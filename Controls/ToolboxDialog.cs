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
internal static partial class ToolboxDialog
{
    /// <summary>
    /// 样式：确认框（取消 + 主按钮）。<para>
    /// 适用场景：删除、覆盖、清空等需要用户明确二选一的操作；主按钮是「确定」，
    /// 关闭按钮是「取消」，不用于只是告知结果的提示（那种用单按钮的 <see cref="ShowAsync(XamlRoot?, string, string, string)"/>）。
    /// 返回 true 表示点了主按钮。</para>
    /// </summary>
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

    /// <summary>
    /// 样式：纯文字提示框（只有一个关闭按钮）。<para>
    /// 适用场景：告知结果、错误原因或注意事项，不需要用户做选择；
    /// 需要用户确认决定时改用 <see cref="ConfirmAsync"/>。</para>
    /// </summary>
    public static async Task ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        string message,
        string closeText = "知道了")
    {
        await ShowCoreAsync(xamlRoot, title, BuildMessageContent(message), null, closeText, isPrimaryDestructive: false);
    }

    /// <summary>
    /// 样式：自定义内容 + 只读提示框（只有一个关闭按钮）。<para>
    /// 适用场景：展示一个任意的 WinUI 内容块（列表、说明面板等）但不需要保存/确认；
    /// 带「关闭/取消」即可，如弹出的只读信息或恢复码展示。</para>
    /// </summary>
    public static async Task ShowAsync(
        XamlRoot? xamlRoot,
        string title,
        UIElement content,
        string closeText = "关闭")
    {
        await ShowCoreAsync(xamlRoot, title, content, null, closeText, isPrimaryDestructive: false);
    }

    /// <summary>
    /// 样式：自定义内容 + 确认/取消双按钮。
    /// 适用场景：表单、勾选树等复杂编辑内容，用户点主按钮才提交（如完成度设置、导入勾选）。
    /// <paramref name="contentMaxHeight"/> 默认 460，内容更长可调大；超过会让用户滚动。
    /// 返回 true 表示点了主按钮。</summary>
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
    /// 样式：自定义内容 + 确认/取消双按钮，并把建好的 <see cref="ContentDialog"/> 交给调用方。
    /// 适用场景：确认按钮的可用状态、文案或打开后的焦点要随输入实时变化（如项目代号两步确认、
    /// 点列表项即应用的候选框）。普通表单优先用前一个带 <c>contentMaxHeight</c> 的重载。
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
    /// 样式：单字段表单块（标签在上、控件居中、说明在下）。<para>
    /// 适用场景：1–3 个字段的小弹窗或单独一项（如「一句话简介」「预计游玩时长」）；
    /// 字段多到要分节时改用 <see cref="BuildForm"/> + <see cref="BuildSection"/>；
    /// 页面级设置项（左标签右控件）不要用它，改用 <see cref="BuildSectionedForm"/> 里的 <see cref="BuildRow"/>。</para>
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

    /// <summary>
    /// 样式：多个单字段表单块的纵向容器（间距 14、最小宽 360）。
    /// 适用场景：一个弹窗里并排 2–4 个同层级字段（如商业模式 + 售价）；
    /// 有分组层级时把字段装进 <see cref="BuildSection"/>，或用 <see cref="BuildSectionedForm"/>。
    /// </summary>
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
    /// 样式：分组块（小标题 + 组内若干项，间距 8）。
    /// 适用场景：弹窗里需要分组的列表/勾选区（如平台分组、类型/题材/风格勾选、链接列表自定义区）；
    /// 单字段不需要分组，用 <see cref="BuildField"/> 即可。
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
    /// 样式：左标签右控件的设置行（48px 左右，说明贴标签下方）。
    /// 适用场景：设置页/长表单里一行一个开关或下拉；不要拿它拼弹窗里的多字段表单，
    /// 弹窗内字段用 <see cref="BuildField"/>；也不要在一个行里塞多行长文本。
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

    /// <summary>样式：1px 分隔线。适用场景：同一张卡里分隔两个不同语义的区域；不同卡片之间不需要。</summary>
    public static UIElement BuildDivider() => new Border
    {
        Height = 1,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Background = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush
    };

    /// <summary>
    /// 样式：分组纵向表单（组间距 20、组内 8）。
    /// 适用场景：设置页这种「多组设置 + 组内多行」的表单（如语音设置）；
    /// 2–3 个单字段的简单弹窗用 <see cref="BuildForm"/>，别套多层分组。
    /// </summary>
    public static StackPanel BuildSectionedForm(params UIElement[] sections)
    {
        var panel = new StackPanel { Spacing = 20, MinWidth = 360 };
        foreach (var section in sections)
        {
            panel.Children.Add(section);
        }

        return panel;
    }

    /// <summary>
    /// 样式：自动保存弹窗的行内错误状态条（12px 红字、默认隐藏、自动换行）。
    /// 适用场景：没有「保存」按钮、改一下就写盘的弹窗（项目介绍、制作人员、平台、发行信息等），
    /// 保存失败时显示「自动保存失败，详情见日志。」；由 <see cref="SetAutoSaveStatus"/> 统一切换。
    /// 不用于手动点「保存」的弹窗（如完成度），那种失败走顶部轻提示。
    /// </summary>
    public static TextBlock BuildAutoSaveStatusText()
    {
        return new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush,
            Visibility = Visibility.Collapsed
        };
    }

    /// <summary>
    /// 更新自动保存状态条：成功清空并隐藏；失败显示默认失败文案（可传入具体文案）。
    /// 与 <see cref="BuildAutoSaveStatusText"/> 配套使用。
    /// </summary>
    public static void SetAutoSaveStatus(
        TextBlock statusText,
        bool saved,
        string failureText = "自动保存失败，详情见日志。")
    {
        if (saved)
        {
            statusText.Text = string.Empty;
            statusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            statusText.Text = failureText;
            statusText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 样式：弹窗内的持久警告块（12px、警示色、自动换行）。
    /// 适用场景：打开弹窗时发现数据异常但还能继续查看/编辑，需要持续告知用户
    /// （例如 JSON 损坏已备份、当前按空内容显示）；与一次性轻提示不同，它留在内容区直到用户关闭/修复。
    /// </summary>
    public static TextBlock BuildWarningText(string? text = null)
    {
        var warning = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush,
            Visibility = Visibility.Collapsed
        };
        SetWarningText(warning, text);
        return warning;
    }

    /// <summary>更新 <see cref="BuildWarningText"/> 产出的警告块；空/空白文本时隐藏。</summary>
    public static void SetWarningText(TextBlock warningText, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            warningText.Text = string.Empty;
            warningText.Visibility = Visibility.Collapsed;
            return;
        }

        warningText.Text = text.Trim();
        warningText.Visibility = Visibility.Visible;
    }
}
