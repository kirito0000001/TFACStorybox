using System.ComponentModel;
using Microsoft.UI.Xaml;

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

    public string IdentityKey => Option is null
        ? $"S:{Section.Section}"
        : $"O:{Option.ChoiceFunction}#{Option.OptionIndex}";

    public event PropertyChangedEventHandler? PropertyChanged;
}
