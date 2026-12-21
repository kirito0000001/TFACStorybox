using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 导入时的一次性文件事务：覆盖/新增/删除前记住旧状态，整个导入失败可退回。
///
/// <para>【备份放哪】放在项目根下的 <c>.galexcle-import-rollback-&lt;guid&gt;</c>，
/// 不落在导出/删除范围内的子目录里，避免替换模式扫描时误删备份；
/// 成功或回滚完成后删除。若回滚本身也失败，备份保留并返回错误让上层写日志/提示。</para>
///
/// <para>【删除语义】替换模式要删的文件先复制一份备份，再走 <see cref="RecycleBinUtility"/>；
/// 回滚时目标不见了就从备份复制回来。成功时备份删除，原文件仍在回收站。</para>
/// </summary>
internal sealed class ImportFileTransaction : IDisposable
{
    private enum OperationKind
    {
        Added,
        Overwritten,
        Deleted
    }

    private sealed record Operation(OperationKind Kind, string TargetPath, string? BackupPath);

    private readonly string _backupRoot;
    private readonly List<Operation> _operations = [];
    private int _backupCounter;
    private bool _finished;

    public ImportFileTransaction(string projectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        _backupRoot = Path.Combine(projectPath, $".galexcle-import-rollback-{Guid.NewGuid():N}");
    }

    /// <summary>回滚时保留的备份目录（只有回滚失败才可能留在项目根下）。</summary>
    public string BackupRoot => _backupRoot;

    /// <summary>
    /// 用暂存文件覆盖/新增目标文件：旧目标先移到备份区（同卷移动很快），
    /// 新文件复制或移入目标；之后任何异常由 <see cref="Rollback"/> 退回。
    /// </summary>
    public void WriteFile(string sourceFile, string targetFile)
    {
        var directory = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(targetFile))
        {
            var backupPath = NextBackupPath("overwritten");
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.Move(targetFile, backupPath);
            _operations.Add(new Operation(OperationKind.Overwritten, targetFile, backupPath));
        }
        else
        {
            _operations.Add(new Operation(OperationKind.Added, targetFile, null));
        }

        File.Copy(sourceFile, targetFile, overwrite: false);
    }

    /// <summary>
    /// 删除一个范围外文件：先复制备份（供回滚），再把真实路径送回收站。
    /// 调用方在进入删除阶段前应已通过写入校验。
    /// </summary>
    public void DeleteFile(string targetFile)
    {
        if (!File.Exists(targetFile))
        {
            return;
        }

        var backupPath = NextBackupPath("deleted");
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        File.Copy(targetFile, backupPath, overwrite: false);
        _operations.Add(new Operation(OperationKind.Deleted, targetFile, backupPath));
        RecycleBinUtility.DeleteFile(targetFile);
    }

    /// <summary>导入全部成功：清掉回滚备份（回收站里的已删文件保持原语义）。</summary>
    public void Commit()
    {
        _finished = true;
        TryDeleteBackupRoot();
    }

    /// <summary>
    /// 逆向撤销本次事务里已经发生的写入/覆盖/删除。
    /// 返回 null 表示全部回滚成功；否则返回错误文字且备份目录保留。
    /// </summary>
    public string? Rollback()
    {
        if (_finished)
        {
            return null;
        }

        var errors = new List<string>();
        for (var index = _operations.Count - 1; index >= 0; index--)
        {
            var operation = _operations[index];
            try
            {
                switch (operation.Kind)
                {
                    case OperationKind.Added:
                        if (File.Exists(operation.TargetPath))
                        {
                            File.Delete(operation.TargetPath);
                        }

                        break;
                    case OperationKind.Overwritten:
                        if (File.Exists(operation.TargetPath))
                        {
                            File.Delete(operation.TargetPath);
                        }

                        if (!string.IsNullOrWhiteSpace(operation.BackupPath) && File.Exists(operation.BackupPath))
                        {
                            var directory = Path.GetDirectoryName(operation.TargetPath);
                            if (!string.IsNullOrWhiteSpace(directory))
                            {
                                Directory.CreateDirectory(directory);
                            }

                            File.Move(operation.BackupPath, operation.TargetPath);
                        }

                        break;
                    case OperationKind.Deleted:
                        if (!File.Exists(operation.TargetPath) &&
                            !string.IsNullOrWhiteSpace(operation.BackupPath) &&
                            File.Exists(operation.BackupPath))
                        {
                            var directory = Path.GetDirectoryName(operation.TargetPath);
                            if (!string.IsNullOrWhiteSpace(directory))
                            {
                                Directory.CreateDirectory(directory);
                            }

                            File.Copy(operation.BackupPath, operation.TargetPath, overwrite: true);
                        }

                        break;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(operation.TargetPath)}：{error.Message}");
            }
        }

        if (errors.Count == 0)
        {
            _finished = true;
            TryDeleteBackupRoot();
            return null;
        }

        // 回滚失败的备份必须保留；清空操作列表避免 Dispose 再追一次。
        _finished = true;
        return $"回滚失败（{errors.Count} 项，备份保留在 {_backupRoot}）：{errors[0]}";
    }

    public void Dispose()
    {
        if (!_finished)
        {
            // 正常路径都应显式 Commit/Rollback；兜底回滚失败时留日志和备份，不抛进收尾路径。
            var rollbackError = Rollback();
            if (rollbackError is not null)
            {
                ToolboxLog.Error($"导入事务清理时回滚失败：{rollbackError}");
            }
        }
    }

    private string NextBackupPath(string category)
    {
        _backupCounter++;
        return Path.Combine(_backupRoot, category, _backupCounter.ToString());
    }

    private void TryDeleteBackupRoot()
    {
        try
        {
            if (Directory.Exists(_backupRoot))
            {
                Directory.Delete(_backupRoot, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"导入回滚备份清理失败（不影响导入结果）：{_backupRoot}", error);
        }
    }
}
