using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GalExcleTools;

/// <summary>
/// 「选项与分支」左侧树里的一行。
///
/// 为什么不是两个列表：小节与选项是父子关系（小节名本身就来自"选项1-分支2"），
/// 拆成两栏并列会让用户在两处之间来回找。合成一列后，"去向"直接写在行上。
///
/// 为什么实现 INotifyPropertyChanged：改选项文字时要**就地更新这一行**，
/// 不能重建整个列表 —— 重建会让 ListView 重设选中项、输入框失焦，打字打到一半光标就跳了。
/// </summary>
/// <summary>
/// 分支配色。
///
/// 两条规矩（2026-11-10 用户确认）：
/// ① **颜色不重复** —— 每个选项各占一个色相，A 和 B 不会撞色，第三章的 A 也不会和第二章的 A 同色；
/// ② **只有真有关系的才同色** —— 选项和它跳过去的那个小节用同一个颜色，别的都不共用。
///
/// 做法照说话人配色那套：HSL 生成，但**不用名字哈希**（会撞），
/// 改用黄金角步进：hue = n × 137.508°，相邻两项差 137°，任意两项都不重合。
/// </summary>
internal static class ChapterChoiceManagerPalette
{
    private const double GoldenAngle = 137.508d;
    private const double Saturation = 0.62d;
    private const double Lightness = 0.58d;

    public static SolidColorBrush Brush(int index)
        => new(FromHsl((205d + index * GoldenAngle) % 360d));

    private static Windows.UI.Color FromHsl(double hueDegrees)
    {
        var chroma = (1 - Math.Abs(2 * Lightness - 1)) * Saturation;
        var hue = hueDegrees / 60d;
        var x = chroma * (1 - Math.Abs(hue % 2 - 1));
        var (r1, g1, b1) = hue switch
        {
            < 1 => (chroma, x, 0d),
            < 2 => (x, chroma, 0d),
            < 3 => (0d, chroma, x),
            < 4 => (0d, x, chroma),
            < 5 => (x, 0d, chroma),
            _ => (chroma, 0d, x)
        };
        var m = Lightness - chroma / 2;
        return Windows.UI.Color.FromArgb(
            0xFF,
            (byte)Math.Round((r1 + m) * 255),
            (byte)Math.Round((g1 + m) * 255),
            (byte)Math.Round((b1 + m) * 255));
    }
}

internal sealed class ChapterChoiceManagerRow : INotifyPropertyChanged
{
    private string _title = string.Empty;
    private string _subtitle = string.Empty;

    public required StoryBranchSectionFlow Section { get; init; }

    /// <summary>null = 这一行是小节本身；非 null = 小节的某个选项。</summary>
    public StoryBranchFlowOption? Option { get; init; }

    /// <summary>选项行左侧的 A / B / C。</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>选项行 = 选项文字；小节行 = 小节名。</summary>
    public string Title
    {
        get => _title;
        set
        {
            if (_title == value)
            {
                return;
            }

            _title = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        }
    }

    /// <summary>选项行 = "→ 去向"；小节行 = 该节第一句。</summary>
    public string Subtitle
    {
        get => _subtitle;
        set
        {
            if (_subtitle == value)
            {
                return;
            }

            _subtitle = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Subtitle)));
        }
    }

    public bool IsOption => Option is not null;

    public Visibility SectionVisibility => IsOption ? Visibility.Collapsed : Visibility.Visible;

    public Visibility OptionVisibility => IsOption ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>选项行缩进，让父子关系一眼看出来。</summary>
    public Thickness OptionIndent => new(16, 0, 0, 0);

    /// <summary>这一行对应的分支色。小节行取"跳到它这里的那个选项"的颜色。</summary>
    public SolidColorBrush AccentBrush { get; init; } = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public Visibility AccentVisibility { get; init; } = Visibility.Collapsed;

    public string IdentityKey => Option is null
        ? $"S:{Section.Section}"
        : $"O:{Option.ChoiceFunction}#{Option.OptionIndex}";

    public event PropertyChangedEventHandler? PropertyChanged;
}
