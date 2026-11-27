using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 素材浏览器骨架（照隔壁零境工具箱的 Controls/AssetLibraryBrowser）：
/// 路径栏 + 卡片网格。这里**只管壳**：
///   · 卡片集合由外面塞（<see cref="SetCards"/>）—— 因为每类素材的卡片内容与尺寸都不同
///     （背景图 16:9、音频扁平、立绘带缩略图），统一模板反而绕；
///   · 拖拽重排的接线（CanDragItems / DragItemsStarting / DragItemsCompleted）由外面挂到
///     <see cref="CardGrid"/> 上 —— 那套还要和"改索引 → 同步剧情"绑在一起，属于页面的事。
///
/// ⚠️ 卡片用 <c>CardGrid.Items</c> 直接放，**不绑 ItemsSource**：外面的拖拽代码会
/// <c>Items.Remove/Add</c> 来挪卡片（MoveGridViewItemToEnd），绑了 ItemsSource 就会抛。
/// </summary>
public sealed partial class AssetBrowser : UserControl
{
    private List<object> _allCards = [];
    private Func<object, bool>? _cardFilter;

    public AssetBrowser()
    {
        InitializeComponent();

    }

    /// <summary>当前分类的全部卡片（未筛选），筛选只改 GridView.Items，不销毁卡片。</summary>
    public int TotalCardCount => _allCards.Count;

    /// <summary>当前筛选后仍显示的卡片数。</summary>
    public int VisibleCardCount => CardGrid.Items.Count;

    /// <summary>
    /// 详情宿主：路径栏下方那一片，和卡片区重叠。
    /// 页面把"角色详情"这类子面板塞进来，就不用自己算"路径栏多高"。
    /// </summary>
    // 名字不能叫 DetailHost：x:Name="DetailHost" 生成的字段已经占用了这个名字。
    public Grid DetailHostPanel => DetailHost;

    /// <summary>拖拽重排的接线处（CanDragItems / DragItemsStarting / DragItemsCompleted 都挂它）。</summary>
    public GridView CardsHost => CardGrid;


    /// <summary>
    /// 换卡片集合。
    ///
    /// 默认**保留纵向滚动位置**：改备注 / 替换 / 删除 / 移动素材 / 从查看器返回都会重铺，
    /// 每次甩回顶部的话，图多的分类根本没法用（用户 2026-11-24）。
    /// 切到"分类层"这种新上下文时传 <paramref name="preserveScroll"/>: false。
    /// </summary>
    public void SetCards(IEnumerable<object> cards, bool preserveScroll = true)
    {
        _allCards = cards.ToList();
        ApplyCardFilter(preserveScroll);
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

    public void ClearCardFilter(bool preserveScroll = true)
    {
        SetCardFilter(null, preserveScroll);
    }

    private void ApplyCardFilter(bool preserveScroll)
    {
        var offset = preserveScroll ? GetVerticalScrollOffset() : 0;
        var selected = CardGrid.SelectedItem;

        CardGrid.Items.Clear();
        foreach (var card in _allCards)
        {
            if (_cardFilter is null || _cardFilter(card))
            {
                CardGrid.Items.Add(card);
            }
        }

        if (selected is not null && CardGrid.Items.Contains(selected))
        {
            CardGrid.SelectedItem = selected;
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
    {
        if (CardGrid is not null)
        {
            CardGrid.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

}
