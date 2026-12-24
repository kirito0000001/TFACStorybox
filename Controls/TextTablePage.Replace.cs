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
    // ---------------- 批量替换 ----------------

    /// <summary>上一次替换的备份（撤销用）。null = 这次会话还没替换过。</summary>
    private TextReplaceResult? _lastReplace;

    /// <summary>上面那次替换属于哪个项目：换项目后撤销按钮不能还指着旧项目的备份。</summary>
    private string? _lastReplaceProjectPath;

    private async void ReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _chapters.Count == 0)
        {
            return;
        }

        try
        {
            await ShowReplaceDialogAsync();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[文本] 批量替换失败。", error);
            ShowTip("批量替换失败，详情已写入 Log。");
        }
    }

    /// <summary>
    /// 替换对话框：查找 / 替换 / 选项 / 范围 / 逐条预览 / 勾选。
    ///
    /// 【为什么先出预览再改】这是从 Excel「查找全部」和 memoQ「Preview and replace」抄的：
    /// 批量改文本最怕"点完才发现改错了对象"，而改完再看就晚了。
    /// 【为什么动手前备份】文本没有后悔药就是灾难（Lokalise 的文档里也是这么提醒的）。
    /// </summary>
    private async Task ShowReplaceDialogAsync()
    {
        if (_service is null)
        {
            return;
        }

        var findBox = new TextBox
        {
            Header = "查找",
            PlaceholderText = "要替换的文字（正则模式下按表达式）"
        };
        var replaceBox = new TextBox
        {
            Header = "替换为",
            PlaceholderText = "留空 = 删除匹配到的内容"
        };

        var matchCase = new CheckBox { Content = "区分大小写" };
        var wholeCell = new CheckBox { Content = "整句匹配" };
        var regex = new CheckBox { Content = "正则" };
        var optionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { matchCase, wholeCell, regex }
        };

        var scope = new ComboBox
        {
            Header = "范围",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        scope.Items.Add("当前章节");
        scope.Items.Add("全部章节");
        scope.SelectedIndex = 0;

        var summaryText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        };

        var rowsPanel = new StackPanel { Spacing = 2 };
        var checks = new List<(TextReplacePlanItem Item, CheckBox Box)>();

        var body = new StackPanel { Spacing = 12, MinWidth = 520 };
        body.Children.Add(findBox);
        body.Children.Add(replaceBox);
        body.Children.Add(optionsRow);
        body.Children.Add(scope);
        body.Children.Add(summaryText);
        body.Children.Add(new ScrollViewer
        {
            Content = rowsPanel,
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var refreshTimer = DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMilliseconds(200);
        refreshTimer.IsRepeating = false;

        // 预览请求版本：防抖 / 读全项目期间又输入时，旧的异步预览回来不能覆盖新的。
        var previewVersion = 0;
        string? previewSignature = null;

        string BuildReplaceSignature(string find, string replace, TextSearchOptions options, bool allChapters) =>
            $"{(allChapters ? 1 : 0)}|{(options.MatchCase ? 1 : 0)}{(options.WholeCell ? 1 : 0)}{(options.UseRegex ? 1 : 0)}|" +
            $"{find.Length}:{find}|{replace.Length}:{replace}";

        async Task RefreshAsync()
        {
            var version = ++previewVersion;
            checks.Clear();
            rowsPanel.Children.Clear();
            previewSignature = null;

            var find = findBox.Text ?? string.Empty;
            if (find.Length == 0)
            {
                summaryText.Text = "先输入要查找的内容。";
                return;
            }

            var replace = replaceBox.Text ?? string.Empty;
            var options = BuildOptions();
            var allChapters = scope.SelectedIndex == 1;
            var signature = BuildReplaceSignature(find, replace, options, allChapters);

            try
            {
                if (allChapters && _allRows is null && _project is not null)
                {
                    summaryText.Text = "正在读取全部章节…";
                    var project = _project;
                    var chapters = _chapters.ToList();
                    var service = _service!;
                    var todoCounts = TextTableService.LoadTodoCounts(project);
                    var generation = _dataGeneration;
                    var loaded = await Task.Run(() =>
                    {
                        var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                        return (Rows: rows, FailedChapters: failedChapters);
                    });

                    // 期间对话框关了 / 又输入了新条件 / 页面重读了：这一批预览作废。
                    if (version != previewVersion || generation != _dataGeneration)
                    {
                        return;
                    }

                    _allRows = loaded.Rows;
                    _allRowsFailedChapters = loaded.FailedChapters;
                    _allRowsFingerprint = BuildAllRowsFingerprint();
                    _allRowsReuseLogged = false;
                    UpdateStats();
                }

                if (version != previewVersion)
                {
                    return;
                }

                // 坏章没参与预览时，摘要里点出来 —— 否则「没有会被改动的行」会把缺章说成全项目没问题。
                var scopeWarning = allChapters
                    ? _allRowsFailedChapters.Count == 0
                        ? string.Empty
                        : $"注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与全部章节的预览 / 替换（详情见 Log）。"
                    : string.IsNullOrWhiteSpace(_chapterLoadError)
                        ? string.Empty
                        : $"当前章节读取失败：{_chapterLoadError}（详情见 Log）。";
                var scopeSuffix = scopeWarning.Length == 0 ? string.Empty : $"\n{scopeWarning}";

                var source = allChapters ? (_allRows ?? []) : _chapterRows;
                var plan = TextTableService.BuildReplacePreview(source, find, replace, options, out var truncated);

                if (version != previewVersion)
                {
                    return;
                }

                if (plan.Count == 0)
                {
                    summaryText.Text = "没有会被改动的行。" + scopeSuffix;
                    previewSignature = signature;
                    return;
                }

                var truncatedNote = truncated
                    ? $"（只列出前 {TextTableService.MaxReplacePreview} 条，超出的这次不会改）"
                    : string.Empty;
                summaryText.Text = allChapters
                    ? $"将影响 {plan.Count} 行（跨章节）。勾掉不想改的，再点「替换选中」。{truncatedNote}"
                    : $"将影响 {plan.Count} 行。勾掉不想改的，再点「替换选中」。{truncatedNote}";
                summaryText.Text += scopeSuffix;

                foreach (var item in plan)
                {
                    var box = new CheckBox
                    {
                        IsChecked = true,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 4, 0, 0)
                    };

                    var caption = new StackPanel { Spacing = 1 };
                    caption.Children.Add(new TextBlock
                    {
                        Text = $"{item.ChapterCode} · {StorySectionDisplay.FormatName(item.Section)} · 第 {item.RowName} 句",
                        FontSize = 11,
                        Opacity = 0.65
                    });
                    caption.Children.Add(new TextBlock
                    {
                        Text = $"{item.BeforeText}  →  {item.AfterText}",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 2
                    });

                    var line = new Grid { ColumnSpacing = 6 };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.Children.Add(box);
                    Grid.SetColumn(caption, 1);
                    line.Children.Add(caption);
                    rowsPanel.Children.Add(line);

                    checks.Add((item, box));
                }

                previewSignature = signature;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or JsonException or RegexMatchTimeoutException)
            {
                if (version == previewVersion)
                {
                    ToolboxLog.Warn("[文本] 替换预览失败。", error);
                    checks.Clear();
                    rowsPanel.Children.Clear();
                    previewSignature = null;
                    var failureNote = allChapters && _allRowsFailedChapters.Count > 0
                        ? $"\n注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与全部章节的预览 / 替换（详情见 Log）。"
                        : string.Empty;
                    summaryText.Text = (error is RegexMatchTimeoutException
                        ? "正则匹配超时，请换一个更简单的表达式。"
                        : $"预览失败：{error.Message}") + failureNote;
                }
            }
        }

        TextSearchOptions BuildOptions() => new(
            MatchCase: matchCase.IsChecked == true,
            WholeCell: wholeCell.IsChecked == true,
            UseRegex: regex.IsChecked == true);

        void ScheduleRefresh()
        {
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        refreshTimer.Tick += (_, _) => _ = RefreshAsync();
        findBox.TextChanged += (_, _) => ScheduleRefresh();
        replaceBox.TextChanged += (_, _) => ScheduleRefresh();
        matchCase.Click += (_, _) => ScheduleRefresh();
        wholeCell.Click += (_, _) => ScheduleRefresh();
        regex.Click += (_, _) => ScheduleRefresh();
        scope.SelectionChanged += (_, _) => ScheduleRefresh();

        var confirmed = await ToolboxDialog.ShowAsync(
            XamlRoot,
            "批量替换",
            body,
            "替换选中",
            "取消");
        refreshTimer.Stop();
        previewVersion++;

        if (!confirmed)
        {
            return;
        }

        var selected = checks.Where(entry => entry.Box.IsChecked == true)
            .Select(entry => entry.Item)
            .ToList();

        if (selected.Count == 0)
        {
            ShowTip("一处都没勾选，什么都没改。");
            return;
        }

        var find = findBox.Text ?? string.Empty;
        var replace = replaceBox.Text ?? string.Empty;
        var options = BuildOptions();
        var currentSignature = BuildReplaceSignature(find, replace, options, scope.SelectedIndex == 1);
        if (!string.Equals(currentSignature, previewSignature, StringComparison.Ordinal))
        {
            ShowTip("预览还没完成或查找条件刚改过，请等预览出来后再确认。");
            return;
        }

        var result = _service.ApplyReplace(
            selected,
            _chapters,
            find,
            replace,
            options,
            out var error);

        if (error is not null)
        {
            ShowTip(error);
        }

        if (result.Replaced > 0)
        {
            _lastReplace = result;
            _lastReplaceProjectPath = _project?.Path;
            UndoReplaceButton.Visibility = Visibility.Visible;

            // 改完要让编辑器知道（它内存里那份旧文档会把改动盖回去）。
            foreach (var backup in result.Backups)
            {
                TextSaved?.Invoke(this, backup.Chapter.Code);
            }

            _allRows = null;
            _allRowsFailedChapters = [];
            Reload();

            TipToast.Show(
                TipToastSeverity.Success,
                "已替换",
                $"{result.Replaced} 行 · 备份 {result.Backups.Count} 章",
                owner: this);
        }
    }

    /// <summary>
    /// 撤销上一次批量替换。
    ///
    /// ⚠️ 是**整章回滚**：备份之后对这一章的任何改动都会一起没。所以先问一句，
    /// 而且把"整章"这两个字写在确认框里 —— 不能让人以为只撤了那几行。
    /// </summary>
    private async void UndoReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _lastReplace is null || _lastReplace.Backups.Count == 0)
        {
            return;
        }

        var chapters = string.Join("、", _lastReplace.Backups.Select(item => item.Chapter.Code));
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "撤销这次替换？",
            $"会用替换前的备份把 {chapters} 还原成**整章**的旧样子。\n\n"
            + "注意：替换之后你如果又在别处改过这一章，那些改动也会一起没。",
            "还原整章",
            "取消");
        if (!confirmed)
        {
            return;
        }

        var restored = _service.RestoreBackups(_lastReplace.Backups, out var error);
        if (error is not null)
        {
            if (restored > 0)
            {
                // 前面的章已经回滚了：磁盘变了，表格 / 编辑器内存 / 缓存都得跟着刷新，
                // 否则界面还显示替换后的内容，编辑器下一次保存又会把磁盘盖回去。
                // 没还原的章保留在 _lastReplace 里，用户可以再点一次撤销重试。
                foreach (var backup in _lastReplace.Backups.Take(restored))
                {
                    TextSaved?.Invoke(this, backup.Chapter.Code);
                }

                _allRows = null;
                _allRowsFailedChapters = [];
                Reload();
            }

            ShowTip(error);
            return;
        }

        foreach (var backup in _lastReplace.Backups)
        {
            TextSaved?.Invoke(this, backup.Chapter.Code);
        }

        _lastReplace = null;
        _lastReplaceProjectPath = null;
        UndoReplaceButton.Visibility = Visibility.Collapsed;
        _allRows = null;
        _allRowsFailedChapters = [];
        Reload();

        TipToast.Show(TipToastSeverity.Success, "已还原", $"{restored} 章", owner: this);
    }
}
