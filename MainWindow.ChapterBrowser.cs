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
/// 章节卡页（项目自包含改造 · 第 6 步）。
///
/// 【为什么要它】用户 2026-11-30 定的左栏里，「剧情 / 语音 / 本地化」是三个并列分区，
/// 但它们**共用同一个中间层**：先看章节卡，点进去才到各自的页面。
/// 照设计 §3.0 的界面规则，这一层也用素材库那套「路径栏 + 卡片网格」。
///
/// 【为什么只写一份】三条路的区别只有「点卡片之后去哪」。
/// 卡片本身（章节名、类型、代号、上次编辑时间、右键菜单）完全一样 ——
/// 所以卡由 <see cref="CreateChapterCard"/> 统一造，这里只按 mode 换点击行为。
/// 写三份的话，以后改一次章节卡要改三遍。
///
/// 【为什么复用素材页那个浏览器实例】路径栏（<c>AssetLibraryPathBar</c>）是**页面级**的，
/// 不是浏览器控件的一部分。再开一个浏览器就得多一套路径栏，两边状态还得各管各的。
/// 复用同一个实例、只换卡片与路径，观感和代码都最省。
/// </summary>
public sealed partial class MainWindow
{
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

        // 「现在停在分区首页」要立刻落进记忆（用户 2026-12-01 的层级语义）：
        // 用户从详情返回章节选择页、再去别的分区，回来必须是章节选择页。
        // 不在这儿清的话，记忆里仍是"停在详情"，回到本分区又被送回详情 ——
        // 那正是「不会返回章节选择页面」的报法。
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

        // 从源文件分区切过来：分流开关必须关掉，否则分类点击会走源文件那套。
        LeaveSourceFilesPartition();

        // 章节卡页是**层栈的栈底**：清掉素材页残留的层，
        // 否则从章节卡页按「上一层」会翻回素材页的另一层。
        // ResetAssetLayerStack 只动内存，不写记忆 —— 素材分区上次停在哪不受影响。
        ResetAssetLayerStack();
        _currentAssetCategoryKey = null;
        _isAssetCategoryLayerOpen = true;
        // ⚠️ 必须清掉当前素材库：章节卡页复用的是素材浏览器，
        // 若还留着上一次打开的库，一个延迟刷新（RequestDelayedRefresh）
        // 就会按"当前分类"把素材分类卡铺上来，把章节卡盖掉。
        // 置空后 RefreshCurrentAssetCategoryAsync 会直接 return。
        _currentAssetLibrary = null;

        WorkbenchPage.Visibility = Visibility.Collapsed;
        ProjectDetailPage.Visibility = Visibility.Collapsed;
        StoryEditorPage.Visibility = Visibility.Collapsed;
        AssetLibraryPage.Visibility = Visibility.Collapsed;
        AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
        CharacterDetailPage.Visibility = Visibility.Collapsed;
        BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
        BgmDetailPage.Visibility = Visibility.Collapsed;
        ProjectTextToolPage.Visibility = Visibility.Collapsed;
        CreateProjectPage.Visibility = Visibility.Collapsed;
        CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
        SyncPanel.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;

        // 章节卡页复用素材库详情页那套壳（路径栏 + 浏览器）。
        // 不新造页面，是为了让"除第一分区外都用规范界面"这条口径真正成立。
        AssetLibraryDetailPage.Visibility = Visibility.Visible;
        ShowAssetBrowserLayer();

        FillChapterBrowser(mode);
        // 章节卡页不导入素材：把路径栏的「导入」收掉。
        // 不刷新的话，从素材页切过来时那个按钮还留着 —— 点了也只会静默无操作。
        UpdateAssetLibraryImportAvailability();
        PlayPageEntrance(AssetLibraryDetailPage);
    }

    /// <summary>
    /// 铺章节卡。**纯视图**：读章节元数据、造卡、设路径。
    /// 不扫别的域、不写盘、不压栈、不改卡片区可见性（可见性归导航层）。
    ///
    /// 【排序口径照 LoadChapters】按代号排，和项目概览里的章节卡一致 ——
    /// 两处顺序不一样会让人以为丢了一章。
    /// </summary>
    private void FillChapterBrowser(ChapterBrowserMode mode)
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        SetAssetLibraryPath(GetChaptersFolderPath(_currentProject));
        // 章节卡页是栈底：没有更上一层可回，按钮留着只会让人按了没反应。
        SetAssetLibraryBackEnabled(false);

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
            cards.Add(BuildChapterCardFor(mode, chapter));
        }

        // 新建卡只给「剧情」：语音和本地化的章节是跟着章节走的，
        // 在配音页新建章节会让人以为两边的章节是两套。
        if (mode == ChapterBrowserMode.Story)
        {
            cards.Add(CreateAddCard("新建章节", "创建故事章节", AddChapterCard_Tapped));
        }

        // 换上下文：不保留滚动位置（和切分类层同一条口径）。
        AssetBrowserHost.SetCards(cards, preserveScroll: false);
        AssetBrowserHost.ResetScroll();
        AppendLog(LogKind.Info, $"已加载章节卡（{mode}）：{chapters.Count} 个。");
    }

    /// <summary>
    /// 从章节卡页返回。左侧「返回」按钮走这里（见 AssetBrowser_BackRequested）。
    ///
    /// 回项目概览而不是素材页 —— 用户是从左栏「剧情/语音/本地化」进来的，
    /// 把他甩到素材库列表完全对不上。
    /// </summary>
    private void BackToProjectOverviewFromChapterBrowser()
    {
        _chapterBrowserMode = null;
        if (_currentProject is not null)
        {
            ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(_currentProject.Path));
            return;
        }

        ShowWorkbenchPage();
    }

    /// <summary>按分区造一张章节卡。卡内容照抄项目概览那张，只换点击行为。</summary>
    private object BuildChapterCardFor(ChapterBrowserMode mode, ChapterInfo chapter)
    {
        return mode switch
        {
            ChapterBrowserMode.Story => CreateChapterCard(chapter),
            ChapterBrowserMode.Voice => CreateChapterCardForTextTool(chapter, ProjectTextToolMode.Voice),
            ChapterBrowserMode.Localization => CreateChapterCardForTextTool(chapter, ProjectTextToolMode.Localization),
            _ => CreateChapterCard(chapter)
        };
    }

    /// <summary>
    /// 语音 / 本地化共用的章节卡：点进去直接开对应 mode 的文本工具页。
    ///
    /// 两张卡只差一个 mode，所以写成一个方法 —— 原来准备写两份，
    /// 那正是这次要消灭的「功能一样、逻辑重写」。
    /// </summary>
    private object CreateChapterCardForTextTool(ChapterInfo chapter, ProjectTextToolMode mode)
    {
        var typeName = ChapterTypes.Options
            .FirstOrDefault(option => option.Kind == chapter.Type)?.DisplayName ?? chapter.Type;
        return DashboardCardFactory.CreateInfoCard(
            chapter,
            null,
            chapter.Name,
            $"{typeName} | {chapter.Code}",
            $"上次编辑时间 {chapter.LastEditedAt:yyyy-MM-dd HH:mm}",
            (_, _) => OpenProjectTextTool(mode, chapter),
            GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem(
                    "打开剧情编辑",
                    (_, _) => OpenStoryEditorFromUi(chapter))));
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
