using System;

namespace GalExcleTools.Services.Atlas;

/// <summary>日志分级，和素材库日志面板的分类对齐，但不依赖任何 WinUI 类型。</summary>
internal enum AtlasLogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>Service 层写日志的出口。界面层实现它并接到底部日志面板。</summary>
internal interface IAtlasLogSink
{
    void Write(AtlasLogLevel level, string message, Exception? error);
}

/// <summary>
/// 图集服务层的日志出口。
///
/// 做成静态门面而不是构造函数注入：图集服务会被 UI、同步链路、
/// 探测逻辑等多处 <c>new</c> 出来，逐个加构造参数不划算。
/// 代价是引入一处全局可变状态 —— 所以限制到最小：只有一个 sink、
/// 只在组合根设一次、默认空实现，且不参与任何业务判断。
///
/// **约定：每个 catch 要么向上抛，要么写一行日志说明为什么吞。不允许静默 catch。**
/// </summary>
internal static class AtlasLog
{
    private static IAtlasLogSink? _sink;

    /// <summary>组合根在启动时接上界面的日志面板。传 null 可以摘掉（测试收尾用）。</summary>
    public static void SetSink(IAtlasLogSink? sink) => _sink = sink;

    public static void Info(string message) => Write(AtlasLogLevel.Info, message, null);

    public static void Warn(string message, Exception? error = null) =>
        Write(AtlasLogLevel.Warning, message, error);

    public static void Error(string message, Exception? error = null) =>
        Write(AtlasLogLevel.Error, message, error);

    private static void Write(AtlasLogLevel level, string message, Exception? error)
    {
        var sink = _sink;
        if (sink is null || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            sink.Write(level, message, error);
        }
        catch
        {
            // 日志本身不能把业务流程带崩。这是本类唯一允许的静默 catch。
        }
    }
}
