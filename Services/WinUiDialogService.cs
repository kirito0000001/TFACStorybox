using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Views;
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

    /// <summary>悬停预览的尺寸与解码宽度（用户 2026-11-24 定的 640×360）。</summary>
    private const double HoverPreviewWidth = 640;

    private const double HoverPreviewHeight = 360;

    private const int HoverPreviewDecodeWidth = 960;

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

        // 悬停预览用 **Flyout**，不走 ToolTip、也不手摆 Popup：
        // - ToolTip 未挂宿主时设 IsOpen 会抛异常；挂给 ToolTipService 又会被服务抢走时机和位置
        //  （离开后再弹一次 = 关不掉的预览；用它自己的 placement = 又变回居中）。
        // - 手摆 Popup 要自己算坐标，而弹窗里的元素做 TransformToVisual 不稳。
        // Flyout 的 ShowAt(列表项) + Placement=Left 直接得到"贴在这一项左边"，行为确定。
        var hoverPreviewImage = new Image
        {
            Width = HoverPreviewWidth,
            Height = HoverPreviewHeight,
            Stretch = Stretch.Uniform
        };
        Flyout? hoverPreviewFlyout = null;
        var hoverPreviewRequestId = 0;
        if (request.Items.Any(item => !string.IsNullOrWhiteSpace(item.HoverPreviewPath)))
        {
            hoverPreviewFlyout = new Flyout
            {
                Placement = FlyoutPlacementMode.Left,
                // 悬停预览不许抢焦点（抢了方向键就翻不动列表了）。
                AllowFocusOnInteraction = false,
                // 悬停要"立刻出现"，不要播放打开/关闭动画。
                AreOpenCloseAnimationsEnabled = false,
                Content = new Border
                {
                    Padding = new Thickness(8),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(238, 30, 30, 30)),
                    CornerRadius = new CornerRadius(6),
                    Child = hoverPreviewImage
                }
            };
        }

        void HideHoverPreview()
        {
            hoverPreviewRequestId++;
            hoverPreviewFlyout?.Hide();
        }

        async void ShowHoverPreview(ListViewItem listItem, string imagePath)
        {
            if (hoverPreviewFlyout is null)
            {
                return;
            }

            var requestId = ++hoverPreviewRequestId;
            try
            {
                // 先关再开：同一个 Flyout 换锚点，直接 ShowAt 不一定重新定位。
                hoverPreviewFlyout.Hide();
                hoverPreviewFlyout.ShowAt(listItem);
            }
            catch
            {
                return;
            }

            hoverPreviewImage.Source = null;
            var bitmap = await StoryDialogContentFactory.LoadPreviewBitmapAsync(imagePath, HoverPreviewDecodeWidth);
            if (requestId != hoverPreviewRequestId)
            {
                return;
            }

            hoverPreviewImage.Source = bitmap;
        }

        foreach (var item in request.Items)
        {
            var listItem = new ListViewItem
            {
                Content = item.Label,
                Tag = item.Value
            };
            if (item.ToolTip is not null)
            {
                // 角色立绘那种"多层合成"的悬停提示仍走服务（不需要我们控制时机 / 位置）。
                ToolTipService.SetToolTip(listItem, item.ToolTip);
            }

            var previewPath = item.HoverPreviewPath;
            if (hoverPreviewFlyout is not null && !string.IsNullOrWhiteSpace(previewPath))
            {
                var previewPathValue = previewPath!;
                var hoverTimer = listItem.DispatcherQueue?.CreateTimer();
                if (hoverTimer is not null)
                {
                    // WinUI 3 的 UIElement 没有 IsPointerOver，自己记一个（前一轮的教训）。
                    var isPointerOver = false;
                    hoverTimer.Interval = TimeSpan.FromMilliseconds(SelectionToolTipHoverDelayMs);
                    hoverTimer.IsRepeating = false;
                    hoverTimer.Tick += (_, _) =>
                    {
                        hoverTimer.Stop();
                        if (isPointerOver)
                        {
                            ShowHoverPreview(listItem, previewPathValue);
                        }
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
                        HideHoverPreview();
                    };
                }
            }

            listView.Items.Add(listItem);
            if (request.IsSelected?.Invoke(item.Value) == true)
            {
                listView.SelectedItem = listItem;
            }
        }

        // 兜底：指针离开整个列表 / 弹窗卸载时，预览一律关掉（快划过去时 PointerExited 可能没送到）。
        listView.PointerExited += (_, _) => HideHoverPreview();
        listView.Unloaded += (_, _) => HideHoverPreview();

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

        var result = await ShowDialogAsync(dialog, cancellationToken);
        return result == ContentDialogResult.Primary &&
            listView.SelectedItem is ListViewItem { Tag: T selectedValue }
                ? selectedValue
                : default;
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
