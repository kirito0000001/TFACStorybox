using System;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 导出包里**永远不带**的「本机工件」。
///
/// 【它们是什么】描述「这台机器上做到哪一步了」的文件，而不是内容本身：
/// 同步状态（<c>unreal-sync-state.json</c>）、同步的中间产物（<c>UnrealSync/</c>）、
/// AI 剧情的逐次备份（<c>AIStoryFillBackups/</c>）、CSV 导出崩在中途才会留下的事务残留
/// （<c>.story-csv-export-transaction</c>），以及语音映射的历史迁移备份
/// （<c>story.voice-map.*.json</c>）。发给对方只会让对方以为已经同步过
/// （2026-10-15 交接协作者时定的口径）。
///
/// 【为什么单独一份】这条判据原来写在 <see cref="FolderBackupService"/> 里，只服务
/// 「整目录压包」那条链路。导出统一到勾选树之后，<see cref="PackageSelectionService"/>
/// 也要同一批名字 —— 两处各写一份，早晚会漂成「导出」和「备份」给出不同结果。
///
/// ⚠️ 这里只判「本机工件」。备份目录（<c>Backups</c> / <c>*Backups</c>）是另一条规则：
/// 备份和导出**都**要跳它，所以由各自的调用方先判。
/// </summary>
internal static class ExportIgnoreRules
{
    /// <summary>导出时跳过的目录名（相对被导出对象根、任意层级）。</summary>
    private static readonly string[] LocalArtifactFolderNames =
    [
        // 同步的中间产物（无头实例的计划 / 日志）。
        "UnrealSync",
        // AI 填表的逐次备份：对方拿到会当成正式数据。
        "AIStoryFillBackups",
        // 损坏项目数据的自动恢复备份：只在本机排错/恢复用，发给对方会让对方导入损坏副本。
        "RecoveryBackups",
        // CSV 导出事务残留：正常跑完会自己删，只有崩在中途才留下。
        ".story-csv-export-transaction"
    ];

    /// <summary>导出时跳过的文件名（同样只描述本机状态）。</summary>
    private static readonly string[] LocalArtifactFileNames =
    [
        // 同步状态：本机做到哪一步了，对方不需要。
        "unreal-sync-state.json",
        // AI 填表的导入状态（和上面同一个目录，见 AiStoryFillService）。
        "ai-story-import-state.json"
    ];

    /// <summary>
    /// 历史迁移备份的名字前缀：<c>story.voice-map.&lt;时间戳&gt;.json</c>。
    /// 迁移会留一批这种备份，正牌的那份不带时间戳。
    /// </summary>
    private const string LocalArtifactFilePrefix = "story.voice-map.";

    /// <summary>前缀要放行的正牌文件（备注映射本身是要带走的）。</summary>
    private const string KeptVoiceMapFileName = "story.voice-map.json";

    /// <summary>
    /// 一条**相对被导出对象根**的路径是不是本机工件。
    ///
    /// 【只看相对路径】按路径段比，不看盘符：工作区上层目录恰好叫
    /// <c>UnrealSync</c> 之类时，不该让整份导出被跳空。
    /// </summary>
    public static bool ShouldSkipLocalArtifact(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var segments = relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        if (segments.Any(segment =>
                LocalArtifactFolderNames.Contains(segment, StringComparer.OrdinalIgnoreCase)))
        {
            return true;
        }

        // 导入事务失败时可能留下的回滚备份目录（项目根下，带唯一后缀）。
        if (segments.Any(segment =>
                segment.StartsWith(".galexcle-import-rollback-", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var fileName = segments[^1];
        if (LocalArtifactFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return fileName.StartsWith(LocalArtifactFilePrefix, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(fileName, KeptVoiceMapFileName, StringComparison.OrdinalIgnoreCase);
    }
}
