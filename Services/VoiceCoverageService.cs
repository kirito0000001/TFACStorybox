using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 语音覆盖率的判据：一行在某个语种下有没有**真文件**、哪些行"别的语种已经配过"。
///
/// <para>
/// 【为什么单独一份】语音页的「语种缺失」筛选（2026-12-12）和文本分区的
/// 「语音标识 / 查账」判的是同一件事：当前语种没配、但别的语种配过的行。
/// 两边各写一遍，改口径时（比如"映射里有就算"还是"文件真在才算"）迟早一处改、一处忘。
/// </para>
/// <para>
/// 【文件存在性由调用方注入】两边的缓存策略不一样：语音页按路径缓存、
/// 文本分区按页面会话缓存。这里只承诺"你给我 exists，我就按它判"，
/// 不自己摸盘 —— 否则分帧铺表时一行会被问好几次，就变成逐行打盘了。
/// </para>
/// </summary>
internal static class VoiceCoverageService
{
    /// <summary>这一行在当前语种下有没有能用的语音文件。</summary>
    public static bool HasVoice(
        ProjectVoiceMapState state,
        string language,
        string rowId,
        Func<string, bool> fileExists)
    {
        if (state is null ||
            string.IsNullOrWhiteSpace(language) ||
            string.IsNullOrWhiteSpace(rowId) ||
            fileExists is null)
        {
            return false;
        }

        var path = state.GetPath(rowId, language);
        return !string.IsNullOrWhiteSpace(path) && fileExists(path);
    }

    /// <summary>
    /// 收出"在**别的语种**里真有文件"的行 Id 集合。
    ///
    /// 【为什么先收成集合】判据要按行问"别的语种有没有配"；
    /// 一千行 × 几百条映射挨个翻会白做很多次。只在这一项筛选时构建一次。
    /// </summary>
    public static HashSet<string> CollectRowsVoicedInOtherLanguages(
        ProjectVoiceMapState state,
        string language,
        Func<string, bool> fileExists)
    {
        var rowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state is null || fileExists is null)
        {
            return rowIds;
        }

        foreach (var (rowId, pathLanguage, path) in state.EnumeratePaths())
        {
            if (string.IsNullOrWhiteSpace(rowId) ||
                string.Equals(pathLanguage, language, StringComparison.OrdinalIgnoreCase) ||
                !fileExists(path))
            {
                continue;
            }

            rowIds.Add(rowId);
        }

        return rowIds;
    }

    /// <summary>
    /// 「语种缺失」：当前语种没有、但别的语种配过这一行。
    ///
    /// 补次级语种（先录中文再录日文）时用它对齐两套：
    /// 切到日文点这一项，剩下的就全是"中文有、日文还没有"的行。
    /// 只看当前语种缺不缺，别的语种有只是**前提**，不是范围。
    /// </summary>
    public static bool IsLanguageMissing(
        ProjectVoiceMapState state,
        string language,
        string rowId,
        HashSet<string> rowsVoicedInOtherLanguages,
        Func<string, bool> fileExists)
    {
        return rowsVoicedInOtherLanguages is not null &&
            !HasVoice(state, language, rowId, fileExists) &&
            rowsVoicedInOtherLanguages.Contains(rowId);
    }
}
