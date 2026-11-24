using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Services;

internal sealed class WinUiDialogService : IDialogService
{
    /// <summary>
    /// 带悬停预览的选择项：指针停多久才出预览（用户 2026-11-24 的口径：0.25 秒）。
    ///
    /// ⚠️ 不能靠 <c>ToolTipService.InitialShowDelay</c> —— 那是 UWP 的属性，
    /// WinUI 3 的 ToolTipService 只有 <c>ToolTip</c> 这一个附加属性，默认悬停延迟约 400 ms 且不可配。
    /// 所以这里自己计时提前打开（见 <c>SelectAsync</c> 里那段注释）。
    /// </summary>
    private const int SelectionToolTipHoverDelayMs = 250;

    /// <summary>靠右弹出的弹窗离窗口右边的距离（像素）。</summary>
    private const double RightAlignedDialogMargin = 24;

    private readonly Func<XamlRoot> _getXamlRoot;
    private readonly IUiSoundService? _uiSoundService;

    public WinUiDialogService(Func<XamlRoot> getXamlRoot, IUiSoundService? uiSoundService = null)
    {
        _getXamlRoot = getXamlRoot;
        _uiSoundService = uiSoundService;
    }

    public async Task<DialogResultKind> ShowAsync(DialogRequest request, CancellationToken cancellationToken = default)
    {
        var dialog = CreateDialog(
            request.Title,
            request.Message,
            request.PrimaryButtonText,
            request.CloseButtonText,
            request.SecondaryButtonText);
        dialog.PrimaryButtonStyle = request.PrimaryButtonStyle;
        AttachButtonSounds(dialog, request.PrimarySound, request.CloseSound);
        AttachCancelShortcuts(dialog, request.CloseSound);
        var result = MapResult(await ShowDialogAsync(dialog, cancellationToken));
        return result;
    }

    public async Task<bool> ConfirmAsync(DialogRequest request, CancellationToken cancellationToken = default)
    {
        return await ShowAsync(request, cancellationToken) == DialogResultKind.Primary;
    }

    public async Task<string?> PromptTextAsync(TextInputDialogRequest request, CancellationToken cancellationToken = default)
    {
        var textBox = new TextBox
        {
            Width = request.Width,
            Header = request.Header,
            Text = request.InitialText,
            PlaceholderText = request.PlaceholderText
        };
        if (request.MaxLength > 0)
        {
            textBox.MaxLength = request.MaxLength;
        }

        object content = textBox;
        if (!string.IsNullOrWhiteSpace(request.Message))
        {
            var panel = new StackPanel
            {
                Spacing = 12
            };
            panel.Children.Add(new TextBlock
            {
                Text = request.Message,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(textBox);
            content = panel;
        }

        var dialog = CreateDialog(
            request.Title,
            content,
            request.PrimaryButtonText,
            request.CloseButtonText);
        AttachButtonSounds(dialog, DialogSoundIntent.Positive, DialogSoundIntent.Negative);
        AttachCancelShortcuts(dialog, DialogSoundIntent.Negative);

        var result = await ShowDialogAsync(dialog, cancellationToken);
        return result == ContentDialogResult.Primary ? textBox.Text.Trim() : null;
    }

    public async Task<DialogResultKind> ShowContentAsync(ContentDialogRequest request, CancellationToken cancellationToken = default)
    {
        var dialog = CreateDialog(
            request.Title,
            request.Content,
            request.PrimaryButtonText,
            request.CloseButtonText,
            request.SecondaryButtonText);
        dialog.DefaultButton = request.DefaultButton;
        dialog.PrimaryButtonStyle = request.PrimaryButtonStyle;
        request.ConfigureDialog?.Invoke(dialog);
        AttachButtonSounds(dialog, request.PrimarySound, request.CloseSound);
        AttachCancelShortcuts(dialog, request.CloseSound);
        return MapResult(await ShowDialogAsync(dialog, cancellationToken));
    }

    public async Task<T?> SelectAsync<T>(SelectionDialogRequest<T> request, CancellationToken cancellationToken = default)
    {
        // 带预览图的选择走「图片条带」（上方大图 + 下方横向缩略图），
        // 纯文字的选择保持 ListView（函数、说话人那些）—— 判据就是"有没有图"，不需要调用方多传开关。
        foreach (var candidate in request.Items)
        {
            if (!string.IsNullOrWhiteSpace(candidate.ImagePath))
            {
                return await SelectWithImageStripAsync(request, cancellationToken);
            }
        }

        var listView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = request.MaxHeight,
            Width = request.Width
        };

        foreach (var item in request.Items)
        {
            var listItem = new ListViewItem
            {
                Content = item.Label,
                Tag = item.Value
            };
            if (item.ToolTip is not null)
            {
                var toolTip = item.ToolTip;
                ToolTipService.SetToolTip(listItem, toolTip);

                // 默认悬停延迟（约 400 ms）在 WinUI 3 里改不了，所以自己计时提前打开。
                // SetToolTip 保留着当兜底：万一手动打开没显示，框架那一拍还会再来一次。
                var hoverTimer = listItem.DispatcherQueue?.CreateTimer();
                if (hoverTimer is not null)
                {
                    // ⚠️ WinUI 3 的 UIElement **没有** IsPointerOver（WPF/UWP 才有），
                    // 所以自己用进出事件记一个——计时器到点时拿它判断"指针还在不在这一项上"。
                    var isPointerOver = false;
                    hoverTimer.Interval = TimeSpan.FromMilliseconds(SelectionToolTipHoverDelayMs);
                    hoverTimer.IsRepeating = false;
                    hoverTimer.Tick += (_, _) =>
                    {
                        hoverTimer.Stop();
                        if (!isPointerOver)
                        {
                            return;
                        }

                        // 程序化打开 ToolTip 的标准写法：先挂目标、再 IsOpen。
                        // 预览显式放在**左侧**：右侧是剧情编辑器自己的右栏，列表又在弹窗中间，
                        // 放上面/下面都会盖住列表（用户 2026-11-24：让预览待在左侧空白处就行）。
                        toolTip.PlacementTarget = listItem;
                        toolTip.Placement = PlacementMode.Left;
                        toolTip.IsOpen = true;
                    };
                    listItem.PointerEntered += (_, _) =>
                    {
                        isPointerOver = true;
                        hoverTimer.Stop();
                        hoverTimer.Start();
                    };
                    listItem.PointerExited += (_, _) =>
                    {
                        isPointerOver = false;
                        hoverTimer.Stop();
                        toolTip.IsOpen = false;
                    };
                }
            }

            listView.Items.Add(listItem);
            if (request.IsSelected?.Invoke(item.Value) == true)
            {
                listView.SelectedItem = listItem;
            }
        }

        if (listView.SelectedItem is null && listView.Items.Count > 0)
        {
            listView.SelectedIndex = 0;
        }
        listView.SelectionChanged += (_, _) => _uiSoundService?.Play(UiSoundKind.Selection);

        var panel = new StackPanel
        {
            Spacing = 12
        };
        panel.Children.Add(new TextBlock
        {
            Text = request.Message,
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(listView);

        var dialog = CreateDialog(
            request.Title,
            panel,
            request.PrimaryButtonText,
            request.CloseButtonText);
        AttachButtonSounds(dialog, DialogSoundIntent.Positive, DialogSoundIntent.Negative);
        AttachCancelShortcuts(dialog, DialogSoundIntent.Negative);
        if (request.AlignRight)
        {
            AlignContentDialogToRight(dialog);
        }

        var result = await ShowDialogAsync(dialog, cancellationToken);
        return result == ContentDialogResult.Primary &&
            listView.SelectedItem is ListViewItem { Tag: T selectedValue }
                ? selectedValue
                : default;
    }

    /// <summary>
    /// 把 ContentDialog 整体推到窗口右侧。
    ///
    /// 【为什么要走模板树】ContentDialog 没有任何"摆放位置"属性 —— 居中是模板写死的：
    /// 默认模板里 <c>BackgroundElement</c> 那个 Border 带 <c>HorizontalAlignment="Center"</c>。
    /// 所以这里把模板应用一次、找到那个 Border、改成 Right 并留一点右边距。
    /// 找不到就什么都不做（弹窗还是居中，不报错、不阻塞）。
    ///
    /// 【为什么要它】「更换背景图 / BGM / 环境音」这类选择框给素材留了 640×360 的悬停预览；
    /// 弹窗居中时预览会压在列表上（用户 2026-11-24 报的）。弹窗靠右之后，左侧画布整块空出来放预览。
    /// </summary>
    private static void AlignContentDialogToRight(ContentDialog dialog)
    {
        try
        {
            dialog.ApplyTemplate();
            if (FindTemplateElement(dialog, "BackgroundElement") is FrameworkElement background)
            {
                background.HorizontalAlignment = HorizontalAlignment.Right;
                background.Margin = new Thickness(0, 0, RightAlignedDialogMargin, 0);
            }
        }
        catch
        {
            // 模板结构变了也不该让"选素材"打不开 —— 退回默认居中。
        }

        // 有些情况下模板是等弹窗真正打开后才建完的，Opened 再兜一次（幂等）。
        dialog.Opened += (_, _) =>
        {
            if (FindTemplateElement(dialog, "BackgroundElement") is FrameworkElement background &&
                background.HorizontalAlignment != HorizontalAlignment.Right)
            {
                background.HorizontalAlignment = HorizontalAlignment.Right;
                background.Margin = new Thickness(0, 0, RightAlignedDialogMargin, 0);
            }
        };
    }

    private static DependencyObject? FindTemplateElement(DependencyObject root, string elementName)
    {
        if (root is FrameworkElement element &&
            string.Equals(element.Name, elementName, StringComparison.Ordinal))
        {
            return root;
        }

        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var found = FindTemplateElement(VisualTreeHelper.GetChild(root, index), elementName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// 带预览图的选择：图片条带形态。
    ///
    /// 形态本身（大图 + 横向条带 + 选中态 + 方向键）在 <c>Controls/ImageStripPicker</c> 里，
    /// 这里只负责把请求喂进去、把选中值带出来 —— 以后改条带只动那个控件。
    /// </summary>
    private async Task<T?> SelectWithImageStripAsync<T>(
        SelectionDialogRequest<T> request,
        CancellationToken cancellationToken)
    {
        var items = new List<ImageStripPickerItem>(request.Items.Count);
        var initialIndex = 0;
        for (var index = 0; index < request.Items.Count; index++)
        {
            var item = request.Items[index];
            if (request.IsSelected?.Invoke(item.Value) == true)
            {
                initialIndex = index;
            }

            items.Add(new ImageStripPickerItem(item.Label, item.ImagePath, item.Value));
        }

        // 大图要占地方：条带那点高度不够看细节（请求里的 MaxHeight 是给列表用的）。
        var picker = new ImageStripPicker
        {
            Width = request.Width,
            Height = Math.Max(420, request.MaxHeight)
        };
        picker.SetItems(items, initialIndex);
        picker.SelectionChanged += (_, _) => _uiSoundService?.Play(UiSoundKind.Selection);

        var panel = new StackPanel
        {
            Spacing = 12
        };
        panel.Children.Add(new TextBlock
        {
            Text = request.Message,
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(picker);

        var dialog = CreateDialog(
            request.Title,
            panel,
            request.PrimaryButtonText,
            request.CloseButtonText);
        AttachButtonSounds(dialog, DialogSoundIntent.Positive, DialogSoundIntent.Negative);
        AttachCancelShortcuts(dialog, DialogSoundIntent.Negative);

        var result = await ShowDialogAsync(dialog, cancellationToken);
        return result == ContentDialogResult.Primary && picker.SelectedValue is T selectedValue
            ? selectedValue
            : default;
    }

    private ContentDialog CreateDialog(
        string title,
        object content,
        string primaryButtonText,
        string closeButtonText,
        string? secondaryButtonText = null)
    {
        var xamlRoot = _getXamlRoot();
        return new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryButtonText,
            SecondaryButtonText = secondaryButtonText ?? string.Empty,
            CloseButtonText = closeButtonText,
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
            // 对话框挂在 XamlRoot 上、不在 RootGrid 的可视树里，不会跟着夜晚模式走；
            // 把根内容当前的实际主题抄给它（对齐零境工具箱 WinUiDialogService 的做法）。
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default
        };
    }

    private void AttachButtonSounds(
        ContentDialog dialog,
        DialogSoundIntent primarySound,
        DialogSoundIntent closeSound)
    {
        dialog.PrimaryButtonClick += (_, _) => PlayDialogSound(primarySound);
        dialog.SecondaryButtonClick += (_, _) => PlayDialogSound(DialogSoundIntent.Selection);
        dialog.CloseButtonClick += (_, _) => PlayDialogSound(closeSound);
    }

    private void AttachCancelShortcuts(ContentDialog dialog, DialogSoundIntent closeSound)
    {
        dialog.RightTapped += (_, args) =>
        {
            PlayDialogSound(closeSound);
            dialog.Hide();
            args.Handled = true;
        };
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape)
            {
                PlayDialogSound(closeSound);
                dialog.Hide();
                args.Handled = true;
            }
        };
    }

    private static async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(dialog.Hide);
        return await dialog.ShowAsync();
    }

    private static DialogResultKind MapResult(ContentDialogResult result)
    {
        return result switch
        {
            ContentDialogResult.Primary => DialogResultKind.Primary,
            ContentDialogResult.Secondary => DialogResultKind.Secondary,
            ContentDialogResult.None => DialogResultKind.None,
            _ => DialogResultKind.Cancel
        };
    }

    private void PlayDialogSound(DialogSoundIntent intent)
    {
        var kind = intent switch
        {
            DialogSoundIntent.Positive => UiSoundKind.Positive,
            DialogSoundIntent.Negative => UiSoundKind.Negative,
            DialogSoundIntent.Selection => UiSoundKind.Selection,
            _ => (UiSoundKind?)null
        };

        if (kind is not null)
        {
            _uiSoundService?.Play(kind.Value);
        }
    }
}
