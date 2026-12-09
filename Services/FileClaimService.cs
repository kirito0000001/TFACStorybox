using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>没有服务器时的认领实现：包一层现有的 <see cref="ChapterClaimService"/>。</summary>
internal sealed class FileClaimService : IClaimService
{
    private readonly ChapterClaimService _inner = new();

    public Task<IReadOnlyList<ChapterClaimEntry>> ReadActiveAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_inner.ReadActive(projectPath));
    }

    public Task<ChapterClaimResult> ClaimAsync(
        string projectPath,
        string chapterCode,
        string member,
        string? note,
        bool force,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_inner.Claim(projectPath, chapterCode, member, note, force));
    }

    public Task<bool> ReleaseAsync(
        string projectPath,
        string chapterCode,
        string member,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_inner.Release(projectPath, chapterCode, member));
    }
}
