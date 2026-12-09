using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 一个文件在「索引 / 工作区」里的变化类型。
///
/// 【为什么不直接用 LibGit2Sharp 的 FileStatus】那份枚举是位标志，
/// 一个文件可以同时「已暂存新增 + 工作区又改了」；页面只需要一句人话。
/// 两边各留一份会让 UI 到处判位，所以在服务层就归一成这几类。
/// </summary>
internal enum GitChangeKind
{
    Added,
    Modified,
    Deleted,
    Renamed,
    Conflicted,
    Untracked
}

/// <summary>
/// 变更列表里的一行。
/// </summary>
/// <param name="Path">项目相对路径，统一用 <c>/</c>。</param>
/// <param name="IsStaged">这条改动是否已经在索引里（仅用于显示，提交时会按勾选重排索引）。</param>
internal sealed record GitChangeEntry(string Path, GitChangeKind Kind, bool IsStaged)
{
    /// <summary>列表里那一小列「新增 / 修改 / 删除」。</summary>
    public string KindText => Kind switch
    {
        GitChangeKind.Added => "新增",
        GitChangeKind.Modified => "修改",
        GitChangeKind.Deleted => "删除",
        GitChangeKind.Renamed => "改名",
        GitChangeKind.Conflicted => "冲突",
        GitChangeKind.Untracked => "未跟踪",
        _ => "变化"
    };

    /// <summary>能不能「还原到最近一次提交」；未跟踪文件没有历史版本，不提供。</summary>
    public bool CanRestore => Kind is GitChangeKind.Modified
        or GitChangeKind.Deleted
        or GitChangeKind.Renamed;
}

/// <summary>
/// 一次仓库状态读取的结果。
///
/// 【为什么把分支、HEAD、领先落后一起带回来】它们和变更列表是同一时刻的现场；
/// 分几次读会出现「变更里有 3 个文件、HEAD 还是上一个提交」的错位。
/// </summary>
internal sealed record GitRepositoryStatus(
    string BranchName,
    bool IsUnborn,
    string? HeadSha,
    string? HeadMessage,
    string? HeadAuthor,
    DateTimeOffset? HeadWhen,
    string? UpstreamBranch,
    int? AheadBy,
    int? BehindBy,
    IReadOnlyList<GitChangeEntry> Changes)
{
    public string ShortHeadSha => string.IsNullOrWhiteSpace(HeadSha)
        ? string.Empty
        : HeadSha[..Math.Min(7, HeadSha.Length)];
}

/// <summary>历史列表里的一条提交。</summary>
internal sealed record GitCommitInfo(
    string Sha,
    string Message,
    string AuthorName,
    DateTimeOffset When)
{
    public string ShortSha => Sha[..Math.Min(7, Sha.Length)];
}

/// <summary>提交身份（写进 commit 的 author/committer）。</summary>
internal sealed record GitIdentity(string Name, string Email)
{
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Email);

    public static readonly GitIdentity Empty = new(string.Empty, string.Empty);
}

/// <summary>初始化仓库的结果：新建了哪些文件，面板上要如实说。</summary>
internal sealed record GitInitializationResult(bool Created, IReadOnlyList<string> CreatedFiles);

/// <summary>提交结果。</summary>
internal sealed record GitCommitResult(string Sha, string Message)
{
    public string ShortSha => Sha[..Math.Min(7, Sha.Length)];
}

/// <summary>拉取结果（一句话给界面显示）。</summary>
internal sealed record GitPullResult(string Summary);

/// <summary>推送结果（一句话给界面显示）。</summary>
internal sealed record GitPushResult(string Summary);
