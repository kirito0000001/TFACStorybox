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
using GalExcleTools.Controls;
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

        private bool IsAudioNormalizing(AudioAssetKind kind)
        {
            return kind switch
            {
                AudioAssetKind.Music => _isNormalizingMusicFiles,
                AudioAssetKind.Ambient => _isNormalizingAmbientSoundFiles,
                AudioAssetKind.SoundEffect => _isNormalizingSoundEffectFiles,
                _ => false
            };
        }

        private void SetAudioNormalizing(AudioAssetKind kind, bool value)
        {
            switch (kind)
            {
                case AudioAssetKind.Music:
                    _isNormalizingMusicFiles = value;
                    break;
                case AudioAssetKind.Ambient:
                    _isNormalizingAmbientSoundFiles = value;
                    break;
                case AudioAssetKind.SoundEffect:
                    _isNormalizingSoundEffectFiles = value;
                    break;
            }
        }

        /// <summary>为素材处理在工作区私有临时目录下取独立子目录路径，避免污染素材目录，也不落系统盘。</summary>
        private static string CreateOperationTempFolder(string category)
            => AppCachePathService.GetTempSubdirectoryPath(category);

        private static void DeleteOperationTempFolder(string? folderPath, string operation)
        {
            if (folderPath is null)
            {
                return;
            }

            try
            {
                if (Directory.Exists(folderPath))
                {
                    Directory.Delete(folderPath, recursive: true);
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"清理{operation}临时目录失败：{folderPath}", error);
            }
        }

        private async Task<string?> RenameAudioAsync(AudioAssetKind kind, string audioPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(audioPath))
            {
                return null;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var parsed = AudioAssetService.ParseFileName(kind, audioPath);
            var baseCode = AudioAssetService.GetBaseCode(audioPath);
            var remarkInput = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                parsed.Remark,
                remark => $"{baseCode}_{remark}.wav");
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
                return null;
            }

            try
            {
                return await ApplyAudioRenameCoreAsync(kind, audioPath, remarkInput);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}重命名失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"重命名{displayName}失败：{Path.GetFileName(audioPath)}");
                return null;
            }
        }

        private async Task<string?> ApplyAudioRenameCoreAsync(AudioAssetKind kind, string audioPath, string remarkInput)
        {
            if (_currentAssetLibrary is null || !File.Exists(audioPath))
            {
                return null;
            }

            var library = _currentAssetLibrary;
            var folderPath = GetAudioFolderPath(library, kind);
            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, audioPath))
            {
                ReleaseBgmPlayerSource();
            }

            string? renamedPath;
            SetAudioNormalizing(kind, true);
            try
            {
                renamedPath = await Task.Run(
                    () => _audioAssetService.UpdateRemark(kind, folderPath, audioPath, remarkInput));
            }
            finally
            {
                SetAudioNormalizing(kind, false);
            }

            if (renamedPath is not null)
            {
                MigrateAudioMetadataForRename(library, kind, audioPath, renamedPath);
            }

            // 音乐 → BGM 列、环境音 → Scene 列的身份指纹跟着改名；特殊音效没有剧情列。
            var audioIdentityColumn = kind switch
            {
                AudioAssetKind.Music => "BGM",
                AudioAssetKind.Ambient => "Scene",
                _ => null
            };
            if (renamedPath is not null && audioIdentityColumn is not null)
            {
                var oldIdentityName = Path.GetFileNameWithoutExtension(audioPath);
                var newIdentityName = Path.GetFileNameWithoutExtension(renamedPath);
                var identityResult = _storyAssetIndexSyncService.RenameAssetIdentity(
                    library,
                    audioIdentityColumn,
                    oldIdentityName,
                    newIdentityName);
                SyncOpenStoryAssetIdentitiesAfterRename(
                    audioIdentityColumn,
                    oldIdentityName,
                    newIdentityName,
                    identityResult);
                if (identityResult.ChangedChapterCount > 0)
                {
                    AppendLog(LogKind.Info, $"{AudioAssetService.GetDisplayName(kind)}重命名：已更新 {identityResult.ChangedChapterCount} 个章节里的素材引用指纹。");
                }
            }

            TouchAssetLibraryLastEditedAt(library);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());

            RequestDelayedRefresh();
            var displayName = AudioAssetService.GetDisplayName(kind);
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已重命名",
                Path.GetFileName(renamedPath ?? audioPath),
                logMessage: $"已重命名{displayName}：{Path.GetFileName(audioPath)} → {Path.GetFileName(renamedPath ?? audioPath)}");
            return renamedPath;
        }

        private async Task<bool> DeleteAudioAsync(AudioAssetKind kind, string audioPath)
        {
            try
            {
                return await DeleteAudioCoreAsync(kind, audioPath);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{AudioAssetService.GetDisplayName(kind)}删除失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"删除{AudioAssetService.GetDisplayName(kind)}失败：{Path.GetFileName(audioPath)}");
                return !File.Exists(audioPath);
            }
        }

        private async Task<bool> DeleteAudioCoreAsync(AudioAssetKind kind, string audioPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(audioPath))
            {
                return false;
            }

            // 两个"无声音"是停 BGM / 停环境音的兜底素材，位置固定，不允许删。
            if (DefaultAssetService.IsProtectedDefault(audioPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "默认素材不能删除",
                    $"{Path.GetFileName(audioPath)} 是随程序走的「无声音」素材，停音频时要用它兜底。");
                return false;
            }

            var library = _currentAssetLibrary!;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var folderPath = GetAudioFolderPath(library, kind);
            var beforeOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            var deletedIndex = FindPathIndex(beforeOrderedPaths, audioPath);
            if (deletedIndex < 0)
            {
                return false;
            }

            List<StoryAssetReference> references;
            try
            {
                references = await Task.Run(() => CollectAudioReferences(library, kind, audioPath));
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"无法统计{displayName}引用",
                    "为避免删完后剧情索引错位，这次删除已取消。错误详情已写入 Log。",
                    error,
                    $"删除{displayName}前统计引用失败：{Path.GetFileName(audioPath)}");
                return false;
            }

            var consequence = kind switch
            {
                AudioAssetKind.Music => "删除后这些句子的 BGM 会改为 0（无声音），其余引用自动前移。",
                AudioAssetKind.Ambient => "删除后这些句子的 Scene 会改为 0（无声音），其余引用自动前移。",
                AudioAssetKind.SoundEffect => "删除后这些函数里的特殊音效引用会被移除，不会改播 0 号音效。",
                _ => string.Empty
            };
            var referenceImpact = BuildAssetReferenceImpactText(references, consequence);
            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                $"删除{displayName}",
                $"确定删除 {Path.GetFileName(audioPath)} 吗？{referenceImpact}",
                references.Count > 0 ? "删除并处理引用" : "删除",
                "取消",
                PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
            if (!confirmed)
            {
                return false;
            }

            if (_currentAssetLibrary is null ||
                !PathsEqual(_currentAssetLibrary.Path, library.Path))
            {
                return false;
            }

            var remainingPaths = beforeOrderedPaths
                .Where(path => !PathsEqual(path, audioPath))
                .ToList();
            // 删除会把后面的文件整体左移重命名；BGM / Scene / Scene_n 都是位置，需要重映射。
            var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, remainingPaths);
            // 音乐/环境音有「无声音」兜底：被删掉的号显式回到 0。
            // 特殊音效没有空项，不能这样补，交给 SyncSoundEffectIndexes 摘函数。
            if (kind is AudioAssetKind.Music or AudioAssetKind.Ambient)
            {
                indexRemap[deletedIndex] = 0;
            }

            var oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, remainingPaths).OldLabels;
            LogAssetIndexRemapEvidence(displayName, beforeOrderedPaths, remainingPaths);

            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, audioPath))
            {
                ReleaseBgmPlayerSource();
                _playingMusicPath = null;
            }

            SetAudioNormalizing(kind, true);
            try
            {
                await Task.Run(() => _audioAssetService.DeleteAndNormalize(kind, folderPath, audioPath));
            }
            finally
            {
                SetAudioNormalizing(kind, false);
            }

            DeleteBgmOriginal(library, kind, audioPath);
            new BgmLoudnessCacheService().Remove(
                library.Path,
                displayName,
                Path.GetFileName(audioPath));

            var finalOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            // 删掉一条后，后面所有音频都会左移改名：标签、响度缓存、原始版、
            // 声音种类和正在播放路径都按「剩余旧列表 → 最终列表」逐位迁移。
            MigrateAudioMetadataForOrder(library, kind, remainingPaths, finalOrderedPaths, remainingPaths);
            if (indexRemap.Count > 0 || references.Count > 0)
            {
                var newLabels = finalOrderedPaths
                    .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
                    .ToDictionary(item => item.index, item => item.Name);
                switch (kind)
                {
                    case AudioAssetKind.Music:
                        await SyncStoryGlobalAssetIndexesWithProgressAsync(
                            library, displayName, "BGM",
                            indexRemap, oldLabels, newLabels, beforeOrderedPaths.Count);
                        break;
                    case AudioAssetKind.Ambient:
                        await SyncStoryGlobalAssetIndexesWithProgressAsync(
                            library, displayName, "Scene",
                            indexRemap, oldLabels, newLabels, beforeOrderedPaths.Count);
                        break;
                    case AudioAssetKind.SoundEffect:
                        await SyncStorySoundEffectIndexesWithProgressAsync(
                            library,
                            indexRemap,
                            oldLabels,
                            newLabels,
                            beforeOrderedPaths.Count,
                            deletedAssetIndex: deletedIndex);
                        break;
                }

                AppendLog(LogKind.Info, $"删除{displayName}后已同步章节索引：{Path.GetFileName(audioPath)}");
            }

            TouchAssetLibraryLastEditedAt(library);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            var referenceNote = references.Count > 0
                ? $"，已处理 {references.Count} 处剧情引用"
                : string.Empty;
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已删除",
                $"{Path.GetFileName(audioPath)}{referenceNote}",
                logMessage: $"已删除{displayName}：{Path.GetFileName(audioPath)}");
            return true;
        }

        private async Task<bool> ReplaceAudioAsync(AudioAssetKind kind, string audioPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(audioPath))
            {
                return false;
            }

            var library = _currentAssetLibrary;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var tempFolder = CreateOperationTempFolder("AudioReplace");
            try
            {
                var sourcePath = await PickReplacementFileAsync(AudioAssetService.ImportExtensions, PickerLocationId.MusicLibrary);
                if (sourcePath is null)
                {
                    return false;
                }

                if (!AudioAssetService.IsValidImportPath(sourcePath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"{displayName}未替换",
                        $"不支持文件 {Path.GetFileName(sourcePath)}。",
                        logMessage: $"替换{displayName}失败：不支持的文件类型 {Path.GetFileName(sourcePath)}");
                    return false;
                }

                AppendLog(
                    LogKind.User,
                    $"开始替换{displayName}：{Path.GetFileName(audioPath)} ← {Path.GetFileName(sourcePath)}");
                Directory.CreateDirectory(tempFolder);
                var tempWavPath = Path.Combine(tempFolder, "replacement.wav");
                SetVoiceBusyOverlay(true, $"正在转换{displayName}…");
                if (!await TryConvertAudioToWavAsync(sourcePath, tempWavPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"{displayName}未替换",
                        "转换失败，或文件里没有可用的音频轨。",
                        logMessage: $"替换{displayName}失败：转换失败 {Path.GetFileName(sourcePath)}");
                    return false;
                }

                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, audioPath))
                {
                    ReleaseBgmPlayerSource();
                }

                SetAudioNormalizing(kind, true);
                try
                {
                    await Task.Run(() => File.Copy(tempWavPath, audioPath, overwrite: true));
                    AudioAssetService.DeleteIgnoredSidecarFiles(kind, GetAudioFolderPath(library, kind));
                    // 内容换了：上一版留下的"初始文件"已经没意义，留着会让还原覆盖掉新内容。
                    DeleteBgmOriginal(library, kind, audioPath);
                    new BgmLoudnessCacheService().Remove(
                        library.Path,
                        displayName,
                        Path.GetFileName(audioPath));
                }
                finally
                {
                    SetAudioNormalizing(kind, false);
                }

                TouchAssetLibraryLastEditedAt(library);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, audioPath))
                {
                    await ReloadBgmPlayerSourceAsync(audioPath);
                }

                var logMessage = $"已替换{displayName}素材：{Path.GetFileName(audioPath)} <- {Path.GetFileName(sourcePath)}";
                ShowFloatingTip(InfoBarSeverity.Success, $"{displayName}已替换", Path.GetFileName(audioPath), logMessage: logMessage);
                return true;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}替换失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"替换{displayName}失败：{Path.GetFileName(audioPath)}");
                return false;
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                DeleteOperationTempFolder(tempFolder, "音频替换");
            }
        }

        /// <summary>
        /// 特殊音效「创建副本」：复制一份插到源文件后面。
        /// SFX 的编号是**位置**，后面所有 Scene_n 都会后移，所以必须走 ApplyAudioOrderAsync
        /// 的完整链路（重命名 + 同步剧情）。before 列表要在复制**之前**取，否则映射会把
        /// 新副本当成本来就存在，后面的索引不会后移。
        /// </summary>
        private async Task DuplicateSoundEffectAsync(string sourcePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(sourcePath))
            {
                return;
            }

            var library = _currentAssetLibrary;
            var folderPath = GetSoundEffectFolderPath(library);
            var beforeOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            var sourceIndex = beforeOrderedPaths.FindIndex(path => PathsEqual(path, sourcePath));
            if (sourceIndex < 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "找不到源音效", Path.GetFileName(sourcePath));
                return;
            }

            var duplicatePath = BuildUniqueSoundEffectCopyPath(folderPath, sourcePath);
            try
            {
                await Task.Run(() => File.Copy(sourcePath, duplicatePath));
            }
            catch (Exception error)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "创建副本失败", Path.GetFileName(sourcePath), error);
                return;
            }

            var orderedPaths = beforeOrderedPaths.ToList();
            orderedPaths.Insert(sourceIndex + 1, duplicatePath);
            try
            {
                await ApplyAudioOrderAsync(AudioAssetKind.SoundEffect, orderedPaths, beforeOrderedPaths);
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已创建副本",
                    Path.GetFileName(duplicatePath),
                    logMessage: $"特殊音效创建副本：{Path.GetFileName(sourcePath)} → {Path.GetFileName(duplicatePath)}");
            }
            catch (Exception error)
            {
                TryDeleteFileToRecycleBin(duplicatePath);
                ShowFloatingTip(InfoBarSeverity.Error, "创建副本失败", Path.GetFileName(sourcePath), error);
            }
        }

        private static string BuildUniqueSoundEffectCopyPath(string folderPath, string sourcePath)
        {
            var code = AudioAssetService.GetBaseCode(sourcePath);
            var remark = AudioAssetService.ParseFileName(AudioAssetKind.SoundEffect, sourcePath).Remark;
            var baseRemark = string.IsNullOrWhiteSpace(remark) ? "副本" : $"{remark} 副本";
            for (var index = 0; ; index++)
            {
                var suffix = index == 0 ? string.Empty : $" {index + 1}";
                var candidate = Path.Combine(folderPath, $"{code}_{baseRemark}{suffix}.wav");
                if (!File.Exists(candidate) && !PathsEqual(candidate, sourcePath))
                {
                    return candidate;
                }
            }
        }

        /// <summary>
        /// 「+」占位音频：复制一条库里的 SoundAir 静音音频进目录，按正常编号落位。
        /// 后续用「替换素材」实装即可，位置/名字都不变；不另造占位清单。
        /// </summary>
        private async Task AddAudioPlaceholderAsync(AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var promptResult = await PromptAudioPlaceholderNameAsync(kind);
            if (promptResult is null)
            {
                return;
            }

            var remark = promptResult.Remark;
            if (_currentAssetLibrary is null ||
                !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
                !IsCurrentAudioCategory(kind))
            {
                return;
            }

            var folderPath = GetAudioFolderPath(library, kind);
            Directory.CreateDirectory(folderPath);
            var prefix = AudioAssetService.GetPrefix(kind);
            var safeRemark = TextUtility.SanitizeRemark(remark);
            if (string.IsNullOrWhiteSpace(safeRemark))
            {
                safeRemark = "占位";
            }

            var beforeOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            string? targetPath = null;
            for (var index = 99; index < 1000; index++)
            {
                var candidate = Path.Combine(folderPath, $"{prefix}{index}_{safeRemark}.wav");
                if (!File.Exists(candidate) &&
                    !beforeOrderedPaths.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    targetPath = candidate;
                    break;
                }
            }

            if (targetPath is null)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "无法创建占位", "目录里同名文件太多了。");
                return;
            }

            try
            {
                var silenceSource = FindSoundAirPlaceholderPath(library);
                await Task.Run(() =>
                {
                    if (silenceSource is not null)
                    {
                        File.Copy(silenceSource, targetPath);
                    }
                    else
                    {
                        File.WriteAllBytes(targetPath, DefaultAssetService.CreateSilenceWavBytes());
                    }
                });

                if (_currentAssetLibrary is null ||
                    !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
                    !IsCurrentAudioCategory(kind))
                {
                    TryDeleteFileToRecycleBin(targetPath);
                    return;
                }

                var orderedPaths = beforeOrderedPaths.ToList();
                orderedPaths.Add(targetPath);
                await ApplyAudioOrderAsync(kind, orderedPaths, beforeOrderedPaths);
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已创建占位音频",
                    $"{safeRemark}（SoundAir 占位，之后用替换素材实装）",
                    logMessage: $"创建{AudioAssetService.GetDisplayName(kind)}占位：{safeRemark}");
                if (promptResult.SearchName is { Length: > 0 } searchName)
                {
                    OpenAudioPlaceholderSearch(searchName);
                }
            }
            catch (Exception error)
            {
                TryDeleteFileToRecycleBin(targetPath);
                ShowFloatingTip(InfoBarSeverity.Error, "创建占位失败", safeRemark, error);
            }
        }

        private static string? FindSoundAirPlaceholderPath(AssetLibraryInfo library)
        {
            foreach (var folderPath in new[]
                     {
                         GetMusicFolderPath(library),
                         GetAmbientSoundFolderPath(library)
                     })
            {
                var sourcePath = AudioAssetService.GetFilePaths(folderPath)
                    .FirstOrDefault(path => DefaultAssetService.IsSilenceAudioName(
                        Path.GetFileNameWithoutExtension(path)));
                if (sourcePath is not null)
                {
                    return sourcePath;
                }
            }

            return null;
        }

        private async Task<AudioPlaceholderPromptResult?> PromptAudioPlaceholderNameAsync(AudioAssetKind kind)
        {
            var englishBox = new TextBox
            {
                PlaceholderText = "例如：DoorOpen",
                MinWidth = 320
            };
            var chineseBox = new TextBox
            {
                PlaceholderText = "例如：开门",
                MinWidth = 320
            };
            var preview = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Opacity = 0.72
            };
            void UpdatePreview()
            {
                var composed = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
                preview.Text = string.IsNullOrWhiteSpace(composed)
                    ? $"文件名：{AudioAssetService.GetPrefix(kind)}99_占位.wav"
                    : $"文件名：{AudioAssetService.GetPrefix(kind)}99_{TextUtility.SanitizeRemark(composed)}.wav";
            }

            bool HasSearchName()
                => !string.IsNullOrWhiteSpace(chineseBox.Text) ||
                   !string.IsNullOrWhiteSpace(englishBox.Text);

            string? ResolveSearchName()
            {
                var chinese = chineseBox.Text.Trim();
                if (chinese.Length > 0)
                {
                    return chinese;
                }

                var english = englishBox.Text.Trim();
                return english.Length > 0 ? english : null;
            }

            englishBox.TextChanged += (_, _) => UpdatePreview();
            chineseBox.TextChanged += (_, _) => UpdatePreview();
            UpdatePreview();

            var hint = new TextBlock
            {
                Text = "先复制一条 SoundAir 静音占位音频占住位置；之后右键「替换素材」换成真实音频即可。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Opacity = 0.72
            };
            var form = Controls.ToolboxDialog.BuildForm(
                Controls.ToolboxDialog.BuildField("英文", englishBox, "拼在文件名里，建议只用英文字母 / 数字。"),
                Controls.ToolboxDialog.BuildField("中文", chineseBox, "显示为卡片标题；留空则只显示英文。"),
                preview,
                hint);

            var title = $"新建{AudioAssetService.GetDisplayName(kind)}占位";
            if (kind == AudioAssetKind.Ambient)
            {
                // ContentDialog 三个按钮的视觉顺序是 Primary → Secondary → Close。
                // 要让「寻找素材」在「创建」左边，只能把前者放在 Primary 位、后者放在 Secondary 位；
                // 默认按钮仍指定 Secondary，让「创建」保留强调样式，Enter 也仍然执行创建。
                var result = await Controls.ToolboxDialog.ShowWithResultAsync(
                    RootGrid.XamlRoot,
                    title,
                    form,
                    "寻找素材",
                    "取消",
                    dialog =>
                    {
                        dialog.SecondaryButtonText = "创建";
                        dialog.DefaultButton = ContentDialogButton.Secondary;
                        dialog.IsPrimaryButtonEnabled = HasSearchName();
                        englishBox.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = HasSearchName();
                        chineseBox.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = HasSearchName();
                    });
                if (result == ContentDialogResult.None)
                {
                    return null;
                }

                var composed = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
                var searchName = result == ContentDialogResult.Primary ? ResolveSearchName() : null;
                return new AudioPlaceholderPromptResult(
                    string.IsNullOrWhiteSpace(composed) ? "占位" : composed,
                    searchName);
            }

            if (!await Controls.ToolboxDialog.ShowAsync(
                    RootGrid.XamlRoot,
                    title,
                    form,
                    "创建",
                    "取消"))
            {
                return null;
            }

            var remark = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
            return new AudioPlaceholderPromptResult(
                string.IsNullOrWhiteSpace(remark) ? "占位" : remark,
                null);
        }

        private sealed record AudioPlaceholderPromptResult(string Remark, string? SearchName);

        /// <summary>
        /// 用占位弹窗里的名字搜环境音：中文名优先，中文为空时退回英文名。
        /// 中文用户更容易在爱给网命中，所以不要把两个字段拼成一个关键词。
        /// </summary>
        private static string BuildAudioPlaceholderSearchUrl(string searchName)
            => "https://www.aigei.com/s?type=sound&q=" + Uri.EscapeDataString(searchName);

        private void OpenAudioPlaceholderSearch(string searchName)
        {
            var query = searchName.Trim();
            if (query.Length == 0)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(BuildAudioPlaceholderSearchUrl(query))
                {
                    UseShellExecute = true
                });
                AppendLog(LogKind.User, $"寻找环境音素材：{query}");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "占位已创建，但打不开素材搜索",
                    "浏览器没有成功启动，可手动打开爱给网搜索。",
                    error,
                    $"打开环境音素材搜索失败：{query}");
            }
        }

        private async Task AddAudioFilesAsync(AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary
            };
            foreach (var extension in AudioAssetService.ImportExtensions)
            {
                picker.FileTypeFilter.Add(extension);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var selectedFiles = await picker.PickMultipleFilesAsync();
            if (selectedFiles.Count == 0)
            {
                return;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            try
            {
                var importedCount = await ImportAudioFilesAsync(kind, selectedFiles.Select(file => file.Path));
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? $"{displayName}已导入" : $"没有导入{displayName}",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入{displayName}：{importedCount} 个文件。");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"导入{displayName}失败。");
            }
        }

        /// <summary>
        /// 导入音频：接受 ffmpeg 能解码的多种格式（含视频音轨），统一转成 PCM WAV 再落库。
        /// 已经是 PCM WAV 的直接复制，不重新编码；转换在工作区私有临时目录完成，不污染素材目录。
        /// </summary>
        private async Task<int> ImportAudioFilesAsync(AudioAssetKind kind, IEnumerable<string> sourcePaths)
        {
            if (_currentAssetLibrary is null)
            {
                return 0;
            }

            var library = _currentAssetLibrary;
            var validSourcePaths = sourcePaths
                .Where(AudioAssetService.IsValidImportPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (validSourcePaths.Count == 0)
            {
                return 0;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var tempFolder = CreateOperationTempFolder("AudioImport");
            var convertedPaths = new List<string>();
            AppendLog(LogKind.User, $"导入{displayName}：开始处理 {validSourcePaths.Count} 个文件");
            SetVoiceBusyOverlay(true, $"正在导入{displayName}…");
            try
            {
                Directory.CreateDirectory(tempFolder);
                for (var index = 0; index < validSourcePaths.Count; index++)
                {
                    var sourcePath = validSourcePaths[index];
                    SetVoiceBusyOverlay(true, $"正在转换 {index + 1}/{validSourcePaths.Count}：{Path.GetFileName(sourcePath)}");
                    try
                    {
                        // 临时文件用**原文件名**：ImportFiles 会把文件名当备注，
                        // 用 GUID 命名会让所有导入的音频备注变成一串随机码。
                        var targetFolder = Path.Combine(tempFolder, index.ToString());
                        Directory.CreateDirectory(targetFolder);
                        var targetPath = Path.Combine(
                            targetFolder,
                            Path.GetFileNameWithoutExtension(sourcePath) + ".wav");
                        if (await TryConvertAudioToWavAsync(sourcePath, targetPath))
                        {
                            convertedPaths.Add(targetPath);
                        }
                        else
                        {
                            AppendLog(LogKind.Warning, $"导入{displayName}：跳过无法转换的文件 {Path.GetFileName(sourcePath)}");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppendLog(LogKind.Warning, $"导入{displayName}：转换失败 {Path.GetFileName(sourcePath)}", ex);
                    }
                }

                if (convertedPaths.Count == 0)
                {
                    return 0;
                }

                var folderPath = GetAudioFolderPath(library, kind);
                SetAudioNormalizing(kind, true);
                int importedCount;
                try
                {
                    importedCount = await Task.Run(
                        () => _audioAssetService.ImportFiles(kind, folderPath, convertedPaths));
                }
                finally
                {
                    SetAudioNormalizing(kind, false);
                }

                if (importedCount == 0)
                {
                    return 0;
                }

                TouchAssetLibraryLastEditedAt(library);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                return importedCount;
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                DeleteOperationTempFolder(tempFolder, "音频导入");
            }
        }

        /// <summary>
        /// 把一个导入源转成 PCM WAV。已是 PCM WAV 直接复制；视频容器只取第一条音轨。
        /// 采样率与声道保持源样，位深 ≤16 用 s16le、其余（含浮点）用 s24le。
        /// </summary>
        private async Task<bool> TryConvertAudioToWavAsync(string sourcePath, string targetPath)
        {
            var info = await ProbeAudioInfoAsync(sourcePath, CancellationToken.None);
            var isPcmWav =
                string.Equals(Path.GetExtension(sourcePath), ".wav", StringComparison.OrdinalIgnoreCase) &&
                info.Codec is { } sourceCodec &&
                sourceCodec.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase);
            if (isPcmWav)
            {
                await Task.Run(() => File.Copy(sourcePath, targetPath, overwrite: true));
                return true;
            }

            var ffmpeg = ResolveFfmpegPathOrNull()
                ?? throw new InvalidOperationException("找不到 ffmpeg.exe，无法转换音频格式。");
            var targetCodec =
                info.BitDepth > 16 ||
                (info.Codec?.Contains("flt", StringComparison.OrdinalIgnoreCase) ?? false)
                    ? "pcm_s24le"
                    : "pcm_s16le";

            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", sourcePath,
                 "-map", "0:a:0", "-vn",
                 "-c:a", targetCodec,
                 targetPath],
                CancellationToken.None);
            return File.Exists(targetPath) && new FileInfo(targetPath).Length > 44;
        }
    }
}
