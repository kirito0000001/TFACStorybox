using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 素材对象的传输接口（P8）。
///
/// 【为什么不全走包】包适合没有服务器的时候；有了服务器之后，
/// 按 sha256 直接传对象更快、也更容易重试。两种方式共用同一个指纹，
/// 以后谁快用谁，清单不用变。
/// </summary>
internal interface IAssetTransport
{
    Task<bool> ExistsAsync(string sha256, CancellationToken cancellationToken);

    Task UploadAsync(string filePath, string sha256, CancellationToken cancellationToken);

    Task DownloadAsync(string sha256, string targetPath, CancellationToken cancellationToken);
}
