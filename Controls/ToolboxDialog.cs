using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace GalExcleTools.Controls;

/// <summary>
/// 本项目统一弹窗的**单文件版本**。
///
/// 【为什么单独做一个】原来的弹窗散在 `IDialogService` / `FunctionDialogService` 里，
/// 每个页面各自拼 ContentDialog，样式和按钮顺序都不完全一致。这里先把"长得一样"
/// 这件事收敛到一个文件：确认、提示、带内容三种，全部走同一套参数与排版。
/// 之后逐步把老调用点换过来（先给语音设置用），换完再删旧的。
///
/// 【为什么不用 XAML】和 TipToast 同一个理由：单文件、零依赖，拷到别的项目改个
/// namespace 就能用；也方便以后抽成共享源文件。
/// </summary>
internal static class ToolboxDialog
{
    /// <summary>确认框。返回 true 表示点了主按钮。</summary>
    public static async Task<bool> ConfirmAsync(
        XamlRoot? xamlRoot,
        string title,
        string message,
        string primaryText = "确定",
        string closeText = "取消")
    {
        var result = await ShowCoreAsync(
            xamlRoot,
            title,
            BuildMessageContent(message),
            primaryText,
            closeText,
            isPrimaryDestructive: false);
        return result == ContentDialogResult.Primary;
    }

    /// <summary>只有一个关闭按钮的提示框。</summary>
    public static async Task ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        string message,
        string closeText = "知道了")
    {
        await ShowCoreAsync(xamlRoot, title, BuildMessageContent(message), null, closeText, isPrimaryDestructive: false);
    }

    /// <summary>带自定义内容的提示框（只有一个关闭按钮）。</summary>
    public static async Task ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        UIElement content,
        string closeText = "关闭")
    {
        await ShowCoreAsync(xamlRoot, title, content, null, closeText, isPrimaryDestructive: false);
    }

    /// <summary>带自定义内容 + 确认按钮。返回 true 表示点了主按钮。</summary>
    public static async Task<bool> ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        UIElement content,
        string primaryText,
        string closeText,
        double contentMaxHeight = 460)
    {
        var result = await ShowCoreAsync(
            xamlRoot,
            title,
            content,
            primaryText,
            closeText,
            isPrimaryDestructive: false,
            contentMaxHeight: contentMaxHeight);
        return result == ContentDialogResult.Primary;
    }

    /// <summary>
    /// 带自定义内容 + 确认按钮，并把建好的 <see cref="ContentDialog"/> 交给调用方。
    ///
    /// 【为什么需要】有些内容自己就要"点一下即完成"——比如说话人候选：
    /// 点角色应该直接应用并关掉弹窗，而不是先填进输入框、再点一次、再点「应用」。
    /// 那种内容需要自己调 <c>Hide()</c>，所以这里把 dialog 递出去。
    /// 返回原始结果（Primary = 点了确认按钮，None = 被 Hide / 关掉）。
    /// </summary>
    public static async Task<ContentDialogResult> ShowWithResultAsync(
        XamlRoot? xamlRoot,
        string title,
        UIElement content,
        string primaryText,
        string closeText,
        Action<ContentDialog> configureDialog)
    {
        return await ShowCoreAsync(
            xamlRoot,
            title,
            content,
            primaryText,
            closeText,
            isPrimaryDestructive: false,
            configureDialog: configureDialog);
    }

    private static TextBlock BuildMessageContent(string message) => new()
    {
        Text = message ?? string.Empty,
        TextWrapping = TextWrapping.Wrap,
        // 长报错不该把弹窗撑成一条细线，也不该让它无限制地拉宽。
        MinWidth = 320,
        MaxWidth = 560
    };

    /// <summary>
    /// 真正弹窗的地方。**统一在这里兜异常**：
    /// WinUI 同一个 XamlRoot 同时只允许一个 ContentDialog，抢不到会抛
    /// （本项目已有 DialogGate 处理这套，但这里也要自己兜住 —— 组件要能独立用）。
    /// </summary>
    private static async Task<ContentDialogResult> ShowCoreAsync(
        XamlRoot? xamlRoot,
        string title,
        UIElement content,
        string? primaryText,
        string closeText,
        bool isPrimaryDestructive,
        double contentMaxHeight = 460,
        Action<ContentDialog>? configureDialog = null)
    {
        if (xamlRoot is null)
        {
            return ContentDialogResult.None;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                // 内容高度上限：短弹窗不该被撑高，长表单（如语音设置的分组版）
                // 可以传更大的上限，少让用户滚一次。
                MaxHeight = contentMaxHeight,
                // 内容淡入 + 轻微上移：ContentDialog 自带的是"整块弹出"，
                // 内容再补一层会让它看起来像"展开"而不是"砸下来"。
                Transitions = new TransitionCollection { new EntranceThemeTransition() }
            },
            CloseButtonText = closeText,
            DefaultButton = primaryText is null ? ContentDialogButton.Close : ContentDialogButton.Primary
        };

        // 快捷键与鼠标习惯（对齐 WinUiDialogService.AttachCancelShortcuts）：
        // Esc 关、右键关。ContentDialog 本身不处理右键，不补的话用户会以为"这弹窗关不掉"。
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape)
            {
                dialog.Hide();
                args.Handled = true;
            }
        };
        dialog.RightTapped += (_, args) =>
        {
            dialog.Hide();
            args.Handled = true;
        };

        if (!string.IsNullOrWhiteSpace(primaryText))
        {
            dialog.PrimaryButtonText = primaryText;
        }

        if (isPrimaryDestructive)
        {
            dialog.PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style;
        }

        // 交给调用方挂自己的交互（比如"点列表项直接关弹窗"）。放在 Show 之前，
        // 这样调用方拿到的一定是同一个实例、也能在首次渲染前挂好处理器。
        configureDialog?.Invoke(dialog);

        try
        {
            return await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // 已经有一个弹窗开着 / XamlRoot 还没准备好 —— 当作"用户没确认"处理，
            // 绝不把异常抛给调用方（调用方通常在一个业务流程中间，抛出去就断在半路）。
            return ContentDialogResult.None;
        }
    }

    /// <summary>
    /// 造一行"标签 + 说明"的表单项，弹窗内容用它可以保持同一套间距。
    /// </summary>
    public static UIElement BuildField(string label, UIElement control, string? hint = null)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        panel.Children.Add(control);

        if (!string.IsNullOrWhiteSpace(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            });
        }

        return panel;
    }

    /// <summary>造一个纵向表单容器，Spacing 统一。</summary>
    public static StackPanel BuildForm(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 14, MinWidth = 360 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    // ---------------- 分组设置面板（2026-12-11） ----------------
    //
    // 上面那套「标签 / 控件 / 说明」三层竖排适合两三个字段的小弹窗；
    // 到了语音设置这种五六个字段的表单，它有两个毛病：
    //   · 没有层级 —— 播放、处理、说话人混在一起，看不出是一类；
    //   · 纵向太费 —— 每个字段占三行，内容一多就被挤到滚动区外面
    //     （「清空所有音频处理」就是这么被藏起来的）。
    //
    // 所以补一组「分组 + 行式」构建块：组标题（小号、字距、三级文字色）
    // 把设置分成几块，块内每一项是一行（左标签右控件），说明贴在标签下面。
    // 参考的是 DSH 设计库里 Productivity Tool 的口径：清晰层级 + 功能性颜色，
    // 间距走 4/8 的节奏。

    /// <summary>
    /// 造一个分组：小标题 + 组内若干项（项之间 8px）。
    /// </summary>
    public static UIElement BuildSection(string title, params UIElement[] children)
    {
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            // 中文没有大小写，靠一点字距把它和正文区分开。
            CharacterSpacing = 60,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Application.Current.Resources["TextFillColorTertiaryBrush"] as Brush
        });

        foreach (var child in children)
        {
            section.Children.Add(child);
        }

        return section;
    }

    /// <summary>
    /// 造一行设置项：左边标签（可带一行说明），右边控件，垂直居中。
    ///
    /// 行高 44 是折中：低于 40 开关会贴边，高于 48 一屏放不下几项。
    /// 说明文字放在标签下面而不是控件下面 —— 读的是"这一项是什么"，不是"那个开关下面有字"。
    /// </summary>
    public static UIElement BuildRow(string label, FrameworkElement control, string? hint = null)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = label,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(hint))
        {
            text.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            });
        }

        var grid = new Grid { MinHeight = 44, ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);

        return grid;
    }

    /// <summary>一条 1px 分隔线（分组之间用）。</summary>
    public static UIElement BuildDivider() => new Border
    {
        Height = 1,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Background = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush
    };

    /// <summary>造一个纵向分组表单：组与组之间 20px。</summary>
    public static StackPanel BuildSectionedForm(params UIElement[] sections)
    {
        var panel = new StackPanel { Spacing = 20, MinWidth = 360 };
        foreach (var section in sections)
        {
            panel.Children.Add(section);
        }

        return panel;
    }
}
