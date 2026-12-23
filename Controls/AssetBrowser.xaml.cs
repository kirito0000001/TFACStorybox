using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 素材浏览器骨架：卡片网格 + 框选层。这里**只管壳**：
///   · 卡片集合由外面塞（<see cref="SetCards"/>）—— 因为每类素材的卡片内容与尺寸都不同
///     （背景图 16:9、音频扁平、立绘带缩略图），统一模板反而绕；
///   · 拖拽重排的接线（CanDragItems / DragItemsStarting / DragItemsCompleted）由外面挂到
///     <see cref="CardGrid"/> 上 —— 那套还要和"改索引 → 同步剧情"绑在一起，属于页面的事。
///
/// ⚠️ 卡片用 <c>CardGrid.Items</c> 直接放，**不绑 ItemsSource**：宿主会通过
/// <c>Items.Remove/Add</c> 增删卡片，绑定 ItemsSource 后会抛。
/// </summary>
public sealed partial class AssetBrowser : UserControl
{
    private List<object> _allCards = [];
    private Func<object, bool>? _cardFilter;

    public AssetBrowser()
    {
        InitializeComponent();

        // GridView 默认给每一项挂 ItemContainerTransitions，新卡片会从下方淡入；
        // 整片内容另有横滑入场动画（PlayLayerSlide / PlayPageEntrance），
        // 两项叠加会同时横移和上下移动。
        CardGrid.ItemContainerTransitions = null;
    }

    /// <summary>当前分类的全部卡片（未筛选），筛选只改 GridView.Items，不销毁卡片。</summary>
    public int TotalCardCount => _allCards.Count;

    /// <summary>全部素材卡数量，不包含新建/空状态等 Tag 为空的占位卡。</summary>
    public int AssetCardCount => _allCards
        .OfType<FrameworkElement>()
        .Count(card => card.Tag is not null);

    /// <summary>当前筛选后仍显示的素材卡数量，不包含占位卡。</summary>
    public int VisibleAssetCardCount => CardGrid.Items
        .OfType<FrameworkElement>()
        .Count(card => card.Tag is not null);

    /// <summary>拖拽重排的接线处（CanDragItems / DragItemsStarting / DragItemsCompleted 都挂它）。</summary>
    public GridView CardsHost => CardGrid;


    /// <summary>
    /// 换卡片集合。
    ///
    /// 默认**保留纵向滚动位置**：改备注 / 替换 / 删除 / 移动素材 / 从查看器返回都会重铺，
    /// 每次甩回顶部的话，图多的分类很难继续操作。
    /// 切到"分类层"这种新上下文时传 <paramref name="preserveScroll"/>: false。
    /// </summary>
    public void SetCards(IEnumerable<object> cards, bool preserveScroll = true)
    {
        _allCards = cards.ToList();
        ApplyCardFilter(preserveScroll);
    }

    /// <summary>
    /// 按新的卡宽/卡高重排现有卡片（不重建、不重新解码缩略图）。
    ///
    /// 背景图卡宽要按可用宽度算 5 列；首次填充时网格还没量出最终宽度，
    /// 先按旧宽度造出来的卡会在网格展开后多出一列。
    /// 布局稳定后只改尺寸，比整批重造卡轻，也不会把缩略图重新加载一遍。
    /// </summary>
    public void ResizeCards(double width, double height)
    {
        foreach (var card in _allCards.OfType<FrameworkElement>())
        {
            card.Width = width;
            card.Height = height;
        }
    }

    /// <summary>
    /// 设置卡片筛选器。筛选只增删 **CardGrid.Items** 里的现有卡片对象，
    /// 不重新造卡、不换 ItemsSource —— 输入时列表不会闪，缩略图也不会重新解码。
    /// 传 null = 清除筛选。
    /// </summary>
    public void SetCardFilter(Func<object, bool>? filter, bool preserveScroll = true)
    {
        _cardFilter = filter;
        ApplyCardFilter(preserveScroll);
    }

    private void ApplyCardFilter(bool preserveScroll)
    {
        var offset = preserveScroll ? GetVerticalScrollOffset() : 0;

        CardGrid.Items.Clear();
        foreach (var card in _allCards)
        {
            if (_cardFilter is null || _cardFilter(card))
            {
                CardGrid.Items.Add(card);
            }
        }

        if (offset > 0)
        {
            RestoreVerticalScrollOffset(offset);
        }
    }

    /// <summary>回到顶部（新进一个分类时用；从查看器/详情返回时不要调，要保留原位）。</summary>
    public void ResetScroll()
    {
        FindDescendant<ScrollViewer>(CardGrid)?.ChangeView(null, 0, null, true);
    }

    /// <summary>当前纵向滚动位置；切模块再回来时由窗口保存/恢复。</summary>
    public double VerticalScrollOffset => GetVerticalScrollOffset();

    /// <summary>卡片网格当前可滚动高度（排查“有卡片但一片空白”用）。</summary>
    public double ScrollableHeight => FindDescendant<ScrollViewer>(CardGrid)?.ScrollableHeight ?? 0;

    public double ViewportWidth => CardGrid.ActualWidth;

    public double ViewportHeight => CardGrid.ActualHeight;

    /// <summary>恢复纵向滚动位置；和 SetCards 内部一样等一帧布局后再落。</summary>
    public void RestoreScrollOffset(double offset)
    {
        if (offset > 0)
        {
            RestoreVerticalScrollOffset(offset);
        }
    }

    private double GetVerticalScrollOffset()
    {
        // 网格藏起来时（查看器/角色详情盖着）不取偏移：那时的位置没有意义，
        // 恢复也轮不到这一层负责（关闭查看器会 ScrollIntoView 到那张卡）。
        if (CardGrid.Visibility != Visibility.Visible || CardGrid.Items.Count == 0)
        {
            return 0;
        }

        return FindDescendant<ScrollViewer>(CardGrid)?.VerticalOffset ?? 0;
    }

    private void RestoreVerticalScrollOffset(double offset)
    {
        // 新卡片要等一次布局才量得出新高度；先排一帧再改，然后在下一拍再校一次
        // （和角色详情恢复滚动是同一个套路，单拍偶尔会被自动布局回正）。
        DispatcherQueue.TryEnqueue(() =>
        {
            var scrollViewer = FindDescendant<ScrollViewer>(CardGrid);
            if (scrollViewer is null)
            {
                return;
            }

            CardGrid.UpdateLayout();
            // 重铺/筛选后卡片变少时，旧偏移可能落在内容高度之外；不夹一下会只剩一片空白。
            scrollViewer.ChangeView(
                null,
                Math.Clamp(offset, 0, Math.Max(0, scrollViewer.ScrollableHeight)),
                null,
                true);
            DispatcherQueue.TryEnqueue(() =>
            {
                CardGrid.UpdateLayout();
                scrollViewer.ChangeView(
                    null,
                    Math.Clamp(offset, 0, Math.Max(0, scrollViewer.ScrollableHeight)),
                    null,
                    true);
            });
        });
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>
    /// 卡片网格的显隐。角色详情这类"子面板"要盖在卡片区上，
    /// 但**路径栏必须留着** —— 所以不能整个控件藏掉，只藏网格。
    /// </summary>
    public void SetCardsVisible(bool visible)
        => CardGrid.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------
    // 框选（源文件分区使用；素材页不调用这些方法）
    // ------------------------------------------------------------------

    /// <summary>开始画框选矩形。<paramref name="origin"/> 是相对 CardGrid 的坐标。</summary>
    public void BeginSelectionRect(Windows.Foundation.Point origin)
    {
        if (SelectionOverlay is null || SelectionRectangle is null)
        {
            return;
        }

        _selectionOrigin = origin;
        EnsureSelectionVisual();
        SelectionOverlay.Visibility = Visibility.Visible;
        SelectionRectangle.Visibility = Visibility.Visible;
        ApplySelectionRect(origin, origin);
    }

    /// <summary>拖动中：更新矩形。</summary>
    public void UpdateSelectionRect(Windows.Foundation.Point current)
    {
        if (SelectionRectangle is null || SelectionRectangle.Visibility != Visibility.Visible)
        {
            return;
        }

        ApplySelectionRect(_selectionOrigin, current);
    }

    /// <summary>结束框选，返回**被矩形覆盖到的卡片**（按当前 Items 顺序）。</summary>
    public IReadOnlyList<object> EndSelectionRect()
    {
        var hit = new List<object>();

        if (SelectionRectangle is null || SelectionRectangle.Visibility != Visibility.Visible)
        {
            HideSelectionRect();
            return hit;
        }

        var rect = new Windows.Foundation.Rect(
            Canvas.GetLeft(SelectionRectangle),
            Canvas.GetTop(SelectionRectangle),
            SelectionRectangle.Width,
            SelectionRectangle.Height);

        // 只是"点了一下空白"（没拖动）→ 当成清空选择，不返回任何卡片。
        if (rect.Width < 3 && rect.Height < 3)
        {
            HideSelectionRect();
            return hit;
        }

        foreach (var item in CardGrid.Items)
        {
            if (item is not FrameworkElement card)
            {
                continue;
            }

            if (TryGetCardBounds(card, out var bounds) && RectsIntersect(rect, bounds))
            {
                hit.Add(item);
            }
        }

        HideSelectionRect();
        return hit;
    }

    /// <summary>取消框选（Esc、指针被打断时）。</summary>
    public void CancelSelectionRect() => HideSelectionRect();

    private Windows.Foundation.Point _selectionOrigin;

    private void ApplySelectionRect(Windows.Foundation.Point origin, Windows.Foundation.Point current)
    {
        if (SelectionRectangle is null)
        {
            return;
        }

        var left = Math.Min(origin.X, current.X);
        var top = Math.Min(origin.Y, current.Y);
        var width = Math.Abs(current.X - origin.X);
        var height = Math.Abs(current.Y - origin.Y);

        Canvas.SetLeft(SelectionRectangle, left);
        Canvas.SetTop(SelectionRectangle, top);
        SelectionRectangle.Width = width;
        SelectionRectangle.Height = height;
    }

    /// <summary>
    /// 给框选矩形上色（只做一次）。
    ///
    /// 【为什么要这一步】XAML 里只写了 BorderThickness，没给 BorderBrush / Background ——
    /// 画笔是 null 时整个矩形完全透明，拖框时什么都看不见
    /// 颜色和移动强调色保持一致。
    /// </summary>
    private void EnsureSelectionVisual()
    {
        if (SelectionRectangle is null || SelectionRectangle.BorderBrush is not null)
        {
            return;
        }

        var accent = Windows.UI.Color.FromArgb(0xFF, 0x4F, 0xB3, 0xD9);
        SelectionRectangle.BorderBrush = new SolidColorBrush(accent);
        // 很淡的一层填充，能看出范围又不挡住底下的卡片。
        SelectionRectangle.Background = new SolidColorBrush(
            Windows.UI.Color.FromArgb(0x28, 0x4F, 0xB3, 0xD9));
    }

    private void HideSelectionRect()
    {
        if (SelectionRectangle is not null)
        {
            SelectionRectangle.Visibility = Visibility.Collapsed;
            SelectionRectangle.Width = 0;
            SelectionRectangle.Height = 0;
        }

        if (SelectionOverlay is not null)
        {
            SelectionOverlay.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>一张卡在 CardGrid 坐标系里的位置和大小。</summary>
    private bool TryGetCardBounds(FrameworkElement card, out Windows.Foundation.Rect bounds)
    {
        bounds = default;
        try
        {
            var origin = card.TransformToVisual(CardGrid)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            bounds = new Windows.Foundation.Rect(origin.X, origin.Y, card.ActualWidth, card.ActualHeight);
            return card.ActualWidth > 0 && card.ActualHeight > 0;
        }
        catch (Exception)
        {
            // 卡片还没进可视化树（刚加进来、还没布局）：这一张跳过就行，
            // 不能因为一张卡把整次框选搞崩。
            return false;
        }
    }

    private static bool RectsIntersect(Windows.Foundation.Rect a, Windows.Foundation.Rect b)
    {
        return a.X < b.X + b.Width &&
               a.X + a.Width > b.X &&
               a.Y < b.Y + b.Height &&
               a.Y + a.Height > b.Y;
    }

    /// <summary>
    /// 给定一个坐标，判断它落在**卡片外面**（空白处）还是某张卡上。
    /// 框选只从空白处起手 —— 在卡片上按下应该是"点这张卡"，不是拉框。
    /// </summary>
    public bool IsPointOnCard(Windows.Foundation.Point pointInCardGrid)
    {
        foreach (var item in CardGrid.Items)
        {
            if (item is not FrameworkElement card)
            {
                continue;
            }

            if (TryGetCardBounds(card, out var bounds) && bounds.Contains(pointInCardGrid))
            {
                return true;
            }
        }

        return false;
    }

}
