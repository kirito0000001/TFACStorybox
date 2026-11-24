using System;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 章节内文本查找（剧情编辑器里按 <c>Ctrl+F</c>）。
///
/// 【解决什么】原来只能按行号 / 小节跳 —— 想找"那句提到猎头网站的台词"在一千行的章节里
/// 就是手动翻。现在输入关键字 → 列出命中的句子（第几句 · 第几小节 · 命中片段）→ 选一条跳过去。
///
/// 【为什么用弹窗而不是常驻搜索栏】它是"找一次就走"的动作，不是编辑状态；
/// 常驻搜索栏会永久占掉右栏宽度，也容易和"切句后要不要清空搜索"扯不清。
///
/// 【定位复用】跳转直接走 <c>NavigateToStoryRow</c> —— 存旧句、刷预览、刷检查器、
/// 刷新行进度全在那条路上，和备注跳转完全同一套。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>上次的查找关键字 / 「只搜当前小节」开关：再次 Ctrl+F 时保留，省得重敲。</summary>
    private string _lastStoryFindQuery = string.Empty;

    private bool _lastStoryFindSectionOnly;

    private async Task ShowStoryFindDialogAsync()
    {
        if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
        {
            return;
        }

        var searchBox = new TextBox
        {
            PlaceholderText = "输入要查找的文字（不区分大小写，回车刷新结果）",
            Text = _lastStoryFindQuery
        };
        var sectionCheckBox = new CheckBox
        {
            Content = $"只搜当前小节（{StorySectionDisplay.FormatName(GetCurrentStorySection())}）",
            IsChecked = _lastStoryFindSectionOnly
        };
        var summaryText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };
        var resultsList = new ListView
        {
            MaxHeight = 320,
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        void RefreshResults()
        {
            var hits = StoryTextSearchService.Search(
                _storyRows,
                _storyRowSections,
                searchBox.Text,
                sectionCheckBox.IsChecked == true ? GetCurrentStorySection() : null);
            resultsList.Items.Clear();
            foreach (var hit in hits)
            {
                resultsList.Items.Add(new ListViewItem
                {
                    Tag = hit,
                    Content = new TextBlock
                    {
                        Text = FormatStoryFindHit(hit),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }

            if (resultsList.Items.Count > 0)
            {
                resultsList.SelectedIndex = 0;
            }

            summaryText.Text = string.IsNullOrWhiteSpace(searchBox.Text)
                ? "输入关键字后回车查找。"
                : hits.Count == 0
                    ? "没有找到。"
                    : hits.Count >= StoryTextSearchService.MaxHitCount
                        ? $"命中很多，只列前 {StoryTextSearchService.MaxHitCount} 处；选一条后点「跳过去」。"
                        : $"共 {hits.Count} 处；选一条后点「跳过去」。";
        }

        // 输入即刷新：命中扫描就是 1000 行各一次 IndexOf，几毫秒，不需要 debounce。
        searchBox.TextChanged += (_, _) => RefreshResults();
        searchBox.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                RefreshResults();
                args.Handled = true;
                return;
            }

            // ↓ 直接进结果列表：查完最常见的动作就是挑一条，不用再摸一次 Tab。
            if (args.Key == Windows.System.VirtualKey.Down && resultsList.Items.Count > 0)
            {
                resultsList.Focus(FocusState.Programmatic);
                args.Handled = true;
            }
        };
        sectionCheckBox.Checked += (_, _) => RefreshResults();
        sectionCheckBox.Unchecked += (_, _) => RefreshResults();

        var panel = new StackPanel
        {
            Width = 560,
            Spacing = 8,
            Children =
            {
                searchBox,
                sectionCheckBox,
                summaryText,
                resultsList
            }
        };

        var accepted = await ToolboxDialog.ShowAsync(
            RootGrid.XamlRoot,
            "本章文本查找",
            panel,
            "跳过去",
            "关闭");
        _lastStoryFindQuery = searchBox.Text.Trim();
        _lastStoryFindSectionOnly = sectionCheckBox.IsChecked == true;
        if (!accepted || resultsList.SelectedItem is not ListViewItem { Tag: StoryTextSearchHit hit })
        {
            return;
        }

        NavigateToStoryRow(hit.RowIndex, rebuildPersistentState: true);
    }

    /// <summary>
    /// 结果行："第 45 句 · 第 2 小节 — …提到猎头网站的那句…"。
    ///
    /// 片段只截命中点前后一小段：整句可能上千字，全塞进列表既看不清也撑爆弹窗。
    /// </summary>
    private static string FormatStoryFindHit(StoryTextSearchHit hit)
    {
        const int SnippetTailLength = 40;
        var text = hit.Text;
        var start = Math.Max(0, hit.MatchIndex - 12);
        var length = Math.Min(text.Length - start, 12 + hit.MatchLength + SnippetTailLength);
        var snippet = text.Substring(start, length).ReplaceLineEndings(" ");
        if (start > 0)
        {
            snippet = "…" + snippet;
        }

        if (start + length < text.Length)
        {
            snippet += "…";
        }

        return $"第 {hit.RowIndex + 1} 句 · {StorySectionDisplay.FormatName(hit.Section)} — {snippet}";
    }
}
