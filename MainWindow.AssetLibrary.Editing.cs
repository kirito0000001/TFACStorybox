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

        private async Task<string?> RenameImageSetAssetAsync(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return null;
            }

            var isBackground = string.Equals(
                GetImageSetFolderOf(imagePath),
                GetBackgroundFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase);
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
                updatedPath = _imageSetService.UpdateRemark(folderPath, imagePath, remarkInput);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            // 重命名换掉的是文件名里的标签：号与位置都没变（剧情索引不用动），
            // 但**身份指纹记的就是文件名**，必须跟着改 —— 否则下次打开章节会报一片
            // 「记录里那张素材已不在列表里」（用户 2026-10-17 遇到的就是这个）。
            if (_currentAssetLibrary is not null && updatedPath is not null)
            {
                MigrateAssetTagPath(imagePath, updatedPath);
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

            var library = _currentAssetLibrary!;
            var folderPath = GetImageSetFolderOf(imagePath);
            var isBackground = string.Equals(
                folderPath,
                GetBackgroundFolderPath(library),
                StringComparison.OrdinalIgnoreCase);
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
                "删除背景图",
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

            // 删除会把后面的文件整体左移重命名 —— 剧情里的 BGindex 是**位置**，
            // 不跟着改就是静默错位（2026-11-24）。照「移动素材」同一条链：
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
                "背景图已删除",
                $"{Path.GetFileName(imagePath)}{referenceNote}",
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

            string BuildPreview(string remark)
            {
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

            // 三合一之后只留一个入口（2026-11-30）：服装/表情/装饰共用同一份实现。
            return await SetCharacterLayerRemarkAsync(layerKind, layerPath, remarkInput);
        }

        /// <summary>
        /// 立绘图层改备注 —— **服装 / 表情 / 装饰共用这一份**。
        ///
        /// 【为什么合并】原来有三个方法 <c>SetCharacterClothRemarkAsync</c> /
        /// <c>SetCharacterFaceRemarkAsync</c> / <c>SetCharacterAdornRemarkAsync</c>，
        /// 各 60 多行，**逐行只差一个 layerKind 参数**（2026-11-30 复核确认）。
        /// 三份并存意味着修一次要改三遍，漏一处就是行为不一致。
        ///
        /// 【有一处差异是**有意**的，不能抹平】
        /// 服装走 <see cref="CharacterLayerAssetService.RenameEntries"/>，
        /// 表情 / 装饰走 <c>RenameEntriesAndScopeMeta</c> —— scope meta（适用范围）
        /// 只对表情和装饰有意义。见下面的分支。
        ///
        /// 【滚动位置必须保住】改完备注要回到原来那一条，不能跳回顶部。
        /// </summary>
        private async Task<string?> SetCharacterLayerRemarkAsync(
            CharacterLayerKind layerKind,
            string layerPath,
            string? remarkOverride = null)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return null;
            }

            var displayName = GetCharacterLayerDisplayName(layerKind);
            var restoreHorizontalOffset = CharacterDetailScrollViewer.HorizontalOffset;
            var restoreVerticalOffset = CharacterDetailScrollViewer.VerticalOffset;
            var parsed = CharacterLayerAssetService.ParseFileName(layerPath, layerKind, string.Empty);
            var remark = remarkOverride ?? await PromptRemarkAsync(
                $"重命名{displayName}",
                parsed.Remark,
                layerKind switch
                {
                    CharacterLayerKind.Cloth => "例如：校服",
                    CharacterLayerKind.Face => "例如：微笑",
                    _ => "例如：帽子"
                });
            if (remark is null)
            {
                return null;
            }

            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(_currentCharacter, layerKind);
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
                // 服装没有 scope meta；表情 / 装饰有。这是唯一实质差异。
                if (layerKind == CharacterLayerKind.Cloth)
                {
                    _characterLayerAssetService.RenameEntries(updatedEntries, layerKind, _currentCharacter.Code);
                }
                else
                {
                    _characterLayerAssetService.RenameEntriesAndScopeMeta(updatedEntries, layerKind);
                }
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
                    // ⚠️ 服装的文件名带角色代号前缀（`Wei_DN00_校服.png`），
                    // 不传代号算出来的是 `DN00_校服.png` —— 和 RenameEntries 实际改出来的名字
                    // 对不上，于是原始版会改到错误的名字、选中项也会指向不存在的路径。
                    // 表情/装饰不带代号，传 null 与原实现一致。
                    layerKind == CharacterLayerKind.Cloth ? _currentCharacter.Code : null)
                : null;
            if (updatedPath is not null)
            {
                RenameCharacterLayerOriginal(layerKind, layerPath, updatedPath);
                if (GetSelectedCharacterLayerPath(layerKind) is { } selectedLayer &&
                    PathsEqual(selectedLayer, layerPath))
                {
                    SetSelectedCharacterLayer(layerKind, updatedPath);
                }

                // 标签路径跟着改名走。
                //
                // 【2026-11-30 补】这里原来**漏了** —— 做标签功能时立绘排在特殊音效之后，
                // 立绘这层没接上。用户确认：基本上是个素材都要标签，
                // 所以立绘和特殊音效都补上（标签功能本身以后再单独完善）。
                MigrateAssetTagPath(layerPath, updatedPath);
            }

            ReloadCharacterDetailLayersPreservingScroll(restoreHorizontalOffset, restoreVerticalOffset);
            // 改名可能发生在「图层浏览」整页网格里；这里只刷角色详情页的话，
            // 卡片标题仍绑着旧路径（用户 2026-12-02 报的“重命名后名字还是旧的”）。
            RefreshCharacterLayerBrowseIfActive(layerKind);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已重命名",
                Path.GetFileName(updatedPath ?? layerPath),
                logMessage: $"已重命名{displayName}：{Path.GetFileName(layerPath)}");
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
            var baseCode = AudioAssetService.GetBaseCode(musicPath);
            var remarkInput = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"重命名{displayName}",
                parsed.Remark,
                remark => $"{baseCode}_{remark}.wav");
            if (string.IsNullOrWhiteSpace(remarkInput))
            {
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
                var oldIdentityName = Path.GetFileNameWithoutExtension(musicPath);
                var newIdentityName = Path.GetFileNameWithoutExtension(renamedPath);
                var identityResult = _storyAssetIndexSyncService.RenameAssetIdentity(
                    _currentAssetLibrary,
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

            var library = _currentAssetLibrary!;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var folderPath = GetAudioFolderPath(library, kind);
            var beforeOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            var deletedIndex = FindPathIndex(beforeOrderedPaths, musicPath);
            if (deletedIndex < 0)
            {
                return false;
            }

            List<StoryAssetReference> references;
            try
            {
                references = await Task.Run(() => CollectAudioReferences(library, kind, musicPath));
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"无法统计{displayName}引用",
                    "为避免删完后剧情索引错位，这次删除已取消。错误详情已写入 Log。",
                    error,
                    $"删除{displayName}前统计引用失败：{Path.GetFileName(musicPath)}");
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
                $"确定删除 {Path.GetFileName(musicPath)} 吗？{referenceImpact}",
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
                .Where(path => !PathsEqual(path, musicPath))
                .ToList();
            // 删除会把后面的文件整体左移重命名 —— BGM / Scene / Scene_n 全是位置，
            // 不跟着改就会指向别的音频（和背景图删除同一个坑）。
            var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, remainingPaths);
            // 音乐/环境音有「无声音」兜底：被删掉的号显式回到 0。
            // 特殊音效没有空项，不能这样补，交给 SyncSoundEffectIndexes 摘函数。
            if (kind is AudioAssetKind.Music or AudioAssetKind.Ambient)
            {
                indexRemap[deletedIndex] = 0;
            }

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
            new BgmLoudnessCacheService().Remove(
                library.Path,
                displayName,
                Path.GetFileName(musicPath));

            var finalOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
            MigrateAssetTagPaths(remainingPaths, finalOrderedPaths);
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

                AppendLog(LogKind.Info, $"删除{displayName}后已同步章节索引：{Path.GetFileName(musicPath)}");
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
                $"{Path.GetFileName(musicPath)}{referenceNote}",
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
