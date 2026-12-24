using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    /// <summary>
    /// 铺表：把当前视角的行列表交给 ItemsRepeater，由布局按视口实例化行。
    /// 旧视觉通过 ItemsSource=null 回收到 ReleaseRowElement，行键 / 选中态在此重置。
    /// </summary>
    private void RenderRows()
    {
        var syncWatch = Stopwatch.StartNew();

        CancelEdit(commit: true);
        TextTableRowFactory.ResetCachedBrushes();

        _selectedRowVisual = null;
        _pendingScrollKey = null;
        _renderLogPending = false;

        // 视角优先级：只看问题 > 搜索结果 > 当前章。
        // 语音标注只改标记列，不筛行，否则无法对照上下文查看该行的语音状态。
        List<TextTableRow> rows;
        if (_onlyIssues)
        {
            rows = (_allRows ?? _chapterRows).Where(row => row.HasIssues).ToList();
        }
        else if (_isSearching)
        {
            rows = _displayRows;
        }
        else
        {
            rows = _chapterRows.ToList();
        }

        _displayRows = rows;

        // 选中行跟随当前视角：被筛选掉则取消选中，仍存在则换成这一轮的最新记录。
        if (_selectedRow is not null)
        {
            _selectedRow = FindRow(rows, _selectedRow.Key);
        }

        UpdateStats();
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _onlyIssues
            ? "没有发现问题行。"
            : string.IsNullOrWhiteSpace(SearchBox.Text)
                ? (!string.IsNullOrWhiteSpace(_chapterLoadError)
                    ? $"读取这一章失败：{_chapterLoadError}（详情见 Log）"
                    : CurrentChapter is null ? "这个项目还没有章节。" : "这一章没有可显示的文本。")
                : "没有命中。换个关键字试试。";

        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;

        // 先摘旧 ItemsSource 回收旧视觉并清理 _rowVisuals，再挂新列表。
        RowsRepeater.ItemsSource = null;
        _rowVisuals.Clear();
        _realizedRowCount = 0;
        _realizedBuildMilliseconds = 0;
        _renderTotalRows = rows.Count;
        _renderSyncMilliseconds = syncWatch.ElapsedMilliseconds;

        if (rows.Count == 0)
        {
            ToolboxLog.Info($"[性能] 文本分区：铺表 0 行 {syncWatch.ElapsedMilliseconds} ms");
            return;
        }

        _renderLogPending = true;
        _renderWatch.Restart();
        var sourceWatch = Stopwatch.StartNew();
        RowsRepeater.ItemsSource = rows;
        _renderSourceSetMilliseconds = sourceWatch.Elapsed.TotalMilliseconds;
    }

    /// <summary>首帧布局完成（ItemsRepeater 已实例化视口附近的行）后补写性能日志。</summary>
    private void LogRenderFirstFrameIfPending()
    {
        if (!_renderLogPending)
        {
            return;
        }

        _renderLogPending = false;
        ToolboxLog.Info(
            $"[性能] 文本分区：铺表 {_renderTotalRows} 行（装表 {_renderSyncMilliseconds} ms / 设源 {_renderSourceSetMilliseconds:F1} ms / 已造行 {_realizedRowCount} 个，造行 {_realizedBuildMilliseconds:F1} ms / 首帧共 {_renderWatch.ElapsedMilliseconds} ms）");
    }

    /// <summary>ItemsRepeater 的行工厂：按需创建行视觉，滚出视口时释放。</summary>
    private sealed class TextTableRowElementFactory(TextTablePage owner) : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args) =>
            owner.CreateRowElement((TextTableRow)args.Data);

        public void RecycleElement(ElementFactoryRecycleArgs args) =>
            owner.ReleaseRowElement((FrameworkElement)args.Element);
    }

    /// <summary>
    /// 实例化一行（只给视口附近的行调用）：挂事件、延迟右键菜单、搜索高亮和选中态。
    /// </summary>
    private UIElement CreateRowElement(TextTableRow row)
    {
        var buildWatch = Stopwatch.StartNew();
        var visual = TextTableRowFactory.CreateRow(
            row,
            _resolveSpeakerBrush,
            HasVoice(row),
            ShouldMarkMissing(row),
            SpeakerDisplayName(row));
        var key = row.Key;
        _rowVisuals[key] = visual;

        visual.Root.Tag = key;
        visual.Root.Tapped += Row_Tapped;
        visual.Root.DoubleTapped += Row_DoubleTapped;
        visual.TextCell.Tag = key;
        visual.TextCell.DoubleTapped += TextCell_DoubleTapped;
        visual.SpeakerCell.Tag = key;
        visual.SpeakerCell.DoubleTapped += SpeakerCell_DoubleTapped;
        // 行菜单延迟到悬停 / 获得焦点 / 请求右键时再创建，避免为每个已实例化行预建菜单对象。
        void EnsureContextMenu()
        {
            if (visual.Root.ContextFlyout is not null)
            {
                return;
            }

            visual.Root.ContextFlyout = BuildRowMenu(row);
        }

        visual.Root.PointerEntered += (_, _) => EnsureContextMenu();
        visual.Root.GotFocus += (_, _) => EnsureContextMenu();
        visual.Root.ContextRequested += (_, _) => EnsureContextMenu();

        if (_highlightKeys?.Contains(key) == true)
        {
            visual.TextBlock.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
        {
            visual.Root.Background = TextTableRowFactory.SelectionBrush;
            _selectedRowVisual = visual;
        }

        _realizedRowCount++;
        _realizedBuildMilliseconds += buildWatch.Elapsed.TotalMilliseconds;
        return visual.Root;
    }

    /// <summary>行滚出视口 / 重铺被回收：清掉活动视觉索引；若正编辑这一行先提交再释放。</summary>
    private void ReleaseRowElement(FrameworkElement element)
    {
        if (_editingRowVisual is not null && ReferenceEquals(_editingRowVisual.Root, element))
        {
            CancelEdit(commit: true);
        }

        if (element.Tag is string key &&
            _rowVisuals.TryGetValue(key, out var current) &&
            ReferenceEquals(current.Root, element))
        {
            _rowVisuals.Remove(key);
        }

        if (_selectedRowVisual is not null && ReferenceEquals(_selectedRowVisual.Root, element))
        {
            _selectedRowVisual = null;
        }
    }

    private MenuFlyout BuildRowMenu(TextTableRow row)
    {
        var openEditor = new MenuFlyoutItem { Text = "编辑器" };
        openEditor.Click += (_, _) => OpenRowRequested?.Invoke(this, ResolveCurrentRow(row));

        var openVoice = new MenuFlyoutItem { Text = "语音" };
        openVoice.Click += (_, _) => OpenVoiceRequested?.Invoke(this, ResolveCurrentRow(row));

        var openMenu = new MenuFlyoutSubItem { Text = "打开" };
        openMenu.Items.Add(openEditor);
        openMenu.Items.Add(openVoice);

        // 设置语音直接在行上挂 wav，不跳页面；多语种时先选语种。
        var setVoice = BuildSetVoiceMenuItem(row);

        // 定位到这句：打开对应章节、滚到该行并选中，同章行也适用。
        var locate = new MenuFlyoutItem { Text = "定位到这句" };
        locate.Click += (_, _) => LocateRowInItsChapter(ResolveCurrentRow(row));

        var copyText = new MenuFlyoutItem { Text = "复制正文" };
        // 菜单是延迟创建的，不能使用建行时捕获的旧 row。
        copyText.Click += (_, _) =>
        {
            var current = ResolveCurrentRow(row);
            ToolboxLog.Info($"[文本] 复制正文：{current.Key}");
            CopyToClipboard(current.Text);
        };

        var copyLocation = new MenuFlyoutItem { Text = "复制位置" };
        copyLocation.Click += (_, _) =>
        {
            var current = ResolveCurrentRow(row);
            ToolboxLog.Info($"[文本] 复制位置：{current.Key}");
            CopyToClipboard(
                $"{current.ChapterCode} / {StorySectionDisplay.FormatName(current.Section)} / 第 {current.RowName} 句");
        };

        return new MenuFlyout { Items = { openMenu, setVoice, locate, copyText, copyLocation } };
    }

    /// <summary>
    /// 取这一行此刻的记录。菜单延迟创建时捕获的是旧 <see cref="TextTableRow"/>，
    /// 行内编辑会替换列表里的 record，因此按行键从当前列表重新查找最新记录。
    /// </summary>
    private TextTableRow ResolveCurrentRow(TextTableRow fallback)
    {
        var key = fallback.Key;
        return FindRow(_displayRows, key) ?? FindRow(_chapterRows, key) ?? FindRow(_allRows, key) ?? fallback;
    }

    /// <summary>
    /// 「设置语音」菜单项。
    /// 只有一个语种时是平铺菜单项；多语种时是子菜单，每个语种一项。
    /// </summary>
    private MenuFlyoutItemBase BuildSetVoiceMenuItem(TextTableRow row)
    {
        if (_voiceIndicator is { } voiceIndicator && voiceIndicator.Languages.Count > 1)
        {
            var subMenu = new MenuFlyoutSubItem { Text = "设置语音" };
            foreach (var language in voiceIndicator.Languages)
            {
                var item = new MenuFlyoutItem { Text = language };
                item.Click += (_, _) =>
                    SetVoiceRequested?.Invoke(
                        this,
                        new TextVoiceSetRequest(ResolveCurrentRow(row), language));
                subMenu.Items.Add(item);
            }

            return subMenu;
        }

        var single = new MenuFlyoutItem { Text = "设置语音" };
        single.Click += (_, _) =>
            SetVoiceRequested?.Invoke(this, new TextVoiceSetRequest(ResolveCurrentRow(row), null));
        return single;
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[文本] 复制到剪贴板失败。", error);
            ShowTip("复制失败，详情已写入 Log。");
        }
    }

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        var key = (string)((FrameworkElement)sender).Tag;
        SetSelectedRow(FindRow(_displayRows, key));
        ToolboxLog.Info($"[文本] 选中行：{key}");
    }

    private void Row_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var key = (string)((FrameworkElement)sender).Tag;
        if (FindRow(_displayRows, key) is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }

    private void TextCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 正文格双击进入行内编辑；跳编辑器仍由工具栏按钮和右键菜单承担。
        var key = (string)((Border)sender).Tag;
        if (FindRow(_displayRows, key) is { } row &&
            _rowVisuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Text);
        }
    }

    private void SpeakerCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 说话人格双击与正文双击共用同一套行内编辑。
        var key = (string)((Border)sender).Tag;
        if (FindRow(_displayRows, key) is { } row &&
            _rowVisuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Speaker);
        }
    }

    private void UpdateSelectionVisual()
    {
        // 只更新上一次和这一次选中的行，避免遍历整表。
        if (_selectedRowVisual is { } previous)
        {
            // 用底色表达选中，不改边框，避免行内文字位置跳动。
            previous.Root.Background = TextTableRowFactory.RowBrush;
        }

        _selectedRowVisual = null;
        if (_selectedRow is not null &&
            _rowVisuals.TryGetValue(_selectedRow.Key, out var visual))
        {
            visual.Root.Background = TextTableRowFactory.SelectionBrush;
            _selectedRowVisual = visual;
        }
    }

    private void SetSelectedRow(TextTableRow? row)
    {
        _selectedRow = row;
        UpdateSelectionVisual();
        OpenInEditorButton.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenInEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRow is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }
}
