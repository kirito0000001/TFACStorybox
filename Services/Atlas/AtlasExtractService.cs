using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 「拆分图集」这个工具：一张图集 + 它的坐标 json → 一张张 PNG。
///
/// 支持的坐标文件就是**装箱器写出来的那两种**（都是 TexturePacker 的格式，
/// 所以别人用 TexturePacker 打的图集也能拆）：
/// <list type="bullet">
/// <item>Hash：<c>frames: { "名字": { frame{x,y,w,h}, rotated, trimmed,
///       spriteSourceSize{x,y,w,h}, sourceSize{w,h} } }</c>
///       —— 我们自己的 <c>&lt;图集名&gt;.json</c> 就是这种；</item>
/// <item>Array：<c>frames: [ { filename, frame{...}, ... } ]</c>
///       —— 我们另外写的 <c>.paper2dsprites</c> 是这种。</item>
/// </list>
///
/// **为什么要"贴回原画布"这个开关**：打包时默认裁掉了透明边（<c>trimmed</c>），
/// 直接按格子切出来的图会变小、位置也不对。开这个开关就按 <c>spriteSourceSize</c>
/// 把图贴回 <c>sourceSize</c> 尺寸的透明画布上，拆出来的图能和原始帧逐像素对上。
///
/// 图像读写走 Windows.Graphics.Imaging（和立绘规整同一套），不引 System.Drawing。
/// </summary>
internal sealed class AtlasExtractService
{
    private const string ReportFileName = "_extract_report.json";

    /// <summary>素材库里放这个工具输出的目录名（<c>&lt;素材库&gt;\Tools\AtlasExtract</c>）。</summary>
    public const string OutputFolderName = "AtlasExtract";

    /// <summary>
    /// 默认落点：<c>&lt;素材库&gt;\Tools\AtlasExtract\&lt;图集名&gt;</c>。
    /// 拆出来的图**按名字各占一个目录**：<c>_extract_report.json</c> 是每个目录一份，混在一起会互相盖掉。
    /// </summary>
    public static string ResolveDefaultOutputFolder(string libraryRootPath, string? atlasName) =>
        ToolOutputLayout.Resolve(libraryRootPath, OutputFolderName, atlasName);

    /// <summary>找同名的坐标文件：<c>X.png</c> → <c>X.json</c> / <c>X.paper2dsprites</c>。</summary>
    public static string? ResolveDataFilePath(string atlasImagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasImagePath);
        var stem = Path.GetFileNameWithoutExtension(atlasImagePath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(atlasImagePath))!;
        foreach (var candidate in new[] { $"{stem}.json", $"{stem}.paper2dsprites" })
        {
            var path = Path.Combine(directory, candidate);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public async Task<AtlasExtractResult> ExtractAsync(AtlasExtractRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(request.AtlasImagePath))
        {
            throw new FileNotFoundException("找不到图集图片。", request.AtlasImagePath);
        }

        if (!File.Exists(request.DataFilePath))
        {
            throw new FileNotFoundException(
                "找不到坐标文件，拆不出来（需要打包时一起生成的 json；只有一张 PNG 没法还原每格的位置）。",
                request.DataFilePath);
        }

        var entries = ReadEntries(request.DataFilePath);
        if (entries.Count == 0)
        {
            throw new InvalidOperationException($"坐标文件里没有可拆的格子：{request.DataFilePath}");
        }

        var rotated = entries.Where(entry => entry.Rotated).Select(entry => entry.Name).ToArray();
        if (rotated.Length > 0)
        {
            throw new InvalidOperationException(
                "这份图集里有旋转过的格子（rotated=true），拆分暂不支持："
                + string.Join("、", rotated.Take(5)));
        }

        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);
        // 只删"上一次拆分写出来的那些文件"（报告里记着），不动用户放进来的东西。
        ClearPreviousOutputs(outputDirectory);

        var sheet = await DecodeAsync(request.AtlasImagePath);
        var frames = new List<AtlasExtractFrame>();
        var paddedCount = 0;
        foreach (var entry in entries)
        {
            var rect = entry.Rectangle;
            if (rect.W <= 0 || rect.H <= 0 ||
                rect.X + rect.W > sheet.Width || rect.Y + rect.H > sheet.Height)
            {
                throw new InvalidOperationException(
                    $"坐标文件里的格子越界：{entry.Name}"
                    + $"（{rect.X},{rect.Y} {rect.W}×{rect.H} 超出图集 {sheet.Width}×{sheet.Height}）。");
            }

            var cropped = Crop(sheet, rect);
            int width;
            int height;
            byte[] output;
            if (request.PasteBackToCanvas && entry.SourceSize.W > 0 && entry.SourceSize.H > 0)
            {
                output = PasteBack(cropped, entry, out width, out height);
                if (width != cropped.Width || height != cropped.Height)
                {
                    paddedCount++;
                }
            }
            else
            {
                output = cropped.Pixels;
                width = cropped.Width;
                height = cropped.Height;
            }

            var fileName = $"{SanitizeFileName(entry.Name)}.png";
            var targetPath = Path.Combine(outputDirectory, fileName);
            await WritePngAsync(targetPath, output, width, height);
            frames.Add(new AtlasExtractFrame(entry.Name, targetPath, null, width, height));
        }

        var reportPath = WriteReport(request, outputDirectory, frames, paddedCount);
        return new AtlasExtractResult(outputDirectory, frames, paddedCount, reportPath);
    }

    /// <summary>读坐标文件（两种格式都认）。</summary>
    public static IReadOnlyList<AtlasExtractEntry> ReadEntries(string dataFilePath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(dataFilePath, Encoding.UTF8));
        var root = document.RootElement;
        if (!root.TryGetProperty("frames", out var frames))
        {
            throw new InvalidOperationException(
                $"这份 json 里没有 frames 段，不像是图集的坐标文件：{dataFilePath}");
        }

        var entries = new List<AtlasExtractEntry>();
        if (frames.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in frames.EnumerateObject())
            {
                entries.Add(ParseEntry(property.Name, property.Value, dataFilePath));
            }
        }
        else if (frames.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in frames.EnumerateArray())
            {
                var name = item.TryGetProperty("filename", out var file) ? file.GetString() : null;
                entries.Add(ParseEntry(name ?? $"sprite_{entries.Count + 1:0000}", item, dataFilePath));
            }
        }
        else
        {
            throw new InvalidOperationException($"frames 既不是对象也不是数组：{dataFilePath}");
        }

        return entries;
    }

    private static AtlasExtractEntry ParseEntry(string name, JsonElement element, string dataFilePath)
    {
        if (!element.TryGetProperty("frame", out var frame))
        {
            throw new InvalidOperationException($"坐标文件里的 {name} 没有 frame 段：{dataFilePath}");
        }

        var rect = new AtlasPixelRect(
            frame.GetProperty("x").GetInt32(),
            frame.GetProperty("y").GetInt32(),
            frame.GetProperty("w").GetInt32(),
            frame.GetProperty("h").GetInt32());
        var rotated = element.TryGetProperty("rotated", out var rotatedValue) &&
            rotatedValue.ValueKind == JsonValueKind.True;

        var sourceWidth = 0;
        var sourceHeight = 0;
        if (element.TryGetProperty("sourceSize", out var sizeElement))
        {
            sourceWidth = sizeElement.GetProperty("w").GetInt32();
            sourceHeight = sizeElement.GetProperty("h").GetInt32();
        }

        var offsetX = 0;
        var offsetY = 0;
        if (element.TryGetProperty("spriteSourceSize", out var sourceRectangle))
        {
            offsetX = sourceRectangle.GetProperty("x").GetInt32();
            offsetY = sourceRectangle.GetProperty("y").GetInt32();
        }

        return new AtlasExtractEntry(
            name,
            rect,
            rotated,
            new AtlasPixelSize(sourceWidth, sourceHeight),
            new AtlasPixelPoint(offsetX, offsetY));
    }

    private static AtlasBitmap Crop(AtlasBitmap sheet, AtlasPixelRect rect)
    {
        var target = new byte[rect.W * rect.H * 4];
        for (var row = 0; row < rect.H; row++)
        {
            var sourceOffset = ((rect.Y + row) * sheet.Width + rect.X) * 4;
            var targetOffset = row * rect.W * 4;
            Buffer.BlockCopy(sheet.Pixels, sourceOffset, target, targetOffset, rect.W * 4);
        }

        return new AtlasBitmap(rect.W, rect.H, target);
    }

    /// <summary>把裁过的图贴回原始画布（尺寸与位置都按坐标文件来）。</summary>
    private static byte[] PasteBack(
        AtlasBitmap cropped,
        AtlasExtractEntry entry,
        out int width,
        out int height)
    {
        width = entry.SourceSize.W;
        height = entry.SourceSize.H;
        // BGRA + Premultiplied：全 0 就是完全透明的黑，等于 Clear(Transparent)。
        var canvas = new byte[width * height * 4];
        var copyWidth = Math.Min(cropped.Width, width - entry.Offset.X);
        if (copyWidth <= 0)
        {
            return canvas;
        }

        for (var row = 0; row < cropped.Height; row++)
        {
            var targetY = entry.Offset.Y + row;
            if (targetY < 0 || targetY >= height)
            {
                continue;
            }

            var sourceOffset = row * cropped.Width * 4;
            var targetOffset = (targetY * width + entry.Offset.X) * 4;
            Buffer.BlockCopy(cropped.Pixels, sourceOffset, canvas, targetOffset, copyWidth * 4);
        }

        return canvas;
    }

    /// <summary>删掉上一次拆分写出的文件（读上次的报告，只删它列出来的那些）。</summary>
    private static void ClearPreviousOutputs(string outputDirectory)
    {
        var reportPath = Path.Combine(outputDirectory, ReportFileName);
        if (!File.Exists(reportPath))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(reportPath, Encoding.UTF8));
            if (!document.RootElement.TryGetProperty("frames", out var frames) ||
                frames.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in frames.EnumerateArray())
            {
                var file = item.TryGetProperty("output", out var output) ? output.GetString() : null;
                if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                {
                    AtomicFileWriter.TryDelete(file);
                }
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // 清不掉不该让拆分失败：同名文件后面会被覆盖。
            AtlasLog.Warn($"上次拆分的结果没清干净：{outputDirectory}", error);
        }
    }

    private static string WriteReport(
        AtlasExtractRequest request,
        string outputDirectory,
        IReadOnlyList<AtlasExtractFrame> frames,
        int paddedCount)
    {
        var payload = new Dictionary<string, object?>
        {
            ["atlas"] = Path.GetFileNameWithoutExtension(request.AtlasImagePath),
            ["sheet"] = Path.GetFullPath(request.AtlasImagePath),
            ["data"] = Path.GetFullPath(request.DataFilePath),
            ["pastedBackToCanvas"] = request.PasteBackToCanvas,
            ["paddedFrameCount"] = paddedCount,
            ["frameCount"] = frames.Count,
            ["frames"] = frames.Select(frame => new Dictionary<string, object?>
            {
                ["name"] = frame.SpriteName,
                ["output"] = frame.OutputFilePath,
                ["width"] = frame.Width,
                ["height"] = frame.Height
            }).ToArray()
        };
        var reportPath = Path.Combine(outputDirectory, ReportFileName);
        AtomicFileWriter.WriteAllText(
            reportPath,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return reportPath;
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "sprite" : cleaned;
    }

    private static async Task<AtlasBitmap> DecodeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        return new AtlasBitmap((int)decoder.PixelWidth, (int)decoder.PixelHeight, data.DetachPixelData());
    }

    private static async Task WritePngAsync(string targetPath, byte[] pixels, int width, int height)
    {
        var folderPath = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("拆分结果没有目录。");
        Directory.CreateDirectory(folderPath);
        var tempPath = Path.Combine(folderPath, $".atlas-extract-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)width,
                    (uint)height,
                    96,
                    96,
                    pixels);
                await encoder.FlushAsync();
                stream.Seek(0);
                var length = checked((int)stream.Size);
                var pngBytes = new byte[length];
                using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)length);
                    reader.ReadBytes(pngBytes);
                }

                await File.WriteAllBytesAsync(tempPath, pngBytes);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private sealed record AtlasBitmap(int Width, int Height, byte[] Pixels);
}

/// <summary>坐标文件里的一格。</summary>
internal sealed record AtlasExtractEntry(
    string Name,
    AtlasPixelRect Rectangle,
    bool Rotated,
    AtlasPixelSize SourceSize,
    AtlasPixelPoint Offset);

internal readonly record struct AtlasPixelRect(int X, int Y, int W, int H);

internal readonly record struct AtlasPixelSize(int W, int H);

internal readonly record struct AtlasPixelPoint(int X, int Y);
