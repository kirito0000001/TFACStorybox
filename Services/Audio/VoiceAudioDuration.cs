using System;
using System.IO;
using System.Text;

namespace GalExcleTools.Services;

/// <summary>
/// 从 WAV 文件头读取时长：不启动 ffmpeg，适合以读为主、逐条展示的页面。
///
/// <para>只认 RIFF/WAVE 容器；读不懂、截断、非 WAV 一律返回 null，交给调用方显示成未知，
/// 不把「未知」伪装成 0 秒。非 WAV 映射在语音页正常走转码流程，这里不会去解码。</para>
/// </summary>
internal static class VoiceAudioDuration
{
    public static TimeSpan? TryReadWavDuration(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 12)
            {
                return null;
            }

            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
            {
                return null;
            }

            reader.ReadUInt32();
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "WAVE")
            {
                return null;
            }

            long? byteRate = null;
            long? dataBytes = null;
            for (var chunkIndex = 0;
                 chunkIndex < 4096 && stream.Position + 8 <= stream.Length;
                 chunkIndex++)
            {
                var chunkId = Encoding.ASCII.GetString(reader.ReadBytes(4));
                var declaredSize = reader.ReadUInt32();
                var bodyStart = stream.Position;
                var remaining = stream.Length - bodyStart;
                var available = Math.Min((long)declaredSize, remaining);

                if (chunkId == "fmt " && available >= 16)
                {
                    reader.ReadUInt16(); // format tag
                    reader.ReadUInt16(); // channels
                    reader.ReadUInt32(); // samples per second
                    var rate = reader.ReadUInt32(); // average bytes per second
                    reader.ReadUInt16(); // block align
                    reader.ReadUInt16(); // bits per sample
                    if (rate > 0)
                    {
                        byteRate = rate;
                    }
                }
                else if (chunkId == "data")
                {
                    // 个别录音工具会在不可回写的流上把 data 长度写成 0；
                    // 这时剩余内容就是数据，按文件尾兜底。
                    dataBytes = declaredSize == 0 ? remaining : available;
                }

                if (byteRate is > 0 && dataBytes is > 0)
                {
                    break;
                }

                var declared = (long)declaredSize;
                var next = bodyStart + declared + (declared & 1L);
                if (next <= bodyStart || next > stream.Length)
                {
                    break;
                }

                stream.Position = next;
            }

            if (byteRate is not > 0 || dataBytes is not > 0)
            {
                return null;
            }

            var seconds = dataBytes.Value / (double)byteRate.Value;
            return double.IsFinite(seconds) && seconds > 0d
                ? TimeSpan.FromSeconds(seconds)
                : null;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
