using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
// FlyoutBase 在 Primitives 里（ContextFlyout 的声明类型）—— 只写 Controls 会 CS0246。
using Microsoft.UI.Xaml.Controls.Primitives;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 「移动素材」：右键菜单点一下进入**移动模式**，之后像拖动那样用鼠标选落点 ——
/// 鼠标压在哪张卡上哪张高亮，左键点它，素材就放到**那张的后面**，然后自动退出。
///
/// 【为什么不做真拖拽】用户 2026-10-17 定的：拖拽那条路（自写落位、边界判定、
/// 往后拖的下标前移）逻辑风险高、还容易误触；而"移动素材"要的只是**拖动那种方便**，
/// 不需要拖动本身 —— 判定变成"点一下"，落点规则只剩一条。
///
/// 【落点规则（用户口径）】点的那张 = 目标，插到它**后面**；点被移动的那张自己 = 取消。
/// 【链子复用】落地走 ApplyBackgroundImageOrderAsync：
/// 位置映射 → 记证据日志 → 重命名 → 同步所有章节 BGindex（一行没改）。
/// </summary>
public sealed partial class MainWindow
{
    // 移动中的那个"身份对象"：文件类分类放路径字符串，滤镜放 CharacterFilterEntry ——
    // 所以类型是 object（名字保留 _movingBackgroundImagePath，少动引用点）。
    private object? _movingBackgroundImagePath;
    private FrameworkElement? _moveTargetCard;
    private FrameworkElement? _moveSourceCard;

    /// <summary>
    /// 移动模式期间被临时摘掉的卡片右键菜单（卡片 → 原菜单）。
    ///
    /// 为什么要摘：卡片自己的 ContextFlyout 由框架在右键时弹出，光在 ContextRequested 里
    /// 把 Handled 置 true **不一定**拦得住（用户 2026-11-24 反馈"右键取消没生效"）。
    /// 进入移动模式时先把菜单摘掉，右键就只剩"取消"这一个语义；退出时再挂回去。
    /// </summary>
    private readonly Dictionary<FrameworkElement, FlyoutBase> _moveSuppressedFlyouts = [];

    /// <summary>移动模式里显示用的名字：路径取文件名，其它身份对象（如滤镜条目）用 ToString。</summary>
    private static string DescribeMoveItem(object item)
    {
        return item is string path ? Path.GetFileNameWithoutExtension(path) : item.ToString() ?? "素材";
    }

    /// <summary>
    /// 移动素材的**两个可替换零件**：取当前分类的条目列表、把新顺序落地。
    /// 条目是**不透明身份对象** —— 文件类分类放路径字符串（string），
    /// 角色滤镜放 <c>CharacterFilterEntry</c>（卡片 Tag 就是它），比较一律用 Equals。
    /// 默认（null）= 背景图那一套；各分类在填充方法里 ConfigureMoveAsset 一次即可 ——
    /// 交互（进入模式 / 悬停高亮 / 左键落位 / 右键取消）完全通用，不必按分类再写一遍。
    /// </summary>
    private Func<List<object>>? _moveItemProvider;
    private Func<List<object>, Task>? _moveOrderApplier;

    private void ConfigureMoveAsset(Func<List<object>> itemProvider, Func<List<object>, Task> orderApplier)
    {
        _moveItemProvider = itemProvider;
        _moveOrderApplier = orderApplier;
    }

    private bool IsMovingBackgroundImage => _movingBackgroundImagePath is not null;

    /// <summary>进入移动模式（右键菜单「移动素材」）。</summary>
    private void BeginMoveBackgroundImage(object item, FrameworkElement? sourceCard = null)
    {
        // 默认素材（黑白透明背景 / 两个"无声音"）固定在列表最前面，位置就是剧情里的号 —— 不许移动。
        if (item is string protectedPath && DefaultAssetService.IsProtectedDefault(protectedPath))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "默认素材不能移动",
                $"{Path.GetFileName(protectedPath)} 是随程序走的默认素材，固定在列表最前面；挪动它会让全章引用的号跟着错。");
            return;
        }

        _movingBackgroundImagePath = item;
        _moveSourceCard = sourceCard;
        ClearMoveTargetHighlight();
        // 移动模式里右键只有一个意思：取消。把卡片的右键菜单先摘掉，免得又弹出来。
        SuppressCardFlyoutsForMove();

        // 被移动的那张**自己也变样**：不然"点了移动素材没反应"（用户 2026-10-17 的反馈）——
        // 原来只有状态条一行字，太弱。
        if (sourceCard is Control source)
        {
            source.BorderThickness = new Thickness(3);
            source.Opacity = 0.55;
        }

        var name = DescribeMoveItem(item);
        // ⚠️ 写的是**详情页**的状态条（AssetLibraryDetailStatusText，Grid.Row=2，看得见）。
        // 之前写成 AssetLibraryStatusText —— 那是**外层素材库列表页**的（导入流程在用），
        // 此刻是隐藏的，于是"点了移动素材一点反应都没有"（用户 2026-10-17）。
        AssetLibraryDetailStatusText.Text =
            $"移动素材：鼠标压到目标卡片上、左键点它，素材会放到它后面；右键取消。（{name}）";
        // 日志也留一行：状态条不一定被看到，日志是这套工具里最稳的反馈通道。
        AppendLog(LogKind.User, $"移动素材：已选中 {name}，点目标卡片把它放到后面（右键取消）。");
    }

    /// <summary>鼠标压在卡片上：移动模式下高亮它（用户要的"像拖动那样"）。</summary>
    private void Card_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!IsMovingBackgroundImage || sender is not FrameworkElement card)
        {
            return;
        }

        if (ReferenceEquals(card, _moveTargetCard))
        {
            return;
        }

        ClearMoveTargetHighlight();
        _moveTargetCard = card;
        if (card is Control control)
        {
            // 和拖动那版同一个手法：只加粗描边，不换底色（免得和主题悬停色打架）。
            // 3px 而不是 2px：1px→2px 在深色主题下几乎看不出来（用户反馈"没反应"）。
            control.BorderThickness = new Thickness(3);
        }
    }

    /// <summary>
    /// 左键点某张卡：移动模式下 = 把素材放到它后面（返回 true，调用方别再打开看图页）；
    /// 不在移动模式返回 false，调用方照旧。
    /// </summary>
    private async Task<bool> TryCompleteMoveBackgroundImageAsync(object targetItem)
    {
        if (_movingBackgroundImagePath is null || _currentAssetLibrary is null)
        {
            return false;
        }

        var movingItem = _movingBackgroundImagePath;
        // 条目列表与落地动作都走"可替换零件"：默认是背景图，各分类配置过就用自己的。
        var items = _moveItemProvider?.Invoke()
            ?? ImageSetService.GetFilePaths(GetBackgroundFolderPath(_currentAssetLibrary)).Cast<object>().ToList();
        ClearMoveTargetHighlight();
        RestoreMoveSourceCard();
        _movingBackgroundImagePath = null;
        RestoreCardFlyoutsAfterMove();

        if (Equals(movingItem, targetItem))
        {
            AssetLibraryDetailStatusText.Text = "移动素材：已取消（点的是它自己）。";
            return true;
        }

        var movingIndex = items.FindIndex(item => Equals(item, movingItem));
        var targetIndex = items.FindIndex(item => Equals(item, targetItem));
        if (movingIndex < 0 || targetIndex < 0)
        {
            AssetLibraryDetailStatusText.Text = "移动素材：找不到那张素材，已取消。";
            return true;
        }

        // 先摘掉自己：目标在原位置之后时，摘掉会让目标下标前移一格。
        items.RemoveAt(movingIndex);
        if (targetIndex > movingIndex)
        {
            targetIndex--;
        }

        // 默认素材（黑白透明背景 / 两个"无声音"）固定在列表最前面 —— 不许把东西插到它们前面。
        var minimumInsertIndex = DefaultAssetService.GetLeadingDefaultCount(items);
        items.Insert(Math.Clamp(targetIndex + 1, minimumInsertIndex, items.Count), movingItem);
        AssetLibraryDetailStatusText.Text =
            $"移动素材：已把 {DescribeMoveItem(movingItem)} 放到 {DescribeMoveItem(targetItem)} 后面。";
        await (_moveOrderApplier?.Invoke(items)
            ?? ApplyBackgroundImageOrderAsync(items.Cast<string>().ToList()));
        return true;
    }

    /// <summary>
    /// 移动模式下**右键 = 取消**。现在有两道：
    /// · 进入移动模式时先把卡片右键菜单摘掉（见 <see cref="SuppressCardFlyoutsForMove"/>），
    ///   所以右键会走 <see cref="Card_RightTapped"/>；
    /// · 万一菜单没摘干净，ContextRequested 这一道也会把 Handled 置 true 拦下来。
    /// </summary>
    private void Card_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (!IsMovingBackgroundImage)
        {
            return;
        }

        args.Handled = true;
        CancelMoveBackgroundImage();
    }

    /// <summary>
    /// 移动模式下右键 = 取消。ContextRequested 之外再挂一道 RightTapped：
    /// 菜单摘掉后右键走的是 RightTapped，这一道保证"按了右键一定退出移动模式"。
    /// </summary>
    private void Card_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (!IsMovingBackgroundImage)
        {
            return;
        }

        e.Handled = true;
        CancelMoveBackgroundImage();
    }

    /// <summary>取消移动模式（右键，或点到自己那张）。</summary>
    private void CancelMoveBackgroundImage()
    {
        // 幂等：切分类/开关查看器时会被顺手调一次，没在移动时什么都不做（不刷日志）。
        if (!IsMovingBackgroundImage)
        {
            return;
        }

        ClearMoveTargetHighlight();
        RestoreMoveSourceCard();
        _movingBackgroundImagePath = null;
        RestoreCardFlyoutsAfterMove();
        AssetLibraryDetailStatusText.Text = "移动素材：已取消。";
        AppendLog(LogKind.User, "移动素材：已取消。");
    }

    /// <summary>
    /// 网格级兜底：移动模式下在卡片之间的空白处右键也算取消
    /// （卡片级 RightTapped 只覆盖卡片本身）。
    /// </summary>
    private void AssetBrowserCardsHost_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (!IsMovingBackgroundImage)
        {
            return;
        }

        e.Handled = true;
        CancelMoveBackgroundImage();
    }

    /// <summary>进入移动模式：把当前所有卡片的右键菜单摘掉，右键就只剩"取消"。</summary>
    private void SuppressCardFlyoutsForMove()
    {
        RestoreCardFlyoutsAfterMove();
        if (AssetBrowserHost is null)
        {
            return;
        }

        foreach (var item in AssetBrowserHost.CardsHost.Items)
        {
            if (item is FrameworkElement element && element.ContextFlyout is { } flyout)
            {
                _moveSuppressedFlyouts[element] = flyout;
                element.ContextFlyout = null;
            }
        }
    }

    private void RestoreCardFlyoutsAfterMove()
    {
        foreach (var pair in _moveSuppressedFlyouts)
        {
            pair.Key.ContextFlyout = pair.Value;
        }

        _moveSuppressedFlyouts.Clear();

        if (IsMovingBackgroundImage ||
            AssetBrowserHost is null ||
            _currentAssetCategoryKey is not ("backgrounds" or "props"))
        {
            return;
        }

        // 移动期间才被虚拟化出来的单张卡没有建过菜单，这里补上已加载的卡片。
        foreach (var item in AssetBrowserHost.CardsHost.Items)
        {
            if (item is Button { ContextFlyout: null, XamlRoot: not null } card &&
                GetSingleImageSetCardPath(card) is { } path)
            {
                card.ContextFlyout = CreateImageSetCardMenu(card, path);
            }
        }
    }

    /// <summary>把"被移动的那张"恢复成普通样子（落位成功或取消时都要调）。</summary>
    private void RestoreMoveSourceCard()
    {
        if (_moveSourceCard is Control source)
        {
            source.BorderThickness = new Thickness(1);
            source.Opacity = 1;
        }

        _moveSourceCard = null;
    }

    private void ClearMoveTargetHighlight()
    {
        if (_moveTargetCard is Control control)
        {
            control.BorderThickness = new Thickness(1);
        }

        _moveTargetCard = null;
    }
}
