using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {

        /// <summary>
        /// 一行视觉刚被 ItemsRepeater 实例化：登记到「当前已实例化」的字典里。
        /// 各字典只服务已实例化的行，滚出视口后在 <see cref="ReleaseVoiceRowVisual"/> 里摘掉。
        /// </summary>
        private void RegisterVoiceRowVisual(VoiceRowVisual visual)
        {
            visual.IsPooled = false;
            _voiceRowVisualsByElement[visual.Root] = visual;
            var rowId = visual.Row.Id;
            _voiceRowVisuals[rowId] = visual;
            _voiceButtons[rowId] = visual.VoiceButton;
            _voicePreviewButtons[rowId] = visual.PreviewButton;
            _voiceDbCells[rowId] = visual.DbCell;
            _voiceSelectOverlays[rowId] = visual.SelectOverlay;
            _voiceProgressBars[rowId] = visual.ProgressBar;
        }

        /// <summary>
        /// 一行视觉滚出视口 / 重铺被回收：只摘掉这一行自己的登记。
        /// 全局播放 / 完成 / 等待定位状态保留，滚回来重建时由 <see cref="ApplyVoiceRowState"/> 恢复。
        /// </summary>
        private void ReleaseVoiceRowVisual(FrameworkElement element)
        {
            if (!_voiceRowVisualsByElement.Remove(element, out var visual) || visual.IsPooled)
            {
                return;
            }

            var rowId = visual.Row.Id;
            var isCurrent = _voiceRowVisuals.TryGetValue(rowId, out var current) &&
                ReferenceEquals(current, visual);
            if (isCurrent)
            {
                _voiceRowVisuals.Remove(rowId);
                _voiceButtons.Remove(rowId);
                _voicePreviewButtons.Remove(rowId);
                _voiceDbCells.Remove(rowId);
                _voiceSelectOverlays.Remove(rowId);
                _voiceProgressBars.Remove(rowId);

                // 悬停白条是拖拽过程的临时状态：行没了就别让下一次拖拽恢复成悬空的白条。
                if (string.Equals(_voiceDropHoverRowId, rowId, StringComparison.Ordinal))
                {
                    _voiceDropHoverRowId = null;
                }
            }

            // 定位高亮若还挂在这一行上，先摘掉；行 Id 仍记着，目标行重新实例化时会补回来。
            if (_voiceLocatedRowHighlight is { } located &&
                ReferenceEquals(located.Parent, visual.Root))
            {
                visual.Root.Children.Remove(located);
                if (isCurrent)
                {
                    _voiceLocatedRowHighlight = null;
                }
            }

            // 右键菜单在每次打开时重建，回收时清空旧项，避免闭包跟着视觉留在池里。
            if (visual.VoiceButton.ContextFlyout is MenuFlyout menu)
            {
                menu.Items.Clear();
            }

            visual.IsPooled = true;
            if (_voiceRowVisualPool.Count < _voiceRowPoolCapacity)
            {
                _voiceRowVisualPool.Push(visual);
            }
        }

        /// <summary>按本章文本总量重算回收池上限；超过新上限的旧视觉直接丢掉。</summary>
        private void UpdateVoiceRowPoolCapacity(int chapterRowCount)
        {
            _voiceRowPoolCapacity = Math.Clamp(
                (int)Math.Ceiling(Math.Max(0, chapterRowCount) * VoiceRowPoolRowRatio),
                VoiceRowPoolMinCapacity,
                VoiceRowPoolMaxCapacity);
            while (_voiceRowVisualPool.Count > _voiceRowPoolCapacity)
            {
                _voiceRowVisualPool.Pop();
            }
        }

        /// <summary>行实例化后把「不随视觉存在」的状态贴回去：批量选择、试听进度 / 图标、定位高亮。</summary>
        private void ApplyVoiceRowState(VoiceRowVisual visual)
        {
            if (_voiceBatchSelectMode && _voiceBatchSelection.Contains(visual.Row.Id))
            {
                visual.SelectOverlay.Visibility = Visibility.Visible;
                visual.SelectOverlay.Opacity = 1;
                if (visual.SelectOverlay.RenderTransform is ScaleTransform selectScale)
                {
                    selectScale.ScaleY = 1;
                }
            }

            RestoreVoiceRowPlaybackVisual(visual);

            if (string.Equals(_voiceLocatedTextRowId, visual.Row.Id, StringComparison.OrdinalIgnoreCase))
            {
                ApplyVoiceLocateHighlight(visual.Root);
            }
        }

        /// <summary>表头的时长列（在 DB 前面）。</summary>
        private Border CreateVoiceDurationHeaderCell()
        {
            var border = new Border
            {
                Padding = new Thickness(8, 8, 8, 8),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new TextBlock
                {
                    Text = "时长",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    Foreground = ProjectTextBrush("TextFillColorPrimaryBrush")
                }
            };
            Grid.SetColumn(border, 2);
            return border;
        }

        /// <summary>表头的 DB 列。列名就叫 DB，下面一行小字说明这三个数字分别是什么。</summary>
        private Border CreateVoiceDbHeaderCell()
        {
            var panel = new StackPanel { Spacing = 1 };
            panel.Children.Add(new TextBlock
            {
                Text = "DB",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                Foreground = ProjectTextBrush("TextFillColorPrimaryBrush")
            });
            panel.Children.Add(new TextBlock
            {
                Text = "LUFS · dBTP · LRA",
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Foreground = ProjectTextBrush("TextFillColorTertiaryBrush")
            });

            var border = new Border
            {
                Padding = new Thickness(8, 8, 8, 8),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = panel
            };
            Grid.SetColumn(border, 3);
            return border;
        }

        /// <summary>创建一行的时长与 DB 两格；每个已实例化行都建控件并登记，确保后续可回填。</summary>
        private (Border DurationCell, Border DbCell, VoiceDbCell Cell) CreateVoiceMetricsCellTemplate()
        {
            // 时长与 DB 三列统一横向居中。
            var durationText = CreateVoiceDbValueText(12, TextAlignment.Center);
            var loudnessText = CreateVoiceDbValueText(13, TextAlignment.Center);
            var peakText = CreateVoiceDbValueText(11, TextAlignment.Center);
            var rangeText = CreateVoiceDbValueText(11, TextAlignment.Center);

            // 三个数值之间保留较紧的间距。
            var grid = new Grid { ColumnSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(loudnessText);
            Grid.SetColumn(peakText, 1);
            grid.Children.Add(peakText);
            Grid.SetColumn(rangeText, 2);
            grid.Children.Add(rangeText);

            var cell = new VoiceDbCell(
                string.Empty,
                durationText,
                loudnessText,
                peakText,
                rangeText);

            return (WrapVoiceColumn(durationText, 2), WrapVoiceColumn(grid, 3), cell);
        }

        private Border WrapVoiceColumn(UIElement content, int column)
        {
            var border = new Border
            {
                Padding = new Thickness(8, 8, 8, 8),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = content
            };
            Grid.SetColumn(border, column);
            return border;
        }


        /// <summary>
        /// 造一条语音行的空模板：控件树和事件只建一次，后续进回收池复用。
        /// 文字 / 图标 / 命令都按 Tag 里的行 Id 现取行，不能在这里闭包捕获某一行。
        /// </summary>
        private VoiceRowVisual CreateProjectTextVoiceRowTemplate()
        {
            var grid = CreateProjectTextGrid(includeVoicePreview: true, includeLoudness: true);
            // 固定行高减少虚拟化布局测量；超长文本通过悬停提示查看。
            grid.Height = VoiceRowHeight;
            grid.Background = _voiceRowTransparentHitBrush;
            grid.AllowDrop = true;
            grid.Children.Add(CreateProjectTextSourceCellTemplate(out var sourceText, out var sourceLocation));

            var buttonText = new TextBlock
            {
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Button
            {
            // 按钮直接占满语音列，文件名过长时省略并通过悬停提示显示全路径。
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0,
                Margin = new Thickness(8),
                Content = buttonText
            };

            var previewGlyph = new SymbolIcon(Symbol.Play);
            var previewButton = new Button
            {
                Width = 40,
                Height = 36,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Content = previewGlyph
            };
            previewButton.Click += async (_, _) =>
            {
                if (FindVisibleVoiceRow(previewButton.Tag as string) is { } row)
                {
                    await ToggleProjectVoicePreviewAsync(row);
                }
            };

            var flyout = new MenuFlyout();
            flyout.Opening += (_, _) => PopulateVoiceRowMenu(flyout, button, previewButton);
            button.ContextFlyout = flyout;
            button.Click += async (_, _) =>
            {
                if (button.Tag is not string rowId)
                {
                    return;
                }

                // 批量模式下，点这个按钮是"选中/取消"，不是换文件。
                if (_voiceBatchSelectMode)
                {
                    ToggleVoiceBatchSelection(rowId);
                    return;
                }

                if (FindVisibleVoiceRow(rowId) is not { } row)
                {
                    return;
                }

                var existingVoicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
                if (IsVoiceFileLocked(existingVoicePath))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再更换语音。");
                    return;
                }

                var selectedPath = await PickReplacementFileAsync(
                    ProjectVoiceAssetService.Extensions, PickerLocationId.MusicLibrary);
                if (string.IsNullOrWhiteSpace(selectedPath))
                {
                    return;
                }

                var isReplacing = !string.IsNullOrWhiteSpace(existingVoicePath);
                if (await ImportVoiceIntoRowAsync(row, _voiceChapterRowCount, selectedPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Success,
                        isReplacing ? "语音文件已更换" : "语音文件已设置",
                        Path.GetFileName(selectedPath));
                }
            };

            // 整行都能接文件：拖放目标是这一行的 Grid，不是那个小按钮。
            grid.DragOver += (_, args) =>
            {
                if (grid.Tag is not string rowId)
                {
                    return;
                }

                if (FindVisibleVoiceRow(rowId) is { } hoverRow && IsVoiceRowLocked(hoverRow))
                {
                    args.AcceptedOperation = DataPackageOperation.None;
                    return;
                }

                if (!args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    args.AcceptedOperation = DataPackageOperation.None;
                    return;
                }

                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = "设为这一行的语音";
                args.DragUIOverride.IsCaptionVisible = true;

                // 悬停即预览：亮出这一行的进度条，同时收掉上一条悬停白条 ——
                // 靠"当前悬停是谁"来收，不指望 DragLeave（它在行与行之间经常不触发）。
                SetVoiceDropHover(rowId);
            };
            grid.DragLeave += (_, args) =>
            {
                if (grid.Tag is not string rowId)
                {
                    return;
                }

                // 指针只是移到这一行的子元素（文字、按钮）上时也会收到 DragLeave；
                // 只有真的离开这一行范围才收线。
                var position = args.GetPosition(grid);
                if (position.X < 0 || position.Y < 0 ||
                    position.X > grid.ActualWidth || position.Y > grid.ActualHeight)
                {
                    ClearVoiceDropHover(rowId);
                }
            };
            grid.Drop += async (_, args) =>
            {
                if (grid.Tag is not string rowId)
                {
                    return;
                }

                if (FindVisibleVoiceRow(rowId) is not { } row)
                {
                    return;
                }
                if (IsVoiceRowLocked(row))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再拖入替换。");
                    return;
                }

                // DragOver 里没法 await（拿不到文件列表），所以"是不是音频"只能在落地时判。
                if (!args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    return;
                }

                var items = await args.DataView.GetStorageItemsAsync();
                var files = items
                    .OfType<StorageFile>()
                    .Select(item => item.Path)
                    .Where(path => ProjectVoiceAssetService.IsValidVoicePath(path))
                    .ToList();

                if (files.Count == 0)
                {
                    // 拖了不支持的东西：把悬停时亮起来的线收回去，别留一条空的。
                    if (!string.Equals(_voicePlayingRowId, rowId, StringComparison.Ordinal))
                    {
                        HideVoiceProgressBar(rowId);
                    }

                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "不是支持的音频格式",
                        "支持：" + string.Join(" / ", ProjectVoiceAssetService.Extensions));
                    return;
                }

                await HandleVoiceFilesDroppedAsync(row, _voiceChapterRowCount, files);
            };

            grid.Children.Add(CreateProjectTextVoiceButtonCell(button, 1, hasRightBorder: true));
            // 时长列（DB 前面）+ DB 列：两格都是「测量后才知道」的信息。
            var (durationCell, loudnessCell, dbCell) = CreateVoiceMetricsCellTemplate();
            grid.Children.Add(durationCell);
            grid.Children.Add(loudnessCell);
            Grid.SetColumn(previewButton, 4);
            grid.Children.Add(previewButton);

            // 说话人竖线：勾了「有语音」的角色，台词行左侧一条角色色竖线。
            var speakerLine = new Border
            {
                Width = 2,
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            grid.Children.Add(speakerLine);

            // 批量选择标记：叠在角色色竖线上的一层炫彩条。
            var selectOverlay = new Border
            {
                Width = 4,
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransform = new ScaleTransform { ScaleX = 1, ScaleY = 0 },
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                // 渐变画刷共享（见 _voiceSelectOverlayBrush）：颜色是固定的紫→蓝。
                Background = _voiceSelectOverlayBrush
            };
            grid.Children.Add(selectOverlay);

            // 播放进度条：白色轨道 + 绿色填充，必须最后加，别被单元格盖住。
            var progressTrack = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = _voiceProgressTrackBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0, ScaleY = 1 }
            };
            Grid.SetColumnSpan(progressTrack, grid.ColumnDefinitions.Count);
            grid.Children.Add(progressTrack);

            var progressFill = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = ProjectTextBrush("AccentFillColorDefaultBrush"),
                IsHitTestVisible = false,
                RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0 },
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumnSpan(progressFill, grid.ColumnDefinitions.Count);
            grid.Children.Add(progressFill);
            var progressBar = new VoiceProgressBar(progressTrack, progressFill);

            return new VoiceRowVisual(
                grid,
                sourceText,
                sourceLocation,
                speakerLine,
                button,
                previewButton,
                previewGlyph,
                selectOverlay,
                progressTrack,
                progressFill,
                progressBar,
                dbCell);
        }

        private void PopulateVoiceRowMenu(MenuFlyout flyout, Button button, Button previewButton)
        {
            flyout.Items.Clear();
            if (button.Tag is not string rowId || FindVisibleVoiceRow(rowId) is not { } row)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            var hasVoiceFile = VoiceFileExistsCached(voicePath);
            var isLocked = IsVoiceFileLocked(voicePath);
            var copySources = GetVoiceSourcesInOtherLanguages(row.Id);

            var copyItem = GridViewItemFactory.CreateMenuItem(
                "从其他语种复制",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await CopyVoiceFromOtherLanguageAsync(current, _voiceChapterRowCount);
                    }
                });
            copyItem.IsEnabled = !isLocked && copySources.Count > 0;
            if (isLocked)
            {
                ToolTipService.SetToolTip(copyItem, "已锁定，先解锁");
            }
            else if (copySources.Count == 0)
            {
                ToolTipService.SetToolTip(copyItem, "别的语种也没有这一行的语音");
            }

            var editAudioMenu = new MenuFlyoutSubItem { Text = "编辑音频" };
            var editWithAudition = new MenuFlyoutItem { Text = "Adobe Audition" };
            editWithAudition.Click += (_, _) =>
            {
                if (FindVisibleVoiceRow(rowId) is { } current)
                {
                    EditProjectVoiceAudio(current, "audition");
                }
            };
            var editWithSoundCraft = new MenuFlyoutItem { Text = "SoundCraft" };
            editWithSoundCraft.Click += (_, _) =>
            {
                if (FindVisibleVoiceRow(rowId) is { } current)
                {
                    EditProjectVoiceAudio(current, "soundcraft");
                }
            };
            editAudioMenu.Items.Add(editWithAudition);
            editAudioMenu.Items.Add(editWithSoundCraft);

            var checkComplianceItem = GridViewItemFactory.CreateMenuItem(
                "检查规范",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await CheckVoiceFileComplianceAsync(current);
                    }
                });
            checkComplianceItem.IsEnabled = hasVoiceFile;
            ToolTipService.SetToolTip(
                checkComplianceItem,
                !hasVoiceFile
                    ? "这一行还没有语音文件"
                    : isLocked
                        ? "只检查这一条语音的格式与 DB 规范（文件已锁定，不规整）"
                        : "只检查这一条语音的格式与 DB 规范，并询问是否规整");

            var openInEditorItem = GridViewItemFactory.CreateMenuItem(
                "在编辑器中打开",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await OpenProjectTextRowInStoryEditorAsync(current);
                    }
                });
            var remarkItem = GridViewItemFactory.CreateMenuItem(
                "更改备注",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await SetProjectVoiceRemarkAsync(current, _voiceChapterRowCount, button, previewButton);
                    }
                });
            var locateItem = GridViewItemFactory.CreateMenuItem(
                "定位文件",
                (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        RevealProjectVoiceFile(current);
                    }
                });
            var postProcessItem = GridViewItemFactory.CreateMenuItem(
                "后期处理",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await ShowVoicePostProcessDialogAsync(current);
                    }
                });
            var restoreItem = GridViewItemFactory.CreateMenuItem(
                "还原最初版",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await RestoreProjectVoiceOriginalAsync(current);
                    }
                });
            var removeItem = GridViewItemFactory.CreateMenuItem(
                "移除",
                async (_, _) =>
                {
                    if (FindVisibleVoiceRow(rowId) is { } current)
                    {
                        await RemoveProjectVoiceAsync(current, button, previewButton);
                    }
                });

            editAudioMenu.IsEnabled = !isLocked;
            remarkItem.IsEnabled = !isLocked;
            postProcessItem.IsEnabled = !isLocked;
            restoreItem.IsEnabled = !isLocked;
            removeItem.IsEnabled = !isLocked;

            var lockItem = new MenuFlyoutItem
            {
                Text = isLocked ? "文件锁（已锁）" : "文件锁",
                IsEnabled = hasVoiceFile || isLocked
            };
            ToolTipService.SetToolTip(
                lockItem,
                isLocked
                    ? "已锁定：不参与任何变更（点击解锁）"
                    : hasVoiceFile
                        ? "锁定后，这个语音文件不参与规整 / 去噪 / 改名 / 移除 / 替换等任何变更"
                        : "这一行还没有语音文件");
            lockItem.Click += (_, _) =>
            {
                if (FindVisibleVoiceRow(rowId) is { } current)
                {
                    SetProjectVoiceFileLocked(current, !isLocked);
                }
            };

            flyout.Items.Add(openInEditorItem);
            flyout.Items.Add(remarkItem);
            flyout.Items.Add(copyItem);
            flyout.Items.Add(locateItem);
            flyout.Items.Add(editAudioMenu);
            flyout.Items.Add(checkComplianceItem);
            flyout.Items.Add(postProcessItem);
            flyout.Items.Add(restoreItem);
            flyout.Items.Add(lockItem);
            flyout.Items.Add(removeItem);
        }

        /// <summary>把可复用行视觉绑定到新行并复位选择条、进度条、试听图标与 DB 值。</summary>
        private void BindVoiceRowVisual(VoiceRowVisual visual, ProjectTextRow row, string value)
        {
            visual.Row = row;
            var rowId = row.Id;
            visual.Root.Tag = rowId;
            visual.SourceText.Text = row.Text;
            visual.SourceLocation.Text = CreateProjectTextRowLocation(row);
            ToolTipService.SetToolTip(visual.SourceText, row.Text);

            var speakerKey = ToSpeakerKey(row.Speaker);
            if (speakerKey.Length > 0 && IsSpeakerVoiced(speakerKey))
            {
                visual.SpeakerLine.Visibility = Visibility.Visible;
                visual.SpeakerLine.Background = ResolveSpeakerBrush(speakerKey);
            }
            else
            {
                visual.SpeakerLine.Visibility = Visibility.Collapsed;
                visual.SpeakerLine.Background = null;
            }

            var effectivePath = GetExistingVoicePath(value);
            visual.VoiceButton.Tag = rowId;
            UpdateProjectVoiceButton(visual.VoiceButton, effectivePath);
            visual.PreviewButton.Tag = rowId;
            visual.PreviewGlyph.Symbol = Symbol.Play;
            UpdateProjectVoicePreviewButton(visual.PreviewButton, effectivePath);
            visual.DbCell = visual.DbCell with
            {
                FileName = string.IsNullOrWhiteSpace(effectivePath) ? string.Empty : Path.GetFileName(effectivePath)
            };
            UpdateVoiceDbCell(visual.DbCell);

            visual.SelectOverlay.Visibility = Visibility.Collapsed;
            visual.SelectOverlay.Opacity = 0;
            if (visual.SelectOverlay.RenderTransform is ScaleTransform selectScale)
            {
                selectScale.ScaleY = 0;
            }

            visual.ProgressTrack.Visibility = Visibility.Collapsed;
            visual.ProgressFill.Visibility = Visibility.Collapsed;
            visual.ProgressTrack.Opacity = 0;
            if (visual.ProgressTrack.RenderTransform is ScaleTransform trackScale)
            {
                trackScale.ScaleX = 0;
            }
            if (visual.ProgressFill.RenderTransform is ScaleTransform fillScale)
            {
                fillScale.ScaleX = 0;
            }

            if (_voiceLocatedRowHighlight is { } located && ReferenceEquals(located.Parent, visual.Root))
            {
                visual.Root.Children.Remove(located);
                _voiceLocatedRowHighlight = null;
            }
        }

        private ProjectTextRow? FindVisibleVoiceRow(string? rowId)
        {
            if (string.IsNullOrEmpty(rowId))
            {
                return null;
            }

            return _visibleVoiceRowsById.TryGetValue(rowId, out var row) ? row : null;
        }

        /// <summary>语音行源文本列的模板：文字在 BindVoiceRowVisual 里填。</summary>
        private Border CreateProjectTextSourceCellTemplate(out TextBlock sourceText, out TextBlock sourceLocation)
        {
            sourceText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ProjectTextBrush("TextFillColorSecondaryBrush")
            };
            sourceLocation = new TextBlock
            {
                TextWrapping = TextWrapping.NoWrap,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12,
                Opacity = 0.65,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = ProjectTextBrush("TextFillColorSecondaryBrush")
            };

            var panel = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            panel.Children.Add(sourceText);
            panel.Children.Add(sourceLocation);

            var border = new Border
            {
                Padding = new Thickness(10, 6, 10, 6),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = panel
            };
            Grid.SetColumn(border, 0);
            return border;
        }

        private UIElement GetVoiceRowElement(ProjectTextRow row)
        {
            var buildWatch = Stopwatch.StartNew();
            var value = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage) ?? string.Empty;
            var reused = _voiceRowVisualPool.Count > 0;
            var visual = reused
                ? _voiceRowVisualPool.Pop()
                : CreateProjectTextVoiceRowTemplate();
            if (!_voiceTableRenderLogPending)
            {
                if (reused)
                {
                    _voiceRowPoolHits++;
                }
                else
                {
                    _voiceRowPoolMisses++;
                }

                if (!_voiceScrollLayoutWatchRunning)
                {
                    _voiceScrollLayoutWatch.Restart();
                    _voiceScrollLayoutWatchRunning = true;
                }
            }

            BindVoiceRowVisual(visual, row, value);
            RegisterVoiceRowVisual(visual);
            ApplyVoiceRowState(visual);

            var buildMilliseconds = buildWatch.Elapsed.TotalMilliseconds;
            _voiceTableRealizedRows++;
            _voiceTableRealizedBuildMilliseconds += buildMilliseconds;
            if (!_voiceTableRenderLogPending)
            {
                _voiceScrollRealizedRows++;
                _voiceScrollRealizedBuildMilliseconds += buildMilliseconds;
            }
            return visual.Root;
        }

        /// <summary>ItemsRepeater 回收一行：只清掉这一行自己的视觉引用，全局播放 / 完成状态保留给重建时恢复。</summary>
        private void ReleaseVoiceRowElement(FrameworkElement element) => ReleaseVoiceRowVisual(element);

        /// <summary>语音列的按钮格：直接放按钮，不再为每个已实例化行套一层 ScrollViewer。</summary>
        private Border CreateProjectTextVoiceButtonCell(Button button, int column, bool hasRightBorder = false)
        {
            var border = new Border
            {
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = hasRightBorder ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Child = button
            };
            Grid.SetColumn(border, column);
            return border;
        }

        private void UpdateProjectVoiceButton(Button button, string voicePath)
        {
            var hasVoice = !string.IsNullOrWhiteSpace(voicePath);
            var textBlock = (TextBlock)button.Content;
            textBlock.Text = hasVoice ? Path.GetFileName(voicePath) : "点击/拖入 设置语音文件";
            var foreground = ProjectTextBrush(
                hasVoice ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
            button.Foreground = foreground;
            textBlock.Foreground = foreground;
            button.Opacity = hasVoice ? 1 : 0.72;
            ToolTipService.SetToolTip(
                button,
                hasVoice
                    ? (IsVoiceFileLocked(voicePath)
                        ? voicePath + "\n文件锁：已锁定（不参与任何变更）"
                        : voicePath)
                    : "未设置语音文件");
        }

        /// <summary>
        /// 刷一次试听按钮的可用性。
        ///
        /// 存在性走 <see cref="VoiceFileExistsCached"/>：建行时已经查过同一条路径，
        /// 这里不该再 stat 一次（一千行就是一千次多余的文件系统调用）。
        /// 改名 / 移除之后传进来的是新路径或空串，缓存里没有或者直接为 false，结果仍然正确。
        /// </summary>
        private void UpdateProjectVoicePreviewButton(Button button, string voicePath)
        {
            var canPreview = VoiceFileExistsCached(voicePath);
            button.IsEnabled = canPreview;
            ToolTipService.SetToolTip(button, canPreview ? "播放语音测试" : "当前行没有可播放的语音");
        }


        /// <summary>语音行共享的透明命中背景、进度白条与选择条渐变画刷。</summary>
        private readonly SolidColorBrush _voiceRowTransparentHitBrush =
            new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        private readonly SolidColorBrush _voiceProgressTrackBrush =
            new(Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));

        private readonly LinearGradientBrush _voiceSelectOverlayBrush = new()
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x7C, 0x3A, 0xED), Offset = 0.0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x63, 0x66, 0xF1), Offset = 0.5 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6), Offset = 1.0 }
            }
        };

        /// <summary>语音行固定高度：源文本最多两行 + 位置行一行（默认字体下的实际高度约 75~80，留余量）。</summary>
        private const double VoiceRowHeight = 84;

    }
}
