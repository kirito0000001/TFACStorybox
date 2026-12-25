using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private bool _isApplyingStoryPreviewDisplaySettings;

        private void StoryInspectorTabButton_Click(object sender, RoutedEventArgs e)
        {
            var showState = ReferenceEquals(sender, StoryInspectorStateTabButton);
            AppendLog(LogKind.User, $"切换检查器页签：{(showState ? "本句" : "工具")}");
            StoryInspectorStateTabButton.IsChecked = showState;
            StoryInspectorToolsTabButton.IsChecked = !showState;
            StorySidePanelContent.Visibility = showState ? Visibility.Visible : Visibility.Collapsed;
            StoryInspectorToolsScrollViewer.Visibility = showState ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StorySlotVisibilityCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingStoryPreviewDisplaySettings)
            {
                return;
            }

            if (sender is CheckBox checkBox)
            {
                var slotIndex = ReferenceEquals(checkBox, ShowCharacterSlot5CheckBox) ? 5 : 4;
                AppendLog(LogKind.User, $"立绘显示设置：{slotIndex} 号位{(checkBox.IsChecked == true ? "显示" : "隐藏")}");
                if (slotIndex == 5)
                {
                    Settings.ShowStoryCharacterSlot5 = checkBox.IsChecked == true;
                }
                else
                {
                    Settings.ShowStoryCharacterSlot4 = checkBox.IsChecked == true;
                }
            }
        }

        private void StoryCharacterDisplayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingStoryPreviewDisplaySettings)
            {
                return;
            }

            AppendLog(
                LogKind.User,
                $"显示设置：完整立绘{(ShowFullCharacterArtCheckBox?.IsChecked == true ? "开启" : "关闭")}");
            Settings.ShowFullStoryCharacterArt = ShowFullCharacterArtCheckBox?.IsChecked == true;
        }

        /// <summary>把已保存的预览显示偏好铺到编辑器复选框与画布；设置页改了也走这里。</summary>
        private void ApplyStoryPreviewDisplaySettingsToUi()
        {
            if (ShowFullCharacterArtCheckBox is null ||
                ShowCharacterSlot4CheckBox is null ||
                ShowCharacterSlot5CheckBox is null)
            {
                return;
            }

            _isApplyingStoryPreviewDisplaySettings = true;
            try
            {
                ShowFullCharacterArtCheckBox.IsChecked = Settings.ShowFullStoryCharacterArt;
                ShowCharacterSlot4CheckBox.IsChecked = Settings.ShowStoryCharacterSlot4;
                ShowCharacterSlot5CheckBox.IsChecked = Settings.ShowStoryCharacterSlot5;
            }
            finally
            {
                _isApplyingStoryPreviewDisplaySettings = false;
            }

            UpdateStoryCharacterSlotLayout();
            _storyCharacterPreviewKeys.Clear();
            if (_currentStoryChapter is not null)
            {
                _ = RefreshStoryPreviewAsync();
            }
        }

        /// <summary>
        /// 焦点在页面外时把它还给剧情编辑器，保证悬挂在页面上的快捷键可用；
        /// 焦点还在页面内时不抢，避免 PointerMoved 反复调 Focus()。
        /// </summary>
        private void EnsureStoryEditorFocus()
        {
            var focused = FocusManager.GetFocusedElement(StoryEditorPage.XamlRoot);
            // 只判断是否在页面内，不能因为焦点不是页面本身就把按钮焦点抢走。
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
        /// 鼠标移到立绘位（说话人的 Tag 为 0）时更新悬停项并确保页面快捷键可用。
        /// 用 PointerMoved 而非 PointerEntered：切句重布局时 PointerEntered 也会触发，
        /// 可能把焦点抢进说话人输入框并弹出下拉。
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

                // 高亮幂等，画笔共用静态实例。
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
                // 只给没有自带提示的元素补快捷键 tooltip，避免覆盖素材信息，也避免提示反复开合。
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
            // Tab 用于清空悬停立绘位；必须在隧道阶段拦截，否则焦点导航会先吃掉 Tab。
            // 带 Ctrl 或 Shift 的 Tab 仍放行给焦点导航。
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
            // F12 与 F1 打开同一层快捷键参考。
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

    }
}
