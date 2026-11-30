using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 加密容器的头部（明文，同时作为每块 GCM 的 AAD）。
/// </summary>
/// <param name="KdfId">0 = 直接给密钥；1 = PBKDF2-SHA256。</param>
/// <param name="Salt">KDF 盐（直接密钥模式为全 0）。</param>
/// <param name="KdfIterations">PBKDF2 迭代数（直接密钥模式为 0）。</param>
/// <param name="ChunkSize">明文块大小。</param>
/// <param name="PlaintextLength">明文总字节数。</param>
/// <param name="PlaintextSha256">明文整体哈希，解密后比对。</param>
internal sealed record ExportPackageHeader(
    int KdfId,
    byte[] Salt,
    int KdfIterations,
    int ChunkSize,
    long PlaintextLength,
    byte[] PlaintextSha256);

/// <summary>加密容器的读写。</summary>
internal sealed class EncryptionProgress(string message, double percent)
{
    public string Message { get; } = message;

    public double Percent { get; } = percent;
}

/// <summary>
/// 导出包加密容器：<c>TFACPKG1</c> + AES-256-GCM 分块。
///
/// 【为什么自己封容器】用户 2026-11-30 定：不要 7-Zip 互通，只要本工具能开。
/// 那就没必要迁就 zip 的 AES 扩展，直接做一个够用的容器。
///
/// 【为什么分块】.NET 的 <see cref="AesGcm"/> 是**一次性 API**（整块进出内存），
/// 而导出包可能 6 GB，不能一次读进来。所以按 <see cref="ChunkSize"/> 切开，
/// 每块独立加密、各自带 tag。
///
/// 【nonce 怎么保证不重复】每块 nonce = 4 字节随机前缀 + 8 字节块序号（大端）。
/// 同一密钥下块序号单调递增，上限 2^64 —— GCM 要求 nonce 永不重复，这是硬性的。
///
/// 【头部为什么当 AAD】有人偷改 <c>KdfIterations</c> 或 <c>ChunkSize</c>，
/// 会让所有块的 tag 校验失败，改不动。
/// </summary>
internal sealed class ExportEncryptionService
{
    /// <summary>容器魔数。前 8 字节不是它，就当明文 zip 处理（老包兼容）。</summary>
    public static ReadOnlySpan<byte> Magic => "TFACPKG1"u8;

    public const ushort CurrentVersion = 1;

    /// <summary>头部长度：所有字段加起来正好 92 字节。</summary>
    public const int HeaderSize = 92;

    /// <summary>默认明文块大小。</summary>
    public const int DefaultChunkSize = 1024 * 1024;

    /// <summary>GCM tag 长度。</summary>
    private const int TagSize = 16;

    private const int NonceSize = 12;

    private const int SaltSize = 16;

    /// <summary>KDF 标识。</summary>
    public const int KdfNone = 0;

    public const int KdfPbkdf2 = 1;

    /// <summary>PBKDF2 迭代次数（OWASP 2023 对 PBKDF2-SHA256 的口径）。</summary>
    public const int Pbkdf2Iterations = 600_000;

    /// <summary>口令最短长度。太短的口令在高迭代下也慢，但仍可能弱。</summary>
    public const int MinPassphraseLength = 12;

    // ---- 头部内的字段偏移（改这里必须同步改 WriteHeader / ReadHeader）----
    private const int OffsetVersion = 8;
    private const int OffsetFlags = 10;
    private const int OffsetKdfId = 12;
    private const int OffsetNonceSize = 14;
    private const int OffsetChunkSize = 16;
    private const int OffsetPlaintextLength = 20;
    private const int OffsetSalt = 28;
    private const int OffsetKdfIterations = 44;
    private const int OffsetPlaintextSha256 = 48;
    private const int OffsetBaseNonce = 80;

    /// <summary>
    /// 这个文件是不是加密容器。只读前 8 字节，很快。
    ///
    /// 任何异常都当成"不是"——调用方随后会按明文 zip 处理，由解析器报真正的错。
    /// </summary>
    public bool IsEncryptedPackage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < HeaderSize)
            {
                return false;
            }

            Span<byte> magic = stackalloc byte[8];
            return stream.Read(magic) == 8 && magic.SequenceEqual(Magic);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>读头部（不解密）。不是容器或版本不对返回 null。</summary>
    public ExportPackageHeader? TryReadHeader(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < HeaderSize)
            {
                return null;
            }

            var buffer = new byte[HeaderSize];
            if (stream.Read(buffer, 0, HeaderSize) != HeaderSize)
            {
                return null;
            }

            if (!buffer.AsSpan(0, 8).SequenceEqual(Magic))
            {
                return null;
            }

            var version = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(OffsetVersion));
            if (version != CurrentVersion)
            {
                return null;
            }

            var kdfId = buffer[OffsetKdfId];
            var chunkSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(OffsetChunkSize));
            var plaintextLength = (long)BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(OffsetPlaintextLength));
            var iterations = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(OffsetKdfIterations));

            // 防御：块大小必须落在合理区间，否则后面会按一个荒谬的尺寸分配内存。
            if (chunkSize is < 4096 or > 16 * 1024 * 1024)
            {
                return null;
            }

            return new ExportPackageHeader(
                kdfId,
                buffer.AsSpan(OffsetSalt, SaltSize).ToArray(),
                iterations,
                chunkSize,
                plaintextLength,
                buffer.AsSpan(OffsetPlaintextSha256, 32).ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>口令 → 32 字节密钥。随机密钥模式不需要走这里。</summary>
    public static byte[] DeriveKeyFromPassphrase(string passphrase, byte[] salt, int iterations)
    {
        if (iterations <= 0)
        {
            iterations = Pbkdf2Iterations;
        }

        return Rfc2898DeriveBytes.Pbkdf2(
            passphrase,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    /// <summary>
    /// 加密一个已经打好的 zip。
    ///
    /// 【顺序】先读一遍明文算整体哈希（写进头部），再读一遍做加密 ——
    /// 头部必须在前，所以只能两遍。6 GB 的包多读一遍可以接受，
    /// 换来的是「解密后能整包校验」。
    /// </summary>
    public async Task EncryptAsync(
        string plainPath,
        string targetPath,
        ExportEncryptionOptions options,
        ExportKeyMaterial keyMaterial,
        IProgress<EncryptionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var plainLength = new FileInfo(plainPath).Length;

        // ---- 第一遍：整体哈希 ----
        progress?.Report(new EncryptionProgress("正在计算明文哈希…", 0));
        byte[] plaintextHash;
        await using (var hashStream = new FileStream(
            plainPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        {
            using var sha = SHA256.Create();
            plaintextHash = await sha.ComputeHashAsync(hashStream, cancellationToken);
        }

        // ---- 准备密钥与头部 ----
        var isPassphrase = options.Mode == ExportKeyMode.Passphrase;
        var salt = isPassphrase ? RandomNumberGenerator.GetBytes(SaltSize) : new byte[SaltSize];
        var iterations = isPassphrase ? Pbkdf2Iterations : 0;
        var key = isPassphrase
            ? DeriveKeyFromPassphrase(keyMaterial.Passphrase, salt, iterations)
            : keyMaterial.Key ?? throw new InvalidOperationException("随机密钥模式缺少密钥。");

        var baseNonce = RandomNumberGenerator.GetBytes(4);
        var header = BuildHeader(
            isPassphrase ? KdfPbkdf2 : KdfNone,
            salt,
            iterations,
            DefaultChunkSize,
            plainLength,
            plaintextHash,
            baseNonce);

        // ---- 第二遍：逐块加密 ----
        // 先写临时文件，成功才原子替换目标 —— 和导出一致的失败安全纪律。
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var input = new FileStream(
                plainPath, FileMode.Open, FileAccess.Read, FileShare.Read, DefaultChunkSize, useAsync: true))
            await using (var output = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None, DefaultChunkSize, useAsync: true))
            {
                await output.WriteAsync(header, cancellationToken);

                using var aes = new AesGcm(key, TagSize);
                var plainBuffer = new byte[DefaultChunkSize];
                var cipherBuffer = new byte[DefaultChunkSize + TagSize];
                var lengthBuffer = new byte[4];
                long processed = 0;
                long chunkIndex = 0;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await ReadFullAsync(input, plainBuffer, cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    var nonce = BuildNonce(baseNonce, chunkIndex);
                    var cipherLength = read + TagSize;
                    aes.Encrypt(
                        nonce,
                        plainBuffer.AsSpan(0, read),
                        cipherBuffer.AsSpan(0, read),
                        cipherBuffer.AsSpan(read, TagSize),
                        header);

                    BinaryPrimitives.WriteUInt32LittleEndian(lengthBuffer, (uint)cipherLength);
                    await output.WriteAsync(lengthBuffer, cancellationToken);
                    await output.WriteAsync(cipherBuffer.AsMemory(0, cipherLength), cancellationToken);

                    processed += read;
                    chunkIndex++;
                    progress?.Report(new EncryptionProgress(
                        $"正在加密 {chunkIndex} 块",
                        20 + (plainLength == 0 ? 0 : processed * 78d / plainLength)));
                }

                await output.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report(new EncryptionProgress("加密完成。", 100));
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// 解密到一个新的明文文件。
    ///
    /// 【明文落在哪】调用方必须给**临时目录**的路径 ——
    /// 明文 zip 落到工作目录就等于没加密。
    /// </summary>
    public async Task DecryptAsync(
        string packagePath,
        string outputPath,
        byte[] key,
        IProgress<EncryptionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        await using var input = new FileStream(
            packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, DefaultChunkSize, useAsync: true);

        var headerBuffer = new byte[HeaderSize];
        if (await ReadFullAsync(input, headerBuffer, cancellationToken) != HeaderSize)
        {
            throw new InvalidDataException("加密包头部不完整。");
        }

        if (!headerBuffer.AsSpan(0, 8).SequenceEqual(Magic))
        {
            throw new InvalidDataException("这不是 TFAC 加密包。");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(headerBuffer.AsSpan(OffsetVersion));
        if (version != CurrentVersion)
        {
            throw new InvalidDataException($"加密包版本不支持：{version}。");
        }

        var chunkSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(headerBuffer.AsSpan(OffsetChunkSize));
        if (chunkSize is < 4096 or > 16 * 1024 * 1024)
        {
            throw new InvalidDataException($"加密包的块大小不合理：{chunkSize}。");
        }

        var plainLength = (long)BinaryPrimitives.ReadUInt64LittleEndian(headerBuffer.AsSpan(OffsetPlaintextLength));
        var expectedHash = headerBuffer.AsSpan(OffsetPlaintextSha256, 32).ToArray();
        var baseNonce = headerBuffer.AsSpan(OffsetBaseNonce, 4).ToArray();

        var tempPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            long written = 0;
            long chunkIndex = 0;
            using (var sha = SHA256.Create())
            await using (var output = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None, DefaultChunkSize, useAsync: true))
            using (var aes = new AesGcm(key, TagSize))
            {
                var lengthBuffer = new byte[4];
                var plainBuffer = new byte[chunkSize];
                byte[] cipherBuffer = new byte[chunkSize + TagSize];

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await ReadFullAsync(input, lengthBuffer, cancellationToken) == 0)
                    {
                        break;
                    }

                    var cipherLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(lengthBuffer);
                    if (cipherLength <= TagSize || cipherLength > chunkSize + TagSize)
                    {
                        throw new InvalidDataException($"第 {chunkIndex} 块的长度不合理：{cipherLength}。");
                    }

                    if (cipherBuffer.Length < cipherLength)
                    {
                        cipherBuffer = new byte[cipherLength];
                    }

                    if (await ReadFullAsync(input, cipherBuffer.AsMemory(0, cipherLength), cancellationToken) != cipherLength)
                    {
                        throw new InvalidDataException($"加密包在第 {chunkIndex} 块被截断。");
                    }

                    var nonce = BuildNonce(baseNonce, chunkIndex);
                    var plainLengthThisChunk = cipherLength - TagSize;
                    try
                    {
                        aes.Decrypt(
                            nonce,
                            cipherBuffer.AsSpan(0, plainLengthThisChunk),
                            cipherBuffer.AsSpan(plainLengthThisChunk, TagSize),
                            plainBuffer.AsSpan(0, plainLengthThisChunk),
                            headerBuffer);
                    }
                    catch (CryptographicException error)
                    {
                        // 口令错、或包被改过，都会走到这里。两者在密码学上本来就分不出来。
                        throw new InvalidDataException("解密失败：密钥不对，或这个包被改过。", error);
                    }

                    await output.WriteAsync(plainBuffer.AsMemory(0, plainLengthThisChunk), cancellationToken);
                    sha.TransformBlock(plainBuffer, 0, plainLengthThisChunk, null, 0);

                    written += plainLengthThisChunk;
                    chunkIndex++;
                    progress?.Report(new EncryptionProgress(
                        $"正在解密 {chunkIndex} 块",
                        plainLength == 0 ? 0 : written * 96d / plainLength));
                }

                sha.TransformFinalBlock([], 0, 0);
                var actualHash = sha.Hash ?? [];

                if (written != plainLength)
                {
                    throw new InvalidDataException($"解密后大小不符：应为 {plainLength}，实际 {written}。");
                }

                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                {
                    throw new InvalidDataException("解密后整体哈希不符，这个包可能被改过。");
                }

                await output.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, outputPath, overwrite: true);
            progress?.Report(new EncryptionProgress("解密完成。", 100));
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static byte[] BuildHeader(
        int kdfId,
        byte[] salt,
        int iterations,
        int chunkSize,
        long plaintextLength,
        byte[] plaintextHash,
        byte[] baseNonce)
    {
        var header = new byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(OffsetVersion), CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(OffsetFlags), 0);
        header[OffsetKdfId] = (byte)kdfId;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(OffsetNonceSize), NonceSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(OffsetChunkSize), (uint)chunkSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(OffsetPlaintextLength), (ulong)plaintextLength);
        salt.AsSpan(0, SaltSize).CopyTo(header.AsSpan(OffsetSalt));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(OffsetKdfIterations), (uint)iterations);
        plaintextHash.AsSpan(0, 32).CopyTo(header.AsSpan(OffsetPlaintextSha256));
        baseNonce.AsSpan(0, 4).CopyTo(header.AsSpan(OffsetBaseNonce));
        return header;
    }

    /// <summary>nonce = 4 字节随机前缀 + 8 字节块序号（大端）。</summary>
    private static byte[] BuildNonce(byte[] baseNonce, long chunkIndex)
    {
        var nonce = new byte[NonceSize];
        nonce[0] = baseNonce[0];
        nonce[1] = baseNonce[1];
        nonce[2] = baseNonce[2];
        nonce[3] = baseNonce[3];
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), chunkIndex);
        return nonce;
    }

    private static async Task<int> ReadFullAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static async Task<int> ReadFullAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        return await ReadFullAsync(stream, buffer.AsMemory(0, buffer.Length), cancellationToken);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败不影响主流程。
        }
    }
}
