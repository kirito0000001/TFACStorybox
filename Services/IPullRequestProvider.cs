using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 合并请求（PR）的平台接口。P5 只实现 Gitee；GitHub / 自建 Gitea 以后按同一份接口加。
///
/// 【为什么评论单独一个方法】Gitee 的 PR 审阅接口在不同版本上不完全一样，
/// 但「在 PR 下发一条评论」走的是 Issue 评论接口，稳定得多；先把评论接通，
/// 正式的 Approve/Request changes 等实测平台端点后再补。
/// </summary>
internal interface IPullRequestProvider
{
    string Name { get; }

    /// <summary>这个平台能不能处理给定的远端地址。</summary>
    bool CanHandle(string remoteUrl);

    /// <summary>从 <c>https://host/owner/repo.git</c> 里拆出 owner/repo。</summary>
    (string Owner, string Repo)? ParseRepository(string remoteUrl);

    Task<IReadOnlyList<PullRequestSummary>> ListAsync(
        string owner,
        string repo,
        string token,
        PullRequestFilter filter,
        CancellationToken cancellationToken);

    Task<PullRequestCreateResult> CreateAsync(
        string owner,
        string repo,
        string token,
        string title,
        string body,
        string head,
        string baseBranch,
        CancellationToken cancellationToken);

    Task<PullRequestMergeResult> MergeAsync(
        string owner,
        string repo,
        string token,
        int number,
        CancellationToken cancellationToken);

    Task CommentAsync(
        string owner,
        string repo,
        string token,
        int number,
        string body,
        CancellationToken cancellationToken);
}
