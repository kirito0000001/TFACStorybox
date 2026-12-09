using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>分支之间一个文件的变化（PR 审阅列表用）。</summary>
internal sealed record GitChangedFile(string Path, string Status, bool IsAsset)
{
    public string StatusText => Status switch
    {
        "Added" => "新增",
        "Modified" => "修改",
        "Deleted" => "删除",
        "Renamed" => "改名",
        _ => Status
    };
}

/// <summary>PR 列表的状态筛选（Gitee 的 state 参数）。</summary>
internal enum PullRequestFilter
{
    Open,
    All
}

/// <summary>PR 列表里的一条（只保留界面要用的字段）。</summary>
internal sealed record PullRequestSummary(
    int Number,
    string Title,
    string State,
    string Author,
    string HeadRef,
    string BaseRef,
    string WebUrl,
    DateTimeOffset? CreatedAt)
{
    public string StateText => State?.ToLowerInvariant() switch
    {
        "open" => "待审",
        "merged" => "已合并",
        "closed" => "已关闭",
        _ => State ?? string.Empty
    };
}

internal sealed record PullRequestCreateResult(int Number, string WebUrl);

internal sealed record PullRequestMergeResult(bool Merged, string Message);
