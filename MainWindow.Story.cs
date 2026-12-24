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
        private const double StoryEditorBodyMinWidth = 1000;

        private async void OpenStoryEditorFromUi(ChapterInfo chapter)
        {
            try
            {
                await ShowStoryEditorPageAsync(chapter);
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "打开章节失败", ex.Message);
                AppendLog(LogKind.Error, "打开章节编辑器失败。", ex);
            }
        }

        private async Task ShowStoryEditorPageAsync(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法打开章节", "请先打开一个项目。");
                return;
            }

            _workbenchReturnPage = WorkbenchReturnPage.StoryEditor;
            SaveCurrentStoryRow();
            // 换章同理：先把当前句的备注落盘，再切走。
            SaveStoryTodosIfDirty();
            _storyEditSaveTimer?.Stop();
            await _storySaveCoordinator.FlushAsync();
            _currentStoryChapter = chapter;
            // 同时记章节代号和“停在详情层”，才能区分章节选择页与详情层。
            UpdateProjectViewState(state =>
            {
                state.StoryChapterCode = chapter.Code;
                state.StoryInDetail = true;
            });
            _currentStoryAssetLibrary = ResolveProjectAssetLibrary(_currentProject);
            // 默认素材（黑白透明背景 + 两个「无声音」）必须齐：停 BGM / 停环境音靠它兜底，
            // 黑屏 / 纯色卡也靠背景那三张。只在空目录里补，已有素材的库不动（避免号整体后移）。
            if (_currentStoryAssetLibrary is not null)
            {
                DefaultAssetService.EnsureDefaults(_currentStoryAssetLibrary);
            }

            _currentStoryDocumentPath = _storyDocumentRepository.GetDocumentPath(chapter);
            ClearStoryUndoStack();
            UpdateStoryDebugModeUi();
            _storyBackgroundPreviewKey = null;
            _lastStoryVoiceRowId = null;
            _storyCharacterPreviewKeys.Clear();
            _storyPreviewRefreshCancellation?.Cancel();
            _storyPreviewRefreshCancellation?.Dispose();
            _storyPreviewRefreshCancellation = null;
            _storyPreviewPreloadCancellation?.Cancel();
            // 预览图缓存按“项目”保留，不随换章清空：同一项目跨章经常复用同一张背景 /
            // 角色图层，清掉就会在下一章重新解码几百毫秒。图片文件变了由缓存键里的
            // mtime / 长度负责失效（见 GetStoryPreviewImageCacheKey）。
            var projectPath = _currentProject.Path ?? string.Empty;
            if (!string.Equals(_storyPreviewImageCacheProjectPath, projectPath, StringComparison.OrdinalIgnoreCase))
            {
                _storyPreviewImageCache.Clear();
                _storyPreviewImageCacheOrder.Clear();
                _storyPreviewImageCacheProjectPath = projectPath;
            }
            ClearStoryAssetPathCache();
            _storyBgmPlaybackSuppressed = false;
            ApplyStoryTextFontSizeToUi();
            UpdateStoryEditorHeader();
            _storyEditorViewModel.AssetStatusText = _currentStoryAssetLibrary is null
                ? "当前项目未关联素材库。"
                : $"素材库：{_currentStoryAssetLibrary.Name}";

            LoadStoryDocument(chapter);
            // 语音映射与播放语种可能刚在其他页面改过；进编辑器时各读一次。
            if (_currentProject is not null)
            {
                _projectVoiceMapState = _projectTextDataService.ReadVoiceMap(_currentProject);
                LoadVoiceFileLocks(_currentProject);
                _voiceTrackSettings = _voiceTrackSettingsStore.Read(_currentProject);
            }

            // 换章后显式作废前缀状态表，不能依赖行数变化来判定。
            InvalidateStoryPersistentStateCache();
            var storyDataMigrated = NormalizeStoryCharacterCodes();
            storyDataMigrated |= SynchronizeStorySectionState();
            storyDataMigrated |= NormalizeStoryChoiceFunctionPrefixes(out var migratedChoiceNotes);
            if (storyDataMigrated)
            {
                QueueCurrentStoryDocumentSave(choiceNotes: migratedChoiceNotes);
            }

            _currentStoryRowIndex = Math.Clamp(chapter.LastEditedRowIndex, 0, _storyRows.Count - 1);
            // 打开一章就把备注读回来（一个项目一份文件）。
            LoadStoryTodos();
            _storyEditorViewModel.RefreshCommandStates();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            UpdateStoryCharacterSlotLayout();
            LoadStoryRowIntoUi();
            // 打开章节就核一次素材引用的身份指纹（见 MainWindow.Story.AssetIdentity.cs）：
            // 号还在、指向的图被换过（素材重排 / 改名 / 中间插了一张）时按记录修回来。
            VerifyAndRepairStoryAssetIdentities();
            // 顺手量一次"存盘快照"的真实耗时（日志里留一行，用来决定要不要改成增量存盘）。
            MeasureStoryDocumentSnapshotCost();

            StopAssetLibraryBgmBeforeStoryEditor();
            // 从其他分区跳进来时同步左栏选中项，否则页面切换了、导航高亮还停在旧分区。
            ShowShellPage(StoryEditorPage, StoryNavItem);
            // 进了编辑器就不再是「停在章节卡页」：清掉模式，
            // 免得之后再回到素材页时「返回」被误判（第 6 步引入的分派）。
            _chapterBrowserMode = null;
            PlayPageEntrance(StoryEditorPage);
            StoryEditorBackButton.Focus(FocusState.Programmatic);
            StoryEditorPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开章节编辑器：{chapter.Name}（{chapter.Code}）");
        }

        private void StoryEditorBodyScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            StoryEditorBodyGrid.Width = Math.Max(StoryEditorBodyMinWidth, e.NewSize.Width);
        }

        private async void CloseStoryEditorButton_Click(object sender, RoutedEventArgs e)
        {
            var chapter = _currentStoryChapter;
            PlayNegativeSound();
            try
            {
                SaveCurrentStoryRow();
                SaveCurrentChapterProgress();
                _storyEditSaveTimer?.Stop();
                await _storySaveCoordinator.FlushAsync();
            }
            catch (Exception ex)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "保存失败",
                    "未能完成保存，暂时不能关闭编辑器；请查看 Log。",
                    ex,
                    "关闭章节编辑器前保存失败。");
                return;
            }

            _storyPreviewRefreshCancellation?.Cancel();
            _storyPreviewPreloadCancellation?.Cancel();
            StopStoryEditorAudio();
            if (_currentProject is not null)
            {
                // 按钮提示写的是「返回章节列表」，就真的回章节卡页 ——
                // 以前这里回项目详情，和提示对不上，也绕过了章节卡这一层。
                ShowChapterBrowser(ChapterBrowserMode.Story);
            }
            else
            {
                ShowWorkbenchPage();
            }

            if (chapter is not null)
            {
                AppendLog(LogKind.User, $"关闭章节编辑器：{chapter.Name}（{chapter.Code}）");
            }
        }

        private void StoryDebugModeCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _isStoryDebugModeEnabled = StoryDebugModeCheckBox?.IsChecked == true;
            UpdateStoryDebugModeUi();
            AppendLog(LogKind.User, _isStoryDebugModeEnabled ? "剧情编辑器调试模式已开启。" : "剧情编辑器调试模式已关闭。");
        }

        private void UpdateStoryDebugModeUi()
        {
            if (StorySpeakerButton is not null)
            {
                StorySpeakerButton.IsReadOnly = _isStoryDebugModeEnabled;
            }

            if (StoryVoiceRow is not null)
            {
                // 语音行现在是入口：调试模式只读时不许跳页改语音。
                StoryVoiceRow.IsReadOnly = _isStoryDebugModeEnabled;
            }

            if (StoryTextTextBox is not null)
            {
                StoryTextTextBox.IsReadOnly = _isStoryDebugModeEnabled;
            }

            if (InsertStoryRowBeforeButton is not null)
            {
                InsertStoryRowBeforeButton.Visibility = _isStoryDebugModeEnabled ? Visibility.Collapsed : Visibility.Visible;
            }

            if (InsertStoryRowAfterButton is not null)
            {
                InsertStoryRowAfterButton.Visibility = _isStoryDebugModeEnabled ? Visibility.Collapsed : Visibility.Visible;
            }

            _storyEditorViewModel.RefreshCommandStates();
        }

        private bool CanEditStoryData()
        {
            if (!_isStoryDebugModeEnabled)
            {
                return true;
            }

            ShowStoryStatus(InfoBarSeverity.Informational, "调试模式只读", "关闭调试模式后才能修改剧情数据。");
            return false;
        }

        /// <summary>
        /// 整份文档的撤销快照（每一行、小节表、选项备注和分支路线）。
        /// 用于可能跨行或同时改动小节/选项结构的操作；只改当前行的操作使用
        /// <see cref="CaptureStoryRowUndoState"/>。
        /// </summary>
        private void CaptureStoryUndoState(string description)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            CompletePendingTextEdit();
            _storyEditorViewModel.UndoService.Begin(
                _storyEditorViewModel.Document,
                _currentStoryRowIndex,
                description);
        }

        /// <summary>
        /// 只记当前这一行的撤销快照（<see cref="Services.StoryUndoService.BeginRowEdit"/>）。
        ///
        /// 用在只动当前句的地方：说话人、快捷切换角色或图层、清空立绘位、重置分层。
        /// 撤销表现和整份快照完全一样（别的行根本没动），但代价是 O(1) 行。
        /// </summary>
        private void CaptureStoryRowUndoState(string description)
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            CompletePendingTextEdit();
            _storyEditorViewModel.UndoService.BeginRowEdit(
                _storyEditorViewModel.Document,
                _currentStoryRowIndex,
                description);
        }

        /// <summary>
        /// 正文输入的事务单独开始，不能先保存当前句，否则刚输入的内容会立刻失去撤销快照。
        /// </summary>
        private void CaptureStoryTextUndoState()
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            _storyEditorViewModel.UndoService.BeginRowEdit(
                _storyEditorViewModel.Document,
                _currentStoryRowIndex,
                "编辑当前句文本");
        }

        /// <summary>结束已开始的正文编辑事务，避免后续操作拿到交叉的快照。</summary>
        private void CompletePendingTextEdit()
        {
            SaveCurrentStoryRow();
            if (_storyEditorViewModel.UndoService.HasPendingRowEdit)
            {
                CommitStoryUndoState();
            }
        }

        private void CommitStoryUndoState()
        {
            if (_storyEditorViewModel.UndoService.Commit(
                    _storyEditorViewModel.Document,
                    _currentStoryRowIndex))
            {
                var change = _storyEditorViewModel.UndoService.LastUndoChange;
                AppendLog(
                    LogKind.User,
                    $"编辑器操作：{change?.Description}（变化行 {change?.ChangedRowCount ?? 0}）");
            }

            _storyTextEditUndoCaptured = false;
            UpdateStoryUndoState();
        }

        private void ClearStoryUndoStack()
        {
            _storyEditorViewModel.UndoService.Clear();
            UpdateStoryUndoState();
        }

        private void UpdateStoryUndoState()
        {
            _storyEditorViewModel.RefreshUndoState();
        }

        private void UndoStoryEditorOperation()
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            _storyEditSaveTimer?.Stop();
            SaveCurrentStoryRow();
            CommitStoryUndoState();
            if (!_storyEditorViewModel.UndoService.TryUndo(
                    _storyEditorViewModel.Document,
                    _currentStoryRowIndex,
                    out var application) || application is null)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "没有可撤回操作", "当前章节编辑器还没有可撤回的操作。");
                return;
            }

            _currentStoryRowIndex = application.RowIndex;
            _isStoryRowDirty = false;
            _storyTextEditUndoCaptured = false;
            QueueCurrentStoryDocumentSave();
            SaveCurrentChapterProgress();
            ClearStoryFunctionTips();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            LoadStoryRowIntoUi();
            UpdateStoryUndoState();
            _storyEditorViewModel.RefreshCommandStates();
            ShowStoryStatus(InfoBarSeverity.Success, "已撤回", application.Description);
            AppendLog(LogKind.User, $"撤回编辑器操作：{application.Description}");
        }

        private void RedoStoryEditorOperation()
        {
            if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
            {
                return;
            }

            _storyEditSaveTimer?.Stop();
            SaveCurrentStoryRow();
            CommitStoryUndoState();
            if (!_storyEditorViewModel.UndoService.TryRedo(
                    _storyEditorViewModel.Document,
                    _currentStoryRowIndex,
                    out var application) || application is null)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "没有可重做操作", "当前章节编辑器还没有可重做的操作。");
                return;
            }

            _currentStoryRowIndex = application.RowIndex;
            _isStoryRowDirty = false;
            _storyTextEditUndoCaptured = false;
            QueueCurrentStoryDocumentSave();
            SaveCurrentChapterProgress();
            ClearStoryFunctionTips();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            LoadStoryRowIntoUi();
            UpdateStoryUndoState();
            _storyEditorViewModel.RefreshCommandStates();
            ShowStoryStatus(InfoBarSeverity.Success, "已重做", application.Description);
            AppendLog(LogKind.User, $"重做编辑器操作：{application.Description}");
        }

        private void LoadStoryRowIntoUi(bool playMedia = true)
        {
            if (_storyRows.Count == 0)
            {
                StopStoryVoicePlayback();
                return;
            }

            ClearStoryFunctionTips();
            var hotPath = Stopwatch.StartNew();
            // 细分探针：整条"切句"的热路径阈值是 50 ms，会把 30–40 ms 的段全部藏掉；
            // 这两段各自过 15 ms 就记一行，用来回答"那 50–90 ms 到底花在字段还是检查器上"。
            var stepHotPath = Stopwatch.StartNew();
            _isLoadingStoryRow = true;
            _storyTextEditUndoCaptured = false;
            IReadOnlyList<FunctionEntry> functions = [];
            try
            {
                var row = _storyRows[_currentStoryRowIndex];
                _storyEditorViewModel.SpeakerText = GetStorySpeakerDisplayName(row.Get("TalkChar"));
                UpdateStorySpeakerButton();
                _storyEditorViewModel.StoryText = row.Get("Tesxt");
                // 所有刷新当前句的路径都会经过这里；备注要和正文一起刷，避免撤销/重做后停在上一句。
                LoadStoryTodoIntoUi();
                UpdateStoryRowIndexInput();
                var section = GetCurrentStorySection();
                EnsureStorySectionOptions(section);
                SelectStorySection(section);
                UpdateStoryEditorHeader();
                LogStoryStepHotPath("切句·字段（正文/备注/行号/小节/标题）", stepHotPath);
                stepHotPath.Restart();
                functions = GetStoryFunctions();
                UpdateStoryToolbarCurrentInfo(functions);
                LogStoryStepHotPath("切句·检查器（素材/函数/转场）", stepHotPath);
                _isStoryRowDirty = false;
            }
            finally
            {
                _isLoadingStoryRow = false;
            }

            _ = RefreshStoryPreviewAsync(refreshSpeakerInspector: false);
            // 到这里为止都是**同步**跑在 UI 线程上的（再往下是即发即忘的媒体播放）——
            // 这一段有多久，就是"切句顿一下"有多久。
            LogStoryHotPath("切句", hotPath);
            if (!playMedia)
            {
                return;
            }

            var activeRowId = _storyRows[_currentStoryRowIndex].StableId;
            if (!string.Equals(_lastStoryVoiceRowId, activeRowId, StringComparison.OrdinalIgnoreCase))
            {
                _lastStoryVoiceRowId = activeRowId;
                _ = PlayCurrentStoryVoiceFromUiAsync();
            }
            _ = ApplyCurrentStoryRowMediaAndFunctionAsync(functions);
        }

        private void UpdateStoryRowIndexInput()
        {
            _isUpdatingStoryRowIndexText = true;
            try
            {
                if (_appSettings.ShowFullStoryChapterLength)
                {
                    _storyEditorViewModel.RowIndexText = (_currentStoryRowIndex + 1).ToString();
                    _storyEditorViewModel.RowTotalText = $"/ {_storyRows.Count} 句";
                }
                else
                {
                    var sectionInfo = _storyEditorViewModel.GetCurrentSectionPositionInfo();
                    _storyEditorViewModel.RowIndexText = sectionInfo.LocalIndex.ToString();
                    _storyEditorViewModel.RowTotalText = $"/ {sectionInfo.Total} 句";
                }

            }
            finally
            {
                _isUpdatingStoryRowIndexText = false;
            }
        }

        private void SaveCurrentChapterProgress()
        {
            if (_currentStoryChapter is null)
            {
                return;
            }

            _projectWorkspaceService.SaveChapterProgress(_currentStoryChapter, _currentStoryRowIndex);
        }

        private void StoryRowIndexTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                CommitStoryRowIndexJump();
                e.Handled = true;
            }
        }

        private void StoryRowIndexTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitStoryRowIndexJump();
        }

        private void CommitStoryRowIndexJump()
        {
            if (_isUpdatingStoryRowIndexText || _storyRows.Count == 0)
            {
                return;
            }

            if (!int.TryParse(StoryRowIndexTextBox.Text.Trim(), out var rowNumber))
            {
                UpdateStoryRowIndexInput();
                return;
            }

            if (_appSettings.ShowFullStoryChapterLength)
            {
                NavigateToStoryRow(Math.Clamp(rowNumber, 1, _storyRows.Count) - 1, rebuildPersistentState: true);
                return;
            }

            var currentSection = GetCurrentStorySection();
            var sectionIndexes = Enumerable.Range(0, _storyRows.Count)
                .Where(index => GetStorySectionAtRowIndex(index) == currentSection)
                .ToList();
            if (sectionIndexes.Count == 0)
            {
                UpdateStoryRowIndexInput();
                return;
            }

            var targetLocalIndex = Math.Clamp(rowNumber, 1, sectionIndexes.Count) - 1;
            NavigateToStoryRow(sectionIndexes[targetLocalIndex], rebuildPersistentState: true);
        }

        private void NavigateToStoryRow(
            int targetIndex,
            bool rebuildPersistentState)
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            targetIndex = Math.Clamp(targetIndex, 0, _storyRows.Count - 1);
            SaveCurrentStoryRow();
            // 备注也要跟着存一次：打完备注立刻点别的行时，debounce 那一拍可能还没到 ——
            // 不在这里存的话那段文字就丢了（"一句话都存不了"的另一种表现）。
            SaveStoryTodosIfDirty();
            if (targetIndex == _currentStoryRowIndex)
            {
                UpdateStoryRowIndexInput();
                return;
            }

            var previousRowIndex = _currentStoryRowIndex;
            _currentStoryRowIndex = targetIndex;
            SaveCurrentChapterProgress();
            AppendLog(
                LogKind.User,
                $"切换当前句：第 {previousRowIndex + 1} 句 → 第 {targetIndex + 1} 句（{StorySectionDisplay.FormatName(GetCurrentStorySection())}）");
            _storyEditorViewModel.RefreshCommandStates();
            if (rebuildPersistentState)
            {
                RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            }

            LoadStoryRowIntoUi();
        }

        private void NavigatePreviousStoryRow()
        {
            if (_storyRows.Count == 0 || _currentStoryRowIndex <= 0)
            {
                return;
            }

            NavigateToStoryRow(
                _currentStoryRowIndex - 1,
                rebuildPersistentState: true);
        }

        private void NavigateStorySection(int direction)
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            var orderedSections = Enumerable.Range(0, _storyRows.Count)
                .Select(index => new
                {
                    Section = GetStorySectionAtRowIndex(index),
                    FirstRowIndex = index
                })
                .GroupBy(item => item.Section)
                .Select(group => group.First())
                .OrderBy(item => item.FirstRowIndex)
                .ToList();
            if (orderedSections.Count <= 1)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "没有其他小节", "当前章节只有一个小节。");
                return;
            }

            var currentSection = GetCurrentStorySection();
            var currentSectionIndex = orderedSections.FindIndex(item => item.Section == currentSection);
            if (currentSectionIndex < 0)
            {
                currentSectionIndex = 0;
            }

            var targetSectionIndex = currentSectionIndex + Math.Sign(direction);
            if (targetSectionIndex < 0)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "已经是第一个小节", "没有更前面的小节。");
                return;
            }

            if (targetSectionIndex >= orderedSections.Count)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "已经是最后一个小节", "没有更后面的小节。");
                return;
            }

            NavigateToStoryRow(orderedSections[targetSectionIndex].FirstRowIndex, rebuildPersistentState: true);
        }

        private void NavigateNextStoryRow()
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            SaveCurrentStoryRow();
            if (_currentStoryRowIndex >= _storyRows.Count - 1)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "已经是最后一句", "“下一句”只负责导航，不会自动创建新句子。");
                _storyEditorViewModel.RefreshCommandStates();
                return;
            }

            var result = _storyEditorService.MoveNext(_storyRows, _storyRowSections, _currentStoryRowIndex);
            var previousRowIndex = _currentStoryRowIndex;
            _currentStoryRowIndex = result.RowIndex;
            SaveCurrentChapterProgress();
            AppendLog(
                LogKind.User,
                $"切换当前句：第 {previousRowIndex + 1} 句 → 第 {result.RowIndex + 1} 句（{StorySectionDisplay.FormatName(GetCurrentStorySection())}）");
            _storyEditorViewModel.RefreshCommandStates();
            LoadStoryRowIntoUi();
        }

        private void InsertStoryRowBefore()
        {
            InsertStoryRow(insertAfter: false);
        }

        private void InsertStoryRowAfter()
        {
            InsertStoryRow(insertAfter: true);
        }

        private void InsertStoryRow(bool insertAfter)
        {
            if (_storyRows.Count == 0 || _currentStoryDocumentPath is null)
            {
                return;
            }

            if (_isStoryDebugModeEnabled)
            {
                ShowStoryStatus(InfoBarSeverity.Informational, "调试模式", "调试模式下已隐藏插入功能。");
                return;
            }

            SaveCurrentStoryRow();
            CaptureStoryUndoState(insertAfter ? "向右插入一句" : "向左插入一句");
            var result = insertAfter
                ? _storyEditorService.InsertAfterCurrent(_storyRows, _storyRowSections, _currentStoryRowIndex)
                : _storyEditorService.InsertAtCurrent(_storyRows, _storyRowSections, _currentStoryRowIndex);
            _currentStoryRowIndex = result.RowIndex;
            QueueCurrentStoryDocumentSave();
            SaveCurrentChapterProgress();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            _storyEditorViewModel.RefreshCommandStates();
            LoadStoryRowIntoUi();
            ShowStoryStatus(
                InfoBarSeverity.Success,
                insertAfter ? "已右插入" : "已左插入",
                insertAfter ? "新句子已插入原句右侧。" : "新句子已插入原句左侧，后面的剧情已顺延。");
        }

        private void StoryEditorPage_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (StoryEditorPage.Visibility != Visibility.Visible)
            {
                return;
            }

            var properties = e.GetCurrentPoint(StoryEditorPage).Properties;
            if (properties.IsXButton1Pressed)
            {
                NavigateNextStoryRow();
                e.Handled = true;
            }
            else if (properties.IsXButton2Pressed)
            {
                NavigatePreviousStoryRow();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 删除当前句。
        ///
        /// 窗口这边只做"界面该做的事"：问一句能不能改、进撤销栈、把 Service 算好的结果
        /// 落进保存队列并刷新界面。那一串连带规则
        ///（小节锚点顺延 → 选项备注剪枝 → 补小节号空洞 → Choice 名迁移）在
        /// <see cref="StoryEditorService.DeleteCurrentRowWithRepair"/> —— 顺序是硬约束，
        /// **别在这里重排**（改错顺序会留下悬空锚点或错位的选项名，症状要到同步时才露出来）。
        /// </summary>
        private void DeleteCurrentStoryRow()
        {
            if (!CanEditStoryData() || _storyRows.Count == 0 || _currentStoryDocumentPath is null)
            {
                return;
            }

            CaptureStoryUndoState("删除当前句");
            var result = _storyEditorService.DeleteCurrentRowWithRepair(
                _storyEditorViewModel.Document,
                _currentStoryRowIndex,
                _currentStoryChapter?.Code,
                _currentProject?.Code);
            _currentStoryRowIndex = result.RowIndex;
            QueueCurrentStoryDocumentSave(choiceNotes: result.MigratedChoiceNotes);
            SaveCurrentChapterProgress();
            RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
            _storyEditorViewModel.RefreshCommandStates();
            LoadStoryRowIntoUi();
            if (result.SectionAnchorsRepointed)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "小节锚点已顺延",
                    "选项跳转 / 自定义跳转原来指向这一句，已改指向接替的那一句。");
            }
            else if (result.SectionsRenumbered)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Informational,
                    "小节已重排",
                    "这一节被删空了，后面的小节号往前补了一位，Choice 函数名已跟着更新。");
            }
        }

    }
}
