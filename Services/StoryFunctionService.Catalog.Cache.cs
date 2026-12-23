using System;
using System.Collections.Generic;
using System.IO;

namespace GalExcleTools.Services;

internal static partial class StoryFunctionService
{
    private static string BuildFunctionCacheStamp(string folderPath, IReadOnlyList<string> files)
    {
        var builder = new System.Text.StringBuilder(folderPath);
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            builder.Append('|')
                .Append(info.Name)
                .Append(':')
                .Append(info.Length)
                .Append(':')
                .Append(info.LastWriteTimeUtc.Ticks);
        }

        return builder.ToString();
    }

    // ── 函数目录缓存 ────────────────────────────────────────────────
    // 【为什么要缓存】剧情编辑器的热路径上，读函数目录是**按切句 / 按改字**发生的：
    //   UpdateStoryToolbarCurrentInfo → GetStoryFunctions → ReadFunctions。
    // 一个函数一个 JSON 之后，一次读取要枚举并反序列化整个目录；缓存仍然值得留。
    //
    // 【失效口径】用**目录指纹**：每个 json 的文件名 + 长度 + 最后写入时间拼成戳。
    // 外部改文件、本进程写单条，戳都会变；WriteFunctions/WriteFunction 另外直接作废。
    private static readonly object FunctionCacheSync = new();
    private static string? _cachedFunctionStamp;
    private static List<FunctionEntry>? _cachedFunctions;

    private static List<FunctionEntry>? TryReadFunctionCache(string stamp)
    {
        lock (FunctionCacheSync)
        {
            if (_cachedFunctions is null ||
                !string.Equals(_cachedFunctionStamp, stamp, StringComparison.Ordinal))
            {
                return null;
            }

            return new List<FunctionEntry>(_cachedFunctions);
        }
    }

    private static void StoreFunctionCache(string stamp, IReadOnlyList<FunctionEntry> functions)
    {
        lock (FunctionCacheSync)
        {
            _cachedFunctionStamp = stamp;
            _cachedFunctions = new List<FunctionEntry>(functions);
        }
    }

    private static void InvalidateFunctionCache()
    {
        lock (FunctionCacheSync)
        {
            _cachedFunctionStamp = null;
            _cachedFunctions = null;
        }
    }
}
