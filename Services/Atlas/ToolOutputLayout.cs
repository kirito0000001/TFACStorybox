using System;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 工具输出往哪落：一律 <c>&lt;素材库&gt;\Tools\&lt;工具目录&gt;[\&lt;名字&gt;]</c>。
///
/// 和音频那边同一个规矩（<c>Tools\Audio\ffmpeg</c>），也和源工具箱
/// 「所有工具输出都收在 Tools 下面」一致：一类工具一个目录、一套东西一个子目录
/// （<c>Tools\Atlas\&lt;图集名&gt;</c>、<c>Tools\AtlasExtract\&lt;图集名&gt;</c>）。
///
/// 素材库路径只有壳知道，所以这里每个入口都要调用方传进来 ——
/// 服务自己不去猜盘上的位置。
/// </summary>
internal static class ToolOutputLayout
{
    /// <summary>素材库里放各种工具输出的那一层目录名。</summary>
    public const string ToolsFolderName = "Tools";

    /// <summary><c>&lt;素材库&gt;\Tools</c>。</summary>
    public static string ResolveToolsRoot(string libraryRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryRootPath);
        return System.IO.Path.Combine(libraryRootPath, ToolsFolderName);
    }

    /// <summary>
    /// <c>&lt;素材库&gt;\Tools\&lt;工具目录&gt;[\&lt;名字&gt;]</c>。
    /// <paramref name="name"/> 空着就只到工具目录 —— 名字还没填时给出的落点也算能用。
    /// </summary>
    public static string Resolve(string libraryRootPath, string toolFolderName, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolFolderName);
        var folder = System.IO.Path.Combine(ResolveToolsRoot(libraryRootPath), toolFolderName.Trim());
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? folder : System.IO.Path.Combine(folder, trimmed);
    }
}
