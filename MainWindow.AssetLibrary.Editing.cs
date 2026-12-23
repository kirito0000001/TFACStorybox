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

        /// <summary>图片所属的图集分类键（backgrounds / props）；不在图集目录内返回 null。</summary>
        private string? GetImageSetCategoryKey(string imagePath)
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            if (string.Equals(
                folderPath,
                GetBackgroundFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase))
            {
                return "backgrounds";
            }

            return string.Equals(
                folderPath,
                GetPropImageFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase)
                    ? "props"
                    : null;
        }

        /// <summary>按图片所在的分类刷新当前卡片列表；不属于图集分类时不刷新。</summary>
        private void RefreshImageSetCardsFor(string imagePath)
        {
            if (GetImageSetCategoryKey(imagePath) is null)
            {
                return;
            }

            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        }

        private async Task<string?> RenameImageSetAssetAsync(string imagePath)
        {
            try
            {
                return await RenameImageSetAssetCoreAsync(imagePath);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "重命名素材失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"重命名素材失败：{Path.GetFileName(imagePath)}");
                return null;
            }
        }

        private async Task<string?> RenameImageSetAssetCoreAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return null;
            }

            if (DefaultAssetService.IsProtectedDefault(imagePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "默认素材不能重命名",
                    $"{Path.GetFileName(imagePath)} 是随程序走的默认背景，位置和名字都固定。");
                return null;
            }

            var isBackground = GetImageSetCategoryKey(imagePath) == "backgrounds";
            var displayName = isBackground ? "背景图" : "道具图片";
            var parsed = ImageSetService.ParseFileName(imagePath);
            var baseCode = ImageSetService.GetBaseCode(imagePath);
            var (englishPlaceholder, chinesePlaceholder) = isBackground
                ? ("例如：BathhouseNight", "例如：澡堂夜晚")
                : ("例如：KeyItem", "例如：钥匙");

            // 和特殊音效共用同一个双字段弹窗：英文在前、中文在后，
            // 文件名预览跟着基名走，避免手写第二套命名规则。
            var remarkInput = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                parsed.Remark,
                remark => $"{baseCode}_{remark}.png",
                englishPlaceholder,
                chinesePlaceholder);
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
                return null;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            string? updatedPath;
            _isNormalizingBackgroundImages = true;
            try
            {
                updatedPath = await Task.Run(() => _imageSetService.UpdateRemark(folderPath, imagePath, remarkInput));
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            // 重命名换掉的是文件名里的标签：号与位置都没变（剧情索引不用动），
            // 但身份指纹记的就是文件名，必须跟着改，否则下次打开章节会报一片
            // 「记录里那张素材已不在列表里」。
            if (_currentAssetLibrary is not null && updatedPath is not null)
            {
                // 初始文件跟着改名：不动它，一次重命名就让「还原初始文件」找不到备份。
                RenameImageAssetOriginal(imagePath, updatedPath);
                MigrateAssetTagPath(imagePath, updatedPath);
                // 只有背景图进剧情 BGindex；道具图片改名不需要扫描章节里的身份指纹。
                if (isBackground)
                {
                    var oldIdentityName = Path.GetFileNameWithoutExtension(imagePath);
                    var newIdentityName = Path.GetFileNameWithoutExtension(updatedPath);
                    var identityResult = _storyAssetIndexSyncService.RenameAssetIdentity(
                        _currentAssetLibrary,
                        "BGindex",
                        oldIdentityName,
                        newIdentityName);
                    SyncOpenStoryAssetIdentitiesAfterRename(
                        "BGindex",
                        oldIdentityName,
                        newIdentityName,
                        identityResult);
                    if (identityResult.ChangedChapterCount > 0)
                    {
                        AppendLog(LogKind.Info, $"{displayName}重命名：已更新 {identityResult.ChangedChapterCount} 个章节里的素材引用指纹。");
                    }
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
                $"{displayName}已重命名",
                Path.GetFileName(updatedPath ?? imagePath),
                logMessage: $"已重命名{displayName}：{Path.GetFileName(imagePath)} → {Path.GetFileName(updatedPath ?? imagePath)}");
            return updatedPath;
        }

        private async Task<bool> DeleteImageSetAssetAsync(string imagePath)
        {
            try
            {
                return await DeleteImageSetAssetCoreAsync(imagePath);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "删除素材失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"删除素材失败：{Path.GetFileName(imagePath)}");
                return !File.Exists(imagePath);
            }
        }

        private async Task<bool> DeleteImageSetAssetCoreAsync(string imagePath)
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

            var library = _currentAssetLibrary!;
            var folderPath = GetImageSetFolderOf(imagePath);
            var isBackground = GetImageSetCategoryKey(imagePath) == "backgrounds";
            var displayName = isBackground ? "背景图" : "道具图片";
            var beforeOrderedPaths = ImageSetService.GetFilePaths(folderPath);
            var deletedIndex = FindPathIndex(beforeOrderedPaths, imagePath);
            if (deletedIndex < 0)
            {
                return false;
            }

            List<StoryAssetReference> references = [];
            var referenceImpact = string.Empty;
            if (isBackground)
            {
                try
                {
                    references = await Task.Run(() => CollectBackgroundReferences(library, imagePath));
                }
                catch (Exception error)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        "无法统计背景图引用",
                        "为避免删完后剧情索引错位，这次删除已取消。错误详情已写入 Log。",
                        error,
                        $"删除背景图前统计引用失败：{Path.GetFileName(imagePath)}");
                    return false;
                }

                referenceImpact = BuildAssetReferenceImpactText(
                    references,
                    "删除后这些句子的 BGindex 会改为 0（黑屏默认背景），其余引用自动前移。");
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                $"删除{displayName}",
                $"确定删除 {Path.GetFileName(imagePath)} 吗？{referenceImpact}",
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

            // 删除会把后面的文件整体左移重命名 —— 剧情里的 BGindex 是位置，
            // 不跟着改就是静默错位。照「移动素材」同一条链：
            // 先按旧路径算映射 → 删 → 重命名 → 用**最终文件名**同步索引与身份指纹。
            // 道具图片不进剧情，不需要这一段。
            var indexRemap = new Dictionary<int, int>();
            var oldLabels = new Dictionary<int, string>();
            // 校验用的是**删除前**的张数：同步方法会拿它判"旧索引越界"，
            // 传删除后的张数会把旧列表末尾那张（旧索引 = 新张数）误判成越界、跳过迁移。
            var sourceAssetCount = 0;
            var remainingPaths = beforeOrderedPaths
                .Where(path => !PathsEqual(path, imagePath))
                .ToList();
            if (isBackground)
            {
                sourceAssetCount = beforeOrderedPaths.Count;
                indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, remainingPaths);
                // 被删掉的那个号本身没有“新位置”，必须显式映射到默认背景 0。
                // 否则引用原样留着：中间删一张会静默指到补位图，删末尾会越界。
                indexRemap[deletedIndex] = 0;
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
            // 初始文件同理：被删那位的备份一起删掉，剩下的人按位置搬家。
            DeleteImageAssetOriginal(imagePath);
            MigrateImageAssetOriginalsByPosition(remainingPaths, finalOrderedPaths);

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
            var referenceNote = references.Count > 0
                ? $"，已处理 {references.Count} 处剧情引用"
                : string.Empty;
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已删除",
                $"{Path.GetFileName(imagePath)}{referenceNote}",
                logMessage: $"已删除{displayName}：{Path.GetFileName(imagePath)}");
            return true;
        }

        private async Task<bool> ReplaceImageSetAssetAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return false;
            }

            if (DefaultAssetService.IsProtectedDefault(imagePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "默认素材不能替换",
                    $"{Path.GetFileName(imagePath)} 是随程序走的默认背景，替换会让黑屏 / 纯色引用对不上号。");
                return false;
            }

            var isBackground = GetImageSetCategoryKey(imagePath) == "backgrounds";
            var displayName = isBackground ? "背景图" : "道具图片";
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

                if (PathsEqual(sourcePath, imagePath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "没有替换",
                        "选择的是当前文件本身。");
                    return false;
                }

                // 替换会覆盖文件：先存初始文件（已有就不覆盖）。
                // 和规整共用同一份 —— 「还原初始文件」永远回到第一次被工具改动前的那一版。
                if (!BackupImageAssetOriginal(imagePath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"{displayName}未替换",
                        "创建初始文件备份失败，当前文件没有改动。");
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
                    await ThumbnailFactory.LoadThumbnailFromFileAsync(
                        BackgroundImageViewerImage,
                        imagePath,
                        shouldApply: () => _viewingBackgroundImagePath is { } current &&
                            PathsEqual(current, imagePath));
                }

                var logMessage = $"已替换{displayName}素材：{Path.GetFileName(imagePath)} <- {Path.GetFileName(sourcePath)}";
                ShowFloatingTip(InfoBarSeverity.Success, $"{displayName}已替换", Path.GetFileName(imagePath), logMessage: logMessage);
                return true;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}替换失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"替换{displayName}失败：{Path.GetFileName(imagePath)}");
                return false;
            }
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
            if (_currentCharacter is not { } character || !File.Exists(layerPath))
            {
                return null;
            }

            var displayName = GetCharacterLayerDisplayName(layerKind);
            var parsed = CharacterLayerAssetService.ParseFileName(layerPath, layerKind, string.Empty);

            string BuildPreview(string remark)
            {
                try
                {
                    var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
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
                            layerKind == CharacterLayerKind.Cloth ? character.Code : null);
                        return Path.GetFileName(targetPath);
                    }
                }
                catch
                {
                    // 预览失败不影响输入。
                }

                return $"{Path.GetFileNameWithoutExtension(layerPath)}_{remark}{Path.GetExtension(layerPath)}";
            }

            var remarkInput = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                parsed.Remark,
                BuildPreview,
                "例如：JK",
                "例如：十指交叉");
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
                return null;
            }

            try
            {
                // 服装/表情/装饰共用同一份实现。
                return await SetCharacterLayerRemarkAsync(layerKind, layerPath, remarkInput);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}重命名失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"重命名{displayName}失败：{Path.GetFileName(layerPath)}");
                return null;
            }
        }

        /// <summary>
        /// 立绘图层改备注 —— **服装 / 表情 / 装饰共用这一份**。
        ///
        /// 服装走 <see cref="CharacterLayerAssetService.RenameEntries"/>，
        /// 表情/装饰走 <c>RenameEntriesAndPreviewMeta</c>；范围数据只写 asset-map.json，
        /// 文件名只保留编号和备注。
        ///
        /// 【滚动位置必须保住】改完备注要回到原来那一条，不能跳回顶部。
        /// </summary>
        private async Task<string?> SetCharacterLayerRemarkAsync(
            CharacterLayerKind layerKind,
            string layerPath,
            string remark)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return null;
            }

            var character = _currentCharacter;
            var displayName = GetCharacterLayerDisplayName(layerKind);
            var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
            var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;

            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            var updatedEntries = _characterLayerAssetService.CreateRemarkEntries(
                folderPath,
                layerPath,
                layerKind,
                string.Empty,
                remark);
            var updatedIndex = _characterLayerAssetService.FindEntryIndex(updatedEntries, layerPath);

            SetCharacterLayerNormalizing(layerKind, true);
            try
            {
                _characterLayerAssetService.EnsureAssetMap(character);
                await Task.Run(() =>
                {
                    // 服装只改文件名；表情/装饰还要同步迁移小预览元数据。
                    if (layerKind == CharacterLayerKind.Cloth)
                    {
                        _characterLayerAssetService.RenameEntries(updatedEntries, layerKind, character.Code);
                    }
                    else
                    {
                        _characterLayerAssetService.RenameEntriesAndPreviewMeta(updatedEntries, layerKind);
                    }
                });
            }
            finally
            {
                SetCharacterLayerNormalizing(layerKind, false);
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            var updatedPath = updatedIndex >= 0
                ? CharacterLayerAssetService.GetTargetPath(
                    updatedEntries,
                    updatedIndex,
                    layerKind,
                    // 服装、表情、装饰的文件名都只保留编号和备注；角色代号在目录名里。
                    layerKind == CharacterLayerKind.Cloth ? character.Code : null)
                : null;
            if (updatedPath is not null)
            {
                RenameCharacterLayerOriginal(layerKind, layerPath, updatedPath);
                _characterLayerAssetService.RenameAsset(
                    character,
                    layerKind,
                    layerPath,
                    updatedPath);
                _characterWorkspaceService.MigratePortraitCheckpoints(
                    character,
                    [layerPath],
                    [updatedPath]);

                // 标签路径跟着改名走。
                MigrateAssetTagPath(layerPath, updatedPath);
            }

            if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
            {
                if (updatedPath is not null &&
                    GetSelectedCharacterLayerPath(layerKind) is { } selectedLayer &&
                    PathsEqual(selectedLayer, layerPath))
                {
                    SetSelectedCharacterLayer(layerKind, updatedPath);
                }

                ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
                // 改名可能发生在「图层浏览」整页网格里；这里只刷角色详情页的话，
                // 卡片标题仍绑着旧路径。
                RefreshCharacterLayerBrowseIfActive(layerKind);
            }

            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已重命名",
                Path.GetFileName(updatedPath ?? layerPath),
                logMessage: $"已重命名{displayName}：{Path.GetFileName(layerPath)} → {Path.GetFileName(updatedPath ?? layerPath)}");
            return updatedPath;
        }

        private Task<bool> DeleteCharacterClothAsync(string clothPath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Cloth, clothPath);
        }

        private Task<bool> DeleteCharacterFaceAsync(string facePath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Face, facePath);
        }

        private Task<bool> DeleteCharacterAdornAsync(string adornPath)
        {
            return DeleteCharacterLayerAsync(CharacterLayerKind.Adorn, adornPath);
        }

        private async Task<bool> ReplaceCharacterLayerAsync(CharacterLayerKind layerKind, string layerPath)
        {
            if (_currentCharacter is not { } character || !File.Exists(layerPath))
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

                var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
                var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
                await Task.Run(() => File.Copy(sourcePath, layerPath, overwrite: true));
                // 替换不是“处理”：新文件就是新的初版。旧的初始文件必须丢掉，
                // 否则「还原初始文件」会把刚换进来的素材又覆盖回旧版。
                DeleteCharacterLayerOriginal(layerKind, layerPath);

                if (_currentAssetLibrary is not null)
                {
                    TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                }

                _characterWorkspaceService.ClearPortraitCheckpoints(character, [layerPath]);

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
                    await LoadCharacterLayerViewerImageAsync(
                        layerPath,
                        layerKind,
                        () => _viewingCharacterLayer is { } current &&
                            current.Kind == layerKind &&
                            PathsEqual(current.Path, layerPath));
                }

                if (_isViewingCharacterComposite)
                {
                    await LoadCharacterCompositeViewerImagesAsync(
                        () => _isViewingCharacterComposite &&
                            _currentCharacter is not null &&
                            PathsEqual(_currentCharacter.Path, character.Path));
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

            var character = _currentCharacter;
            try
            {
                await Task.Run(() => _characterLayerAssetService.SetPortraitPreview(
                    character,
                    Path.GetFileName(layerPath),
                    sourcePath));
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "小预览设置失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"设置{GetCharacterLayerDisplayName(layerKind)}小预览失败：{Path.GetFileName(layerPath)}");
                return;
            }
            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(layerKind);

            RequestDelayedRefresh();
            var displayName = GetCharacterLayerDisplayName(layerKind);
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}小预览已设置",
                Path.GetFileName(layerPath),
                logMessage: $"已设置{displayName}小预览：{Path.GetFileName(layerPath)} <- {Path.GetFileName(sourcePath)}");
        }

    }
}
