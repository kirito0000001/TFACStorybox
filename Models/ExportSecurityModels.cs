using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GalExcleTools;

/// <summary>导出包的密钥模式。</summary>
internal enum ExportKeyMode
{
    /// <summary>工具生成 256 位随机密钥，以「恢复码」或 <c>.tfcakey</c> 文件交给对方。</summary>
    Random = 0,

    /// <summary>用户自定义口令，走 PBKDF2 派生。</summary>
    Passphrase = 1
}

/// <summary>
/// 导出时「要不要加密、用哪种模式」。**不含密钥本身** ——
/// 密钥由界面生成后单独传，避免它出现在打包逻辑里。
/// </summary>
internal sealed class ExportEncryptionOptions
{
    public bool Enabled { get; set; }

    public ExportKeyMode Mode { get; set; } = ExportKeyMode.Random;

    /// <summary>自定义口令（<see cref="ExportKeyMode.Passphrase"/> 时有效）。</summary>
    public string Passphrase { get; set; } = string.Empty;
}

/// <summary>
/// 一次导出用的密钥材料。
///
/// 【为什么不把口令存这里】随机模式下这里是 32 字节真密钥；
/// 口令模式下密钥要等 salt 生成后才能派生，所以这里只存口令。
/// 两种情况都由 <see cref="ExportEncryptionService"/> 统一处理。
/// </summary>
internal sealed class ExportKeyMaterial
{
    /// <summary>32 字节密钥（随机模式）；口令模式为 null。</summary>
    public byte[]? Key { get; init; }

    /// <summary>恢复码（随机模式）。口令模式为空串。</summary>
    public string RecoveryCode { get; init; } = string.Empty;

    /// <summary>口令（口令模式）。随机模式为空串。</summary>
    public string Passphrase { get; init; } = string.Empty;

    public bool IsPassphrase => !string.IsNullOrEmpty(Passphrase);

    /// <summary>生成一个全新的随机密钥 + 恢复码。</summary>
    public static ExportKeyMaterial CreateRandom()
    {
        var key = RandomNumberGenerator.GetBytes(ExportRecoveryCode.KeySize);
        return new ExportKeyMaterial
        {
            Key = key,
            RecoveryCode = ExportRecoveryCode.Encode(key)
        };
    }

    /// <summary>口令模式。</summary>
    public static ExportKeyMaterial CreatePassphrase(string passphrase)
    {
        return new ExportKeyMaterial { Passphrase = passphrase ?? string.Empty };
    }

    /// <summary>从用户输入的恢复码还原密钥。抄错会抛 <see cref="FormatException"/>。</summary>
    public static ExportKeyMaterial FromRecoveryCode(string recoveryCode)
    {
        var key = ExportRecoveryCode.Decode(recoveryCode);
        return new ExportKeyMaterial
        {
            Key = key,
            RecoveryCode = ExportRecoveryCode.Encode(key)
        };
    }
}

/// <summary>
/// 恢复码的编解码：32 字节密钥 ↔ Crockford Base32 文本。
///
/// 【为什么用 Crockford Base32】
/// 字母表 <c>0123456789ABCDEFGHJKMNPQRSTVWXYZ</c> 去掉了 I / L / O / U ——
/// 前三个和 1 / 0 长得像，是抄写错的主要来源。解码时再把 I、L 当 1，O 当 0，
/// 容错交给用户。
///
/// 【格式】52 个数据字符 + 1 个校验字符 = 53 个符号，显示时每 4 个一组用 '-' 分隔。
/// 校验字符 = 前 52 个符号值之和 mod 32。抄错一位当场就能发现，
/// 不用等解密失败再猜。
/// </summary>
internal static class ExportRecoveryCode
{
    public const int KeySize = 32;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>52 个数据符号。</summary>
    private const int DataSymbolCount = 52;

    /// <summary>总符号数（含 1 个校验位）。</summary>
    public const int TotalSymbolCount = DataSymbolCount + 1;

    /// <summary>每几个符号显示一组。</summary>
    private const int GroupSize = 4;

    /// <summary>把 32 字节密钥编成恢复码（带 '-' 分组）。</summary>
    public static string Encode(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException($"恢复码只支持 {KeySize} 字节密钥。", nameof(key));
        }

        var symbols = new char[TotalSymbolCount];
        var index = 0;
        uint buffer = 0;
        var bits = 0;

        foreach (var value in key)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                symbols[index++] = Alphabet[(int)((buffer >> bits) & 0x1F)];
            }
        }

        // 256 位除不尽 5：最后剩 1 位，补成 1 个符号（低 4 位为 0）。
        if (bits > 0)
        {
            symbols[index++] = Alphabet[(int)((buffer << (5 - bits)) & 0x1F)];
        }

        // 校验位：前 52 个符号值之和 mod 32。
        var sum = 0;
        for (var i = 0; i < DataSymbolCount; i++)
        {
            sum += Alphabet.IndexOf(symbols[i]);
        }

        symbols[DataSymbolCount] = Alphabet[sum % 32];
        return Format(symbols);
    }

    /// <summary>把恢复码还原成 32 字节密钥。长度或校验位不对会抛 <see cref="FormatException"/>。</summary>
    public static byte[] Decode(string recoveryCode)
    {
        if (string.IsNullOrWhiteSpace(recoveryCode))
        {
            throw new FormatException("恢复码是空的。");
        }

        var values = new List<int>(TotalSymbolCount);
        foreach (var raw in recoveryCode)
        {
            if (raw == '-' || raw == ' ' || raw == '\t' || raw == '\r' || raw == '\n')
            {
                continue;
            }

            var value = DecodeSymbol(raw);
            if (value < 0)
            {
                throw new FormatException($"恢复码里有不认识的字符：'{raw}'");
            }

            values.Add(value);
        }

        if (values.Count != TotalSymbolCount)
        {
            throw new FormatException(
                $"恢复码长度不对：应为 {TotalSymbolCount} 个字符，实际 {values.Count} 个。");
        }

        // 先校校验位 —— 抄错一位时这条能立刻报出来，不用等解密失败。
        var sum = 0;
        for (var i = 0; i < DataSymbolCount; i++)
        {
            sum += values[i];
        }

        if (values[DataSymbolCount] != sum % 32)
        {
            throw new FormatException("恢复码校验位对不上，可能抄错了一位。");
        }

        // 52 个符号 = 260 位，取前 256 位就是密钥，末尾 4 位是编码时补的 0。
        var key = new byte[KeySize];
        var bitPosition = 0;
        for (var i = 0; i < DataSymbolCount; i++)
        {
            var value = values[i];
            for (var bit = 4; bit >= 0; bit--)
            {
                if (bitPosition < KeySize * 8 && ((value >> bit) & 1) == 1)
                {
                    key[bitPosition >> 3] |= (byte)(1 << (7 - (bitPosition & 7)));
                }

                bitPosition++;
            }
        }

        return key;
    }

    /// <summary>去掉 '-' 与空白后的纯符号串（比对、日志用）。</summary>
    public static string Normalize(string recoveryCode)
    {
        var builder = new StringBuilder(recoveryCode.Length);
        foreach (var raw in recoveryCode)
        {
            if (raw is '-' or ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            builder.Append(char.ToUpperInvariant(raw));
        }

        return builder.ToString();
    }

    private static int DecodeSymbol(char raw)
    {
        var upper = char.ToUpperInvariant(raw);
        // Crockford 的容错：I/L 当 1，O 当 0（这正是它们被排除出字母表的原因）。
        upper = upper switch
        {
            'I' => '1',
            'L' => '1',
            'O' => '0',
            _ => upper
        };

        return Alphabet.IndexOf(upper);
    }

    private static string Format(char[] symbols)
    {
        var builder = new StringBuilder(TotalSymbolCount + TotalSymbolCount / GroupSize);
        for (var i = 0; i < symbols.Length; i++)
        {
            if (i > 0 && i % GroupSize == 0)
            {
                builder.Append('-');
            }

            builder.Append(symbols[i]);
        }

        return builder.ToString();
    }
}

/// <summary>
/// <c>.tfcakey</c> 密钥文件的内容。
///
/// 【为什么带项目名】用户 2026-11-30：万一忘了也能知道这是哪个项目的密钥 ——
/// 泄露项目名对这个场景反而是优势。
/// </summary>
internal sealed class ExportKeyFile
{
    public const string FileExtension = ".tfcakey";
    public const string FormatValue = "TFAC.ExportKey";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string Format { get; set; } = FormatValue;

    public int Version { get; set; } = 1;

    public string ProjectName { get; set; } = string.Empty;

    public string ProjectCode { get; set; } = string.Empty;

    public DateTimeOffset ExportedAt { get; set; }

    /// <summary>恢复码（去掉分组也好用，<see cref="ExportRecoveryCode"/> 会自己忽略 '-'）。</summary>
    public string RecoveryCode { get; set; } = string.Empty;

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>解析密钥文件；不是本工具的密钥文件返回 null。</summary>
    public static ExportKeyFile? TryParse(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ExportKeyFile>(json, JsonOptions);
            if (parsed is null ||
                !string.Equals(parsed.Format, FormatValue, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(parsed.RecoveryCode))
            {
                return null;
            }

            return parsed;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
