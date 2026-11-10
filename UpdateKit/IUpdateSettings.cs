// <updatekit file="IUpdateSettings.cs" kit="1.1.0" origin="AxTools\Tools\UpdateKit" />
using System;

namespace AxTools.UpdateKit;

/// <summary>
/// 更新链路需要宿主工具箱提供的设置项。
///
/// 组件只认这一份接口，不再认识任何一个具体的 SettingsViewModel —— 这是"四个工具共用一套更新逻辑"的前提：
/// 各工具的设置页照旧用自己的 SettingsViewModel，只要 <c>class SettingsViewModel : ..., IUpdateSettings</c>
/// 并且这些属性的读写语义与原来一致，组件就完全不用知道它是谁。
///
/// 成员是照着剧情工具箱原来的 <c>SettingsViewModel</c> 精确对齐的，后来加了四个与"更新源"有关的：
/// Gitee 被限流时切到 GitHub 这条回退通道原先只有 AX 与幻杀卡牌自己有，现在收进组件。
/// 接一个新工具 = 让它实现这些成员。
/// </summary>
public interface IUpdateSettings
{
    /// <summary>
    /// 更新源（Gitee / GitHub）。只有档案里两个坐标都配了才允许切换；
    /// 否则界面那一行不显示，值恒为 <see cref="UpdateSource.Gitee"/>。
    /// </summary>
    UpdateSource UpdateSource { get; set; }

    /// <summary>更新源在界面上的下标：0 = Gitee，1 = GitHub。</summary>
    int UpdateSourceIndex { get; }

    /// <summary>这个工具是否允许切源（档案里配了 GitHub 坐标才为 true）。</summary>
    bool CanChooseSource { get; }

    /// <summary>按界面下标切换更新源。</summary>
    void SetUpdateSourceIndex(int index);

    /// <summary>更新通道（正式版 / 测试版）。</summary>
    UpdateChannel UpdateChannel { get; set; }

    /// <summary>通道在界面上的下标：0 = 正式版，1 = 测试版。</summary>
    int UpdateChannelIndex { get; }

    /// <summary>通道的中文文案（写进确认对话框与日志）。</summary>
    string UpdateChannelText { get; }

    /// <summary>启动后是否自动检查一次更新。</summary>
    bool UpdateAutoCheckEnabled { get; set; }

    /// <summary>连接超时（秒）。界面上是 NumberBox，所以这里是 double。</summary>
    double UpdateConnectionTimeoutSeconds { get; set; }

    /// <summary>连接超时（秒）的整数形式，供请求预算与 HTTP 客户端使用。</summary>
    int UpdateConnectionTimeoutSecondsValue { get; }

    /// <summary>上次检查时间；从未检查过是 null。</summary>
    DateTimeOffset? UpdateLastCheckAt { get; }

    /// <summary>按界面下标切换通道（ComboBox 只负责显示，真正的值仍由设置层落盘）。</summary>
    void SetUpdateChannelIndex(int index);

    /// <summary>记下这次检查的时间。手点检查的请求预算缓存靠它。</summary>
    void RecordUpdateCheckResult(DateTimeOffset checkedAt);
}
