using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 章节认领的抽象（P8）：有服务器时走 HTTP，没有时读写 <c>Tools/claims.json</c>。
/// 界面只认这个接口，所以接不接服务器都不用改页面。
/// </summary>
internal interface IClaimService
{
    Task<IReadOnlyList<ChapterClaimEntry>> ReadActiveAsync(
        string projectPath,
        CancellationToken cancellationToken);

    Task<ChapterClaimResult> ClaimAsync(
        string projectPath,
        string chapterCode,
        string member,
        string? note,
        bool force,
        CancellationToken cancellationToken);

    Task<bool> ReleaseAsync(
        string projectPath,
        string chapterCode,
        string member,
        CancellationToken cancellationToken);
}
