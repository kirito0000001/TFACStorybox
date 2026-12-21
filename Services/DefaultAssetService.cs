using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>
/// 素材库的**默认素材**：随程序走、不归用户管的那几个。
///
/// 【有哪些】
/// - 背景图三张：<c>BG00_BlackTex</c>（纯黑）、<c>BG01_WhiteTex</c>（纯白）、
///   <c>BG02_AirTex</c>（透明）—— 黑屏转场、淡出、纯色卡都靠它们，缺一张剧情号就会错位；
///   它们仍占背景目录前三个位置，但不在背景图素材列表中显示；
/// - BGM / 环境音各一个 <c>……_SoundAir（无声音）</c>：**静音素材**。
///   停 BGM / 停环境音的函数在某些章节里不生效时，就靠把号切到这个"无声音"来兜底；
///   没有它，停不掉就只能留空号，而空号在引擎那边不等于静音。
///
/// 【为什么运行时生成，而不是往仓库塞文件】
/// 纯色 PNG 和静音 WAV 都是确定性的字节，生成比维护二进制副本干净；也省得 `Assets/`
/// 里塞几张没人看得懂的图。生成只发生在文件不存在时（<see cref="EnsureDefaults"/> 幂等）。
///
/// 【不能删、不能移】<see cref="IsProtectedDefault(string)"/> 是各处删除 / 移动入口的判据：
/// 背景三张与两个 SoundAir 在列表里的**位置就是剧情里的号**，挪一下全章的号都会跟着错。
/// </summary>
internal static class DefaultAssetService
{
    public const string BlackTextureFileName = "BG00_BlackTex.png";
    public const string WhiteTextureFileName = "BG01_WhiteTex.png";
    public const string AirTextureFileName = "BG02_AirTex.png";

    /// <summary>静音音频的文件名主干（后面的「（无声音）」备注可有可无）。</summary>
    public const string MusicSilenceFilePrefix = "BGM00_SoundAir";
    public const string AmbientSilenceFilePrefix = "Sc00_SoundAir";

    private const string SilenceRemark = "（无声音）";

    /// <summary>背景图默认三张（按显示顺序）。</summary>
    public static readonly IReadOnlyList<string> DefaultBackgroundFileNames =
        [BlackTextureFileName, WhiteTextureFileName, AirTextureFileName];

    /// <summary>
    /// 默认背景靠**纹理名**认（BlackTex / WhiteTex / AirTex），不认前面的编号。
    ///
    /// 【为什么不能认编号】用户库里的实际顺序是 `BG00_BlackTex` / `BG01_AirTex` /
    /// `BG02_WhiteTex`（日志 2026-11-24 17:20 实证）—— 编号和纹理的对应关系不是固定的；
    /// 按编号写死会漏保护（那次 `BG02_WhiteTex` 就被成功移动了）。
    ///
    /// 【为什么不能再用 Contains】`BG12_AirTex11` 这种“拿默认图当占位、名字后面加序号”的
    /// 文件也被 `Contains("AirTex")` 算成默认素材，导致用户想删占位时被拦住
    ///（2026-12-02）。这里只认「默认纹理名 + 可选备注」：备注必须以 `_`、空格、`(`、`（`
    /// 开头；`AirTex11` 这种直接跟数字的不算。
    /// </summary>
    private static readonly Regex DefaultBackgroundNamePattern = new(
        @"^(?:BG[0-9]+_)?(?:BlackTex|WhiteTex|AirTex)(?:[_(（ ].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 这个素材是不是"默认素材"（不可删 / 不可移）。只认文件名，不碰内容。
    /// </summary>
    public static bool IsProtectedDefault(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        return IsDefaultBackgroundName(name) || IsSilenceAudioName(name);
    }

    /// <summary>默认背景：默认纹理名，或默认纹理名后面带备注（编号任意）。</summary>
    public static bool IsDefaultBackgroundName(string fileNameWithoutExtension)
    {
        return DefaultBackgroundNamePattern.IsMatch(fileNameWithoutExtension);
    }

    /// <summary>路径是否为随程序生成、不参与素材列表显示的默认背景图。</summary>
    public static bool IsDefaultBackgroundPath(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               IsDefaultBackgroundName(Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>BGM / 环境音的静音素材（前缀匹配，允许带「（无声音）」备注）。</summary>
    public static bool IsSilenceAudioName(string fileNameWithoutExtension)
    {
        return fileNameWithoutExtension.StartsWith(MusicSilenceFilePrefix, StringComparison.OrdinalIgnoreCase) ||
               fileNameWithoutExtension.StartsWith(AmbientSilenceFilePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 列表里打头的那一串默认素材有几个（用于"不许排到它们前面"的判断）。
    /// items 是 <see cref="string"/> 路径；不是字符串的条目一律不算。
    /// </summary>
    public static int GetLeadingDefaultCount(IReadOnlyList<object> items)
    {
        var count = 0;
        foreach (var item in items)
        {
            if (item is not string path || !IsProtectedDefault(path))
            {
                break;
            }

            count++;
        }

        return count;
    }

    /// <summary>
    /// 把默认素材固定在列表最前面，其余条目保持原来的相对顺序。
    ///
    /// ⚠️ **默认素材之间不再排序**：它们的相对顺序是用户库里的既有事实（可能是黑/透明/白），
    /// 这里一排序就会触发改名、把全章的号整体换掉。只保证"它们在最前面"。
    ///
    /// 这是**最后一道保险**：正常路径上移动 / 删除入口已经拦过了；
    /// 万一还有别的路径改乱了顺序，落地前先在这里掰回来。
    /// </summary>
    public static List<string> NormalizeDefaultOrder(IReadOnlyList<string> orderedPaths)
    {
        var defaults = orderedPaths.Where(IsProtectedDefault).ToList();
        if (defaults.Count == 0)
        {
            return orderedPaths.ToList();
        }

        var result = new List<string>(orderedPaths.Count);
        result.AddRange(defaults);
        result.AddRange(orderedPaths.Where(path => !IsProtectedDefault(path)));
        return result;
    }

    /// <summary>
    /// 补齐默认素材：缺哪个建哪个，已经有了就一个字节都不动（幂等，可以在每次打开素材库时调用）。
    ///
    /// ⚠️ **只在"这一类是空目录"时才补**。默认素材必须占 0/1/2 这几个位置，
    /// 往一个已经有素材的目录里插三张，会把后面所有文件的编号整体后移 ——
    /// 而剧情里的 BGindex / BGM / Scene 全是位置，等于把老项目的引用全指错。
    /// （已有素材的素材库要补默认素材，得由用户手工处理，不能自动动。）
    /// </summary>
    public static void EnsureDefaults(AssetLibraryInfo assetLibrary)
    {
        try
        {
            var backgroundFolder = WorkspacePathUtility.GetBackgroundFolderPath(assetLibrary);
            Directory.CreateDirectory(backgroundFolder);
            if (!HasAnyImageFile(backgroundFolder))
            {
                WriteSolidPng(Path.Combine(backgroundFolder, BlackTextureFileName), 0, 0, 0, 255);
                WriteSolidPng(Path.Combine(backgroundFolder, WhiteTextureFileName), 255, 255, 255, 255);
                // 透明：预乘 alpha 下 RGB 也是 0，整张全 0。
                WriteSolidPng(Path.Combine(backgroundFolder, AirTextureFileName), 0, 0, 0, 0);
            }

            var musicFolder = WorkspacePathUtility.GetMusicFolderPath(assetLibrary);
            Directory.CreateDirectory(musicFolder);
            if (!HasAnyAudioFile(musicFolder))
            {
                WriteSilenceWav(musicFolder, MusicSilenceFilePrefix);
            }

            var ambientFolder = WorkspacePathUtility.GetAmbientSoundFolderPath(assetLibrary);
            Directory.CreateDirectory(ambientFolder);
            if (!HasAnyAudioFile(ambientFolder))
            {
                WriteSilenceWav(ambientFolder, AmbientSilenceFilePrefix);
            }
        }
        catch
        {
            // 默认素材补不齐不该拦住打开素材库；缺了顶多是"无声音"那张找不到。
        }
    }

    private static bool HasAnyImageFile(string folderPath)
    {
        return Directory.EnumerateFiles(folderPath)
            .Any(path => ImageSetService.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
    }

    private static bool HasAnyAudioFile(string folderPath)
    {
        return Directory.EnumerateFiles(folderPath, "*.wav").Any();
    }

    private static void WriteSolidPng(string path, byte r, byte g, byte b, byte a)
    {
        if (File.Exists(path))
        {
            return;
        }

        File.WriteAllBytes(path, CreateSolidPng(320, 180, r, g, b, a));
    }

    private static void WriteSilenceWav(string folderPath, string prefix)
    {
        var path = Path.Combine(folderPath, $"{prefix}{SilenceRemark}.wav");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, CreateSilenceWav());
        }
    }

    /// <summary>纯色 PNG（RGBA8，filter 0 扫描线 + zlib）。</summary>
    private static byte[] CreateSolidPng(int width, int height, byte r, byte g, byte b, byte a)
    {
        using var rawStream = new MemoryStream();
        var row = new byte[width * 4 + 1];
        for (var x = 0; x < width; x++)
        {
            var offset = 1 + x * 4;
            row[offset] = r;
            row[offset + 1] = g;
            row[offset + 2] = b;
            row[offset + 3] = a;
        }

        // 每行行首的 0 = filter None。
        for (var y = 0; y < height; y++)
        {
            rawStream.Write(row, 0, row.Length);
        }

        var raw = rawStream.ToArray();
        using var zlibStream = new MemoryStream();
        // zlib 头：CMF=0x78（deflate, 32K 窗口）、FLG=0x9C（默认压缩，校验位对得上）。
        zlibStream.WriteByte(0x78);
        zlibStream.WriteByte(0x9C);
        using (var deflate = new DeflateStream(zlibStream, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(raw, 0, raw.Length);
        }

        WriteBigEndian(zlibStream, ComputeAdler32(raw));

        using var pngStream = new MemoryStream();
        pngStream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        WriteBigEndian(header, 0, width);
        WriteBigEndian(header, 4, height);
        header[8] = 8;  // 位深
        header[9] = 6;  // RGBA
        WritePngChunk(pngStream, "IHDR", header);
        WritePngChunk(pngStream, "IDAT", zlibStream.ToArray());
        WritePngChunk(pngStream, "IEND", []);
        return pngStream.ToArray();
    }

    private static void WritePngChunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        WriteBigEndian(stream, data.Length);
        stream.Write(typeBytes);
        stream.Write(data);

        var crcInput = new byte[typeBytes.Length + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcInput, 0, typeBytes.Length);
        Buffer.BlockCopy(data, 0, crcInput, typeBytes.Length, data.Length);
        WriteBigEndian(stream, ComputeCrc32(crcInput));
    }

    private static void WriteBigEndian(Stream stream, int value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteBigEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static void WriteBigEndian(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc = Crc32Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint ComputeAdler32(byte[] data)
    {
        const uint Modulus = 65521;
        uint a = 1;
        uint b = 0;
        foreach (var value in data)
        {
            a = (a + value) % Modulus;
            b = (b + a) % Modulus;
        }

        return (b << 16) | a;
    }

    /// <summary>给音频占位卡用：标准 SoundAir 静音字节。</summary>
    public static byte[] CreateSilenceWavBytes() => CreateSilenceWav();

    /// <summary>0.25 秒 16bit 单声道 44.1k 的静音 WAV。</summary>
    private static byte[] CreateSilenceWav()
    {
        const int sampleRate = 44100;
        const int dataSize = sampleRate / 4 * 2; // 0.25 秒 × 2 字节
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);      // PCM
        writer.Write((short)1);      // 单声道
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        writer.Write(new byte[dataSize]);
        writer.Flush();
        return stream.ToArray();
    }
}
