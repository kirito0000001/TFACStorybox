using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 创建图集的输入参数。
///
/// <paramref name="SourceFolderPath"/> 说的是「素材在哪」：拖进来一个目录时它就是那个目录
/// （打包那一刻现扫，之后往目录里加图也认）；拖进来几张散图时它是**这些图所在的目录**
/// —— 只用来起默认图集名和铺默认落点。
/// <see cref="SourceImages"/> 非空就表示「只打这几张」，空才打包整个 <paramref name="SourceFolderPath"/>。
/// </summary>
internal sealed record AtlasCreateRequest(
    string SourceFolderPath,
    string OutputDirectory,
    string AtlasName,
    string Mode,
    int Columns,
    int Padding,
    bool Trim,
    int MaxSize)
{
    /// <summary>
    /// 拖进来的那几张散图；空 = 打包整个 <see cref="SourceFolderPath"/>。
    /// 顺序由 <see cref="Services.Atlas.AtlasFolderPackService.ResolveSourceImages"/> 按**文件名**重排
    /// —— 序号就是帧号，拖进来和扫目录必须得到同一个顺序。
    /// </summary>
    public IReadOnlyList<string>? SourceImages { get; init; }
}

/// <summary>
/// 拖进来的一堆路径被认成了什么（<see cref="Services.Atlas.AtlasFolderPackService.ClassifyDrop"/> 的结果）。
/// </summary>
/// <param name="FolderPath">这一堆里的那个目录 —— 拖目录就是它自己；拖散图是这些图所在的目录。</param>
/// <param name="Files">非空 = 只打这几张；空 = 打 <paramref name="FolderPath"/> 整个目录。</param>
/// <param name="IgnoredCount">拖进来的东西里没认出来的个数，只报个数不报错。</param>
internal sealed record AtlasDropSelection(
    string FolderPath,
    IReadOnlyList<string> Files,
    int IgnoredCount)
{
    /// <summary>「只打这几张」的那份清单（空 = 打整个目录）。</summary>
    public bool HasFiles => Files.Count > 0;

    /// <summary>认出来东西了没有：认不出来时界面只提示、不换素材。</summary>
    public bool HasSource => Files.Count > 0 || !string.IsNullOrWhiteSpace(FolderPath);

    /// <summary>打包的是整个目录（而不是挑出来的几张）。</summary>
    public bool IsFolderSource => Files.Count == 0 && !string.IsNullOrWhiteSpace(FolderPath);
}

internal sealed record AtlasCreateResult(
    string OutputDirectory,
    string AtlasImagePath,
    string DataFilePath,
    int FrameCount,
    string SizeText)
{
    /// <summary>
    /// 这一趟**实际用的**最大边长。装不下时它会比请求的值大 ——
    /// 界面和日志要把它说出来，否则用户会奇怪「我填的 2048，产物怎么是 4096 宽」。
    /// （请求的值从此是**起点**，不再是硬上限。）
    /// </summary>
    public int MaxSizeUsed { get; init; }

    /// <summary>请求里原来填的值，用来和 <see cref="MaxSizeUsed"/> 比。</summary>
    public int MaxSizeRequested { get; init; }

    /// <summary>最大边长被自动调大过没有（界面据此决定要不要多写一句）。</summary>
    public bool MaxSizeWasRaised => MaxSizeUsed > MaxSizeRequested && MaxSizeRequested > 0;
}

/// <summary>拆分图集的输入参数。</summary>
internal sealed record AtlasExtractRequest(
    string AtlasImagePath,
    string DataFilePath,
    string OutputDirectory,
    bool PasteBackToCanvas);

internal sealed record AtlasExtractFrame(
    string SpriteName,
    string OutputFilePath,
    string? OriginalSourcePath,
    int Width,
    int Height);

internal sealed record AtlasExtractResult(
    string OutputDirectory,
    IReadOnlyList<AtlasExtractFrame> Frames,
    int PaddedToCanvasCount,
    string? ReportPath);
