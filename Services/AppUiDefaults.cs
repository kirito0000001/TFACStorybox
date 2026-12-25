namespace GalExcleTools.Services;

/// <summary>
/// 从设置页删除后仍保留的固定显示口径。
/// </summary>
internal static class AppUiDefaults
{
    /// <summary>页面滚动倍率（原「整体页面滚动速度」设置删除，固定为 3.0x）。</summary>
    public const double PageScrollSpeedMultiplier = 3.0;

    /// <summary>剧情文本字号（原「剧情文本字号」设置删除，固定为 20）。</summary>
    public const double StoryTextFontSize = 20;
}
