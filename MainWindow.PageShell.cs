using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 整页切换代次：每次 <see cref="ShowShellPage"/> 自己 +1。
    /// 打开文本分区前要等剧情保存队列落盘；等的时候用户可能已经切到别的页，
    /// 回来时对不上这个代次就说明这次打开的意图过期了，不能再把页面抢回文本分区。
    /// </summary>
    private int _shellPageGeneration;

    /// <summary>
    /// 主窗口所有互斥的「整页」宿主。**任何时刻只允许一个可见**。
    ///
    /// 新增整页只需加入这份清单，所有页面切换入口都会自动收起其他宿主。
    /// </summary>
    private FrameworkElement[] GetShellPages() =>
    [
        WorkbenchPage,
        ProjectDetailPage,
        // 章节详情：章节卡右键进入；剧情 / 语音 / 本地化共用同一套壳，右栏按模式切换。
        ChapterDetailPage,
        // 导出项目：章节树、导出详情与加密/导出操作。
        ProjectPackagePage,
        // 协作：本机仓库状态、提交、推送与合并请求。
        CollaborationPage,
        StoryEditorPage,
        // 文本：表格形态的章节文本工作台。
        TextTableHost,
        // 配音台本：由语音章节详情进入的项目级台本页。
        VoiceScriptHost,
        // 工具箱：音频规整页。
        AudioNormalizePage,
        AssetLibraryPage,
        AssetLibraryDetailPage,
        CreateAssetLibraryPage,
        ProjectTextToolPage,
        SyncPanel,
        SettingsPage
    ];

    /// <summary>
    /// 切到某一整页：只亮它，其余全收，并把左栏选中项同步到<b>这一页所属的分区</b>。
    ///
    /// 导航项必填：共享壳和文本工具页的分区由调用方决定，同时保证页面可见性与左栏选中一致。
    /// </summary>
    private void ShowShellPage(FrameworkElement page, NavigationViewItem navItem)
    {
        // 离开语音页前记下筛选与滚动位置；返回同一章时由打开语音页的路径恢复。
        if (!ReferenceEquals(page, ProjectTextToolPage))
        {
            RememberProjectTextVoiceViewState();
        }

        // 离开文本分区：提交还在进行中的行内编辑，停掉没跑完的铺表批次。
        // 页面只是被隐藏，不提交就会丢正在输入的文字；不停批次就会继续替看不见的表格造行。
        if (TextTableHost is not null &&
            !ReferenceEquals(page, TextTableHost) &&
            TextTableHost.Visibility == Visibility.Visible)
        {
            TextTableHost.CloseTransientState();
        }

        // 离开台本页：把正在编辑的一句先提交并落盘。页面自己有失败提示，不在这里抛。
        if (VoiceScriptHost is not null &&
            !ReferenceEquals(page, VoiceScriptHost) &&
            VoiceScriptHost.Visibility == Visibility.Visible)
        {
            VoiceScriptHost.FlushPendingChanges();
            VoiceScriptHost.StopAudioPreview();
        }

        _shellPageGeneration++;

        if (!ReferenceEquals(page, AssetLibraryDetailPage))
        {
            _assetLibraryNavigationVersion++;
            InvalidateBackgroundUsageCache();
        }

        foreach (var host in GetShellPages())
        {
            host.Visibility = ReferenceEquals(host, page)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (!ReferenceEquals(page, AssetLibraryDetailPage))
        {
            LeaveSourceFilesPartition();
        }

        SelectShellNavigationItem(navItem);
    }

    /// <summary>
    /// 进入「素材详情页」这个共享壳 —— 素材库、源文件分区、章节卡页用的是同一个壳。
    ///
    /// BGM、视频、函数、角色、图片查看、立绘规整这六层归素材分区的层栈
    /// （<c>_assetLayerStack</c>）管理，每次进壳统一收起；素材分区随后由层栈回放决定是否显示，
    /// 源文件分区和章节卡页保持隐藏。路径栏按钮与功能区也在这里按当前分区刷新。
    ///
    /// <paramref name="navItem"/> 是"这个壳现在算哪个分区"：素材库、源文件、剧情/语音/本地化的章节卡页。
    /// </summary>
    private void EnterAssetDetailShell(NavigationViewItem navItem)
    {
        _assetLibraryNavigationVersion++;
        ShowShellPage(AssetLibraryDetailPage, navItem);
        CollapseAssetDetailLayers();

        // 三个借壳分区的根层结构不同，导航按钮与功能区按当前分区统一刷新。
        UpdateAssetLibraryPathBarNavigation();
        UpdateAssetLibraryImportAvailability();
        UpdateAssetLibraryFilterAvailability();
    }
}
