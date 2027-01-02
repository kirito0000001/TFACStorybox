using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GalExcleTools
{
    /// <summary>
    /// 章节详情页（2026-12-23）：章节卡右键进入，整页样式照项目概览的详情页。
    ///
    /// <para>三个分区共用同一套页面壳（封面背景 / 左侧点封面返回 / 右栏位置），
    /// 只按分区切换右栏：剧情放章节信息与剧情操作，语音 / 本地化只放各自的操作。</para>
    /// </summary>
    public sealed partial class MainWindow
    {
        private ChapterBrowserMode? _chapterDetailMode;
        private ChapterInfo? _chapterDetailChapter;

        /// <summary>章节卡右键（或菜单键）打开章节详情；左键点击照旧直达各分区页面。</summary>
        private void AttachChapterCardDetailRequest(Button card, ChapterInfo chapter, ChapterBrowserMode mode)
        {
            void Open()
            {
                // 同一次右键通常 ContextRequested 与 RightTapped 都会来：页面已经打开就不再重复。
                if (ChapterDetailPage.Visibility == Visibility.Visible)
                {
                    return;
                }

                ShowChapterDetail(chapter, mode);
            }

            card.ContextRequested += (_, args) =>
            {
                args.Handled = true;
                Open();
            };
            card.RightTapped += (_, args) =>
            {
                args.Handled = true;
                Open();
            };
        }

        private void ShowChapterDetail(ChapterInfo chapter, ChapterBrowserMode mode)
        {
            if (_currentProject is null)
            {
                return;
            }

            _chapterDetailMode = mode;
            _chapterDetailChapter = chapter;
            // 不在章节卡页了；返回时按原分区重新进章节卡页。
            _chapterBrowserMode = null;
            _workbenchReturnPage = WorkbenchReturnPage.ChapterBrowser;

            if (mode == ChapterBrowserMode.Voice)
            {
                // 台本页是语音分区更深的一层；回到章节详情就说明已经离开台本。
                UpdateProjectViewState(state => state.VoiceScriptOpen = false);
            }

            ApplyChapterDetailMode(mode);
            ApplyChapterDetailChapter(chapter);
            ShowShellPage(ChapterDetailPage, GetChapterBrowserNavItem(mode));
            PlayPageEntrance(ChapterDetailPage);
            ChapterDetailCoverSurface.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开章节详情：{chapter.Name}（{chapter.Code}）");
        }

        private NavigationViewItem GetChapterBrowserNavItem(ChapterBrowserMode mode)
        {
            return mode switch
            {
                ChapterBrowserMode.Story => StoryNavItem,
                ChapterBrowserMode.Voice => VoiceNavItem,
                _ => LocalizationNavItem
            };
        }

        private void ApplyChapterDetailMode(ChapterBrowserMode mode)
        {
            ChapterDetailStoryPanel.Visibility = mode == ChapterBrowserMode.Story
                ? Visibility.Visible
                : Visibility.Collapsed;
            ChapterDetailVoicePanel.Visibility = mode == ChapterBrowserMode.Voice
                ? Visibility.Visible
                : Visibility.Collapsed;
            ChapterDetailLocalizationPanel.Visibility = mode == ChapterBrowserMode.Localization
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (mode == ChapterBrowserMode.Localization)
            {
                // 本地化语种记在项目浏览位置里；详情页不依赖本地化文本页已经打开。
                var savedLanguage = ReadProjectViewState().LocalizationLanguage;
                if (!string.IsNullOrWhiteSpace(savedLanguage))
                {
                    _selectedLocalizationLanguage = savedLanguage;
                }

                ChapterDetailSwitchLanguageRow.Value = _selectedLocalizationLanguage;
            }
        }

        private void ApplyChapterDetailChapter(ChapterInfo chapter)
        {
            if (string.IsNullOrWhiteSpace(chapter.CoverPath))
            {
                ChapterDetailCoverImage.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            else
            {
                _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                    ChapterDetailCoverImage,
                    chapter.CoverPath);
            }

            ChapterDetailNameRow.Value = chapter.Name;
            ChapterDetailCodeRow.Value = chapter.Code;
            ChapterDetailTypeRow.Value = ChapterTypes.Options
                .FirstOrDefault(option => option.Kind == chapter.Type)?.DisplayName ?? chapter.Type;
            ChapterDetailLastEditedRow.Value = chapter.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
            ChapterDetailClearCoverRow.Visibility = string.IsNullOrWhiteSpace(chapter.CoverPath)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void ChapterDetailCoverSurface_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_chapterDetailMode is not { } mode)
            {
                return;
            }

            _chapterDetailMode = null;
            _chapterDetailChapter = null;
            ShowChapterBrowser(mode, preserveScroll: true);
        }

        private void ReloadChapterDetailFromDisk()
        {
            if (_chapterDetailChapter is not { } chapter || !Directory.Exists(chapter.Path))
            {
                return;
            }

            try
            {
                var refreshed = _projectWorkspaceService.ReadChapterInfo(chapter.Path, _currentProject?.Code);
                _chapterDetailChapter = refreshed;
                ApplyChapterDetailChapter(refreshed);
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Warning, "刷新章节详情失败。", ex);
            }
        }

        // ---------------- 剧情：章节信息与操作 ----------------

        private async void ChapterDetailNameRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter)
            {
                return;
            }

            var name = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
                "修改章节名称",
                "章节名称",
                chapter.Name,
                PlaceholderText: "例如：第一章 雨夜",
                PrimaryButtonText: "确定",
                CloseButtonText: "取消"));
            if (name is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法修改章节名称", "章节名称不能为空。");
                AppendLog(LogKind.Warning, "章节名称不能为空。");
                return;
            }

            if (string.Equals(name, chapter.Name, StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                var updated = _projectWorkspaceService.UpdateChapterName(chapter, name);
                _chapterDetailChapter = updated;
                ApplyChapterDetailChapter(updated);
                ShowChapterStatus(InfoBarSeverity.Success, "章节名称已修改", updated.Name);
                AppendLog(LogKind.User, $"修改章节名称：{chapter.Code} {chapter.Name} -> {updated.Name}");
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "修改章节名称失败", ex.Message);
                AppendLog(LogKind.Error, "修改章节名称失败。", ex);
            }
        }

        private async void ChapterDetailTypeRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter || _currentProject is not { } project)
            {
                return;
            }

            var selectedType = await ShowChapterTypePickerAsync("修改章节类型", chapter.Type);
            if (selectedType is null)
            {
                return;
            }

            if (string.Equals(selectedType.Kind, chapter.Type, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var oldTypeName = ChapterTypes.Options
                .FirstOrDefault(option => string.Equals(option.Kind, chapter.Type, StringComparison.OrdinalIgnoreCase))?.DisplayName
                ?? chapter.Type;
            var chapters = _projectWorkspaceService.GetChapters(project);
            var oldIsMainline = ChapterCodeService.IsMainlineType(chapter.Type);
            var newIsMainline = ChapterCodeService.IsMainlineType(selectedType.Kind);
            if (!ChapterCodeService.TryParse(chapter, project.Code, out var oldParts))
            {
                ShowChapterStatus(InfoBarSeverity.Error, "修改章节类型失败", "当前章节代号不符合新格式，无法自动修改类型。");
                AppendLog(LogKind.Error, $"修改章节类型失败：章节代号格式不对（{chapter.Code}）。");
                return;
            }

            string newCode;
            string? customCodeMemory;
            if (oldIsMainline == newIsMainline)
            {
                // 同是主线 / 同是非主线：只自动换类型字母，顺序号和小数位都不动。
                if (!ChapterCodeService.TryBuildCode(
                        project.Code,
                        selectedType.Kind,
                        oldParts.Sequence,
                        oldParts.HasProjectCodePrefix,
                        oldParts.CustomCode,
                        out newCode,
                        out var formatError))
                {
                    ShowChapterStatus(InfoBarSeverity.Error, "修改章节类型失败", formatError ?? "章节代号格式不对。");
                    AppendLog(LogKind.Warning, $"修改章节类型失败：{formatError}");
                    return;
                }

                customCodeMemory = oldParts.CustomCode ?? chapter.CustomCode;
            }
            else
            {
                // 跨主线 / 非主线：顺序号的整数/小数格式也要换，接着弹代号弹窗让用户确认。
                var initialSequence = ChapterCodeService.GetNextAutoSequence(project, selectedType.Kind, chapters, chapter);
                if (initialSequence is null)
                {
                    ShowChapterStatus(
                        InfoBarSeverity.Warning,
                        "无法修改章节类型",
                        "非主线章节必须是主线号后的小数；当前没有可用的主线章节。");
                    return;
                }

                var result = await ShowChapterCodeDialogAsync(
                    project,
                    chapters,
                    chapter,
                    selectedType.Kind,
                    initialSequence,
                    oldParts.HasProjectCodePrefix,
                    oldParts.CustomCode is not null,
                    oldParts.CustomCode ?? chapter.CustomCode,
                    "修改章节类型 · 确认章节代号");
                if (result is null)
                {
                    return;
                }

                newCode = result.Code;
                customCodeMemory = result.RememberedCustomCode;
            }

            var updated = ApplyChapterIdentityChange(
                chapter,
                newCode,
                selectedType.Kind,
                customCodeMemory,
                "修改章节类型失败");
            if (updated is null)
            {
                return;
            }

            ShowChapterStatus(InfoBarSeverity.Success, "章节类型已修改", $"{selectedType.DisplayName}（{updated.Code}）");
            AppendLog(
                LogKind.User,
                $"修改章节类型：{chapter.Name}（{chapter.Code}）{oldTypeName} -> {selectedType.DisplayName}，章节代号 -> {updated.Code}");
        }

        /// <summary>代号行：拼接代号弹窗，只有顺序号可直接改。</summary>
        private async void ChapterDetailCodeRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter || _currentProject is not { } project)
            {
                return;
            }

            var chapters = _projectWorkspaceService.GetChapters(project);
            if (!ChapterCodeService.TryParse(chapter, project.Code, out var parts))
            {
                ShowChapterStatus(InfoBarSeverity.Error, "无法修改章节代号", "当前章节代号不符合新格式，无法在这里修改。");
                AppendLog(LogKind.Error, $"无法修改章节代号：格式不对（{chapter.Code}）。");
                return;
            }

            var result = await ShowChapterCodeDialogAsync(
                project,
                chapters,
                chapter,
                chapter.Type,
                parts.Sequence,
                parts.HasProjectCodePrefix,
                parts.CustomCode is not null,
                parts.CustomCode ?? chapter.CustomCode,
                "修改章节代号");
            if (result is null)
            {
                return;
            }

            if (string.Equals(result.Code, chapter.Code, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(result.RememberedCustomCode ?? string.Empty, chapter.CustomCode ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }

            var updated = ApplyChapterIdentityChange(
                chapter,
                result.Code,
                chapter.Type,
                result.RememberedCustomCode,
                "修改章节代号失败");
            if (updated is null)
            {
                return;
            }

            ShowChapterStatus(InfoBarSeverity.Success, "章节代号已修改", updated.Code);
            AppendLog(LogKind.User, $"修改章节代号：{chapter.Name}（{chapter.Code} -> {updated.Code}）");
        }

        private void ChapterDetailOpenStoryRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                OpenStoryEditorFromUi(chapter);
            }
        }

        private async void ChapterDetailChoiceManagerRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await ShowChapterChoiceManagerAsync(chapter);
            }
        }

        private async void ChapterDetailCheckRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await ShowChapterCheckAsync(chapter);
            }
        }

        private async void ChapterDetailAiFillRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await ShowAiStoryFillWorkflowAsync(chapter);
            }
        }

        private async void ChapterDetailImportSectionsRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await ImportStorySectionsFromUiAsync(chapter);
            }
        }

        private async void ChapterDetailChangeCoverRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter)
            {
                return;
            }

            var selectedPath = await PickThumbnailPathAsync();
            if (selectedPath is null)
            {
                return;
            }

            try
            {
                var updated = _projectWorkspaceService.UpdateChapterCover(chapter, selectedPath);
                _chapterDetailChapter = updated;
                ApplyChapterDetailChapter(updated);
                ShowChapterStatus(InfoBarSeverity.Success, "已设置章节海报封面", chapter.Name);
                AppendLog(LogKind.User, $"已设置章节海报封面：{chapter.Name}（{chapter.Code}）<- {Path.GetFileName(selectedPath)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "设置章节海报封面失败", ex.Message);
                AppendLog(LogKind.Error, "设置章节海报封面失败。", ex);
            }
        }

        private async void ChapterDetailClearCoverRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter)
            {
                return;
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "清除海报封面",
                $"确定清除章节 {chapter.Name}（{chapter.Code}）的海报封面吗？章节卡会恢复默认封面。",
                PrimaryButtonText: "清除",
                CloseButtonText: "取消"));
            if (!confirmed)
            {
                return;
            }

            try
            {
                var updated = _projectWorkspaceService.UpdateChapterCover(chapter, null);
                _chapterDetailChapter = updated;
                ApplyChapterDetailChapter(updated);
                ShowChapterStatus(InfoBarSeverity.Success, "已清除章节海报封面", chapter.Name);
                AppendLog(LogKind.User, $"清除章节海报封面：{chapter.Name}（{chapter.Code}）");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "清除章节海报封面失败", ex.Message);
                AppendLog(LogKind.Error, "清除章节海报封面失败。", ex);
            }
        }

        private async void ChapterDetailBackupRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await BackupChapterFromUiAsync(chapter);
            }
        }

        private async void ChapterDetailRestoreRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter)
            {
                return;
            }

            await RestoreChapterFromUiAsync(chapter);
            ReloadChapterDetailFromDisk();
        }

        private async void ChapterDetailRepairRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                await RepairChapterIndexesFromUiAsync(chapter);
            }
        }

        private async void ChapterDetailDeleteRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter)
            {
                return;
            }

            if (!await DeleteChapterFromUiAsync(chapter))
            {
                return;
            }

            _chapterDetailMode = null;
            _chapterDetailChapter = null;
            ShowChapterBrowser(ChapterBrowserMode.Story);
        }

        // ---------------- 语音 / 本地化：各自的操作 ----------------

        private void ChapterDetailOpenVoiceRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                OpenProjectTextTool(ProjectTextToolMode.Voice, chapter);
            }
        }

        private async void ChapterDetailVoiceSettingsRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter || _currentProject is null)
            {
                return;
            }

            if (!await PrepareVoiceTextToolDetailContextAsync(chapter))
            {
                return;
            }

            // 读数据期间用户可能已经离开详情页；别在别的页面上再弹设置窗。
            if (ChapterDetailPage.Visibility != Visibility.Visible)
            {
                return;
            }

            await ShowProjectTextToolVoiceSettingsAsync();
        }

        private async void ChapterDetailVoiceCheckRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter ||
                !PrepareVoiceProcessingDetailContext(chapter))
            {
                return;
            }

            await CheckVoiceLoudnessWithBusyOverlayAsync();
        }

        private async void ChapterDetailVoiceNormalizeRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is not { } chapter ||
                !PrepareVoiceProcessingDetailContext(chapter))
            {
                return;
            }

            await NormalizeVoiceLoudnessWithBusyOverlayAsync();
        }

        /// <summary>
        /// 语音设置弹窗要列「本章说话人」，它读的是语音页的数据；
        /// 这里把同一套数据准备好，但不切换到语音页（详情页右栏不动）。
        /// </summary>
        private async Task<bool> PrepareVoiceTextToolDetailContextAsync(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                return false;
            }

            _selectedVoiceChapter = chapter;
            _selectedTextToolChapter = chapter;
            _projectTextToolMode = ProjectTextToolMode.Voice;
            // 和 OpenProjectTextTool 一样：角色目录缓存可能刚在素材页改过。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;

            try
            {
                ShowProjectTextToolLoadingState();
                if (!await LoadProjectTextRowsForToolAsync())
                {
                    return false;
                }

                // 设置弹窗只需要语种设置与角色目录，不渲染隐藏的语音表。
                LoadVoiceTrackSettingsForCurrentChapter();
                _speakerDirectory = BuildSpeakerDirectory();
                _speakerBrushCache.Clear();
                return true;
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "无法准备语音设置", ex.Message);
                AppendLog(LogKind.Error, "准备语音设置失败。", ex);
                return false;
            }
        }

        /// <summary>
        /// 检查 DB / 规整语音只需要当前章、当前语种和语音映射；
        /// 不读整份文本工具页，也照常用 mapping 保护"孤儿清理"不误删。
        /// </summary>
        private bool PrepareVoiceProcessingDetailContext(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                return false;
            }

            _selectedVoiceChapter = chapter;
            _selectedTextToolChapter = chapter;
            _projectTextToolMode = ProjectTextToolMode.Voice;

            try
            {
                _voiceTrackSettings = _voiceTrackSettingsStore.Read(_currentProject);
                _projectVoiceMapState = _projectTextDataService.ReadVoiceMap(_currentProject);
                LoadVoiceFileLocks(_currentProject);
                _chapterVoiceLoudness.Clear();
                PrefillVoiceLoudnessFromCache();
                return true;
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "无法准备语音操作", ex.Message);
                AppendLog(LogKind.Error, "准备语音操作失败。", ex);
                return false;
            }
        }

        private void ChapterDetailOpenLocalizationRow_Click(object sender, RoutedEventArgs e)
        {
            if (_chapterDetailChapter is { } chapter)
            {
                OpenProjectTextTool(ProjectTextToolMode.Localization, chapter);
            }
        }

        private async void ChapterDetailSwitchLanguageRow_Click(object sender, RoutedEventArgs e)
        {
            if (!await SwitchProjectTextToolLanguageAsync())
            {
                return;
            }

            ChapterDetailSwitchLanguageRow.Value = _selectedLocalizationLanguage;
            ShowChapterStatus(InfoBarSeverity.Success, "目标语言已切换", _selectedLocalizationLanguage);
            AppendLog(LogKind.User, $"切换本地化目标语言：{_selectedLocalizationLanguage}");
        }
    }
}
