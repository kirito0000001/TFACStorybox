// <updatekit file="UpdateKitLog.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System;

namespace AxTools.UpdateKit;

/// <summary>日志级别。与各工具箱自己的日志分级一一对应，不做更细的划分。</summary>
public enum UpdateKitLogLevel
{
    Info,
    Warn,
    Error
}

/// <summary>
/// 组件把日志交给宿主的出口。工具箱把自己的日志服务接进来（通常是包装一下已有的 ToolboxLog），
/// 于是更新链路的每一行都会落进同一个输出框与同一份日志文件。
/// </summary>
public interface IUpdateKitLogSink
{
    void Write(UpdateKitLogLevel level, string message, Exception? error = null);
}

/// <summary>
/// 组件内部统一的日志入口。
///
/// 为什么不直接依赖某个工具箱的 ToolboxLog：这个组件要被复制进四个仓库，
/// 而四个仓库的日志服务签名各不相同（有的静态、有的实例）。抽一个最小的 sink 接口，
/// 接入方写十行包装就够，组件这边一行都不用改。
///
/// 没接 sink 时**静默丢弃**：更新链路不能因为"日志没接好"而失败。
/// </summary>
public static class UpdateKitLog
{
    private static IUpdateKitLogSink? _sink;

    /// <summary>接上/换掉日志出口。传 null 表示不再输出（回归用例里偶尔用得上）。</summary>
    public static void SetSink(IUpdateKitLogSink? sink) => _sink = sink;

    public static void Info(string message) => Write(UpdateKitLogLevel.Info, message, error: null);

    public static void Warn(string message, Exception? error = null) =>
        Write(UpdateKitLogLevel.Warn, message, error);

    public static void Error(string message, Exception? error = null) =>
        Write(UpdateKitLogLevel.Error, message, error);

    private static void Write(UpdateKitLogLevel level, string message, Exception? error)
    {
        var sink = _sink;
        if (sink is null)
        {
            return;
        }

        try
        {
            sink.Write(level, message, error);
        }
        catch
        {
            // 日志出口自己出问题不能反过来把更新链路带崩 —— 这里有意吞掉。
        }
    }
}
