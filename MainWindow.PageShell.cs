using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 主窗口所有互斥的「整页」宿主。**任何时刻只允许一个可见**。
    ///
    /// 【为什么只能有这一份清单】可见性以前是每个 <c>Show*Page</c> 各抄一份 Collapsed 列表，
    /// 全项目十二处。抄的人各写各的，漏了也没人看得出来 —— 函数详情、视频详情就长期漏在
    /// 列表外面，只是因为父级 <c>AssetLibraryDetailPage</c> 一般会被一起收起才没露馅。
    /// 一旦这个壳被别的分区借走（源文件分区、章节卡页都借它），漏掉的那层就和别人叠在一起
    /// （2026-12-05 用户报的重叠）。
    ///
    /// 【新增页面怎么做】只往这里加一项，所有切换点自动跟着收干净，不要再往各处抄列表。
    /// </summary>
    private FrameworkElement[] GetShellPages() =>
    [
        WorkbenchPage,
        ProjectDetailPage,
        // 「导出项目」整页（2026-12-08）：详情页点进来，树 + 右侧详情 + 加密/导出。
        ProjectPackagePage,
        // 「协作」整页（2026-12-09）：本机仓库状态、提交、推送与合并请求。
        CollaborationPage,
        StoryEditorPage,
        // 「文本」分区（用户 2026-12-08）：表格形态的章节文本工作台。
        TextTableHost,
        // 「工具箱」（2026-12-12）：目前是音频规整页。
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
    /// 【为什么导航项是必填参数】可见性和左栏选中是同一件事的两半 ——
    /// 从引用 / TODO / 语音跳进剧情编辑器时，页面切过去了、左栏还停在素材库，
    /// 就是有人只写了一半（2026-12-12 用户报的）。必填参数让"忘了同步"根本编译不过；
    /// 共享壳（素材详情页）和文本工具页的分区由调用方决定，猜不出来，本来也只能由调用方给。
    /// </summary>
    private void ShowShellPage(FrameworkElement page, NavigationViewItem navItem)
    {
        foreach (var host in GetShellPages())
        {
            host.Visibility = ReferenceEquals(host, page)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        SelectShellNavigationItem(navItem);
    }

    /// <summary>
    /// 进入「素材详情页」这个共享壳 —— 素材库、源文件分区、章节卡页用的是同一个壳。
    ///
    /// 【壳里除了浏览器还摞着什么】六个素材详情层：
    /// BGM、视频、函数、角色、图片查看、立绘规整。它们归素材分区自己的层栈
    /// （<c>_assetLayerStack</c>）管，**不属于壳**。所以每次进壳都先把它们全部收起，
    /// 之后要不要亮起来由调用方决定：
    /// 素材分区由层栈回放决定（<see cref="ReplayAssetLayerAsync"/>），
    /// 源文件分区和章节卡页则一直不亮。
    ///
    /// 【不这么做会怎样】以前只有素材库自己那条路收详情层，源文件页和章节卡页各抄了一份，
    /// 两次都只收了 BGM / 角色 / 图片查看，把视频和函数漏了 ——
    /// "函数详情开着 → 切到源文件 / 章节卡页"就成了两个页面叠在一起
    /// （2026-12-05 用户报的重叠）。
    ///
    /// <paramref name="navItem"/> 是"这个壳现在算哪个分区"：素材库、源文件、剧情/语音/本地化的章节卡页。
    /// </summary>
    private void EnterAssetDetailShell(NavigationViewItem navItem)
    {
        ShowShellPage(AssetLibraryDetailPage, navItem);
        CollapseAssetDetailLayers();

        // 借壳的三家（素材库 / 源文件 / 章节卡）根层不同，按钮状态和功能区必须跟着当前分区走。
        // 以前章节卡页不刷新这两项，从素材分类切过去时筛选按钮还留着、← 也还能按。
        UpdateAssetLibraryPathBarNavigation();
        UpdateAssetLibraryImportAvailability();
        UpdateAssetLibraryFilterAvailability();
    }
}
