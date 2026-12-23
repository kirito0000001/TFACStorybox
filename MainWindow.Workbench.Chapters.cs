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
        /// <summary>
        /// 章节卡面：规格照项目概览的项目卡（CardShell、16:9 封面、居中章节名），
        /// 宽度由章节卡页按一行 4 张算。没设封面用默认图占位；
        /// 悬停提示里放章节代号、类型和未关闭 Issue 数。
        /// </summary>
        private Button CreateChapterCoverCard(ChapterInfo chapter, double cardWidth)
        {
            var imageHeight = Math.Round(cardWidth * 9d / 16d);
            var cover = new Image
            {
                Width = cardWidth - 16,
                Height = imageHeight,
                Stretch = Stretch.UniformToFill
            };

            if (string.IsNullOrWhiteSpace(chapter.CoverPath))
            {
                cover.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            else
            {
                _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                    cover,
                    chapter.CoverPath,
                    ProjectThumbnailDecodePixelWidth);
            }

            var content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Children =
                {
                    cover,
                    CreateCenteredCardTitle(chapter.Name)
                }
            };

            var cardHeight = imageHeight + ProjectCardCaptionHeight + 16;
            var card = CardShell.CreateCardShell(
                cardWidth,
                cardHeight,
                new Thickness(8),
                chapter,
                content);

            var typeName = ChapterTypes.Options.FirstOrDefault(option => option.Kind == chapter.Type)?.DisplayName ?? chapter.Type;
            ToolTipService.SetToolTip(
                card,
                BuildChapterCardToolTip(chapter, $"{chapter.Name}{Environment.NewLine}{typeName} · {chapter.Code}"));

            return card;
        }

        private Button CreateChapterCard(ChapterInfo chapter, double cardWidth)
        {
            var card = CreateChapterCoverCard(chapter, cardWidth);
            card.Click += (_, _) => OpenStoryEditorFromUi(chapter);
            AttachChapterCardDetailRequest(card, chapter, ChapterBrowserMode.Story);
            return card;
        }

        private async Task CreateChapterFromUiAsync()
        {
            if (_isCreatingChapter)
            {
                return;
            }

            _isCreatingChapter = true;
            try
            {
                await CreateChapterAsync();
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "创建章节失败", ex.Message);
                AppendLog(LogKind.Error, "创建章节失败。", ex);
            }
            finally
            {
                _isCreatingChapter = false;
            }
        }

        private async Task CreateChapterAsync()
        {
            if (_currentProject is not { } project)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法创建章节", "请先打开一个项目。");
                return;
            }

            var chapters = _projectWorkspaceService.GetChapters(project);
            var selectedType = await ShowChapterTypePickerAsync("新建章节 · 选择类型", ChapterKind.MainThread);
            if (selectedType is null)
            {
                return;
            }

            var initialSequence = ChapterCodeService.GetNextAutoSequence(project, selectedType.Kind, chapters, excludeChapter: null);
            if (initialSequence is null)
            {
                ShowChapterStatus(
                    InfoBarSeverity.Warning,
                    "无法创建章节",
                    "非主线章节必须是主线号后的小数；请先创建主线章节。");
                return;
            }

            var codeResult = await ShowChapterCodeDialogAsync(
                project,
                chapters,
                null,
                selectedType.Kind,
                initialSequence,
                true,
                false,
                null,
                "新建章节 · 选择章节代号");
            if (codeResult is null)
            {
                return;
            }

            ChapterInfo chapter;
            try
            {
                chapter = _projectWorkspaceService.CreateChapter(
                    project,
                    new ChapterEditorInput(
                        ChapterCodeService.DefaultNewChapterName,
                        codeResult.Code,
                        selectedType.Kind,
                        codeResult.RememberedCustomCode));
                _storyDocumentRepository.Save(chapter, StoryDocument.CreateEmpty());
            }
            catch (IOException ex)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法创建章节", ex.Message);
                AppendLog(LogKind.Warning, $"无法创建章节：{ex.Message}");
                return;
            }

            AppendLog(LogKind.User, $"创建章节：{ChapterCodeService.DefaultNewChapterName}（{chapter.Code}）");
            ShowChapterDetail(chapter, ChapterBrowserMode.Story);
            ShowChapterStatus(
                InfoBarSeverity.Success,
                "章节已创建",
                $"{ChapterCodeService.DefaultNewChapterName}（{chapter.Code}）");
        }

        private async Task<bool> DeleteChapterFromUiAsync(ChapterInfo chapter)
        {
            try
            {
                return await DeleteChapterAsync(chapter);
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "删除章节失败", ex.Message);
                AppendLog(LogKind.Error, "删除章节失败。", ex);
                return false;
            }
        }

        private async Task<bool> DeleteChapterAsync(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法删除章节", "请先打开一个项目。");
                return false;
            }

            if (ChapterCodeService.TryParse(chapter, _currentProject.Code, out var chapterParts) &&
                chapterParts.Minor is null)
            {
                var dependents = new List<ChapterInfo>();
                foreach (var other in _projectWorkspaceService.GetChapters(_currentProject))
                {
                    if (string.Equals(other.Code, chapter.Code, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (ChapterCodeService.TryParse(other, _currentProject.Code, out var otherParts) &&
                        otherParts.Minor.HasValue &&
                        otherParts.Major == chapterParts.Major)
                    {
                        dependents.Add(other);
                    }
                }

                if (dependents.Count > 0)
                {
                    var names = string.Join("、", dependents.Take(3).Select(item => $"{item.Name}（{item.Code}）"));
                    ShowChapterStatus(
                        InfoBarSeverity.Warning,
                        "无法删除章节",
                        $"还有 {dependents.Count} 个非主线章节挂在这条主线后（{names}{(dependents.Count > 3 ? " 等" : string.Empty)}）；请先处理它们。");
                    AppendLog(LogKind.Warning, $"无法删除章节：{chapter.Name}（{chapter.Code}）后面还有非主线章节。");
                    return false;
                }
            }

            var confirmed = await ShowDeleteConfirmDialogAsync("删除章节", $"确定删除章节 {chapter.Name}（{chapter.Code}）吗？这会删除整个章节文件夹。");
            if (!confirmed)
            {
                return false;
            }

            _projectWorkspaceService.DeleteChapter(chapter);
            LoadChapters(_currentProject);
            ShowChapterStatus(InfoBarSeverity.Success, "章节已删除", $"{chapter.Name}（{chapter.Code}）");
            AppendLog(LogKind.User, $"删除章节：{chapter.Name}（{chapter.Code}）");
            return true;
        }

        private async Task BackupChapterFromUiAsync(ChapterInfo chapter)
        {
            try
            {
                var note = await ShowBackupNoteDialogAsync("备份章节", $"{chapter.Name}（{chapter.Code}）");
                if (note is null)
                {
                    return;
                }

                var backup = await ShowFolderBackupProgressDialogAsync(
                    "正在备份章节",
                    $"{chapter.Name}（{chapter.Code}）",
                    progress => Task.Run(() => _folderBackupService.CreateBackup(chapter.Path, ChapterBackupsFolderName, chapter.Code, note, progress, GetGlobalProgressCancellationToken())));
                ShowChapterStatus(InfoBarSeverity.Success, "章节已备份", $"{chapter.Name}（{chapter.Code}）\n{backup.DisplayName}");
                AppendLog(LogKind.User, $"备份章节：{chapter.Name}（{chapter.Code}）-> {backup.Path}");
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "备份章节失败", ex.Message);
                AppendLog(LogKind.Error, "备份章节失败。", ex);
            }
        }

        private async Task RestoreChapterFromUiAsync(ChapterInfo chapter)
        {
            try
            {
                if (_currentProject is null)
                {
                    ShowChapterStatus(InfoBarSeverity.Warning, "无法还原章节", "请先打开一个项目。");
                    return;
                }

                var backups = _folderBackupService.GetBackups(chapter.Path, ChapterBackupsFolderName);
                if (backups.Count == 0)
                {
                    ShowChapterStatus(InfoBarSeverity.Warning, "没有可还原的备份", "这个章节还没有创建过备份。");
                    return;
                }

                var selectedBackup = await ShowFolderRestoreDialogAsync("还原章节", $"{chapter.Name}（{chapter.Code}）", backups);
                if (selectedBackup is null)
                {
                    return;
                }

                _folderBackupService.Restore(chapter.Path, ChapterBackupsFolderName, selectedBackup);
                LoadChapters(_currentProject);
                ShowChapterStatus(InfoBarSeverity.Success, "章节已还原", $"{chapter.Name}（{chapter.Code}）\n{selectedBackup.DisplayName}");
                AppendLog(LogKind.User, $"还原章节：{chapter.Name}（{chapter.Code}）<- {selectedBackup.Path}");
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "还原章节失败", ex.Message);
                AppendLog(LogKind.Error, "还原章节失败。", ex);
            }
        }

        private async Task RepairChapterIndexesFromUiAsync(ChapterInfo chapter)
        {
            try
            {
                var project = FindProjectForChapter(chapter);
                if (project is null)
                {
                    ShowChapterStatus(InfoBarSeverity.Warning, "无法修复章节", "没有找到这个章节所属的工作台项目。");
                    return;
                }

                var assetLibrary = ResolveProjectAssetLibrary(project);
                if (assetLibrary is null)
                {
                    ShowChapterStatus(InfoBarSeverity.Warning, "无法修复章节", "这个章节所属项目没有可用的绑定素材库。");
                    return;
                }

                var scanResult = await ShowChapterRepairProgressDialogAsync(
                    "正在检查章节索引",
                    chapter,
                    progress => Task.Run(() => _chapterRepairService.Scan(project, chapter, BuildChapterRepairAssetContext(assetLibrary), repair: false, progress)));
                // 先过一遍"素材引用身份指纹"（记录 vs 现状）。这块**要用户在窗口里决定**
                //（能按记录修回的 / 记录里名字已经不在的，处理方式不一样），
                // 所以放在自动修复之前，而不是替用户做决定。
                if (await RepairStoryAssetIdentitiesAsync(chapter, assetLibrary) >= 0)
                {
                    // 处理窗口可能改了文档（修回或重记），重新扫一遍才知道最新状态。
                    scanResult = await ShowChapterRepairProgressDialogAsync(
                        "正在检查章节索引",
                        chapter,
                        progress => Task.Run(() => _chapterRepairService.Scan(project, chapter, BuildChapterRepairAssetContext(assetLibrary), repair: false, progress)));
                }

                if (scanResult.IssueCount == 0)
                {
                    ShowChapterStatus(InfoBarSeverity.Success, "章节索引正常", $"{chapter.Name}（{chapter.Code}）没有发现错开的素材索引。");
                    return;
                }

                var shouldRepair = await ShowChapterRepairResultDialogAsync(scanResult);
                if (!shouldRepair)
                {
                    ShowChapterStatus(InfoBarSeverity.Warning, "章节索引有异常", $"发现 {scanResult.IssueCount} 处需要注意的数据，尚未改动。");
                    return;
                }

                var repairResult = await ShowChapterRepairProgressDialogAsync(
                    "正在修复章节索引",
                    chapter,
                    progress => Task.Run(() => _chapterRepairService.Scan(project, chapter, BuildChapterRepairAssetContext(assetLibrary), repair: true, progress)));
                RefreshOpenStoryRowsAfterIndexSync(repairResult.ChangedCsvPaths);
                ShowChapterStatus(
                    repairResult.FixedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    repairResult.FixedCount > 0 ? "章节索引已修复" : "没有可自动修复项",
                    $"发现 {repairResult.IssueCount} 处异常，自动修复 {repairResult.FixedCount} 处。其余项目需要手动确认。");
                AppendLog(LogKind.User, $"修复章节索引：{chapter.Name}（{chapter.Code}），自动修复 {repairResult.FixedCount} 处。");
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "修复章节失败", ex.Message);
                AppendLog(LogKind.Error, "修复章节索引失败。", ex);
            }
        }

        private ProjectInfo? FindProjectForChapter(ChapterInfo chapter)
        {
            return _currentProject is not null && IsPathInsideDirectory(chapter.Path, _currentProject.Path)
                ? _currentProject
                : GetProjects().FirstOrDefault(project => IsPathInsideDirectory(chapter.Path, project.Path));
        }

        private ChapterRepairAssetContext BuildChapterRepairAssetContext(AssetLibraryInfo assetLibrary)
        {
            var characters = GetCharactersForAssetLibrary(assetLibrary);
            return ChapterRepairService.BuildAssetContext(
                characters,
                ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary)).Count,
                AudioAssetService.GetFilePaths(GetMusicFolderPath(assetLibrary)).Count,
                AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(assetLibrary)).Count,
                _characterFilterService.Read(assetLibrary).Count);
        }

        private async Task ImportStorySectionsFromUiAsync(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "无法导入小节", "请先打开一个项目。");
                return;
            }

            var csvPaths = await ShowStorySectionImportDialogAsync(chapter);
            if (csvPaths is null || csvPaths.Count == 0)
            {
                return;
            }

            try
            {
                var importedCount = ImportStorySectionCsvFiles(chapter, csvPaths, deleteSourceFiles: false);
                LoadChapters(_currentProject);
                ShowChapterStatus(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? "小节已导入" : "没有导入小节",
                    importedCount > 0 ? $"已导入 {importedCount} 个小节 CSV。" : "选择的 CSV 为空或结构不兼容。");
            }
            catch (Exception ex)
            {
                ShowChapterStatus(InfoBarSeverity.Error, "导入小节失败", ex.Message);
                AppendLog(LogKind.Error, "导入小节 CSV 失败。", ex);
            }
        }

        private async Task<List<string>?> ShowStorySectionImportDialogAsync(ChapterInfo chapter)
        {
            var selectedPaths = new List<string>();
            ContentDialog? activeDialog = null;

            async Task PickCsvFilesAsync()
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".csv");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var selectedFiles = await picker.PickMultipleFilesAsync();
                selectedPaths = selectedFiles
                    .Select(file => file.Path)
                    .Where(path => string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (selectedPaths.Count > 0)
                {
                    activeDialog?.Hide();
                }
            }

            Task AcceptDroppedFilesAsync(IReadOnlyList<string> csvPaths)
            {
                selectedPaths = csvPaths.ToList();
                if (selectedPaths.Count > 0)
                {
                    activeDialog?.Hide();
                }
                return Task.CompletedTask;
            }

            var importContent = StoryDialogContentFactory.CreateStorySectionImportContent(
                PickCsvFilesAsync,
                AcceptDroppedFilesAsync);

            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                $"导入小节：{chapter.Name}",
                importContent.Content,
                string.Empty,
                "取消",
                DefaultButton: ContentDialogButton.Close,
                PrimarySound: DialogSoundIntent.None,
                ConfigureDialog: dialog => activeDialog = dialog));
            return selectedPaths.Count > 0 ? selectedPaths : null;
        }

    }
}
