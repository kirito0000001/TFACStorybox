using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// 语音写入类原子命令：统一格式、规范文件名、清理未映射文件、文件锁与原始版。
/// 每个方法都遵守同一个规则：不带 --apply 只出计划；锁定文件一律不碰。
/// </summary>
internal static class VoiceWriteCommands
{
    private const string InvalidUnrealObjectNameCharacters = "\\:*?\"<>|' ,/.&!~@#(){}[]=;^%$`";

    private static VoiceLoudnessPreset Preset => CliVoiceSupport.Preset;

    public static async Task<CliResult> FormatFixAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var items = new List<CliItemReport>();
        var candidates = new List<(string File, CliItemReport Item)>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var format = CliReports.Format(file);
            var locked = scope.Project.IsLocked(file);
            var needsFix = !format.ExtensionIsWav || !format.Canonical;
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = Path.GetFullPath(file),
                Locked = locked,
                Format = format
            };

            if (!needsFix)
            {
                item.Status = "ok";
            }
            else if (!format.ExtensionIsWav)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "not_wav" };
                item.Fixable = false;
            }
            else if (locked)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "format", "locked" };
                item.Fixable = false;
            }
            else if (!invocation.Apply)
            {
                item.Status = "planned";
                item.Reasons = new List<string> { "format" };
                item.Fixable = true;
            }
            else
            {
                item.Status = "needs_fix";
                item.Reasons = new List<string> { "format" };
                item.Fixable = true;
                candidates.Add((file, item));
            }

            items.Add(item);
        }

        string? backupFolder = null;
        if (invocation.Apply && candidates.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ffmpegPath = await CliFfmpegResolver.RequireAsync(invocation, cancellationToken).ConfigureAwait(false);
            backupFolder = Path.Combine(
                WorkspacePathUtility.GetProjectVoiceSnapshotFolderPath(scope.Project.Info, "VoiceFormat"),
                $"{scope.Chapter.Code}-{scope.Language}-{DateTime.Now:yyyyMMdd-HHmmss}");

            var changes = new List<(string OldPath, string NewPath)>();
            foreach (var (file, item) in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ConvertFormatFile(file, backupFolder, ffmpegPath);
                    item.Status = "applied";
                    item.Fixable = false;
                    changes.Add((file, file));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = error.Message;
                }
            }

            if (changes.Count > 0)
            {
                TryRewriteLoudnessCache(scope, changes);
            }
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;
        if (backupFolder is not null)
        {
            data["backupFolder"] = backupFolder;
        }

        var text = new StringBuilder();
        text.AppendLine($"统一格式：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        AppendMutationLines(text, items, FormatFixLine);
        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        AppendMutationSummary(text, summary);
        if (backupFolder is not null)
        {
            text.AppendLine($"格式备份：{backupFolder}");
        }

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult FilenameCheck(CliInvocation invocation)
    {
        RejectApply(invocation, "voice filename check");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var plans = BuildFilenamePlans(scope, files);
        var items = plans.Select(ToFilenameCheckItem).ToList();
        var summary = new
        {
            Total = plans.Count,
            Ok = plans.Count(plan => !plan.NeedsRename),
            NeedsFix = plans.Count(plan => plan.NeedsRename),
            Fixable = plans.Count(plan => plan.NeedsRename && !plan.Locked && plan.Conflict is null),
            Locked = plans.Count(plan => plan.Locked),
            Conflicts = plans.Count(plan => plan.Conflict is not null)
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"文件名检查：{scope.Chapter.Code} / {scope.Language}");
        foreach (var item in items)
        {
            text.AppendLine(FilenameItemLine(item));
        }

        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        text.AppendLine(
            $"合计 {summary.Total} 条：达标 {summary.Ok}，需改名 {summary.NeedsFix}"
            + $"（可自动改名 {summary.Fixable}，锁定 {summary.Locked}，重名/冲突 {summary.Conflicts}）。");

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult FilenameFix(CliInvocation invocation, CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var plans = BuildFilenamePlans(scope, files);
        var items = new List<CliItemReport>();
        var moveItems = new List<(FilenamePlan Plan, CliItemReport Item)>();

        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = new CliItemReport
            {
                File = plan.FileName,
                Path = plan.FullPath,
                CurrentName = plan.FileName,
                SuggestedName = plan.SuggestedFileName,
                Locked = plan.Locked
            };

            if (!plan.NeedsRename)
            {
                item.Status = "ok";
            }
            else
            {
                var reasons = new List<string> { "filename" };
                if (plan.Locked)
                {
                    reasons.Add("locked");
                }
                else if (plan.Conflict is not null)
                {
                    reasons.Add(plan.Conflict);
                }

                item.Reasons = reasons;
                if (plan.Locked)
                {
                    item.Status = "skipped";
                    item.Fixable = false;
                    item.Detail = "已锁定";
                }
                else if (plan.Conflict is not null)
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = ConflictText(plan.Conflict);
                }
                else if (!invocation.Apply)
                {
                    item.Status = "planned";
                    item.Fixable = true;
                }
                else
                {
                    item.Status = "needs_fix";
                    item.Fixable = true;
                    moveItems.Add((plan, item));
                }
            }

            items.Add(item);
        }

        CliVoiceMapDocument? map = null;
        if (moveItems.Count > 0)
        {
            // 映射读不出来就一个文件都不改，避免改完名才发现无法更新映射。
            map = scope.Project.VoiceMapStore.Load();
        }

        var successes = new List<(FilenamePlan Plan, CliItemReport Item)>();
        foreach (var (plan, item) in moveItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(plan.FullPath, plan.TargetPath);
                item.Status = "applied";
                item.Fixable = false;
                item.ResultPath = plan.TargetPath;
                successes.Add((plan, item));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Fixable = false;
                item.Error = error.Message;
            }
        }

        if (successes.Count > 0)
        {
            var mapChanged = false;
            foreach (var (plan, _) in successes)
            {
                if ((map?.UpdatePath(plan.FullPath, plan.TargetPath) ?? 0) > 0)
                {
                    mapChanged = true;
                }
            }

            try
            {
                if (mapChanged)
                {
                    scope.Project.VoiceMapStore.Save(map!);
                }
            }
            catch (CliException error)
            {
                var rollbackFailures = RollbackFilenameMoves(successes);
                var rollbackText = rollbackFailures.Count == 0
                    ? "已回滚文件名。"
                    : $"回滚有 {rollbackFailures.Count} 个失败：{string.Join("；", rollbackFailures)}";
                throw new CliException(error.Code, $"{error.Message}\n{rollbackText}");
            }

            var archive = new VoiceOriginalArchiveService();
            var denoiseCache = new VoiceDenoiseCacheService();
            foreach (var (plan, _) in successes)
            {
                try
                {
                    archive.RenameOriginal(
                        scope.Project.Info,
                        scope.Chapter.Code,
                        scope.Language,
                        plan.FullPath,
                        plan.TargetPath);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ToolboxLog.Warn($"同步原始版文件名失败：{plan.SuggestedFileName}", error);
                }

                try
                {
                    denoiseCache.RenameDenoised(
                        scope.Project.Info,
                        scope.Chapter.Code,
                        scope.Language,
                        plan.FullPath,
                        plan.TargetPath);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ToolboxLog.Warn($"同步去噪缓存文件名失败：{plan.SuggestedFileName}", error);
                }
            }

            TryRewriteLoudnessCache(
                scope,
                successes
                    .Select(success => (OldPath: success.Plan.FullPath, NewPath: success.Plan.TargetPath))
                    .ToList());
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"规范文件名：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        AppendMutationLines(text, items, FilenameItemLine);
        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        AppendMutationSummary(text, summary);

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult OrphanList(CliInvocation invocation)
    {
        RejectApply(invocation, "voice orphan list");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var map = scope.Project.VoiceMapStore.Load();
        var referencedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in map.EnumerateEntries()
                     .Where(entry => string.Equals(entry.Language, scope.Language, StringComparison.OrdinalIgnoreCase)))
        {
            referencedNames.Add(Path.GetFileName(entry.Path));
            try
            {
                referencedPaths.Add(Path.GetFullPath(entry.Path));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ToolboxLog.Warn($"语音映射里有无效路径：{entry.Path}", error);
            }
        }

        var orphans = files
            .Where(file => IsOrphan(file, referencedNames, referencedPaths))
            .ToList();
        var items = orphans.Select(file => new CliItemReport
        {
            File = Path.GetFileName(file),
            Path = Path.GetFullPath(file),
            Status = "orphan",
            Locked = scope.Project.IsLocked(file),
            Reasons = new List<string> { "orphan" },
            Format = CliReports.Format(file),
            Mapping = new CliMappingReport { IsOrphan = true }
        }).ToList();
        var summary = new
        {
            Scanned = files.Count,
            Orphans = items.Count,
            Locked = items.Count(item => item.Locked == true)
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"未映射语音：{scope.Chapter.Code} / {scope.Language}");
        if (items.Count == 0)
        {
            text.AppendLine("没有未映射的语音文件。");
        }

        foreach (var item in items)
        {
            text.AppendLine($"[ORPHAN] {item.File}{(item.Locked == true ? "（已锁定）" : string.Empty)}");
        }

        text.AppendLine($"扫描 {summary.Scanned} 个音频，未映射 {summary.Orphans} 个（锁定 {summary.Locked}）。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult OrphanClean(CliInvocation invocation, CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var map = scope.Project.VoiceMapStore.Load();
        var referencedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in map.EnumerateEntries()
                     .Where(entry => string.Equals(entry.Language, scope.Language, StringComparison.OrdinalIgnoreCase)))
        {
            referencedNames.Add(Path.GetFileName(entry.Path));
            try
            {
                referencedPaths.Add(Path.GetFullPath(entry.Path));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ToolboxLog.Warn($"语音映射里有无效路径：{entry.Path}", error);
            }
        }

        var orphans = files
            .Where(file => IsOrphan(file, referencedNames, referencedPaths))
            .ToList();
        var backupFolder = Path.Combine(
            WorkspacePathUtility.GetProjectVoiceSnapshotFolderPath(scope.Project.Info, "VoiceOrphans"),
            $"{scope.Chapter.Code}-{DateTime.Now:yyyyMMdd-HHmmss}");
        var items = new List<CliItemReport>();
        foreach (var file in orphans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var locked = scope.Project.IsLocked(file);
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = Path.GetFullPath(file),
                Locked = locked,
                Format = CliReports.Format(file)
            };

            if (locked)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "orphan", "locked" };
                item.Fixable = false;
            }
            else if (!invocation.Apply)
            {
                item.Status = "planned";
                item.Reasons = new List<string> { "orphan" };
                item.Fixable = true;
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(backupFolder);
                    var backupPath = Path.Combine(backupFolder, item.File);
                    File.Move(item.Path, backupPath);
                    item.Status = "applied";
                    item.Fixable = false;
                    item.BackupPath = backupPath;
                    item.ResultPath = backupPath;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = error.Message;
                }
            }

            items.Add(item);
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["scanned"] = files.Count;
        data["items"] = items;
        data["summary"] = summary;
        if (invocation.Apply && items.Any(item => item.Status == "applied"))
        {
            data["backupFolder"] = backupFolder;
        }

        var text = new StringBuilder();
        text.AppendLine($"清理未映射语音：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        if (items.Count == 0)
        {
            text.AppendLine("没有未映射的语音文件。");
        }

        AppendMutationLines(text, items, OrphanCleanLine);
        AppendMutationSummary(text, summary);
        if (data.TryGetValue("backupFolder", out var backup) && backup is string folder)
        {
            text.AppendLine($"备份目录：{folder}");
        }

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult LockList(CliInvocation invocation)
    {
        RejectApply(invocation, "voice lock list");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var items = files.Select(file => new CliItemReport
        {
            File = Path.GetFileName(file),
            Path = Path.GetFullPath(file),
            Status = "ok",
            Locked = scope.Project.IsLocked(file)
        }).ToList();
        var summary = new
        {
            Total = items.Count,
            Locked = items.Count(item => item.Locked == true),
            Unlocked = items.Count(item => item.Locked != true)
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"文件锁：{scope.Chapter.Code} / {scope.Language}");
        foreach (var item in items)
        {
            text.AppendLine($"[{(item.Locked == true ? "LOCK" : "OPEN")}] {item.File}");
        }

        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        text.AppendLine($"合计 {summary.Total} 条：已锁定 {summary.Locked}，未锁定 {summary.Unlocked}。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult LockSetOrClear(CliInvocation invocation, bool locked, CancellationToken cancellationToken)
    {
        if (invocation.Files.Count == 0)
        {
            throw new CliUsageException("设置/解除文件锁必须用 --file 明确指定要改的语音文件。");
        }

        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var store = new VoiceFileLockStore();
        var currentLocks = store.Read(scope.Project.Info);
        var items = new List<CliItemReport>();
        var changedItems = new List<(CliItemReport Item, string FullPath)>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.GetFullPath(file);
            var isLocked = currentLocks.Contains(fullPath);
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = fullPath,
                Locked = isLocked
            };

            if (isLocked == locked)
            {
                item.Status = "ok";
            }
            else
            {
                item.Reasons = new List<string> { locked ? "lock" : "unlock" };
                if (!invocation.Apply)
                {
                    item.Status = "planned";
                    item.Fixable = true;
                }
                else
                {
                    item.Status = "needs_fix";
                    item.Fixable = true;
                    changedItems.Add((item, fullPath));
                }
            }

            items.Add(item);
        }

        if (invocation.Apply && changedItems.Count > 0)
        {
            var updated = new HashSet<string>(currentLocks, StringComparer.OrdinalIgnoreCase);
            foreach (var (_, fullPath) in changedItems)
            {
                if (locked)
                {
                    updated.Add(fullPath);
                }
                else
                {
                    updated.Remove(fullPath);
                }
            }

            var written = store.Write(scope.Project.Info, updated);
            foreach (var (item, _) in changedItems)
            {
                item.Status = written ? "applied" : "failed";
                item.Fixable = false;
                item.Locked = written ? locked : item.Locked;
                if (!written)
                {
                    item.Error = "文件锁状态没有改变（保存失败，详见日志）";
                }
            }
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"{(locked ? "设置" : "解除")}文件锁：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        AppendMutationLines(text, items, LockItemLine);
        AppendMutationSummary(text, summary);

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult OriginalList(CliInvocation invocation)
    {
        RejectApply(invocation, "voice original list");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var archive = new VoiceOriginalArchiveService();
        var items = files.Select(file =>
        {
            var exists = archive.HasOriginal(scope.Project.Info, scope.Chapter.Code, scope.Language, file);
            return new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = Path.GetFullPath(file),
                Status = "ok",
                HasOriginal = exists,
                OriginalPath = archive.GetOriginalPath(scope.Project.Info, scope.Chapter.Code, scope.Language, file)
            };
        }).ToList();
        var summary = new
        {
            Total = items.Count,
            WithOriginal = items.Count(item => item.HasOriginal == true),
            MissingOriginal = items.Count(item => item.HasOriginal != true)
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"原始版：{scope.Chapter.Code} / {scope.Language}");
        foreach (var item in items)
        {
            text.AppendLine($"[{(item.HasOriginal == true ? "HAS" : "NONE")}] {item.File}");
        }

        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        text.AppendLine($"合计 {summary.Total} 条：有原始版 {summary.WithOriginal}，没有原始版 {summary.MissingOriginal}。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult OriginalRestore(CliInvocation invocation, CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var archive = new VoiceOriginalArchiveService();
        var items = new List<CliItemReport>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var originalPath = archive.GetOriginalPath(scope.Project.Info, scope.Chapter.Code, scope.Language, file);
            var hasOriginal = File.Exists(originalPath);
            var locked = scope.Project.IsLocked(file);
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = Path.GetFullPath(file),
                Locked = locked,
                HasOriginal = hasOriginal,
                OriginalPath = originalPath
            };

            if (locked)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "locked" };
                item.Fixable = false;
            }
            else if (!hasOriginal)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "no_original" };
                item.Fixable = false;
            }
            else if (!invocation.Apply)
            {
                item.Status = "planned";
                item.Fixable = true;
            }
            else
            {
                try
                {
                    if (archive.TryRestore(scope.Project.Info, scope.Chapter.Code, scope.Language, file))
                    {
                        item.Status = "applied";
                        item.Fixable = false;
                        item.ResultPath = Path.GetFullPath(file);
                    }
                    else
                    {
                        item.Status = "failed";
                        item.Fixable = false;
                        item.Error = "原始版文件已经不在了";
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = error.Message;
                }
            }

            items.Add(item);
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"还原原始版：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        AppendMutationLines(text, items, OriginalRestoreLine);
        AppendMutationSummary(text, summary);

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult OriginalPurge(CliInvocation invocation, CancellationToken cancellationToken)
    {
        if (invocation.Files.Count > 0)
        {
            throw new CliUsageException("voice original purge 不接受 --file；它按整章清理没有对应工作文件的原始版。");
        }

        var scope = CliVoiceSupport.LoadScope(invocation);
        var liveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(scope.FolderPath))
        {
            foreach (var file in Directory.EnumerateFiles(scope.FolderPath, "*.wav", SearchOption.AllDirectories))
            {
                liveNames.Add(Path.GetFileName(file));
            }
        }

        var originalsFolder = WorkspacePathUtility.GetProjectVoiceOriginalsFolderPath(
            scope.Project.Info,
            scope.Chapter.Code,
            scope.Language);
        var originals = Directory.Exists(originalsFolder)
            ? Directory.EnumerateFiles(originalsFolder, "*", SearchOption.TopDirectoryOnly)
                .Where(file => !liveNames.Contains(Path.GetFileName(file)))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<string>();
        var items = new List<CliItemReport>();
        foreach (var originalPath in originals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = new CliItemReport
            {
                File = Path.GetFileName(originalPath),
                Path = originalPath,
                Status = invocation.Apply ? "needs_fix" : "planned",
                Reasons = new List<string> { "orphan_original" }
            };
            if (!invocation.Apply)
            {
                item.Fixable = true;
            }

            items.Add(item);
        }

        if (invocation.Apply && originals.Count > 0)
        {
            var archive = new VoiceOriginalArchiveService();
            archive.PurgeUnreachable(scope.Project.Info, scope.Chapter.Code, scope.Language, liveNames);
            foreach (var item in items)
            {
                if (File.Exists(item.Path))
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = "没有移走（可能在回收站处理时失败，详见日志）";
                }
                else
                {
                    item.Status = "applied";
                    item.Fixable = false;
                }
            }
        }

        var summary = Summarize(items);
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"清理无主原始版：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用（移入回收站）" : "模式：预览（加 --apply 才写入）");
        if (items.Count == 0)
        {
            text.AppendLine("没有可清理的原始版。");
        }

        AppendMutationLines(text, items, OriginalPurgeLine);
        AppendMutationSummary(text, summary);

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private static List<FilenamePlan> BuildFilenamePlans(CliVoiceScope scope, IReadOnlyList<string> files)
    {
        var raw = new List<FilenamePlan>();
        foreach (var file in files)
        {
            var fullPath = Path.GetFullPath(file);
            var fileName = Path.GetFileName(fullPath);
            var stem = Path.GetFileNameWithoutExtension(fullPath);
            var safeStem = NormalizeFilenameStem(stem);
            var suggestedName = safeStem + Path.GetExtension(fullPath);
            var needsRename = !string.Equals(stem, safeStem, StringComparison.Ordinal);
            var targetPath = needsRename
                ? Path.Combine(Path.GetDirectoryName(fullPath)!, suggestedName)
                : fullPath;
            raw.Add(new FilenamePlan(
                fullPath,
                fileName,
                suggestedName,
                targetPath,
                needsRename,
                scope.Project.IsLocked(fullPath),
                null));
        }

        var targetCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in raw.Where(plan => plan.NeedsRename))
        {
            targetCounts[plan.TargetPath] = targetCounts.GetValueOrDefault(plan.TargetPath) + 1;
        }

        return raw.Select(plan =>
        {
            if (!plan.NeedsRename)
            {
                return plan;
            }

            string? conflict = null;
            if (targetCounts.GetValueOrDefault(plan.TargetPath) > 1)
            {
                conflict = "target_conflict";
            }
            else if ((File.Exists(plan.TargetPath) || Directory.Exists(plan.TargetPath)) &&
                     !string.Equals(plan.TargetPath, plan.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                conflict = "target_exists";
            }

            return plan with { Conflict = conflict };
        }).ToList();
    }

    private static CliItemReport ToFilenameCheckItem(FilenamePlan plan)
    {
        var item = new CliItemReport
        {
            File = plan.FileName,
            Path = plan.FullPath,
            CurrentName = plan.FileName,
            SuggestedName = plan.SuggestedFileName,
            Locked = plan.Locked
        };
        if (!plan.NeedsRename)
        {
            item.Status = "ok";
            return item;
        }

        var reasons = new List<string> { "filename" };
        if (plan.Locked)
        {
            reasons.Add("locked");
        }
        else if (plan.Conflict is not null)
        {
            reasons.Add(plan.Conflict);
        }

        item.Status = "needs_fix";
        item.Reasons = reasons;
        item.Fixable = !plan.Locked && plan.Conflict is null;
        item.Detail = plan.Conflict is not null ? ConflictText(plan.Conflict) : (plan.Locked ? "已锁定" : null);
        return item;
    }

    private static List<string> RollbackFilenameMoves(
        IReadOnlyList<(FilenamePlan Plan, CliItemReport Item)> successes)
    {
        var failures = new List<string>();
        for (var index = successes.Count - 1; index >= 0; index--)
        {
            var plan = successes[index].Plan;
            try
            {
                if (File.Exists(plan.TargetPath))
                {
                    File.Move(plan.TargetPath, plan.FullPath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{plan.SuggestedFileName}：{error.Message}");
            }
        }

        return failures;
    }

    private static void ConvertFormatFile(string file, string backupFolder, string ffmpegPath)
    {
        var tempPath = file + ".converting.wav";
        try
        {
            Directory.CreateDirectory(backupFolder);
            File.Copy(file, Path.Combine(backupFolder, Path.GetFileName(file)), overwrite: true);
            VoiceAudioFormat.Convert(ffmpegPath, file, tempPath, out _);
            File.Move(tempPath, file, overwrite: true);
        }
        catch
        {
            AtomicFileWriter.TryDelete(tempPath);
            throw;
        }
    }

    private static void TryRewriteLoudnessCache(
        CliVoiceScope scope,
        IReadOnlyList<(string OldPath, string NewPath)> changes)
    {
        try
        {
            CliVoiceCache.OnFilesRewritten(
                scope.Project,
                scope.Chapter.Code,
                scope.Language,
                Preset,
                changes);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ToolboxLog.Warn("更新响度缓存失败（不影响已完成的文件处理）。", error);
        }
    }

    private static string NormalizeFilenameStem(string stem)
    {
        var normalized = new string(stem
            .Select(character => char.IsWhiteSpace(character) || InvalidUnrealObjectNameCharacters.Contains(character)
                ? '_'
                : character)
            .ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? "Asset" : normalized;
    }

    private static bool IsOrphan(
        string file,
        IReadOnlySet<string> referencedNames,
        IReadOnlySet<string> referencedPaths)
    {
        var name = Path.GetFileName(file);
        if (referencedNames.Contains(name))
        {
            return false;
        }

        try
        {
            return !referencedPaths.Contains(Path.GetFullPath(file));
        }
        catch (Exception)
        {
            // 判断不了就当它被引用 —— 不搬。
            return false;
        }
    }

    internal static MutationSummary Summarize(IReadOnlyList<CliItemReport> items)
    {
        return new MutationSummary(
            items.Count,
            items.Count(item => item.Status == "ok"),
            items.Count(IsOpenWork),
            items.Count(item => item.Status == "applied"),
            items.Count(item => item.Status == "planned"),
            items.Count(item => item.Status == "skipped"),
            items.Count(item => item.Status == "failed"),
            items.Count(item => item.Locked == true));
    }

    private static bool IsOpenWork(CliItemReport item) =>
        item.Status is "needs_fix" or "planned" or "skipped" or "failed";

    private static void AppendMutationLines(
        StringBuilder text,
        IReadOnlyList<CliItemReport> items,
        Func<CliItemReport, string> lineFormatter)
    {
        foreach (var item in items)
        {
            text.AppendLine(lineFormatter(item));
        }
    }

    internal static void AppendMutationSummary(StringBuilder text, MutationSummary summary)
    {
        text.AppendLine(
            $"合计 {summary.Total} 条：达标 {summary.Ok}，仍需处理 {summary.NeedsFix}"
            + $"（已处理 {summary.Applied}，计划中 {summary.Planned}，跳过 {summary.Skipped}，"
            + $"失败 {summary.Failed}，锁定 {summary.Locked}）。");
    }

    private static string FormatFixLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "ok" => "格式合规",
            "skipped" when item.Reasons?.Contains("locked") == true => "已锁定",
            "skipped" when item.Reasons?.Contains("not_wav") == true => "非 WAV（不自动处理）",
            "planned" or "needs_fix" => "待统一格式",
            "applied" => "格式已统一",
            "failed" => $"失败：{item.Error}",
            _ => "跳过"
        };
        return $"{Marker(item)} {item.File}  {detail}";
    }

    private static string OrphanCleanLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "skipped" => "已锁定",
            "planned" => "待移入备份",
            "applied" => "已移入备份",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{Marker(item)} {item.File}  {detail}";
    }

    private static string LockItemLine(CliItemReport item)
    {
        var wantsLock = item.Reasons?.Contains("lock") == true;
        var detail = item.Status switch
        {
            "ok" => item.Locked == true ? "已锁定" : "未锁定",
            "planned" => wantsLock ? "待锁定" : "待解锁",
            "applied" => wantsLock ? "已锁定" : "已解锁",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{Marker(item)} {item.File}  {detail}";
    }

    private static string OriginalRestoreLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "skipped" when item.Reasons?.Contains("locked") == true => "已锁定",
            "skipped" when item.Reasons?.Contains("no_original") == true => "没有原始版",
            "planned" => "待还原",
            "applied" => "已还原原始版",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{Marker(item)} {item.File}  {detail}";
    }

    private static string OriginalPurgeLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "planned" => "待移入回收站",
            "applied" => "已移入回收站",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{Marker(item)} {item.File}  {detail}";
    }

    private static string FilenameItemLine(CliItemReport item)
    {
        var name = item.CurrentName ?? item.File;
        if (!string.IsNullOrWhiteSpace(item.SuggestedName) &&
            !string.Equals(item.SuggestedName, name, StringComparison.Ordinal))
        {
            name += $" → {item.SuggestedName}";
        }

        var detail = item.Status switch
        {
            "ok" => "命名合规",
            "needs_fix" => item.Fixable == true ? "待改名" : "需改名但不能自动处理",
            "planned" => "待改名",
            "applied" => "已改名",
            "skipped" => string.IsNullOrWhiteSpace(item.Detail) ? "跳过" : item.Detail!,
            "failed" => string.IsNullOrWhiteSpace(item.Error) ? "失败" : item.Error!,
            _ => item.Status
        };
        return $"{Marker(item)} {name}  {detail}";
    }

    internal static string Marker(CliItemReport item) =>
        item.Status switch
        {
            "ok" => "[OK]",
            "applied" => "[DONE]",
            "planned" or "needs_fix" => "[FIX]",
            "skipped" => "[SKIP]",
            "failed" => "[FAIL]",
            "orphan" => "[ORPHAN]",
            _ => "[--]"
        };

    private static string ConflictText(string conflict) =>
        conflict switch
        {
            "target_exists" => "目标文件名已存在",
            "target_conflict" => "多个文件会改成同一个名字",
            _ => conflict
        };

    private static void RejectApply(CliInvocation invocation, string commandName)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException($"`{commandName}` 是只读命令，不能加 --apply。");
        }
    }

    private sealed record FilenamePlan(
        string FullPath,
        string FileName,
        string SuggestedFileName,
        string TargetPath,
        bool NeedsRename,
        bool Locked,
        string? Conflict);

    internal sealed record MutationSummary(
        int Total,
        int Ok,
        int NeedsFix,
        int Applied,
        int Planned,
        int Skipped,
        int Failed,
        int Locked);
}
