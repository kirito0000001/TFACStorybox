using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>冲突里的一条：路径 + 三方文本（二进制/删边为 null）。</summary>
internal sealed record GitConflictEntry(
    string Path,
    string? BaseText,
    string? OursText,
    string? TheirsText)
{
    public bool IsStoryDocument => Path.EndsWith(
        "story.document.json",
        StringComparison.OrdinalIgnoreCase);
}

/// <summary>剧情 JSON 语义合并的结果。</summary>
internal sealed record StoryMergeOutcome(
    bool Success,
    string? MergedJson,
    IReadOnlyList<string> Conflicts,
    int AppliedChanges);
