using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 任务（Issue）的平台接口。P6 只实现 Gitee；GitHub/Gitea 以后按同一份接口加。
/// </summary>
internal interface IIssueProvider
{
    /// <summary>列未关闭的 Issue。</summary>
    Task<IReadOnlyList<IssueSummary>> ListOpenAsync(
        string owner,
        string repo,
        string token,
        CancellationToken cancellationToken);

    Task<IssueCreateResult> CreateAsync(
        string owner,
        string repo,
        string token,
        string title,
        string body,
        CancellationToken cancellationToken);

    Task CommentAsync(
        string owner,
        string repo,
        string token,
        int number,
        string body,
        CancellationToken cancellationToken);
}
