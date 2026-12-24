using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    // ---------------- 铺表 ----------------

    /// <summary>
    /// 铺表：把当前视角的行列表交给 ItemsRepeater（数据驱动，按视口实例化）。
    ///
    /// <para>
    /// 【为什么不再分帧逐行造 UIElement】旧实现自己把整章所有行都造出来、再分帧 Add 到
    /// ListView 的 Items 里 —— 498 行实测造行 344~733 ms、首铺 673~2176 ms，每行还多套一层
    /// ListViewItem；而 ListView 自己的虚拟化根本管不到已造好的 UIElement。
    /// 现在 ItemsSource 只给轻量数据行，ItemsRepeater 只对**视口附近**的行调
    /// IElementFactory.CreateRowElement；滚动时旧行回收释放（ReleaseRowElement）。
    /// </para>
    /// </summary>
    private void RenderRows()
    {
        var syncWatch = Stopwatch.StartNew();

        CancelEdit(commit: true);
        TextTableRowFactory.ResetCachedBrushes();

        _selectedVisual = null;
        _pendingScrollKey = null;
        _renderLogPending = false;

        // 三种视角，优先级：只看问题 > 搜索结果 > 当前章。
        // 「只看问题」要压过搜索：检查是按全项目跑的，叠在搜索上面只会让人以为检查漏了。
        //
        // ⚠️ 语音标注不在这里筛行：用户 2026-12-12 纠正过，"标注未配"是给行打 ❌，
        // 表格仍然是全量的 —— 筛掉之后就没法对着上下文看"这句为什么没配"了。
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

        // 选中行要跟着当前视角走：搜索 / 只看问题把它筛掉了就取消选中，
        // 别让「在编辑器中打开」还对着一行看不见的旧记录；键还在就换成这一轮的新记录。
        if (_selectedRow is not null)
        {
            var selectedKey = _selectedRow.Key;
            _selectedRow = rows.FirstOrDefault(row =>
                string.Equals(row.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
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

        // 先摘旧 ItemsSource：旧行在 RecycleElement → ReleaseRowElement 里清出 _visuals；
        // 再挂这一轮的新列表，避免旧行还挂着上一轮的状态。
        RowsRepeater.ItemsSource = null;
        _visuals.Clear();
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

    /// <summary>首帧布局完成（ItemsRepeater 已实例化视口附近的行）后补写实测日志。</summary>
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

    /// <summary>
    /// ItemsRepeater 的 IElementFactory：只在布局需要某一行时调 <see cref="CreateRowElement"/>，
    /// 滚出视口时调 <see cref="ReleaseRowElement"/> 释放。
    /// </summary>
    private sealed class TextTableRowElementFactory : IElementFactory
    {
        private readonly TextTablePage _owner;

        public TextTableRowElementFactory(TextTablePage owner)
        {
            _owner = owner;
        }

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            return args.Data is TextTableRow row
                ? _owner.CreateRowElement(row)
                : new Grid();
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is FrameworkElement element)
            {
                _owner.ReleaseRowElement(element);
            }
        }
    }

    /// <summary>
    /// 实例化一行（只给视口附近的行调用）：挂事件、延迟右键菜单、搜索高亮和选中态。
    /// </summary>
    private UIElement CreateRowElement(TextTableRow row)
    {
        var buildWatch = Stopwatch.StartNew();
        var visual = TextTableRowFactory.CreateRow(
            row,
            _speakerBrush,
            HasVoice(row),
            ShouldMarkMissing(row),
            SpeakerDisplayName(row));
        var key = row.Key;
        _visuals[key] = visual;

        visual.Root.Tag = key;
        visual.Root.Tapped += Row_Tapped;
        visual.Root.DoubleTapped += Row_DoubleTapped;
        visual.TextCell.Tag = key;
        visual.TextCell.DoubleTapped += TextCell_DoubleTapped;
        visual.SpeakerCell.Tag = key;
        visual.SpeakerCell.DoubleTapped += SpeakerCell_DoubleTapped;
        // 行菜单等到鼠标移上来 / 获得焦点 / 真的右键时再建。以前每行都提前造好 4~5 个菜单项
        //（含子菜单和闭包），648 行就是几千个一次性对象，铺表慢得最冤的一截就在这里。
        // 和素材库卡片同一套延迟建菜单写法（见 MainWindow.AssetLibrary.Utilities）。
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
            _selectedVisual = visual;
        }

        _realizedRowCount++;
        _realizedBuildMilliseconds += buildWatch.Elapsed.TotalMilliseconds;
        return visual.Root;
    }

    /// <summary>行滚出视口 / 重铺被回收：清掉活动视觉索引；若正编辑这一行先提交再释放。</summary>
    private void ReleaseRowElement(FrameworkElement element)
    {
        if (_editingVisual is not null && ReferenceEquals(_editingVisual.Root, element))
        {
            CancelEdit(commit: true);
        }

        if (element.Tag is string key &&
            _visuals.TryGetValue(key, out var current) &&
            ReferenceEquals(current.Root, element))
        {
            _visuals.Remove(key);
        }

        if (_selectedVisual is not null && ReferenceEquals(_selectedVisual.Root, element))
        {
            _selectedVisual = null;
        }
    }

    private MenuFlyout BuildRowMenu(TextTableRow row)
    {
        // 「打开」子菜单（用户 2026-12-11）：这一组回答的是"用什么打开这一句"。
        //
        // 编辑器（剧情侧）和语音（语音页）是同一层的两个去处，所以都放在这里 ——
        // 原来编辑器是平铺的一项、语音藏在子菜单里，同一个问题两种摆法。
        // 以后要加本地化 / 外部工具，也往这一组里放。
        var openEditor = new MenuFlyoutItem { Text = "编辑器" };
        openEditor.Click += (_, _) => OpenRowRequested?.Invoke(this, ResolveCurrentRow(row));

        var openVoice = new MenuFlyoutItem { Text = "语音" };
        openVoice.Click += (_, _) => OpenVoiceRequested?.Invoke(this, ResolveCurrentRow(row));

        var openMenu = new MenuFlyoutSubItem { Text = "打开" };
        openMenu.Items.Add(openEditor);
        openMenu.Items.Add(openVoice);

        // 「设置语音」：就地挂 wav，不跳页面 —— 改稿时最常见的动作是"这一句还没配音"。
        // 多语种时变成子菜单，先选语种（用户 2026-12-18：不选就不知道设置到哪里了）。
        var setVoice = BuildSetVoiceMenuItem(row);

        // 「定位到这句」（用户 2026-12-12）：打开这一章、滚到这一句并选中。
        // 不再对当前章置灰 —— 在命中的搜索结果里点同章的一条，
        // 也要能回到章节视图看看它前后文。
        var locate = new MenuFlyoutItem { Text = "定位到这句" };
        locate.Click += (_, _) => LocateRowInItsChapter(ResolveCurrentRow(row));

        var copyText = new MenuFlyoutItem { Text = "复制正文" };
        // ⚠️ 不能抓建行时的旧 row：菜单是懒建的，行内编辑之后旧的 Text 还在闭包里。
        copyText.Click += (_, _) => CopyToClipboard(ResolveCurrentRow(row).Text);

        var copyLocation = new MenuFlyoutItem { Text = "复制位置" };
        copyLocation.Click += (_, _) =>
        {
            var current = ResolveCurrentRow(row);
            CopyToClipboard(
                $"{current.ChapterCode} / {StorySectionDisplay.FormatName(current.Section)} / 第 {current.RowName} 句");
        };

        return new MenuFlyout { Items = { openMenu, setVoice, locate, copyText, copyLocation } };
    }

    /// <summary>
    /// 取这一行**此刻**的记录。
    ///
    /// 右键菜单在行首次悬停 / 聚焦时懒建（见 <see cref="CreateRowElement"/>），闭包里抓的是当时的
    /// <see cref="TextTableRow"/>；行内编辑会替换列表里的 record，菜单若继续用旧捕获就会
    /// 复制到旧正文 / 传旧的说话人。这里按行键从当前列表取最新的一份，找不到才用旧捕获兜底。
    /// </summary>
    private TextTableRow ResolveCurrentRow(TextTableRow fallback)
    {
        var key = fallback.Key;

        TextTableRow? Find(List<TextTableRow>? rows)
        {
            return rows?.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        return Find(_displayRows) ?? Find(_chapterRows) ?? Find(_allRows) ?? fallback;
    }

    /// <summary>
    /// 「设置语音」菜单项。
    ///
    /// 项目只有一个语种：平铺一项「设置语音」，和以前一样，不搞分支；
    /// 有两种以上：变成「设置语音」子菜单，每个语种一项 —— 点哪个就把这一句的 wav
    /// 写进哪一套（用户 2026-12-18）。子项只写语种名，不带"当前"之类的状态：
    /// 菜单是建行时就造好的（CreateRowElement），状态字容易变成过期信息。
    /// </summary>
    private MenuFlyoutItemBase BuildSetVoiceMenuItem(TextTableRow row)
    {
        if (_voiceIndicator is { } voiceIndicator && voiceIndicator.Languages.Count > 1)
        {
            var subMenu = new MenuFlyoutSubItem { Text = "设置语音" };
            foreach (var language in voiceIndicator.Languages)
            {
                var chosenLanguage = language;
                var item = new MenuFlyoutItem { Text = chosenLanguage };
                item.Click += (_, _) =>
                    SetVoiceRequested?.Invoke(
                        this,
                        new TextVoiceSetRequest(ResolveCurrentRow(row), chosenLanguage));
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
            package.SetText(text ?? string.Empty);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[文本] 复制到剪贴板失败。", error);
            ShowTip("复制失败，详情已写入 Log。");
        }
    }
    // ---------------- 选中 ----------------

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        _selectedRow = _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase));
        UpdateSelectionVisual();
        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Row_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        if (_displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }

    private void TextCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 正文格子上的双击 = 改这一句（不是跳编辑器）。跳编辑器还有工具栏按钮和右键菜单。
        if (sender is Border { Tag: string key } &&
            _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row &&
            _visuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Text);
        }
    }

    private void SpeakerCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 双击说话人格 = 改这一句的说话人（和双击正文同一套行内编辑，用户 2026-12-12）。
        if (sender is Border { Tag: string key } &&
            _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row &&
            _visuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Speaker);
        }
    }

    private void UpdateSelectionVisual()
    {
        // 只动"上一次选中的那一行"和"这一次选中的那一行"。
        // 以前这里是 foreach 整表：每点一行，几百上千行全部重设底色、每行还 new 一个画刷 ——
        // 单看一行不算什么，点起来就是"点一下卡一下"。
        if (_selectedVisual is { } previous)
        {
            // 用底色表达选中，不改边框：改 BorderThickness 会让行内文字左右跳 2px。
            previous.Root.Background = TextTableRowFactory.RowBrush;
        }

        _selectedVisual = null;
        if (_selectedRow is not null &&
            _visuals.TryGetValue(_selectedRow.Key, out var visual))
        {
            visual.Root.Background = TextTableRowFactory.SelectionBrush;
            _selectedVisual = visual;
        }
    }

    private void OpenInEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRow is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }

}
