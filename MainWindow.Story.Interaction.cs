using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private void StoryInspectorTabButton_Click(object sender, RoutedEventArgs e)
        {
            var showState = ReferenceEquals(sender, StoryInspectorStateTabButton);
            StoryInspectorStateTabButton.IsChecked = showState;
            StoryInspectorToolsTabButton.IsChecked = !showState;
            StorySidePanelContent.Visibility = showState ? Visibility.Visible : Visibility.Collapsed;
            StoryInspectorToolsScrollViewer.Visibility = showState ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StorySlotVisibilityCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateStoryCharacterSlotLayout();
            _storyCharacterPreviewKeys.Clear();
            _ = RefreshStoryPreviewAsync();
        }

        private void StoryCharacterDisplayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _storyCharacterPreviewKeys.Clear();
            _ = RefreshStoryPreviewAsync();
        }

        /// <summary>
        /// 让焦点回到剧情编辑器页面 —— 整套快捷键的 KeyDown 挂在页面上，
        /// 焦点不在页面上时（弹窗关闭、Shift+Tab、切出去再切回来…）按什么都没反应。
        ///
        /// 已经在页面上就什么都不做：PointerMoved 触发很频繁，
        /// 别在鼠标滑动时反复调 Focus()。
        /// </summary>
        private void EnsureStoryEditorFocus()
        {
            var focused = FocusManager.GetFocusedElement(StoryEditorPage.XamlRoot);
            // ⚠️ 只有焦点**在页面之外**时才抢。以前判的是"焦点不是页面本身"，
            // 于是鼠标每在页面里的按钮上动一下，就把焦点从按钮抢到页面上 ——
            // 表现为"点右栏的按钮有时候没反应"（第一下点在抢焦点的那一拍上），
            // 鼠标移开再回来又正常（用户 2026-11-24 的猜测是对的）。
            if (focused is DependencyObject focusedElement && IsElementInsideStoryEditor(focusedElement))
            {
                return;
            }

            StoryEditorPage.Focus(FocusState.Programmatic);
        }

        /// <summary>这个元素是不是在剧情编辑器页面里（含页面本身）。</summary>
        private bool IsElementInsideStoryEditor(DependencyObject element)
        {
            for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, StoryEditorPage))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 鼠标移到某个立绘位上（含说话人那个，它的 Tag 是 0）。
        ///
        /// ⚠️ 挂的是 <c>PointerMoved</c>，**不是** <c>Pointer&#69;ntered</c>。
        /// Pointer&#69;ntered 在"控件因为重新布局跑到光标下面"时**也会触发** ——
        /// 快速点上一句/下一句时界面整体刷新、鼠标其实没动，它却接连触发，
        /// 每次都去做 Focus(Programmatic) 抢焦点，焦点落到说话人输入框上，
        /// 那个下拉就自己弹出来了。这就是「切快了就自动聚焦」那个 bug。
        ///
        /// PointerMoved 只在鼠标**真的动了**才触发，切句时鼠标没动就不会触发；
        /// 而快捷键照样能用 —— 鼠标移到立绘上时这里才设 hover 并聚焦。
        ///
        /// 【2026-10-16 修】焦点改成**每次确认**，不再只在"换了个立绘位"那一下抢。
        /// 以前是 <c>_hoveredStoryCharacterSlotIndex != slotIndex</c> 才 Focus，于是只要
        /// 焦点被别的东西带走（弹窗关闭、Shift+Tab、切出窗口再切回、上一位的
        /// PointerExited 没送到而索引还是旧值…），鼠标明明压在立绘上，快捷键却一直按不动 ——
        /// 就是「有时候鼠标在立绘上却触发不了快捷键」那条。
        /// 抢焦点本身仍然只在"焦点不在页面上"时才做（见 EnsureStoryEditorFocus），
        /// 所以鼠标在同一个位上滑动不会反复调 Focus()。
        /// </summary>
        private void StoryCharacterSlot_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Border slot)
            {
                if (slot.Tag is int slotIndex)
                {
                    _hoveredStoryCharacterSlotIndex = slotIndex;
                    EnsureStoryEditorFocus();
                }

                // 高亮是幂等的，但 PointerMoved 触发频繁 —— 每次都 new 一个 Brush 是白扔对象。
                // 这几个画笔是常量，共享一份（见 MainWindow.Story.Preview.cs 顶部）。
                if (slot.BorderBrush is null)
                {
                    slot.BorderBrush = StorySlotHoverBorderBrush;
                    slot.BorderThickness = new Thickness(1);
                    slot.Background = StorySlotHoverBrush;
                }
            }
        }

        private void StoryCharacterSlot_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Border slot)
            {
                if (slot.Tag is int slotIndex && _hoveredStoryCharacterSlotIndex == slotIndex)
                {
                    _hoveredStoryCharacterSlotIndex = null;
                }

                slot.BorderBrush = null;
                slot.BorderThickness = new Thickness(0);
                slot.Background = ReferenceEquals(slot, StorySpeakerPreviewSlot)
                    ? StorySpeakerIdleBrush
                    : StorySlotIdleBrush;
            }
        }

        private void StoryAssetShortcut_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.Tag is string fieldName)
            {
                _hoveredStoryAssetFieldName = fieldName;
                // 只在"这一项本来没有 tooltip"时才挂快捷键提示：本句检查器那几行自己绑了
                // 素材信息的 tooltip，每次移动都覆盖它既丢信息、又会让提示反复开合
                //（提示弹在指针下时会吃掉第一下点击 —— 用户 2026-11-24 的"点不动"）。
                if (ToolTipService.GetToolTip(element) is null)
                {
                    ToolTipService.SetToolTip(element, "Ctrl+C / Ctrl+V：复制或粘贴当前素材");
                }

                // 和立绘位那条共用同一个口径：焦点不在页面上就抢回来（在页面里则不动）。
                EnsureStoryEditorFocus();
            }
        }

        private void StoryAssetShortcut_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string fieldName } &&
                string.Equals(_hoveredStoryAssetFieldName, fieldName, StringComparison.OrdinalIgnoreCase))
            {
                _hoveredStoryAssetFieldName = null;
            }
        }

        private void StoryEditorPage_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Tab = 清空鼠标停着的那个立绘位（快捷键说明里就是这么写的）。
            //
            // 【为什么必须放在**隧道**这一层】Tab 是**焦点导航键**：它在冒泡到
            // StoryEditorPage_KeyDown 之前就被焦点管理器吃掉了，所以挂在那边的那条
            // `case Tab` 永远执行不到 —— 表现是"鼠标停在立绘上按 Tab 没清空，
            // 反而跳到左边导航的第一个按钮"（用户 2026-10-16 报的）。
            // Preview 先于焦点导航到场，再 handled = true 把导航摁住。
            //
            // 只认**不带修饰键**的 Tab：Shift+Tab 仍然走焦点导航 —— 鼠标压在立绘上时
            // 留一个"还能把焦点挪走"的出口（Ctrl+Tab 同理不动）。
            if (e.Key == Windows.System.VirtualKey.Tab &&
                !IsControlKeyDown() &&
                !IsShiftKeyDown() &&
                _currentStoryDocumentPath is not null &&
                _storyRows.Count > 0 &&
                !_isStoryDebugModeEnabled &&
                _hoveredStoryCharacterSlotIndex is int hoveredSlotIndex)
            {
                ClearStoryCharacterSlot(hoveredSlotIndex);
                e.Handled = true;
                return;
            }

            if (_currentStoryDocumentPath is null ||
                _storyRows.Count == 0 ||
                _isStoryDebugModeEnabled ||
                !IsControlKeyDown())
            {
                return;
            }

            if (e.Key == Windows.System.VirtualKey.Y ||
                (e.Key == Windows.System.VirtualKey.Z && IsShiftKeyDown()))
            {
                RedoStoryEditorOperation();
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Z)
            {
                UndoStoryEditorOperation();
                e.Handled = true;
            }
        }

        private async void StoryEditorPage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            // F12 是老的快捷键提示入口，现在直接开 F1 那层参考浮层（内容同一份）——
            // 原来它弹的是一个内容写死在服务里的英文对话框，2026-10-16 并进参考层。
            if (e.Key == Windows.System.VirtualKey.F12)
            {
                ShowShortcutGuideOverlay();
                e.Handled = true;
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // Ctrl+F：本章文本查找。放在复制/粘贴那一段**之前** ——
            // 那一段只认 C/V，但提前判掉更省事，也免得将来加快捷键时撞在一起。
            if (e.Key == Windows.System.VirtualKey.F && IsControlKeyDown())
            {
                await ShowStoryFindDialogAsync();
                e.Handled = true;
                return;
            }

            if (IsControlKeyDown())
            {
                if (_hoveredStoryCharacterSlotIndex is int hoveredSlotIndex)
                {
                    switch (e.Key)
                    {
                        case Windows.System.VirtualKey.C:
                            CopyStoryCharacterSlot(hoveredSlotIndex);
                            e.Handled = true;
                            return;
                        case Windows.System.VirtualKey.V:
                            await PasteStoryCharacterSlotAsync(hoveredSlotIndex);
                            e.Handled = true;
                            return;
                    }
                }

                if (!string.IsNullOrWhiteSpace(_hoveredStoryAssetFieldName))
                {
                    switch (e.Key)
                    {
                        case Windows.System.VirtualKey.C:
                            CopyStoryAssetField(_hoveredStoryAssetFieldName);
                            e.Handled = true;
                            return;
                        case Windows.System.VirtualKey.V:
                            await PasteStoryAssetFieldAsync(_hoveredStoryAssetFieldName);
                            e.Handled = true;
                            return;
                    }
                }
            }

            if (_hoveredStoryCharacterSlotIndex is not int slotIndex)
            {
                return;
            }

            var handled = true;
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Q:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Adorn, -1);
                    break;
                case Windows.System.VirtualKey.E:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Adorn, 1);
                    break;
                case Windows.System.VirtualKey.A:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Face, -1);
                    break;
                case Windows.System.VirtualKey.D:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Face, 1);
                    break;
                case Windows.System.VirtualKey.Z:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Cloth, -1);
                    break;
                case Windows.System.VirtualKey.C:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Cloth, 1);
                    break;
                case Windows.System.VirtualKey.NumberPad4:
                case Windows.System.VirtualKey.Left:
                    await CycleStoryCharacterAsync(slotIndex, -1);
                    break;
                case Windows.System.VirtualKey.NumberPad6:
                case Windows.System.VirtualKey.Right:
                    await CycleStoryCharacterAsync(slotIndex, 1);
                    break;
                case Windows.System.VirtualKey.NumberPad8:
                case Windows.System.VirtualKey.Up:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Vfx, 1);
                    break;
                case Windows.System.VirtualKey.NumberPad2:
                case Windows.System.VirtualKey.Down:
                    await CycleStoryCharacterLayerAsync(slotIndex, CharacterLayerKind.Vfx, -1);
                    break;
                // Tab（清空这一位）不在这儿 —— 它是焦点导航键，冒泡到这里之前就被吃掉了，
                // 所以那条在 StoryEditorPage_PreviewKeyDown 里。别把它加回来。
                default:
                    handled = false;
                    break;
            }

            e.Handled = handled;
        }

        private static bool IsControlKeyDown()
        {
            return InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        }

        private static bool IsShiftKeyDown()
        {
            return InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        }

        private void CopyStoryCharacterSlot(int slotIndex)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            _storyCharacterSlotClipboard = StoryCharacterSlotService.CreateClipboard(row, slotIndex);
            ShowStoryStatus(InfoBarSeverity.Success, "已复制立绘数据", $"{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}：{StoryCharacterSlotService.FormatClipboard(_storyCharacterSlotClipboard)}");
        }

        private async Task PasteStoryCharacterSlotAsync(int slotIndex)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 弹窗让用户自己选（连续粘贴 / 只粘这一句）——但**范围里只有当前这一句时不问**，
            // 那种情况下两个按钮是同一件事（判据在 ConfirmStoryReplacementAsync 里）。

            if (_storyCharacterSlotClipboard is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可粘贴数据", "先悬停一个立绘位并按 Ctrl+C 复制。");
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var slotDisplayName = StoryCharacterSlotService.GetSlotDisplayName(slotIndex);
            var characterField = StoryCharacterSlotService.GetCharacterColumn(slotIndex);

            // 和「更换角色」走同一条路（MainWindow.Story.Assets.cs 那套三段式）：
            // 先建计划 → 问一句"要不要连续到后面" → 再落地。
            // ⚠️ 顺序不能反：先改当前句再问的话，「取消」就退不回去了。
            //
            // 【口径（2026-10-16 两轮）】范围按**整份立绘数据**划：从当前句往后，
            // 五列（角色 / 服装 / 表情 / 装饰 / 滤镜）都和当前句一样的才算这一段，任一列不同就停；
            // 载荷是剪贴板那一整份。
            //   · 第一版只比角色列 → 同角色、只是服装/表情不同时计划是 0 句，Ctrl+V 等于没反应；
            //   · 改成只看角色列之后又太宽 —— 会一路刷过服装/表情已经变了的句子，
            //     把后面手改的表情一起覆盖（用户当天下午报的「服装或者表情有变化也得停下」）。
            // 现在这条口径下，段内每一句本来就完全一样，所以刷它们不会毁掉任何手改过的列。
            var replacementPlan = StoryAssetFieldService.BuildForwardContiguousCharacterSlotPlan(
                _storyRows,
                _currentStoryRowIndex,
                slotIndex,
                _storyCharacterSlotClipboard);

            if (IsStoryCharacterSlotPasteNoop(replacementPlan))
            {
                return;
            }

            var stopText = replacementPlan.StopReason switch
            {
                StoryAssetReplacementStopReason.DifferentContext =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句{replacementPlan.StoppingFieldLabel ?? "立绘数据"}不同后停止。",
                StoryAssetReplacementStopReason.EndOfChapter => "连续范围一直到本章最后一句。",
                _ => string.Empty
            };
            var confirmedPlan = await ConfirmStoryReplacementAsync(
                replacementPlan,
                new StoryReplacementPrompt(
                    "连续粘贴立绘数据",
                    $"将第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句，共 {replacementPlan.Count} 句的{slotDisplayName}立绘数据粘贴为“{StoryCharacterSlotService.FormatClipboard(replacementPlan.Clipboard)}”。\n{stopText}\n\n只覆盖“立绘数据和当前句一样”的句子（角色 / 服装 / 表情 / 装饰 / 滤镜，任一列不同就停）；也可以只粘当前这一句（第 {replacementPlan.StartIndex + 1} 句）。",
                    "连续粘贴",
                    "只粘这一句"),
                plan => plan with { EndIndex = plan.StartIndex, Count = 1 });
            if (confirmedPlan is null)
            {
                // 关掉了（右键 / Esc / 右上角 X）—— 什么都不做，和以前"取消"一个意思。
                return;
            }

            // 选了「只粘这一句」= 范围被压过：压完可能这一段本来就和剪贴板一样，说一句就停。
            if (!ReferenceEquals(confirmedPlan, replacementPlan) && IsStoryCharacterSlotPasteNoop(confirmedPlan))
            {
                return;
            }

            var changedCount = CommitStoryReplacement(
                confirmedPlan,
                $"粘贴{slotDisplayName}立绘数据",
                $"连续粘贴{slotDisplayName}立绘数据",
                plan => StoryAssetFieldService.ApplyForwardContiguousCharacterSlotPlan(_storyRows, plan),
                _ =>
                {
                    // 说话人那一位的按钮跟着走；整段都按剪贴板写过了，图层不会再留旧的。
                    SyncStorySpeakerTextIfNeeded(slotIndex, row.Get(characterField));
                    NormalizeStoryDetachedCharacterLayers(row);
                });
            ShowStoryStatus(
                InfoBarSeverity.Success,
                confirmedPlan.Count > 1 ? $"{slotDisplayName}立绘已连续粘贴" : "已粘贴立绘数据",
                confirmedPlan.Count > 1
                    ? $"共修改 {changedCount} 句（第 {confirmedPlan.StartIndex + 1}-{confirmedPlan.EndIndex + 1} 句）。"
                    : $"{slotDisplayName}：{StoryCharacterSlotService.FormatClipboard(_storyCharacterSlotClipboard)}");
            await RefreshStoryPreviewAsync();
        }

        /// <summary>
        /// 这一段本来就等于剪贴板那一份：不弹窗、不写、不进撤回栈，但**要报一句**。
        ///
        /// 以前这里是静默 <c>return</c> —— 用户按了 Ctrl+V 看着什么都没发生，只能报"不生效"。
        /// 现在把话说清楚，并且分两种情况给不同的下一步：
        ///   · 复制的是当前这一句自己的数据（用户 2026-10-16 就是这么按的）：这条路的用途是
        ///     "把别处那一份刷到这里"，自己刷自己没有可改的，告诉他在那一句上先 Ctrl+C；
        ///   · 整段本来就都是这一份：告诉他这条路的边界口径。
        /// 两种都补一句"只想改服装 / 表情 / 装饰该走哪条路"——那是右键菜单里的对应项
        ///（只动那一列，遇到该列不同或角色变化就停）。
        /// </summary>
        private bool IsStoryCharacterSlotPasteNoop(StoryCharacterSlotReplacementPlan replacementPlan)
        {
            if (StoryAssetFieldService.HasCharacterSlotChange(_storyRows, replacementPlan))
            {
                return false;
            }

            var slotDisplayName = StoryCharacterSlotService.GetSlotDisplayName(replacementPlan.SlotIndex);
            var clipboardText = StoryCharacterSlotService.FormatClipboard(replacementPlan.Clipboard);
            var hint = StoryCharacterSlotService.MatchesClipboard(
                _storyRows[replacementPlan.StartIndex],
                replacementPlan.SlotIndex,
                replacementPlan.Clipboard)
                ? "复制的是当前这一句自己的数据；要把别处的立绘刷过来，先在那一句上 Ctrl+C。只想改服装 / 表情 / 装饰：用右键菜单里对应的那一项，它可以连续更换。"
                : "连续粘贴只覆盖“立绘数据和当前句一样”的句子；只想改服装 / 表情 / 装饰：用右键菜单里对应的那一项，它可以连续更换。";
            ShowStoryStatus(
                InfoBarSeverity.Informational,
                "立绘数据相同",
                $"第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句的{slotDisplayName}已经是“{clipboardText}”，没有要改的。{hint}");
            return true;
        }

        private void CopyStoryAssetField(string fieldName)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            _storyAssetClipboard = StoryAssetFieldService.CreateClipboard(row, fieldName);
            ShowStoryStatus(InfoBarSeverity.Success, "已复制基础素材", $"{StoryAssetFieldService.GetDisplayName(fieldName)}：{_storyAssetClipboard.Value}");
        }

        private async Task PasteStoryAssetFieldAsync(string fieldName)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            // 弹窗让用户自己选（连续更换 / 只换这一句）——同样是**范围只有一句时不问**。

            if (_storyAssetClipboard is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可粘贴数据", "先悬停基础素材并按 Ctrl+C 复制。");
                return;
            }

            if (!StoryAssetFieldService.IsSameField(_storyAssetClipboard, fieldName))
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "素材类型不一致", $"复制的是{StoryAssetFieldService.GetDisplayName(_storyAssetClipboard.FieldName)}，当前悬停的是{StoryAssetFieldService.GetDisplayName(fieldName)}。");
                return;
            }

            var displayName = StoryAssetFieldService.GetDisplayName(fieldName);
            var row = _storyRows[_currentStoryRowIndex];
            if (StoryAssetFieldService.MatchesValue(row, fieldName, _storyAssetClipboard))
            {
                // 和当前这一句一样 = 这一段本来就是这个号，没有要改的。说一句，别静默吞掉。
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "素材相同",
                    $"这一句的{displayName}已经是 {_storyAssetClipboard.Value} 了。");
                return;
            }

            // 同样走「连续更换」那一套（和「更换背景图 / BGM / 环境音」共用确认框与计划）。
            //
            // 【2026-10-16 修】这三个字段是**索引列**，必须用索引计划（BuildForwardContiguousPlan）。
            // 以前这里调的是值计划（BuildForwardContiguousValuePlan），而值计划的开头是
            // ValidateCharacterField —— 只认 TalkChar / Chara1-5，喂 BGindex 会当场抛
            // 「角色字段不支持向后连续修改」。它挂在 async void 的 StoryEditorPage_KeyDown 下、
            // 没人接这个异常，App 那边的 UnhandledException 又只写日志不设 Handled，
            // 所以素材栏 Ctrl+V 是**必崩**的一条（悬停那三个按钮就会把焦点交回页面，按得到）。
            var replacementPlan = StoryAssetFieldService.BuildForwardContiguousPlan(
                _storyRows,
                _currentStoryRowIndex,
                fieldName,
                ParseInt(_storyAssetClipboard.Value));
            if (replacementPlan.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "素材相同",
                    $"这一句的{displayName}已经是 {FormatStoryAssetFieldValue(fieldName, ParseInt(_storyAssetClipboard.Value))} 了。");
                return;
            }

            Func<int, string> formatValue = index => FormatStoryAssetFieldValue(fieldName, index);
            var stopText = replacementPlan.StopReason switch
            {
                StoryAssetReplacementStopReason.DifferentValue =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句遇到不同素材“{formatValue(replacementPlan.StoppingValue!.Value)}”后停止。",
                StoryAssetReplacementStopReason.DifferentContext =>
                    $"到第 {replacementPlan.StoppingIndex!.Value + 1} 句角色或服装发生变化后停止。",
                StoryAssetReplacementStopReason.EndOfChapter => "连续范围一直到本章最后一句。",
                _ => string.Empty
            };
            var confirmedPlan = await ConfirmStoryReplacementAsync(
                replacementPlan,
                new StoryReplacementPrompt(
                    $"连续更换{displayName}",
                    $"将第 {replacementPlan.StartIndex + 1}-{replacementPlan.EndIndex + 1} 句，共 {replacementPlan.Count} 句，从“{formatValue(replacementPlan.OriginalIndex)}”改为“{formatValue(replacementPlan.ReplacementIndex)}”。\n{stopText}\n\n也可以只换当前这一句（第 {replacementPlan.StartIndex + 1} 句）。",
                    "连续更换",
                    "只换一张"),
                plan => plan with { EndIndex = plan.StartIndex, Count = 1 });
            if (confirmedPlan is null)
            {
                return;
            }

            var changedCount = CommitStoryReplacement(
                confirmedPlan,
                $"粘贴{displayName}",
                $"连续粘贴{displayName}",
                plan => StoryAssetFieldService.ApplyForwardContiguousPlan(_storyRows, plan),
                // 用户自己粘的素材 → 身份指纹重记成现状（指纹只跟"用户的意思"走）。
                plan => CaptureStoryAssetIdentities(plan.StartIndex, plan.EndIndex));
            UpdateStoryToolbarCurrentInfo();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                changedCount > 1 ? $"{displayName}已连续粘贴" : "已粘贴基础素材",
                changedCount > 1
                    ? $"共修改 {changedCount} 句（第 {confirmedPlan.StartIndex + 1}-{confirmedPlan.EndIndex + 1} 句）。"
                    : $"{displayName}：{FormatStoryAssetFieldValue(fieldName, ParseInt(_storyAssetClipboard.Value))}");
            if (fieldName == "BGM")
            {
                await ApplyCurrentStoryRowMediaAndFunctionAsync();
            }
            else if (fieldName == "Scene")
            {
                await PlayCurrentStorySceneFromUiAsync();
            }

            // 预览即发即忘：它要解码图片，await 会把这条粘贴拖住不返回。
            _ = RefreshStoryPreviewAsync();
        }

        /// <summary>
        /// 素材索引在弹窗和提示里怎么显示（"13: bg_room" 这种）；查不到名字就退回号。
        /// 候选表就是「更换背景图 / BGM / 环境音」那三张，和更换那条路保持同一个口径。
        /// </summary>
        private string FormatStoryAssetFieldValue(string fieldName, int index)
        {
            var choices = fieldName switch
            {
                "BGindex" => GetStoryBackgroundChoices(),
                "BGM" => GetStoryBgmChoices(),
                "Scene" => GetStorySceneChoices(),
                _ => null
            };
            return choices is null
                ? index.ToString(CultureInfo.InvariantCulture)
                : FormatStoryAssetChoiceValue(choices, index);
        }

        private async Task CycleStoryCharacterLayerAsync(int slotIndex, CharacterLayerKind layerKind, int delta)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            var layerSpec = GetStoryCharacterLayerSpec(layerKind);
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var character = ResolveStoryCharacter(row.Get(StoryCharacterSlotService.GetCharacterColumn(slotIndex)));
            if (character is null)
            {
                return;
            }

            if (layerSpec.Kind == CharacterLayerKind.Vfx)
            {
                var filters = GetStoryCharacterFilters();
                if (filters.Count == 0)
                {
                    ShowStoryStatus(InfoBarSeverity.Warning, $"没有{layerSpec.DisplayName}", "当前素材库还没有角色滤镜。");
                    return;
                }

                var filterColumn = StoryCharacterSlotService.GetLayerColumn(slotIndex, layerSpec.FieldPrefix);
                var filterCurrentIndex = ParseInt(row.Get(filterColumn));
                var nextIndex = ((filterCurrentIndex + delta) % filters.Count + filters.Count) % filters.Count;
                if (nextIndex == filterCurrentIndex)
                {
                    return;
                }

                CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}{layerSpec.DisplayName}");
                row.Set(filterColumn, nextIndex.ToString());
                QueueCurrentStoryDocumentSave();
                ShowStoryLayerChangedStatus(slotIndex, layerSpec.DisplayName, nextIndex, CharacterFilterService.GetDisplayName(filters[nextIndex], nextIndex));
                await RefreshStoryPreviewAsync();
                return;
            }

            var paths = CharacterLayerAssetService.GetLayerPaths(character, layerSpec.Kind);
            var layerColumn = StoryCharacterSlotService.GetLayerColumn(slotIndex, layerSpec.FieldPrefix);
            var layerCurrentIndex = ParseInt(row.Get(layerColumn));
            var validIndexes = GetStoryCompatibleLayerIndexes(character, layerSpec, paths, row, slotIndex);
            if (validIndexes.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, $"没有{layerSpec.DisplayName}", $"角色 {character.Name} 还没有可用的{layerSpec.DisplayName}素材。");
                return;
            }

            var currentPosition = validIndexes.IndexOf(layerCurrentIndex);
            var layerNextIndex = currentPosition < 0
                ? validIndexes[0]
                : validIndexes[(currentPosition + delta + validIndexes.Count) % validIndexes.Count];
            if (layerNextIndex == layerCurrentIndex)
            {
                return;
            }

            CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}{layerSpec.DisplayName}");
            row.Set(layerColumn, layerNextIndex.ToString());
            if (layerSpec.Kind == CharacterLayerKind.Cloth)
            {
                NormalizeStoryRowLayerCompatibility(row, character, slotIndex);
            }

            QueueCurrentStoryDocumentSave();
            ShowStoryLayerChangedStatus(slotIndex, layerSpec.DisplayName, layerNextIndex, StoryCharacterLayerChoiceFactory.GetDisplayName(layerSpec, paths, layerNextIndex));
            await RefreshStoryPreviewAsync();
        }

        private async Task CycleStoryCharacterAsync(int slotIndex, int delta)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var characters = GetStoryCharactersByFolderOrder();
            if (characters.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var characterColumn = StoryCharacterSlotService.GetCharacterColumn(slotIndex);
            var currentCharacter = ResolveStoryCharacter(row.Get(characterColumn));
            var currentIndex = currentCharacter is null
                ? -1
                : characters.FindIndex(character => string.Equals(character.Code, currentCharacter.Code, StringComparison.OrdinalIgnoreCase));
            var nextIndex = currentIndex < 0
                ? (delta > 0 ? 0 : characters.Count - 1)
                : ((currentIndex + delta) % characters.Count + characters.Count) % characters.Count;

            if (string.Equals(row.Get(characterColumn), characters[nextIndex].Code, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // 换角色 = 一定清那四列图层（旧角色的服装号对新角色没意义）。
            // ⚠️ 这条判定的"权威版本"在 StorySpeakerService.CreateWritePlan ——
            // 说话人弹窗走那条；这里因为"循环一定是换人"，直接沿用同样的后果。
            // 改口径时两处要一起看（CreateWritePlan 里 StorySpeakerIntent.ReplaceSlot 那段）。
            CaptureStoryRowUndoState($"快捷切换{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}角色");
            row.Set(characterColumn, characters[nextIndex].Code);
            StoryCharacterSlotService.ResetLayerColumns(row, slotIndex);
            SyncStorySpeakerTextIfNeeded(slotIndex, characters[nextIndex].Code);
            QueueCurrentStoryDocumentSave();
            await RefreshStoryPreviewAsync();
        }
        private void ClearStoryCharacterSlot(int slotIndex)
        {
            if (!CanEditStoryData())
            {
                return;
            }

            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            if (StoryCharacterSlotService.IsEmpty(row, slotIndex))
            {
                return;
            }

            CaptureStoryRowUndoState($"清空{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}立绘位");
            row.Set(StoryCharacterSlotService.GetCharacterColumn(slotIndex), string.Empty);
            StoryCharacterSlotService.ResetLayerColumns(row, slotIndex);
            SyncStorySpeakerTextIfNeeded(slotIndex, string.Empty);
            QueueCurrentStoryDocumentSave();
            _ = RefreshStoryPreviewAsync();
        }

        private void SyncStorySpeakerTextIfNeeded(int slotIndex, string value)
        {
            if (slotIndex != 0)
            {
                return;
            }

            _isLoadingStoryRow = true;
            try
            {
                _storyEditorViewModel.SpeakerText = value;
                UpdateStorySpeakerButton();
            }
            finally
            {
                _isLoadingStoryRow = false;
            }
        }

        /// <summary>
        /// 清掉这一行里"角色已经不在"的立绘分层（保存当前句、粘贴立绘时都会顺手跑一遍）。
        ///
        /// 规则在 <see cref="StoryRowNormalizationService.NormalizeDetachedCharacterLayers"/>：
        /// 空角色 / 中文残留 / 有素材库但查不到这个名字 → 视为掉队；
        /// **没有素材库时不猜**（认不出来不等于不存在，删了就是丢数据）。
        /// </summary>
        private bool NormalizeStoryDetachedCharacterLayers(StoryRow row)
        {
            Func<string, CharacterInfo?>? resolveCharacter = null;
            if (_currentStoryAssetLibrary is not null)
            {
                resolveCharacter = ResolveStoryCharacter;
            }

            return StoryRowNormalizationService.NormalizeDetachedCharacterLayers(row, resolveCharacter);
        }

        private void ShowStoryLayerChangedStatus(int slotIndex, string title, int index, string displayName)
        {
            ShowStoryStatus(
                InfoBarSeverity.Success,
                $"已更换{title}",
                $"{StoryCharacterSlotService.GetSlotDisplayName(slotIndex)}：{displayName}（索引 {index}）");
        }

        private void UpdateStoryCharacterSlotLayout()
        {
            if (StoryCharacterSlot1 is null ||
                StoryCharacterSlot2 is null ||
                StoryCharacterSlot3 is null ||
                StoryCharacterSlot4 is null ||
                StoryCharacterSlot5 is null)
            {
                return;
            }

            var visibleSlots = new List<Border>
            {
                StoryCharacterSlot1,
                StoryCharacterSlot2,
                StoryCharacterSlot3
            };

            var showSlot4 = ShowCharacterSlot4CheckBox?.IsChecked == true;
            var showSlot5 = ShowCharacterSlot5CheckBox?.IsChecked == true;
            StoryCharacterSlot4.Visibility = showSlot4 ? Visibility.Visible : Visibility.Collapsed;
            StoryCharacterSlot5.Visibility = showSlot5 ? Visibility.Visible : Visibility.Collapsed;

            if (showSlot4)
            {
                visibleSlots.Add(StoryCharacterSlot4);
            }

            if (showSlot5)
            {
                visibleSlots.Add(StoryCharacterSlot5);
            }

            var count = visibleSlots.Count;
            var columns = count switch
            {
                3 => new[] { 0, 3, 6 },
                4 => new[] { 0, 2, 5, 7 },
                _ => Enumerable.Range(0, count).Select(i => i * 2).ToArray()
            };

            var spans = count switch
            {
                3 => new[] { 4, 4, 4 },
                4 => new[] { 3, 3, 3, 3 },
                _ => Enumerable.Repeat(2, count).ToArray()
            };

            for (var i = 0; i < visibleSlots.Count; i++)
            {
                Grid.SetColumn(visibleSlots[i], Math.Min(9, columns[i]));
                Grid.SetColumnSpan(visibleSlots[i], spans[i]);
                // ⚠️ 上边距是**负的**，目的是让立绘位伸出预览区上沿。
                // 立绘本身已经按 RenderTransform 放大（见 GetStoryCharacterPreviewScale），
                // 而 Border 的高度受 Grid 行高限制 —— 不把它往上顶出去，
                // 放大的部分会被 Border 的下边界裁掉，"放大"看起来只变成了"往下长"。
                //
                // 2026-12-04：立绘标准变了（画布大、人物小），系数上调后这里也要跟着多顶出去一些，
                // 否则头顶会被切。三处数值（系数 / 锚点 / 这里的负边距）是一套，改要一起改。
                visibleSlots[i].Margin = count <= 3
                    ? new Thickness(4, -60, 4, -44)
                    : count == 4
                        ? new Thickness(4, -42, 4, -24)
                        // 5 位时列很窄，相邻角色的头部会撞在一起，
                        // 所以奇偶两档保留 22px 的错落（原来就有），只是整体往上提了 34。
                        : new Thickness(6, -18 + (i % 2 == 0 ? 0 : 22), 6, 146);
                visibleSlots[i].VerticalAlignment = VerticalAlignment.Stretch;
                visibleSlots[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            }
        }

    }
}
