using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 章节卡页：「剧情 / 语音 / 本地化」三个分区共用章节选择层，
/// 卡片内容一致，仅点击后的目标页面按模式不同。
/// 页面复用素材库的浏览器与路径栏实例（<c>AssetLibraryDetailPage</c>）。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>章节卡目标列数：用户 2026-12-23「一行放 4 个」。</summary>
    private const int ChapterCardColumns = 4;

    /// <summary>最近一次铺章节卡用的卡宽；重排时用来判断要不要重铺。</summary>
    private double _lastChapterCardWidth = double.NaN;

    private bool _isChapterCardWidthRefreshQueued;

    /// <summary>章节卡页当前在服务哪个分区；null = 没停在章节卡页。</summary>
    private ChapterBrowserMode? _chapterBrowserMode;

    /// <summary>
    /// 打开章节卡页。左栏「剧情 / 语音 / 本地化」三项都先来这里。
    /// </summary>
    private void ShowChapterBrowser(ChapterBrowserMode mode)
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        _chapterBrowserMode = mode;
        _workbenchReturnPage = WorkbenchReturnPage.ChapterBrowser;

        // 当前停在章节选择页，清除该分区"在详情内"的浏览位置记忆。
        UpdateProjectViewState(state =>
        {
            switch (mode)
            {
                case ChapterBrowserMode.Story:
                    state.StoryInDetail = false;
                    break;
                case ChapterBrowserMode.Voice:
                    state.VoiceInDetail = false;
                    break;
                case ChapterBrowserMode.Localization:
                    state.LocalizationInDetail = false;
                    break;
            }
        });

        // 关闭源文件分区状态，避免素材分类点击走源文件分支。
        LeaveSourceFilesPartition();

        // 章节卡页是当前层栈的根，只重置内存栈，不覆盖素材分区的浏览位置记忆。
        ResetAssetLayerStack();
        _currentAssetCategoryKey = null;
        _isAssetCategoryLayerOpen = true;
        // 清空当前素材库，避免延迟刷新重新铺素材分类卡覆盖章节卡。
        _currentAssetLibrary = null;

        // 复用素材详情壳并收起素材详情层；左栏选中项随当前章节分区切换。
        EnterAssetDetailShell(mode switch
        {
            ChapterBrowserMode.Story => StoryNavItem,
            ChapterBrowserMode.Voice => VoiceNavItem,
            _ => LocalizationNavItem
        });
        ShowAssetBrowserLayer();

        FillChapterBrowser(mode);
        // 章节卡页不导入素材，刷新路径栏功能按钮的可用状态。
        UpdateAssetLibraryImportAvailability();
        PlayPageEntrance(AssetLibraryDetailPage);
    }

    /// <summary>
    /// 铺章节卡。**纯视图**：读章节元数据、造卡、设路径。
    /// 不写盘、不压栈、不修改卡片区可见性；按章节代号排序，与项目概览一致。
    /// </summary>
    private void FillChapterBrowser(ChapterBrowserMode mode, bool preserveScroll = false)
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        var cardWidth = ComputeChapterCardWidth();
        _lastChapterCardWidth = cardWidth;
        SetAssetLibraryPath(GetChaptersFolderPath(_currentProject));

        List<ChapterInfo> chapters;
        try
        {
            chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code)
                .ToList();
        }
        catch (Exception ex)
        {
            AppendLog(LogKind.Error, "加载章节卡失败。", ex);
            return;
        }

        var cards = new List<object>(chapters.Count + 1);
        foreach (var chapter in chapters)
        {
            cards.Add(BuildChapterCardFor(mode, chapter, cardWidth));
        }

        // 新建卡只给「剧情」：语音和本地化的章节是跟着章节走的，
        // 在配音页新建章节会让人以为两边的章节是两套。
        if (mode == ChapterBrowserMode.Story)
        {
            cards.Add(CreateChapterAddCard(cardWidth));
        }

        // 换上下文：不保留滚动位置（和切分类层同一条口径）。
        AssetBrowserHost.SetCards(cards, preserveScroll);
        if (!preserveScroll)
        {
            AssetBrowserHost.ResetScroll();
            AppendLog(LogKind.Info, $"已加载章节卡（{mode}）：{chapters.Count} 个。");
        }
    }

    /// <summary>
    /// 章节卡宽度：和项目概览的项目卡同一套「可用宽度 ÷ 目标列数」算法，
    /// 只是目标是 4 列；上下限、间距、换行余量都沿用那边的规格。
    /// </summary>
    private double ComputeChapterCardWidth()
    {
        return AssetBrowserHost is null
            ? ProjectCardMinWidth
            : ComputeImageSetCardWidth(
                AssetBrowserHost,
                ChapterCardColumns,
                CardShell.CardGap,
                ProjectCardMinWidth,
                ProjectCardMaxWidth);
    }

    /// <summary>
    /// 首帧可能还没量出最终宽度；卡宽变了就重铺一次章节卡（保留滚动位置）。
    /// 等下一拍布局落定再量，重复的 SizeChanged 只排一次。
    /// </summary>
    private void QueueChapterCardWidthRefresh()
    {
        if (_isChapterCardWidthRefreshQueued || AssetBrowserHost is null)
        {
            return;
        }

        _isChapterCardWidthRefreshQueued = true;
        AssetBrowserHost.CardsHost.DispatcherQueue.TryEnqueue(() =>
        {
            _isChapterCardWidthRefreshQueued = false;
            if (_chapterBrowserMode is not { } mode)
            {
                return;
            }

            var width = ComputeChapterCardWidth();
            if (!double.IsNaN(_lastChapterCardWidth) &&
                Math.Abs(width - _lastChapterCardWidth) < 0.5)
            {
                return;
            }

            FillChapterBrowser(mode, preserveScroll: true);
        });
    }

    /// <summary>
    /// 「新建章节」卡：和项目概览的「新建 / 导入项目」卡同一形态 —— 同尺寸 CardShell、居中加号 + 标题。
    /// </summary>
    private Button CreateChapterAddCard(double cardWidth)
    {
        var imageHeight = Math.Round(cardWidth * 9d / 16d);
        var cardHeight = imageHeight + ProjectCardCaptionHeight + 16;

        var content = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uE710",
                    FontSize = 36,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                new TextBlock
                {
                    Text = "新建章节",
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                }
            }
        };

        var card = CardShell.CreateCardShell(
            cardWidth,
            cardHeight,
            new Thickness(8),
            null,
            content);
        card.HorizontalContentAlignment = HorizontalAlignment.Center;
        card.VerticalContentAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(card, "创建故事章节");
        card.Click += async (_, _) => await CreateChapterFromUiAsync();
        return card;
    }

    /// <summary>按分区造一张章节卡。卡内容照抄项目概览那张，只换点击行为。</summary>
    private Button BuildChapterCardFor(ChapterBrowserMode mode, ChapterInfo chapter, double cardWidth)
    {
        return mode switch
        {
            ChapterBrowserMode.Story => CreateChapterCard(chapter, cardWidth),
            ChapterBrowserMode.Voice => CreateChapterCardForTextTool(chapter, ProjectTextToolMode.Voice, cardWidth),
            ChapterBrowserMode.Localization => CreateChapterCardForTextTool(chapter, ProjectTextToolMode.Localization, cardWidth),
            _ => CreateChapterCard(chapter, cardWidth)
        };
    }

    /// <summary>
    /// 语音 / 本地化共用的章节卡：点进去直接开对应 mode 的文本工具页。
    ///
    /// 两张卡只差一个 mode，所以写成一个方法 —— 原来准备写两份，
    /// 那正是这次要消灭的「功能一样、逻辑重写」。
    /// </summary>
    private Button CreateChapterCardForTextTool(ChapterInfo chapter, ProjectTextToolMode mode, double cardWidth)
    {
        var card = CreateChapterCoverCard(chapter, cardWidth);
        card.Click += (_, _) => OpenProjectTextTool(mode, chapter);
        var menuItems = new List<MenuFlyoutItemBase>
        {
            GridViewItemFactory.CreateMenuItem(
                "打开剧情编辑",
                (_, _) => OpenStoryEditorFromUi(chapter))
        };
        AddChapterCoverMenuItems(menuItems, chapter);
        card.ContextFlyout = GridViewItemFactory.CreateMenu(menuItems.ToArray());
        return card;
    }

    /// <summary>章节操作的状态提示统一走全窗口轻提示。</summary>
    private void ShowChapterStatus(InfoBarSeverity severity, string title, string message)
    {
        ShowFloatingTip(severity, title, message);
    }
}

/// <summary>
/// 章节卡页在服务哪个分区。决定「点卡片之后去哪」，别的地方都一样。
/// </summary>
internal enum ChapterBrowserMode
{
    /// <summary>剧情：点卡片进剧情编辑器。</summary>
    Story,

    /// <summary>语音：点卡片进语音页（ProjectTextToolPage mode=Voice）。</summary>
    Voice,

    /// <summary>本地化：点卡片进本地化页（ProjectTextToolMode.Localization）。</summary>
    Localization
}
