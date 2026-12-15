using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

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

    private readonly Func<XamlRoot> _getXamlRoot;
    private readonly IUiSoundService? _uiSoundService;

    /// <summary>
    /// 试听开始 / 结束时通知宿主（true = 开始，false = 结束）。
    /// 编辑器靠它把正在放的 BGM 压到 40%（否则试听和 BGM 叠在一起，根本听不清）。
    /// </summary>
    private readonly Action<bool>? _previewAudioDuckingChanged;

    /// <summary>排查用日志出口（可为 null）。用来记录弹窗"显示 → 关闭"的实际结果。</summary>
    private readonly Action<string>? _log;

    public WinUiDialogService(
        Func<XamlRoot> getXamlRoot,
        IUiSoundService? uiSoundService = null,
        Action<bool>? previewAudioDuckingChanged = null,
        Action<string>? log = null)
    {
        _getXamlRoot = getXamlRoot;
        _uiSoundService = uiSoundService;
        _previewAudioDuckingChanged = previewAudioDuckingChanged;
        _log = log;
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

        var outcome = await SelectListAsync(request, optionLabel: null, optionChecked: false, cancellationToken);
        return outcome is { } result ? result.Value : default;
    }

    /// <summary>
    /// 纯文字选择 + 一个**附加勾选项**（2026-12-15：运镜「反向播放」）。
    ///
    /// <para>勾选项放在列表**上方**：列表很长时，放在表单底部会被滚出视野
    ///（用户 2026-12-15：「反向的框放在首位吧，不然运镜多了就翻不到了」）。</para>
    /// </summary>
    public async Task<SelectionDialogOptionResult<T>?> SelectWithOptionAsync<T>(
        SelectionDialogRequest<T> request,
        string optionLabel,
        bool optionChecked = false,
        CancellationToken cancellationToken = default)
    {
        var outcome = await SelectListAsync(request, optionLabel, optionChecked, cancellationToken);
        return outcome is { } result && result.Value is not null
            ? new SelectionDialogOptionResult<T>(result.Value!, result.OptionChecked)
            : null;
    }

    private async Task<(T? Value, bool OptionChecked)?> SelectListAsync<T>(
        SelectionDialogRequest<T> request,
        string? optionLabel,
        bool optionChecked,
        CancellationToken cancellationToken)
    {
        var listView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = request.MaxHeight,
            Width = request.Width
        };

        // 音频类（BGM / 环境音 / 特殊音效）的**悬停试听**：独立播放器，
        // 不抢剧情编辑器正在放的那首 BGM。
        // ⚠️ **用到才创建**：以前在弹窗显示之前就 new，一旦媒体栈初始化慢/卡住，
        // 弹窗就一直出不来（用户 2026-11-24 的"点了没反应"）。现在第一次悬停才建。
        AudioPreviewPlayer? audioPreview = null;
        AudioPreviewPlayer? EnsureAudioPreview()
        {
            if (audioPreview is not null)
            {
                return audioPreview;
            }

            try
            {
                audioPreview = new AudioPreviewPlayer();
                // 试听期间让编辑器把 BGM 压低，停了自动恢复（直接转发播放器的事件）。
                if (_previewAudioDuckingChanged is not null)
                {
                    audioPreview.PlaybackStateChanged += _previewAudioDuckingChanged;
                }
            }
            catch
            {
                // 播放器建不起来（没有音频设备 / 媒体栈异常）也不该让"选素材"打不开。
                audioPreview = null;
            }

            return audioPreview;
        }

        var allItems = new List<ListViewItem>(request.Items.Count);
        var searchTexts = new Dictionary<ListViewItem, string>();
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
                // 服务自己弹的那条路（400 ms 兜底）也要靠左：ToolTip 自己的 Placement
                // 在"由服务显示"时会被 ToolTipService.Placement 盖掉，所以两边都设。
                ToolTipService.SetPlacement(listItem, PlacementMode.Left);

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

            // 悬停试听：和图片预览同一个 0.25 秒口径 —— 划过去不响，停住才放。
            var audioFile = item.HoverAudioPath;
            if (!string.IsNullOrWhiteSpace(audioFile))
            {
                var audioPath = audioFile!;
                var startFraction = item.HoverAudioStartFraction;
                var audioTimer = listItem.DispatcherQueue?.CreateTimer();
                if (audioTimer is not null)
                {
                    var isPointerOverRow = false;
                    audioTimer.Interval = TimeSpan.FromMilliseconds(SelectionToolTipHoverDelayMs);
                    audioTimer.IsRepeating = false;
                    audioTimer.Tick += (_, _) =>
                    {
                        audioTimer.Stop();
                        if (isPointerOverRow)
                        {
                            // 第一次悬停时才建播放器（见 EnsureAudioPreview 的注释）。
                            _ = EnsureAudioPreview()?.PlayAsync(audioPath, startFraction);
                        }
                    };
                    listItem.PointerEntered += (_, _) =>
                    {
                        isPointerOverRow = true;
                        audioTimer.Stop();
                        audioTimer.Start();
                    };
                    listItem.PointerExited += (_, _) =>
                    {
                        isPointerOverRow = false;
                        audioTimer.Stop();
                        audioPreview?.Stop();
                    };
                }
            }

            listView.Items.Add(listItem);
            allItems.Add(listItem);
            searchTexts[listItem] = item.SearchText ?? string.Empty;
            if (request.IsSelected?.Invoke(item.Value) == true)
            {
                listView.SelectedItem = listItem;
            }
        }

        if (listView.SelectedItem is null && listView.Items.Count > 0)
        {
            listView.SelectedIndex = 0;
        }

        // 筛选期间会重排 Items，选中音只给"用户自己改选中"的那一下，别在过滤时连响。
        var isFiltering = false;
        listView.SelectionChanged += (_, _) =>
        {
            if (!isFiltering)
            {
                _uiSoundService?.Play(UiSoundKind.Selection);
            }
        };

        TextBox? searchBox = null;
        TextBlock? emptyText = null;
        if (request.EnableSearch)
        {
            searchBox = new TextBox
            {
                PlaceholderText = "搜索名称 / 编号",
                Width = request.Width
            };
            searchBox.TextChanged += (_, _) => ApplySearchFilter();
        }

        var panel = new StackPanel
        {
            Spacing = 12
        };
        panel.Children.Add(new TextBlock
        {
            Text = request.Message,
            TextWrapping = TextWrapping.Wrap,
            // 说明文字必须和列表同宽：ContentDialog 是按内容自动定宽的，
            // 一句长文案就能把整个弹窗撑到系统最大宽度（用户 2026-11-25 报的"更换BGM 弹窗变肥"）。
            MaxWidth = request.Width
        });
        // 附加勾选项放最上面（列表上方）：列表一长就滚不到表单底部（2026-12-15 运镜反向）。
        CheckBox? optionBox = null;
        if (!string.IsNullOrWhiteSpace(optionLabel))
        {
            optionBox = new CheckBox
            {
                Content = optionLabel,
                IsChecked = optionChecked,
                MinWidth = request.Width
            };
            panel.Children.Add(optionBox);
        }

        if (searchBox is not null)
        {
            panel.Children.Add(searchBox);
        }

        panel.Children.Add(listView);

        if (request.EnableSearch)
        {
            emptyText = new TextBlock
            {
                Text = "没有匹配的素材",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = request.Width,
                Opacity = 0.7,
                Visibility = Visibility.Collapsed
            };
            panel.Children.Add(emptyText);
        }

        void ApplySearchFilter()
        {
            if (searchBox is null)
            {
                return;
            }

            var tokens = ParseSearchTokens(searchBox.Text);
            var selected = listView.SelectedItem as ListViewItem;

            // 被筛掉的那一行如果正在试听，先停掉，别让声音跟着消失的行继续放。
            audioPreview?.Stop();

            isFiltering = true;
            try
            {
                listView.Items.Clear();
                foreach (var listItem in allItems)
                {
                    if (MatchesSearch(listItem, searchTexts[listItem], tokens))
                    {
                        listView.Items.Add(listItem);
                    }
                }

                if (selected is not null && listView.Items.Contains(selected))
                {
                    listView.SelectedItem = selected;
                }
                else if (listView.Items.Count > 0)
                {
                    listView.SelectedIndex = 0;
                }

                if (emptyText is not null)
                {
                    emptyText.Visibility = listView.Items.Count == 0 && tokens.Count > 0
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }
            finally
            {
                isFiltering = false;
            }
        }

        var dialog = CreateDialog(
            request.Title,
            panel,
            request.PrimaryButtonText,
            request.CloseButtonText);
        AttachButtonSounds(dialog, DialogSoundIntent.Positive, DialogSoundIntent.Negative);
        AttachCancelShortcuts(dialog, DialogSoundIntent.Negative);

        var result = await ShowDialogWithLogAsync(dialog, cancellationToken, request.Title);
        // 弹窗关了就停掉试听并释放播放器（别让声音跟着关窗继续放）。
        audioPreview?.Dispose();
        if (result != ContentDialogResult.Primary ||
            listView.SelectedItem is not ListViewItem { Tag: T selectedValue })
        {
            return null;
        }

        return (selectedValue, optionBox?.IsChecked == true);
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
            TextWrapping = TextWrapping.Wrap,
            // 同 SelectAsync：说明文字不超过内容宽度，别把弹窗撑宽。
            MaxWidth = request.Width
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

    /// <summary>搜索框分词：空格分隔 = 全部命中；#前缀和素材库漏斗保持一致。</summary>
    private static List<string> ParseSearchTokens(string? text)
    {
        return (text ?? string.Empty)
            .Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.TrimStart('#'))
            .Where(token => token.Length > 0)
            .ToList();
    }

    /// <summary>匹配行文字（"12: 街道-白天"）或文件名（BGM12_街道-白天）。</summary>
    private static bool MatchesSearch(
        ListViewItem listItem,
        string searchText,
        IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return true;
        }

        var label = listItem.Content as string ?? string.Empty;
        foreach (var token in tokens)
        {
            if (!label.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                !searchText.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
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

    /// <summary>
    /// 带日志的弹窗显示（素材选择这类需要排查的弹窗用）。
    ///
    /// 记三件事：**显示前后**、**打开时的实际尺寸**、**最终结果**。
    /// 之前出现过"点了没反应、日志里却说未选择"——没有这几行就分不清
    /// "弹窗根本没显示"和"显示了但被关掉"。
    /// </summary>
    private async Task<ContentDialogResult> ShowDialogWithLogAsync(
        ContentDialog dialog,
        CancellationToken cancellationToken,
        string label)
    {
        _log?.Invoke($"[弹窗] {label}：准备显示（XamlRoot={dialog.XamlRoot is null}）");
        dialog.Opened += (_, _) => _log?.Invoke(
            $"[弹窗] {label}：Opened 尺寸 {dialog.ActualWidth:0}×{dialog.ActualHeight:0}，" +
            $"可见={dialog.Visibility}，主题={dialog.RequestedTheme}");
        try
        {
            // ⚠️ 从按钮 Click / 命令里直接 ShowAsync，有时会赶在同一拍指针事件里 ——
            // 弹窗要么被立刻收掉、要么摆到看不见的位置。让出一拍 UI 消息再开，稳得多。
            await Task.Yield();
            var result = await ShowDialogAsync(dialog, cancellationToken);
            _log?.Invoke($"[弹窗] {label}：已关闭，结果 {result}");
            return result;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[弹窗] {label}：显示失败 {ex.GetType().Name}：{ex.Message}");
            throw;
        }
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
