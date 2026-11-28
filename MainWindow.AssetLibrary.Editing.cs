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
        /// 这张图**自己所在**的分类文件夹。
        ///
        /// 图片永远躺在它那个分类的目录里（<c>&lt;素材库&gt;/背景图/</c> 或 <c>&lt;素材库&gt;/道具图片/</c>），
        /// 所以"所在目录"就是"它的分类文件夹"—— 不用再去问"这是背景图还是道具图片"，
        /// 也就不会出现"处理道具图片时却去查背景图目录"这种串味。
        /// </summary>
        private static string GetImageSetFolderOf(string imagePath) =>
            Path.GetDirectoryName(imagePath) ?? string.Empty;

        /// <summary>
        /// 按图片所在的分类，刷新对应的卡片列表。
        ///
        /// 为什么不用一个统一的 RefreshImageSetCards：两个分类的 GridView 是两个控件，
        /// 各自有自己的懒加载状态（没展开就不铺卡片），刷错那个等于白刷。
        /// </summary>
        private void RefreshImageSetCardsFor(string imagePath)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            var folder = GetImageSetFolderOf(imagePath);
            if (string.Equals(folder, GetBackgroundFolderPath(_currentAssetLibrary), StringComparison.OrdinalIgnoreCase))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }
            else if (string.Equals(folder, GetPropImageFolderPath(_currentAssetLibrary), StringComparison.OrdinalIgnoreCase))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }
        }

        private async Task<string?> SetBackgroundImageRemarkAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return null;
            }

            var parsed = ImageSetService.ParseFileName(imagePath);
            var remarkInput = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
                "设置背景图备注",
                "备注",
                parsed.Remark,
                "例如：我是备注"));
            if (remarkInput is null)
            {
                return null;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            string? updatedPath;
            _isNormalizingBackgroundImages = true;
            try
            {
                updatedPath = _imageSetService.UpdateRemark(folderPath, imagePath, remarkInput);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            // 改备注换掉的是文件名里的标签：号与位置都没变（剧情索引不用动），
            // 但**身份指纹记的就是文件名**，必须跟着改 —— 否则下次打开章节会报一片
            // 「记录里那张素材已不在列表里」（用户 2026-10-17 遇到的就是这个）。
            if (_currentAssetLibrary is not null && updatedPath is not null)
            {
                MigrateAssetTagPath(imagePath, updatedPath);
                var identityCount = _storyAssetIndexSyncService.RenameAssetIdentity(
                    _currentAssetLibrary,
                    "BGindex",
                    Path.GetFileNameWithoutExtension(imagePath),
                    Path.GetFileNameWithoutExtension(updatedPath));
                if (identityCount > 0)
                {
                    AppendLog(LogKind.Info, $"背景图改备注：已更新 {identityCount} 个章节里的素材引用指纹。");
                }
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }
            RefreshImageSetCardsFor(imagePath);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "背景图备注已保存",
                Path.GetFileName(updatedPath ?? imagePath),
                logMessage: $"已设置背景图备注：{Path.GetFileName(imagePath)}");
            return updatedPath;
        }

        private async Task<bool> DeleteBackgroundImageAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return false;
            }

            // 默认素材（黑白透明三张）随程序走，位置就是剧情里的号 —— 不允许删。
            if (DefaultAssetService.IsProtectedDefault(imagePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "默认素材不能删除",
                    $"{Path.GetFileName(imagePath)} 是随程序走的默认背景，删掉会让黑屏 / 纯色引用对不上号。");
                return false;
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "删除背景图",
                $"确定删除 {Path.GetFileName(imagePath)} 吗？",
                "删除",
                "取消",
                PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
            if (!confirmed)
            {
                return false;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            var isBackground = string.Equals(
                folderPath,
                GetBackgroundFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase);

            // 删除会把后面的文件整体左移重命名 —— 剧情里的 BGindex 是**位置**，
            // 不跟着改就是静默错位（2026-11-24）。照「移动素材」同一条链：
            // 先按旧路径算映射 → 删 → 重命名 → 用**最终文件名**同步索引与身份指纹。
            // 道具图片不进剧情，不需要这一段。
            var indexRemap = new Dictionary<int, int>();
            var oldLabels = new Dictionary<int, string>();
            // 校验用的是**删除前**的张数：同步方法会拿它判"旧索引越界"，
            // 传删除后的张数会把旧列表末尾那张（旧索引 = 新张数）误判成越界、跳过迁移。
            var sourceAssetCount = 0;
            var beforeOrderedPaths = ImageSetService.GetFilePaths(folderPath);
            var remainingPaths = beforeOrderedPaths
                .Where(path => !PathsEqual(path, imagePath))
                .ToList();
            if (isBackground)
            {
                sourceAssetCount = beforeOrderedPaths.Count;
                indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, remainingPaths);
                oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, remainingPaths).OldLabels;
                LogAssetIndexRemapEvidence("背景图（删除）", beforeOrderedPaths, remainingPaths);
            }

            _isNormalizingBackgroundImages = true;
            try
            {
                _imageSetService.DeleteAndNormalize(folderPath, imagePath);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            var finalOrderedPaths = ImageSetService.GetFilePaths(folderPath);
            // 已删文件不参与映射：它的标签条目按“丢失”保留，其他文件按剩余列表逐位搬。
            MigrateAssetTagPaths(remainingPaths, finalOrderedPaths);

            if (isBackground && indexRemap.Count > 0)
            {
                var newLabels = finalOrderedPaths
                    .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
                    .ToDictionary(item => item.index, item => item.Name);
                var syncResult = await SyncStoryGlobalAssetIndexesWithProgressAsync(
                    _currentAssetLibrary,
                    "背景图",
                    "BGindex",
                    indexRemap,
                    oldLabels,
                    newLabels,
                    sourceAssetCount);
                if (syncResult.ChangedCsvCount > 0)
                {
                    AppendLog(LogKind.Info, $"背景图删除后已同步 {syncResult.ChangedCsvCount} 个章节的 BGindex。");
                }
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RefreshImageSetCardsFor(imagePath);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "背景图已删除",
                Path.GetFileName(imagePath),
                logMessage: $"已删除背景图：{Path.GetFileName(imagePath)}");
            return true;
        }

        private async Task<bool> ReplaceBackgroundImageAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return false;
            }

            try
            {
                var sourcePath = await PickReplacementFileAsync(ImageSetService.Extensions, PickerLocationId.PicturesLibrary);
                if (sourcePath is null)
                {
                    return false;
                }

                if (!ImageSetService.IsValidSourcePath(sourcePath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "背景图未替换",
                        $"不支持文件 {Path.GetFileName(sourcePath)}。",
                        logMessage: $"替换背景图失败：不支持的文件类型 {Path.GetFileName(sourcePath)}");
                    return false;
                }

                _isNormalizingBackgroundImages = true;
                try
                {
                    await ImportBackgroundImageAsPngAsync(sourcePath, imagePath);
                }
                finally
                {
                    _isNormalizingBackgroundImages = false;
                }

                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                RefreshImageSetCardsFor(imagePath);
                RequestDelayedRefresh();
                if (_viewingBackgroundImagePath is not null && PathsEqual(_viewingBackgroundImagePath, imagePath))
                {
                    await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, imagePath);
                }

                var logMessage = $"已替换背景图素材：{Path.GetFileName(imagePath)} <- {Path.GetFileName(sourcePath)}";
                ShowFloatingTip(InfoBarSeverity.Success, "背景图已替换", Path.GetFileName(imagePath), logMessage: logMessage);
                return true;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "背景图替换失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"替换背景图失败：{Path.GetFileName(imagePath)}");
                return false;
            }
        }

        private async Task<string?> PromptRemarkAsync(string title, string currentRemark, string placeholderText)
        {
            return await _dialogService.PromptTextAsync(new TextInputDialogRequest(
                title,
                "备注",
                currentRemark,
                placeholderText));
        }

        private async Task<bool> ConfirmDeleteAsync(string title, string message)
        {
            return await _dialogService.ConfirmAsync(new DialogRequest(
                title,
                message,
                "删除",
                "取消",
                PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
        }

        private async Task<string?> RenameCharacterLayerWithDialogAsync(
            CharacterLayerKind layerKind,
            string layerPath)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return null;
            }

            var displayName = GetCharacterLayerDisplayName(layerKind);
            var parsed = CharacterLayerAssetService.ParseFileName(layerPath, layerKind, string.Empty);
            var (initialEnglish, initialChinese) = SplitPortraitRenameRemark(parsed.Remark);
            var englishBox = new TextBox
            {
                Text = initialEnglish,
                PlaceholderText = "例如：JK",
                MinWidth = 320
            };
            var chineseBox = new TextBox
            {
                Text = initialChinese,
                PlaceholderText = "例如：十指交叉",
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
                var remark = ComposePortraitRenameRemark(englishBox.Text, chineseBox.Text);
                if (string.IsNullOrWhiteSpace(remark))
                {
                    preview.Text = "文件名：英文或中文至少填一项";
                    return;
                }

                try
                {
                    var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, layerKind);
                    var entries = _characterLayerAssetService.CreateRemarkEntries(
                        folderPath,
                        layerPath,
                        layerKind,
                        string.Empty,
                        remark);
                    var index = _characterLayerAssetService.FindEntryIndex(entries, layerPath);
                    if (index >= 0)
                    {
                        var targetPath = CharacterLayerAssetService.GetTargetPath(
                            entries,
                            index,
                            layerKind,
                            layerKind == CharacterLayerKind.Cloth ? _currentCharacter.Code : null);
                        preview.Text = $"文件名：{Path.GetFileName(targetPath)}";
                        return;
                    }
                }
                catch
                {
                    // 预览失败不影响输入。
                }

                preview.Text = $"文件名：{Path.GetFileNameWithoutExtension(layerPath)}_{remark}{Path.GetExtension(layerPath)}";
            }

            englishBox.TextChanged += (_, _) => UpdatePreview();
            chineseBox.TextChanged += (_, _) => UpdatePreview();
            UpdatePreview();

            var form = Controls.ToolboxDialog.BuildForm(
                Controls.ToolboxDialog.BuildField("英文", englishBox, "拼在文件名里，建议只用英文字母 / 数字。"),
                Controls.ToolboxDialog.BuildField("中文", chineseBox, "显示为卡片标题；留空则只显示英文。"),
                preview);
            var applied = await Controls.ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                form,
                "保存",
                "取消");
            if (!applied)
            {
                return null;
            }

            var remarkInput = ComposePortraitRenameRemark(englishBox.Text, chineseBox.Text);
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "名字不能为空", "英文或中文至少填一个。");
                return null;
            }

            return layerKind switch
            {
                CharacterLayerKind.Cloth => await SetCharacterClothRemarkAsync(layerPath, remarkInput),
                CharacterLayerKind.Face => await SetCharacterFaceRemarkAsync(layerPath, remarkInput),
                CharacterLayerKind.Adorn => await SetCharacterAdornRemarkAsync(layerPath, remarkInput),
                _ => null
            };
        }

        private static (string English, string Chinese) SplitPortraitRenameRemark(string remark)
        {
            var separatorIndex = -1;
            for (var index = 0; index < remark.Length; index++)
            {
                if (remark[index] is '-' or '－')
                {
                    separatorIndex = index;
                    break;
                }
            }

            if (separatorIndex > 0 && separatorIndex < remark.Length - 1)
            {
                return (
                    remark[..separatorIndex].Trim(),
                    remark[(separatorIndex + 1)..].Trim());
            }

            var hasCjk = remark.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');
            return hasCjk ? (string.Empty, remark.Trim()) : (remark.Trim(), string.Empty);
        }

        private static string ComposePortraitRenameRemark(string? english, string? chinese)
        {
            var cleanEnglish = (english ?? string.Empty).Trim();
            var cleanChinese = (chinese ?? string.Empty).Trim();
            if (cleanEnglish.Length > 0 && cleanChinese.Length > 0)
            {
                // 立绘差分靠 - 分组，不能换成音频的括号格式。
                return $"{cleanEnglish}-{cleanChinese}";
            }

            return cleanEnglish.Length > 0 ? cleanEnglish : cleanChinese;
        }

        private async Task<string?> SetCharacterClothRemarkAsync(string clothPath, string? remarkOverride = null)
        {
            if (_currentCharacter is null || !File.Exists(clothPath))
            {
                return null;
            }

            var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
            var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
            var parsed = CharacterLayerAssetService.ParseFileName(clothPath, CharacterLayerKind.Cloth, string.Empty);
            var remark = remarkOverride ?? await PromptRemarkAsync("重命名服装", parsed.Remark, "例如：校服");
            if (remark is null)
            {
                return null;
            }

            var clothFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Cloth);
            var updatedEntries = _characterLayerAssetService.CreateRemarkEntries(
                clothFolderPath,
                clothPath,
                CharacterLayerKind.Cloth,
                string.Empty,
                remark);
            var updatedIndex = _characterLayerAssetService.FindEntryIndex(updatedEntries, clothPath);

            _isNormalizingCharacterClothes = true;
            try
            {
                _characterLayerAssetService.RenameEntries(updatedEntries, CharacterLayerKind.Cloth, _currentCharacter.Code);
            }
            finally
            {
                _isNormalizingCharacterClothes = false;
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            var updatedPath = updatedIndex >= 0
                ? CharacterLayerAssetService.GetTargetPath(updatedEntries, updatedIndex, CharacterLayerKind.Cloth, _currentCharacter.Code)
                : null;
            if (updatedPath is not null)
            {
                RenameCharacterLayerOriginal(CharacterLayerKind.Cloth, clothPath, updatedPath);
                if (GetSelectedCharacterLayerPath(CharacterLayerKind.Cloth) is { } selectedCloth &&
                    PathsEqual(selectedCloth, clothPath))
                {
                    SetSelectedCharacterLayer(CharacterLayerKind.Cloth, updatedPath);
                }
            }

            ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "服装已重命名",
                Path.GetFileName(updatedPath ?? clothPath),
                logMessage: $"已重命名服装：{Path.GetFileName(clothPath)}");
            return updatedPath;
        }

        private Task<bool> DeleteCharacterClothAsync(string clothPath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Cloth, clothPath);
        }

        private async Task<string?> SetCharacterFaceRemarkAsync(string facePath, string? remarkOverride = null)
        {
            if (_currentCharacter is null || !File.Exists(facePath))
            {
                return null;
            }

            var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
            var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
            var parsed = CharacterLayerAssetService.ParseFileName(facePath, CharacterLayerKind.Face, string.Empty);
            var remark = remarkOverride ?? await PromptRemarkAsync("重命名表情", parsed.Remark, "例如：微笑");
            if (remark is null)
            {
                return null;
            }

            var faceFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Face);
            var updatedEntries = _characterLayerAssetService.CreateRemarkEntries(
                faceFolderPath,
                facePath,
                CharacterLayerKind.Face,
                string.Empty,
                remark);
            var updatedIndex = _characterLayerAssetService.FindEntryIndex(updatedEntries, facePath);

            _isNormalizingCharacterFaces = true;
            try
            {
                _characterLayerAssetService.RenameEntriesAndScopeMeta(updatedEntries, CharacterLayerKind.Face);
            }
            finally
            {
                _isNormalizingCharacterFaces = false;
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            var updatedPath = updatedIndex >= 0
                ? CharacterLayerAssetService.GetTargetPath(updatedEntries, updatedIndex, CharacterLayerKind.Face)
                : null;
            if (updatedPath is not null)
            {
                RenameCharacterLayerOriginal(CharacterLayerKind.Face, facePath, updatedPath);
                if (GetSelectedCharacterLayerPath(CharacterLayerKind.Face) is { } selectedFace &&
                    PathsEqual(selectedFace, facePath))
                {
                    SetSelectedCharacterLayer(CharacterLayerKind.Face, updatedPath);
                }
            }

            ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "表情已重命名",
                Path.GetFileName(updatedPath ?? facePath),
                logMessage: $"已重命名表情：{Path.GetFileName(facePath)}");
            return updatedPath;
        }

        private Task<bool> DeleteCharacterFaceAsync(string facePath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Face, facePath);
        }

        private async Task SetCharacterFaceAvailabilityAsync(string facePath)
        {
            if (_currentCharacter is null || !File.Exists(facePath))
            {
                return;
            }

            var faceFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Face);
            await SetCharacterLayerAvailabilityAsync(
                facePath,
                faceFolderPath,
                CharacterLayerKind.Face,
                "表情可用范围",
                "表情");
        }

        private async Task SetCharacterLayerAvailabilityAsync(
            string layerPath,
            string layerFolderPath,
            CharacterLayerKind layerKind,
            string title,
            string logLabel)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return;
            }

            var clothFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Cloth);
            var clothPaths = CharacterLayerAssetService.GetImagePaths(clothFolderPath);
            if (clothPaths.Count == 0)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    $"无法设置{logLabel}",
                    "请先导入至少一套服装。",
                    logMessage: $"还没有服装，暂时无法设置{logLabel}可用范围。");
                return;
            }

            var meta = _characterLayerAssetService.ReadScopeMeta(layerFolderPath, layerKind);
            var layerFileName = Path.GetFileName(layerPath);
            var existingEntry = meta.Entries.TryGetValue(layerFileName, out var savedEntry)
                ? savedEntry
                : new CharacterLayerScopeEntry { UseAllCostumes = true };
            var dialogContent = CharacterDialogContentFactory.CreateCharacterLayerAvailabilityContent(
                clothPaths,
                existingEntry,
                ComputeFileHash,
                clothPath => ThumbnailFactory.CreateThumbnail(clothPath, 120, 150, showAddIcon: false),
                PlaySelectionSound);

            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                title,
                dialogContent.Content,
                "确定",
                "取消"));
            if (result != DialogResultKind.Primary)
            {
                return;
            }

            var checkedHashes = dialogContent.ReadCheckedHashes();
            _characterLayerAssetService.SaveScopeEntry(layerFolderPath, layerKind, layerFileName, new CharacterLayerScopeEntry
            {
                UseAllCostumes = checkedHashes.Count == clothPaths.Count,
                CostumeHashes = checkedHashes.Count == clothPaths.Count ? [] : checkedHashes
            });
            await UpdateCharacterLayerPreviewAsync();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{logLabel}范围已保存",
                layerFileName,
                logMessage: $"已设置{logLabel}可用范围：{layerFileName}");
        }

        private async Task<string?> SetCharacterAdornRemarkAsync(string adornPath, string? remarkOverride = null)
        {
            if (_currentCharacter is null || !File.Exists(adornPath))
            {
                return null;
            }

            var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
            var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
            var parsed = CharacterLayerAssetService.ParseFileName(adornPath, CharacterLayerKind.Adorn, string.Empty);
            var remark = remarkOverride ?? await PromptRemarkAsync("重命名装饰", parsed.Remark, "例如：帽子");
            if (remark is null)
            {
                return null;
            }

            var adornFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Adorn);
            var updatedEntries = _characterLayerAssetService.CreateRemarkEntries(
                adornFolderPath,
                adornPath,
                CharacterLayerKind.Adorn,
                string.Empty,
                remark);
            var updatedIndex = _characterLayerAssetService.FindEntryIndex(updatedEntries, adornPath);

            _isNormalizingCharacterAdorns = true;
            try
            {
                _characterLayerAssetService.RenameEntriesAndScopeMeta(updatedEntries, CharacterLayerKind.Adorn);
            }
            finally
            {
                _isNormalizingCharacterAdorns = false;
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            var updatedPath = updatedIndex >= 0
                ? CharacterLayerAssetService.GetTargetPath(updatedEntries, updatedIndex, CharacterLayerKind.Adorn)
                : null;
            if (updatedPath is not null)
            {
                RenameCharacterLayerOriginal(CharacterLayerKind.Adorn, adornPath, updatedPath);
                if (GetSelectedCharacterLayerPath(CharacterLayerKind.Adorn) is { } selectedAdorn &&
                    PathsEqual(selectedAdorn, adornPath))
                {
                    SetSelectedCharacterLayer(CharacterLayerKind.Adorn, updatedPath);
                }
            }

            ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "装饰已重命名",
                Path.GetFileName(updatedPath ?? adornPath),
                logMessage: $"已重命名装饰：{Path.GetFileName(adornPath)}");
            return updatedPath;
        }

        private Task<bool> DeleteCharacterAdornAsync(string adornPath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Adorn, adornPath);
        }

        private async Task<bool> ReplaceCharacterLayerAsync(CharacterLayerKind layerKind, string layerPath)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return false;
            }

            var displayName = GetCharacterLayerDisplayName(layerKind);
            try
            {
                var sourcePath = await PickReplacementFileAsync(ImageSetService.Extensions, PickerLocationId.PicturesLibrary);
                if (sourcePath is null)
                {
                    return false;
                }

                if (!ImageSetService.IsValidSourcePath(sourcePath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"{displayName}未替换",
                        $"不支持文件 {Path.GetFileName(sourcePath)}。",
                        logMessage: $"替换{displayName}失败：不支持的文件类型 {Path.GetFileName(sourcePath)}");
                    return false;
                }

                if (PathsEqual(sourcePath, layerPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "没有替换",
                        "选择的是当前文件本身。");
                    return false;
                }

                if (!BackupCharacterLayerOriginal(layerKind, layerPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"{displayName}未替换",
                        "初始文件备份失败，已中止（原文件未改动）。",
                        logMessage: $"替换{displayName}失败：初始文件备份失败 {Path.GetFileName(layerPath)}");
                    return false;
                }

                var oldCostumeHash = layerKind == CharacterLayerKind.Cloth
                    ? ComputeFileHash(layerPath)
                    : null;
                var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
                var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
                File.Copy(sourcePath, layerPath, overwrite: true);
                var newCostumeHash = layerKind == CharacterLayerKind.Cloth
                    ? ComputeFileHash(layerPath)
                    : null;

                if (oldCostumeHash is not null && newCostumeHash is not null)
                {
                    var migrated = _characterLayerAssetService.MigrateCostumeHash(
                        _currentCharacter,
                        oldCostumeHash,
                        newCostumeHash);
                    if (migrated > 0)
                    {
                        AppendLog(LogKind.Info, $"服装替换后已迁移 {migrated} 条表情/装饰可用范围。");
                    }
                }

                if (_currentAssetLibrary is not null)
                {
                    TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                }

                if (_currentCharacter is not null)
                {
                    _characterWorkspaceService.ClearPortraitCheckpoints(_currentCharacter, [layerPath]);
                }

                SetSelectedCharacterLayer(layerKind, layerPath);
                ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
                await UpdateCharacterLayerPreviewAsync();
                RefreshCharacterLayerBrowseIfActive(layerKind);
                UpdateCharacterLayerRestoreButton();
                _ = UpdatePortraitNormalizeButtonAsync();
                ResetBackgroundReferencesUi(IsCharacterLayerAssetEditable(layerKind));
                RequestDelayedRefresh();

                if (_viewingCharacterLayer is { } viewingLayer &&
                    viewingLayer.Kind == layerKind &&
                    PathsEqual(viewingLayer.Path, layerPath))
                {
                    await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, layerPath);
                }

                if (_isViewingCharacterComposite)
                {
                    await LoadCharacterCompositeViewerImagesAsync();
                }

                var logMessage = $"已替换{displayName}素材：{Path.GetFileName(layerPath)} <- {Path.GetFileName(sourcePath)}";
                ShowFloatingTip(InfoBarSeverity.Success, $"{displayName}已替换", Path.GetFileName(layerPath), logMessage: logMessage);
                return true;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}替换失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"替换{displayName}失败：{Path.GetFileName(layerPath)}");
                return false;
            }
        }

        private async Task SetCharacterPortraitPreviewAsync(CharacterLayerKind layerKind, string layerPath)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return;
            }

            var sourcePath = await PickReplacementFileAsync(ImageSetService.Extensions, PickerLocationId.PicturesLibrary);
            if (sourcePath is null)
            {
                return;
            }

            if (!ImageSetService.IsValidSourcePath(sourcePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "小预览未设置",
                    $"不支持文件 {Path.GetFileName(sourcePath)}。",
                    logMessage: $"设置{GetCharacterLayerDisplayName(layerKind)}小预览失败：不支持的文件类型 {Path.GetFileName(sourcePath)}");
                return;
            }

            _characterLayerAssetService.SetPortraitPreview(_currentCharacter, Path.GetFileName(layerPath), sourcePath);
            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已设置小预览",
                $"{Path.GetFileNameWithoutExtension(layerPath)} <- {Path.GetFileName(sourcePath)}");
            ReloadCharacterDetailLayersPreservingScroll();
            if (_currentAssetLibrary is not null)
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }

            RequestDelayedRefresh();
            var displayName = GetCharacterLayerDisplayName(layerKind);
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}小预览已设置",
                Path.GetFileName(layerPath),
                logMessage: $"已设置{displayName}小预览：{Path.GetFileName(layerPath)} <- {Path.GetFileName(sourcePath)}");
        }

        private async Task SetCharacterAdornAvailabilityAsync(string adornPath)
        {
            if (_currentCharacter is null || !File.Exists(adornPath))
            {
                return;
            }

            var adornFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, CharacterLayerKind.Adorn);
            await SetCharacterLayerAvailabilityAsync(
                adornPath,
                adornFolderPath,
                CharacterLayerKind.Adorn,
                "装饰可用范围",
                "装饰");
        }

        // SetMusicRemarkAsync 已删：它只是转调 RenameAudioAsync(Music, …)。

        private async Task<string?> RenameAudioAsync(AudioAssetKind kind, string musicPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(musicPath))
            {
                return null;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var parsed = AudioAssetService.ParseFileName(kind, musicPath);
            var (currentChinese, currentEnglish) = AudioAssetService.SplitRemarkParts(parsed.Remark);
            var baseCode = AudioAssetService.GetBaseCode(musicPath);

            var englishBox = new TextBox
            {
                Text = currentEnglish,
                PlaceholderText = "例如：GetMoney",
                MinWidth = 320
            };
            var chineseBox = new TextBox
            {
                Text = currentChinese,
                PlaceholderText = "例如：收银",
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
                var remark = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
                preview.Text = string.IsNullOrWhiteSpace(remark)
                    ? $"文件名：{baseCode}.wav"
                    : $"文件名：{baseCode}_{remark}.wav";
            }

            englishBox.TextChanged += (_, _) => UpdatePreview();
            chineseBox.TextChanged += (_, _) => UpdatePreview();
            UpdatePreview();

            var form = Controls.ToolboxDialog.BuildForm(
                Controls.ToolboxDialog.BuildField("英文", englishBox, "拼在文件名里，建议只用英文字母 / 数字。"),
                Controls.ToolboxDialog.BuildField("中文", chineseBox, "显示为卡片标题；留空则只显示英文。"),
                preview);
            var applied = await Controls.ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                form,
                "保存",
                "取消");
            if (!applied)
            {
                return null;
            }

            var remarkInput = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "名字不能为空", "英文或中文至少填一个。");
                return null;
            }

            return await ApplyAudioRenameAsync(kind, musicPath, remarkInput);
        }

        private async Task<string?> ApplyAudioRenameAsync(AudioAssetKind kind, string musicPath, string remarkInput)
        {
            if (_currentAssetLibrary is null || !File.Exists(musicPath))
            {
                return null;
            }

            var folderPath = GetAudioFolderPath(_currentAssetLibrary, kind);
            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, musicPath))
            {
                ReleaseBgmPlayerSource();
            }

            string? renamedPath;
            SetAudioNormalizing(kind, true);
            try
            {
                renamedPath = _audioAssetService.UpdateRemark(kind, folderPath, musicPath, remarkInput);
            }
            finally
            {
                SetAudioNormalizing(kind, false);
            }

            if (renamedPath is not null)
            {
                MigrateAudioMetadataForRename(kind, musicPath, renamedPath);
            }

            // 和背景图那条同一个道理：改名同步身份指纹（音乐 → BGM 列、环境音 → Scene 列；
            // 特殊音效没有剧情引用，不用管）。
            var audioIdentityColumn = kind switch
            {
                AudioAssetKind.Music => "BGM",
                AudioAssetKind.Ambient => "Scene",
                _ => null
            };
            if (_currentAssetLibrary is not null && renamedPath is not null && audioIdentityColumn is not null)
            {
                var identityCount = _storyAssetIndexSyncService.RenameAssetIdentity(
                    _currentAssetLibrary,
                    audioIdentityColumn,
                    Path.GetFileNameWithoutExtension(musicPath),
                    Path.GetFileNameWithoutExtension(renamedPath));
                if (identityCount > 0)
                {
                    AppendLog(LogKind.Info, $"{AudioAssetService.GetDisplayName(kind)}重命名：已更新 {identityCount} 个章节里的素材引用指纹。");
                }
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }

            RequestDelayedRefresh();
            var displayName = AudioAssetService.GetDisplayName(kind);
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已重命名",
                Path.GetFileName(renamedPath ?? musicPath),
                logMessage: $"已重命名{displayName}：{Path.GetFileName(musicPath)} → {Path.GetFileName(renamedPath ?? musicPath)}");
            return renamedPath;
        }

        // DeleteMusicAsync 已删：它只是转调 DeleteAudioAsync(Music, …)。

        private async Task<bool> DeleteAudioAsync(AudioAssetKind kind, string musicPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(musicPath))
            {
                return false;
            }

            // 两个"无声音"是停 BGM / 停环境音的兜底素材，位置固定，不允许删。
            if (DefaultAssetService.IsProtectedDefault(musicPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "默认素材不能删除",
                    $"{Path.GetFileName(musicPath)} 是随程序走的「无声音」素材，停音频时要用它兜底。");
                return false;
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                $"删除{AudioAssetService.GetDisplayName(kind)}",
                $"确定删除 {Path.GetFileName(musicPath)} 吗？",
                "删除",
                "取消",
                PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
            if (!confirmed)
            {
                return false;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var folderPath = GetAudioFolderPath(_currentAssetLibrary, kind);
            var beforeOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            var remainingPaths = beforeOrderedPaths
                .Where(path => !PathsEqual(path, musicPath))
                .ToList();
            // 删除会把后面的文件整体左移重命名 —— BGM / Scene / Scene_n 全是位置，
            // 不跟着改就会指向别的音频（和背景图删除同一个坑）。
            var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, remainingPaths);
            var oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, remainingPaths).OldLabels;
            LogAssetIndexRemapEvidence(displayName, beforeOrderedPaths, remainingPaths);

            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, musicPath))
            {
                ReleaseBgmPlayerSource();
                _playingMusicPath = null;
            }

            SetAudioNormalizing(kind, true);
            try
            {
                _audioAssetService.DeleteAndNormalize(kind, folderPath, musicPath);
            }
            finally
            {
                SetAudioNormalizing(kind, false);
            }

            DeleteBgmOriginal(kind, musicPath);
            if (_currentAssetLibrary is not null)
            {
                new BgmLoudnessCacheService().Remove(
                    _currentAssetLibrary.Path,
                    AudioAssetService.GetDisplayName(kind),
                    Path.GetFileName(musicPath));
            }

            var finalOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            MigrateAssetTagPaths(remainingPaths, finalOrderedPaths);
            if (indexRemap.Count > 0)
            {
                var newLabels = finalOrderedPaths
                    .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
                    .ToDictionary(item => item.index, item => item.Name);
                switch (kind)
                {
                    case AudioAssetKind.Music:
                        await SyncStoryGlobalAssetIndexesWithProgressAsync(
                            _currentAssetLibrary, displayName, "BGM",
                            indexRemap, oldLabels, newLabels, beforeOrderedPaths.Count);
                        break;
                    case AudioAssetKind.Ambient:
                        await SyncStoryGlobalAssetIndexesWithProgressAsync(
                            _currentAssetLibrary, displayName, "Scene",
                            indexRemap, oldLabels, newLabels, beforeOrderedPaths.Count);
                        break;
                    case AudioAssetKind.SoundEffect:
                        await SyncStorySoundEffectIndexesWithProgressAsync(
                            _currentAssetLibrary,
                            indexRemap, oldLabels, newLabels, beforeOrderedPaths.Count);
                        break;
                }

                AppendLog(LogKind.Info, $"删除{displayName}后已同步章节索引：{Path.GetFileName(musicPath)}");
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已删除",
                Path.GetFileName(musicPath),
                logMessage: $"已删除{displayName}：{Path.GetFileName(musicPath)}");
            return true;
        }

        private async Task<bool> ReplaceAudioAsync(AudioAssetKind kind, string musicPath)
        {
            if (_currentAssetLibrary is null || !File.Exists(musicPath))
            {
                return false;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var tempFolder = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AudioReplace", Guid.NewGuid().ToString("N"));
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

                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, musicPath))
                {
                    ReleaseBgmPlayerSource();
                }

                SetAudioNormalizing(kind, true);
                try
                {
                    File.Copy(tempWavPath, musicPath, overwrite: true);
                    AudioAssetService.DeleteIgnoredSidecarFiles(kind, GetAudioFolderPath(_currentAssetLibrary, kind));
                    // 内容换了：上一版留下的"初始文件"已经没意义，留着会让还原覆盖掉新内容。
                    DeleteBgmOriginal(kind, musicPath);
                }
                finally
                {
                    SetAudioNormalizing(kind, false);
                }

                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, musicPath))
                {
                    await ReloadBgmPlayerSourceAsync(musicPath);
                }

                var logMessage = $"已替换{displayName}素材：{Path.GetFileName(musicPath)} <- {Path.GetFileName(sourcePath)}";
                ShowFloatingTip(InfoBarSeverity.Success, $"{displayName}已替换", Path.GetFileName(musicPath), logMessage: logMessage);
                return true;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}替换失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"替换{displayName}失败：{Path.GetFileName(musicPath)}");
                return false;
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                try
                {
                    if (Directory.Exists(tempFolder))
                    {
                        Directory.Delete(tempFolder, recursive: true);
                    }
                }
                catch (Exception cleanupError)
                {
                    ToolboxLog.Warn($"清理替换临时目录失败：{tempFolder}", cleanupError);
                }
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

            var folderPath = GetSoundEffectFolderPath(_currentAssetLibrary);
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
                File.Copy(sourcePath, duplicatePath);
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
                TryDeleteFile(duplicatePath);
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

            var remark = await PromptAudioPlaceholderNameAsync(kind);
            if (remark is null)
            {
                return;
            }

            var folderPath = GetAudioFolderPath(_currentAssetLibrary, kind);
            Directory.CreateDirectory(folderPath);
            var prefix = AudioAssetService.GetPrefix(kind);
            var safeRemark = TextUtility.SanitizeRemark(remark);
            if (string.IsNullOrWhiteSpace(safeRemark))
            {
                safeRemark = "占位";
            }

            string? targetPath = null;
            for (var index = 99; index < 1000; index++)
            {
                var candidate = Path.Combine(folderPath, $"{prefix}{index}_{safeRemark}.wav");
                if (!File.Exists(candidate))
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
                var silenceSource = FindSoundAirPlaceholderPath();
                if (silenceSource is not null)
                {
                    File.Copy(silenceSource, targetPath);
                }
                else
                {
                    // 库里没有可复制的 SoundAir（老库非空目录不会自动补）时，
                    // 用默认素材同一份静音字节，不另造格式。
                    File.WriteAllBytes(targetPath, DefaultAssetService.CreateSilenceWavBytes());
                }

                // 按正常顺序重编号：现有条目的位置基本不变，占位落在最后。
                _audioAssetService.NormalizeFiles(kind, folderPath);
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已创建占位音频",
                    $"{safeRemark}（SoundAir 占位，之后用替换素材实装）",
                    logMessage: $"创建{AudioAssetService.GetDisplayName(kind)}占位：{safeRemark}");
            }
            catch (Exception error)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "创建占位失败", safeRemark, error);
            }
        }

        private string? FindSoundAirPlaceholderPath()
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            foreach (var folderPath in new[]
                     {
                         GetMusicFolderPath(_currentAssetLibrary),
                         GetAmbientSoundFolderPath(_currentAssetLibrary)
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

        private async Task<string?> PromptAudioPlaceholderNameAsync(AudioAssetKind kind)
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
            if (!await Controls.ToolboxDialog.ShowAsync(
                    RootGrid.XamlRoot,
                    $"新建{AudioAssetService.GetDisplayName(kind)}占位",
                    form,
                    "创建",
                    "取消"))
            {
                return null;
            }

            var remark = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
            return string.IsNullOrWhiteSpace(remark) ? "占位" : remark;
        }

        // NormalizeMusicFilesAsync 已删：它只是转调 NormalizeAudioFilesAsync(Music, …)。

        private async Task NormalizeAudioFilesAsync(AudioAssetKind kind, string musicFolderPath, IReadOnlyList<string>? orderedPaths = null)
        {
            _audioAssetService.NormalizeFiles(kind, musicFolderPath, orderedPaths);
            await Task.CompletedTask;
        }

    }
}
