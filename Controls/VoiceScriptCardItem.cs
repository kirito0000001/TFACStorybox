using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 台本列表里一行台词卡的只读显示数据。行内容变化后会重建列表项，
/// 所以这里不需要变更通知。
/// </summary>
public sealed class VoiceScriptCardItem
{
    public string RowId { get; init; } = string.Empty;

    public string MetaText { get; init; } = string.Empty;

    public string PrimaryText { get; init; } = string.Empty;

    public string SecondaryText { get; init; } = string.Empty;

    public string TertiaryText { get; init; } = string.Empty;

    /// <summary>说话人名字的代表色；没有说话人时为 null，名字保持普通文字色。</summary>
    public Brush? SpeakerBrush { get; init; }
}
