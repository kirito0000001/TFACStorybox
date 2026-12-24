using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 多选 ----------------
    // 未选中时单击只做原动作；从空白处拖框进入多选；有选中后单击卡片切换选中；
    // 点空白不取消，Esc 取消；选中态只改右上角角标，不改变卡片结构。

    private void EnsureMarqueeHandlers()
    {
        if (_marqueeHandlersAttached || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        // Button 内部会处理 PointerPressed，冒到 GridView 时已经是 handled 状态，
        // 不加 handledEventsToo 就收不到。
        cardsHost.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(CardsHost_PointerPressed),
            handledEventsToo: true);
        cardsHost.PointerMoved += CardsHost_PointerMoved;
        cardsHost.PointerReleased += CardsHost_PointerReleased;
        cardsHost.PointerCaptureLost += CardsHost_PointerCaptureLost;
        _marqueeHandlersAttached = true;
    }

    private void CardsHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // 移动模式下不进入框选。
        if (_moveSession is not null || IsInsideArchive(_relativePath) || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        var point = e.GetCurrentPoint(cardsHost);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 点在卡片上按卡片点击处理。
        if (BrowserHost.IsPointOnCard(point.Position))
        {
            return;
        }

        _isMarqueeSelecting = true;
        BrowserHost.BeginSelectionRect(point.Position);
        cardsHost.CapturePointer(e.Pointer);
    }

    private void CardsHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        BrowserHost.UpdateSelectionRect(e.GetCurrentPoint(cardsHost).Position);
    }

    private void CardsHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        _isMarqueeSelecting = false;
        cardsHost.ReleasePointerCapture(e.Pointer);

        var hit = BrowserHost.EndSelectionRect();
        // 点空白不取消选中。
        if (hit.Count == 0)
        {
            return;
        }

        // 框选结果替换当前选中。
        _selection.Clear();

        foreach (var item in hit)
        {
            if (item is not FrameworkElement { Tag: string path })
            {
                continue;
            }

            if (IsLockedPath(path) || IsInsideArchive(GetRelativePath(path)))
            {
                continue;
            }

            _selection.Add(path);
        }

        LogUserAction($"[多选] 框选：选中 {_selection.Count} 项");
        Fill();
    }

    private void CardsHost_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting)
        {
            return;
        }

        _isMarqueeSelecting = false;
        BrowserHost.CancelSelectionRect();
    }

    /// <summary>
    /// 点卡片时先问一句：这一下是"多选"还是"打开"？
    /// 返回 true = 被多选吃掉了，调用方不要再打开。
    /// </summary>
    private bool TryHandleSelectionClick(string path)
    {
        // 移动模式下单击不是"选"也不是"进"，什么都不做（跟着的点击行为由各卡片自己判）。
        if (_moveSession is not null)
        {
            return false;
        }

        if (_selection.Count == 0)
        {
            return false;
        }

        // 只读归档和固定骨架不参与多选。
        if (IsLockedPath(path) || IsInsideArchive(GetRelativePath(path)))
        {
            return false;
        }

        if (!_selection.Remove(path))
        {
            _selection.Add(path);
        }

        LogUserAction($"[多选] 单击切换：当前选中 {_selection.Count} 项");
        Fill();
        return true;
    }

    /// <summary>只更新选中角标，并按选中数量更新常驻提示。</summary>
    private void ApplySelectionVisual()
    {
        foreach (var (path, badge) in _badges)
        {
            var selected = _selection.Contains(path);

            if (selected)
            {
                badge.Block.Text = SelectedBadgeText;
                badge.Block.Visibility = Visibility.Visible;
                badge.Block.Foreground = new SolidColorBrush(MoveAccent);
                if (badge.Icon is not null)
                {
                    badge.Icon.Visibility = Visibility.Collapsed;
                }

                continue;
            }

            badge.Block.Text = badge.NormalText;
            badge.Block.Visibility = string.IsNullOrEmpty(badge.NormalText)
                ? Visibility.Collapsed
                : Visibility.Visible;
            badge.Block.Foreground = new SolidColorBrush(badge.NormalColor);
            if (badge.Icon is not null)
            {
                badge.Icon.Visibility = Visibility.Visible;
            }
        }

        UpdateSelectionTip();
    }

    /// <summary>Esc：先退移动模式，再关预览，最后取消多选；都没有就不吃这一下（留给外层）。</summary>
    private bool HandleEscape()
    {
        if (_moveSession is not null)
        {
            LogUserAction($"[移动] 取消：{_moveSession.DisplayName}");
            EndMove();
            return true;
        }

        if (ClosePreviewByUser())
        {
            return true;
        }

        if (_selection.Count == 0)
        {
            return false;
        }

        _selection.Clear();
        LogUserAction("[多选] Esc 清空选中");
        Fill();
        return true;
    }

    private void RegisterEscapeAccelerator()
    {
        var escape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => args.Handled = HandleEscape();
        KeyboardAccelerators.Add(escape);
    }

    /// <summary>多选动作卡（删除/移动），与「新建文件夹」入口卡相同形状。</summary>
    private Button CreateSelectionActionCard(
        string title,
        string subtitle,
        string glyph,
        Windows.UI.Color accent,
        Func<Task> action)
    {
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                CardShell.CreateTitle(title, accent, 14),
                CardShell.CreateSubtitle(subtitle)
            }
        });

        content.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Opacity = 0.75,
            Foreground = new SolidColorBrush(accent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard($"__source_action_{title}__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        card.Click += async (_, _) =>
        {
            // 先让出当前点击事件，再执行会重铺卡片进而移除本卡的动作。
            await Task.Yield();
            await action();
        };

        ToolTipService.SetToolTip(card, subtitle);
        return card;
    }

    /// <summary>按选中数量显示或关闭多选常驻提示。</summary>
    private void UpdateSelectionTip()
    {
        if (_selection.Count == 0)
        {
            TipToast.DismissHandle(_selectionTipHandle);
            _selectionTipHandle = null;
            return;
        }

        var title = $"已选中 {_selection.Count} 项";
        const string message = "单击卡片加选 / 再点一次取消；Esc 退出多选";

        if (_selectionTipHandle is { IsValid: true })
        {
            TipToast.UpdateHandle(_selectionTipHandle, title, message);
            return;
        }

        _selectionTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            title,
            message,
            owner: this);
    }

    private async Task DeleteSelectedAsync()
    {
        var targets = _selection.ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var preview = string.Join(
            "\n",
            targets.Take(5).Select(path => "· " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))));
        if (targets.Count > 5)
        {
            preview += $"\n……还有 {targets.Count - 5} 项";
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            $"删除选中的 {targets.Count} 项",
            $"确定删除这些吗？\n\n{preview}\n\n会移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        LogUserAction($"[删除] 批量删除：{targets.Count} 项");

        var deleted = 0;
        var failures = new List<string>();

        foreach (var path in targets)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    RecycleBinUtility.DeleteDirectory(path);
                }
                else if (File.Exists(path))
                {
                    RecycleBinUtility.DeleteFile(path);
                }
                else
                {
                    continue;
                }

                deleted++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(path)}（{error.Message}）");
            }
        }

        _selection.Clear();
        InvalidateFolderSummaries();
        Fill();
        LogUserAction($"[删除] 批量删除完成：{deleted} 项");

        if (deleted > 0)
        {
            TipToast.Show(TipToastSeverity.Success, "已删除", $"{deleted} 项", owner: this);
        }

        if (failures.Count > 0)
        {
            ToolboxLog.Warn($"[删除] {failures.Count} 项没删掉 —— {string.Join("；", failures)}");
            TipToast.Show(
                TipToastSeverity.Warning,
                $"{failures.Count} 项没删掉",
                string.Join("；", failures.Take(3)),
                owner: this);
        }
    }
}
