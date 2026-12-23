using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 立绘图层的编辑事务：排序、删除、替换/还原带来的原始版、小预览与可用范围收尾。
///
/// 这些动作都会同时影响文件、旁挂元数据和剧情索引，统一收在这里，
/// 避免某个入口漏掉收尾步骤。
/// </summary>
public sealed partial class MainWindow
{
    // ---------------- 原始版（替换前的初始文件） ----------------

    private string? GetCharacterLayerOriginalPath(CharacterLayerKind layerKind, string layerPath)
    {
        if (_currentAssetLibrary is null || _currentCharacter is null)
        {
            return null;
        }

        return GetCharacterLayerOriginalPath(layerKind, layerPath, _currentAssetLibrary, _currentCharacter);
    }

    private static string? GetCharacterLayerOriginalPath(
        CharacterLayerKind layerKind,
        string layerPath,
        AssetLibraryInfo library,
        CharacterInfo character)
    {
        return WorkspacePathUtility.GetCharacterLayerOriginalPath(
            library,
            character,
            layerKind,
            layerPath);
    }

    private bool HasCharacterLayerOriginal(CharacterLayerKind layerKind, string layerPath)
    {
        var originalPath = GetCharacterLayerOriginalPath(layerKind, layerPath);
        return originalPath is not null && File.Exists(originalPath);
    }

    /// <summary>替换前保存第一版；已有第一版就不覆盖（和 BGM 的“最初版”口径一致）。</summary>
    private bool BackupCharacterLayerOriginal(CharacterLayerKind layerKind, string layerPath)
    {
        if (_currentAssetLibrary is null || _currentCharacter is null)
        {
            return false;
        }

        return BackupCharacterLayerOriginal(layerKind, layerPath, _currentAssetLibrary, _currentCharacter);
    }

    private bool BackupCharacterLayerOriginal(
        CharacterLayerKind layerKind,
        string layerPath,
        AssetLibraryInfo library,
        CharacterInfo character)
    {
        var originalPath = GetCharacterLayerOriginalPath(layerKind, layerPath, library, character);
        if (originalPath is null)
        {
            return false;
        }

        if (File.Exists(originalPath))
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
            File.Copy(layerPath, originalPath, overwrite: false);
            return true;
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"备份{GetCharacterLayerDisplayName(layerKind)}初始文件失败：{Path.GetFileName(layerPath)}", error);
            return false;
        }
    }

    private void RenameCharacterLayerOriginal(CharacterLayerKind layerKind, string oldPath, string newPath)
    {
        if (PathsEqual(oldPath, newPath))
        {
            return;
        }

        var oldOriginalPath = GetCharacterLayerOriginalPath(layerKind, oldPath);
        var newOriginalPath = GetCharacterLayerOriginalPath(layerKind, newPath);
        if (oldOriginalPath is null || newOriginalPath is null || !File.Exists(oldOriginalPath))
        {
            return;
        }

        try
        {
            if (File.Exists(newOriginalPath))
            {
                RecycleBinUtility.DeleteFile(oldOriginalPath);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(newOriginalPath)!);
            File.Move(oldOriginalPath, newOriginalPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"迁移{GetCharacterLayerDisplayName(layerKind)}初始文件失败：{Path.GetFileName(oldPath)}", error);
        }
    }

    private void MigrateCharacterLayerOriginalsByPosition(
        CharacterLayerKind layerKind,
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths)
    {
        var count = Math.Min(beforePaths.Count, afterPaths.Count);
        var staged = new List<(string TempPath, string TargetPath)>(count);
        for (var index = 0; index < count; index++)
        {
            if (PathsEqual(beforePaths[index], afterPaths[index]))
            {
                continue;
            }

            var oldOriginalPath = GetCharacterLayerOriginalPath(layerKind, beforePaths[index]);
            var newOriginalPath = GetCharacterLayerOriginalPath(layerKind, afterPaths[index]);
            if (oldOriginalPath is null || newOriginalPath is null || !File.Exists(oldOriginalPath))
            {
                continue;
            }

            var tempPath = oldOriginalPath + $".migrating-{Guid.NewGuid():N}";
            try
            {
                File.Move(oldOriginalPath, tempPath);
                staged.Add((tempPath, newOriginalPath));
            }
            catch (Exception error)
            {
                AppendLog(
                    LogKind.Warning,
                    $"暂存{GetCharacterLayerDisplayName(layerKind)}初始文件失败：{Path.GetFileName(oldOriginalPath)}",
                    error);
            }
        }

        foreach (var (tempPath, targetPath) in staged)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                if (File.Exists(targetPath))
                {
                    RecycleBinUtility.DeleteFile(targetPath);
                }

                File.Move(tempPath, targetPath);
            }
            catch (Exception error)
            {
                AppendLog(
                    LogKind.Warning,
                    $"落位{GetCharacterLayerDisplayName(layerKind)}初始文件失败：{Path.GetFileName(tempPath)}",
                    error);
            }
        }
    }

    private void DeleteCharacterLayerOriginal(CharacterLayerKind layerKind, string layerPath)
    {
        var originalPath = GetCharacterLayerOriginalPath(layerKind, layerPath);
        if (originalPath is null || !File.Exists(originalPath))
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteFile(originalPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"删除{GetCharacterLayerDisplayName(layerKind)}初始文件失败：{Path.GetFileName(layerPath)}", error);
        }
    }

    private void DeleteCharacterOriginals(CharacterInfo character)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var characterCode = TextUtility.SanitizeCharacterFolderName(character.Code);
        var folderPath = Path.Combine(GetCharacterLayerOriginalsRootPath(_currentAssetLibrary), characterCode);
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteDirectory(folderPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"清理角色初始文件目录失败：{folderPath}", error);
        }
    }

    /// <summary>角色英文代号变化后，把「规整前原件/立绘/&lt;代号&gt;」整目录迁到新代号。</summary>
    private void MigrateCharacterOriginalsFolder(
        AssetLibraryInfo library,
        CharacterInfo oldCharacter,
        CharacterInfo newCharacter)
    {
        var oldRoot = Path.Combine(
            GetCharacterLayerOriginalsRootPath(library),
            TextUtility.SanitizeCharacterFolderName(oldCharacter.Code));
        var newRoot = Path.Combine(
            GetCharacterLayerOriginalsRootPath(library),
            TextUtility.SanitizeCharacterFolderName(newCharacter.Code));
        if (PathsEqual(oldRoot, newRoot) || !Directory.Exists(oldRoot))
        {
            return;
        }

        try
        {
            if (!Directory.Exists(newRoot))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(newRoot)!);
                Directory.Move(oldRoot, newRoot);
                return;
            }

            foreach (var sourcePath in Directory.EnumerateFiles(oldRoot, "*", SearchOption.AllDirectories).ToList())
            {
                var relativePath = Path.GetRelativePath(oldRoot, sourcePath);
                var targetPath = Path.Combine(newRoot, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                if (File.Exists(targetPath))
                {
                    RecycleBinUtility.DeleteFile(targetPath);
                }

                File.Move(sourcePath, targetPath);
            }

            foreach (var directory in Directory
                .EnumerateDirectories(oldRoot, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }

            if (!Directory.EnumerateFileSystemEntries(oldRoot).Any())
            {
                Directory.Delete(oldRoot);
            }
        }
        catch (Exception error)
        {
            AppendLog(
                LogKind.Warning,
                $"迁移角色初始文件目录失败：{oldCharacter.Name}（{oldCharacter.Code}）",
                error);
        }
    }

    // ---------------- 角色 ----------------

    private async Task DeleteCharacterAsync(CharacterInfo character)
    {
        if (_currentAssetLibrary is null || !Directory.Exists(character.Path))
        {
            return;
        }

        var library = _currentAssetLibrary;
        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() =>
                _storyAssetIndexSyncService.CollectCharacterReferences(library, character));
        }
        catch (Exception error)
        {
            references = [];
            AppendLog(LogKind.Warning, $"统计角色引用失败：{character.Name}（{character.Code}）", error);
        }

        var referenceWarning = references.Count == 0
            ? string.Empty
            : $"\n\n有 {references.Count} 处剧情引用这个角色。删除后这些位会被清空（台词会变成旁白）。";

        // 有别名绑着它的话，删了主角色这些别名就成孤儿（素材全空但还在列表里）。
        var aliases = _characterWorkspaceService.GetLinkedAliases(library, character);
        var aliasWarning = aliases.Count == 0
            ? string.Empty
            : $"\n\n有 {aliases.Count} 个别名角色绑定到它（{string.Join("、", aliases.Select(item => $"{item.Name}（{item.Code}）"))}）。"
              + "删除后这些别名会失去素材，建议先把它们删掉或改成独立角色。";
        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "删除角色",
            $"确定删除角色“{character.Name}（{character.Code}）”吗？整个角色目录和所有图层都会被删除，且不可撤销。{referenceWarning}{aliasWarning}",
            "删除角色",
            "取消",
            PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
        if (!confirmed ||
            _currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path))
        {
            return;
        }

        try
        {
            _characterWorkspaceService.DeleteCharacter(character);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "删除角色失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"删除角色失败：{character.Name}（{character.Code}）");
            return;
        }

        // 角色目录删掉之后，剧情表格里指向它的格子必须一起清。
        // 表格存的是代号/名字字符串，和目录是否存在无关，所以放在删除之后清不影响匹配。
        var clearedChapters = Array.Empty<string>();
        var clearedReferences = true;
        try
        {
            clearedChapters = await Task.Run(() => _storyAssetIndexSyncService
                .ClearCharacterReferences(library, character)
                .ToArray());
        }
        catch (Exception error)
        {
            // 表格没清成功不能把角色"复活"，但要如实报出来，避免界面显示清理成功而实际有残留。
            clearedReferences = false;
            AppendLog(
                LogKind.Warning,
                $"清理角色剧情引用失败：{character.Name}（{character.Code}）",
                error);
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "角色已删除，但剧情引用没清干净",
                "详情已写入 Log，可在对应章节手动处理。",
                error,
                $"清理角色剧情引用失败：{character.Name}（{character.Code}）");
        }

        DeleteCharacterOriginals(character);
        if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
        {
            _characterDetailLoadCancellation?.Cancel();
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            _currentCharacter = null;
            ClearCharacterDetailPreview();
            UpdateAssetLibraryImportAvailability();
        }

        _assetLayerStack.RemoveAll(entry =>
            (entry.Kind is AssetLibraryLayerKind.CharacterDetail or AssetLibraryLayerKind.LayerBrowse) &&
            entry.Character is { } layerCharacter &&
            PathsEqual(layerCharacter.Path, character.Path));
        // 角色删了 = 栈里那几层没了：记忆要立刻跟着改，
        // 否则下次进分区会尝试恢复一个已经不存在的角色（然后整条栈截断）。
        RememberAssetLayerStack();
        TouchAssetLibraryLastEditedAt(library);
        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        RequestDelayedRefresh();
        // 清理失败时上面已经弹过警告了，这里不再叠一条"成功"，免得两条提示互相打架。
        if (clearedReferences)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "角色已删除",
                clearedChapters.Length == 0
                    ? $"{character.Name}（{character.Code}）"
                    : $"{character.Name}（{character.Code}），已清理 {clearedChapters.Length} 章里的引用",
                logMessage: clearedChapters.Length == 0
                    ? $"已删除角色：{character.Name}（{character.Code}）"
                    : $"已删除角色：{character.Name}（{character.Code}），清理剧情引用 {clearedChapters.Length} 章。");
        }
    }

    // ---------------- 排序 ----------------

    /// <summary>
    /// 图层顺序落地：位置映射 → 重命名 → 原始版迁移 → 同步剧情索引 → 重铺。
    /// 和背景图/音频同一条链；装饰的 1 起下标由索引同步服务自己换算。
    /// </summary>
    private async Task ApplyCharacterLayerOrderAsync(
        CharacterLayerKind layerKind,
        IReadOnlyList<string> orderedPaths)
    {
        if (_currentAssetLibrary is null ||
            _currentCharacter is null ||
            !IsCharacterLayerAssetEditable(layerKind) ||
            orderedPaths.Count == 0)
        {
            return;
        }

        var character = _currentCharacter;
        var library = _currentAssetLibrary;
        var selectedOldPath = GetSelectedCharacterLayerPath(layerKind);
        var selectedNewIndex = string.IsNullOrWhiteSpace(selectedOldPath)
            ? -1
            : FindPathIndex(orderedPaths, selectedOldPath);
        var beforeOrderedPaths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, orderedPaths);
        var oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, orderedPaths).OldLabels;
        LogAssetIndexRemapEvidence($"{character.Name} {GetCharacterLayerDisplayName(layerKind)}", beforeOrderedPaths, orderedPaths);

        var entries = orderedPaths
            .Select(path => CharacterLayerAssetService.ParseFileName(path, layerKind, string.Empty))
            .ToList();
        _characterLayerAssetService.EnsureAssetMap(character);
        SetCharacterLayerNormalizing(layerKind, true);
        try
        {
            await Task.Run(() => _characterLayerAssetService.RenameEntriesAndPreviewMeta(
                entries,
                layerKind,
                layerKind == CharacterLayerKind.Cloth ? character.Code : null));
        }
        finally
        {
            SetCharacterLayerNormalizing(layerKind, false);
        }

        var finalOrderedPaths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        _characterWorkspaceService.MigratePortraitCheckpoints(character, orderedPaths, finalOrderedPaths);
        MigrateCharacterLayerOriginalsByPosition(layerKind, orderedPaths, finalOrderedPaths);
        var fileNameRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < Math.Min(orderedPaths.Count, finalOrderedPaths.Count); index++)
        {
            var oldFileName = Path.GetFileName(orderedPaths[index]);
            var newFileName = Path.GetFileName(finalOrderedPaths[index]);
            if (!string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
            {
                fileNameRenames[oldFileName] = newFileName;
            }
        }

        _characterLayerAssetService.RenameAssets(character, layerKind, fileNameRenames);
        _characterLayerAssetService.SyncAssetOrder(character, layerKind);

        // 标签路径跟着重排走（和音频重排使用同一套迁移）。
        MigrateAssetTagPaths(beforeOrderedPaths, finalOrderedPaths, orderedPaths);

        var newLabels = finalOrderedPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);

        await SyncStoryCharacterLayerIndexesWithProgressAsync(
            library,
            character,
            layerKind,
            indexRemap,
            oldLabels,
            newLabels,
            beforeOrderedPaths.Count);

        if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
        {
            SelectCharacterLayerAt(layerKind, finalOrderedPaths, selectedNewIndex);
            if (CharacterDetailPage.Visibility == Visibility.Visible)
            {
                ReloadCharacterDetailLayersPreservingScroll();
            }

            RefreshCharacterLayerBrowseIfActive(layerKind);
        }

        TouchAssetLibraryLastEditedAt(library);
        RequestDelayedRefresh();
        if (indexRemap.Count > 0)
        {
            AppendLog(LogKind.User, $"已调整{GetCharacterLayerDisplayName(layerKind)}顺序并同步剧情索引。");
        }
    }

    // ---------------- 删除 ----------------

    private async Task<bool> DeleteCharacterLayerAsync(CharacterLayerKind layerKind, string layerPath)
    {
        try
        {
            return await DeleteCharacterLayerCoreAsync(layerKind, layerPath);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                $"{GetCharacterLayerDisplayName(layerKind)}删除失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"删除{GetCharacterLayerDisplayName(layerKind)}失败：{Path.GetFileName(layerPath)}");
            return !File.Exists(layerPath);
        }
    }

    private async Task<bool> DeleteCharacterLayerCoreAsync(CharacterLayerKind layerKind, string layerPath)
    {
        if (_currentAssetLibrary is null ||
            _currentCharacter is null ||
            !IsCharacterLayerAssetEditable(layerKind) ||
            !File.Exists(layerPath))
        {
            return false;
        }

        var character = _currentCharacter;
        var library = _currentAssetLibrary;
        var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
        var beforeOrderedPaths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        var deletedIndex = FindPathIndex(beforeOrderedPaths, layerPath);
        var selectedOldPath = GetSelectedCharacterLayerPath(layerKind);
        var selectedOldIndex = string.IsNullOrWhiteSpace(selectedOldPath)
            ? -1
            : FindPathIndex(beforeOrderedPaths, selectedOldPath);
        if (deletedIndex < 0)
        {
            return false;
        }

        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() =>
                _storyAssetIndexSyncService.CollectCharacterLayerReferences(
                    library,
                    character,
                    layerKind,
                    deletedIndex));
        }
        catch (Exception error)
        {
            references = [];
            AppendLog(LogKind.Warning, $"统计{GetCharacterLayerDisplayName(layerKind)}引用失败：{Path.GetFileName(layerPath)}", error);
        }

        var displayName = GetCharacterLayerDisplayName(layerKind);
        var resetHint = deletedIndex == 0 && layerKind != CharacterLayerKind.Adorn
            ? "这张是 0 号：被引用的句子会落到补位上来的新第一张（剧情没有空服装/空表情）。"
            : "删除后这些句子会重置为 0（服装/表情=列表第一张，装饰=无装饰）。";
        var referenceWarning = references.Count == 0
            ? string.Empty
            : $"\n\n有 {references.Count} 处剧情引用这一张。{resetHint}其余句子的编号会自动迁移。";
        var folderName = Path.GetFileNameWithoutExtension(layerPath);
        var confirmed = await ConfirmDeleteAsync(
            $"删除{displayName}",
            $"确定删除 {folderName} 吗？{referenceWarning}");
        if (!confirmed)
        {
            return false;
        }

        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            _currentCharacter is null ||
            !PathsEqual(_currentCharacter.Path, character.Path))
        {
            return false;
        }

        _characterLayerAssetService.EnsureAssetMap(character);
        SetCharacterLayerNormalizing(layerKind, true);
        try
        {
            var entries = _characterLayerAssetService.DeleteFileAndCreateRemainingEntries(
                layerPath,
                folderPath,
                layerKind,
                string.Empty);

            // 文件删成功后再清旁挂数据：万一文件被占用，原图和预览都还在。
            _characterLayerAssetService.DeleteAsset(character, layerKind, layerPath);

            // 小预览先摘掉：否则重编号后旧 key 可能和新 key 撞上，预览会串到别的图层。
            _characterLayerAssetService.RemovePortraitPreview(character, Path.GetFileName(layerPath));
            DeleteCharacterLayerOriginal(layerKind, layerPath);
            _characterWorkspaceService.ClearPortraitCheckpoints(character, [layerPath]);
            await Task.Run(() => _characterLayerAssetService.RenameEntriesAndPreviewMeta(
                entries,
                layerKind,
                layerKind == CharacterLayerKind.Cloth ? character.Code : null));
        }
        finally
        {
            SetCharacterLayerNormalizing(layerKind, false);
        }

        var finalOrderedPaths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        var remainingBeforePaths = beforeOrderedPaths
            .Where((_, index) => index != deletedIndex)
            .ToList();
        _characterWorkspaceService.MigratePortraitCheckpoints(character, remainingBeforePaths, finalOrderedPaths);
        MigrateCharacterLayerOriginalsByPosition(layerKind, remainingBeforePaths, finalOrderedPaths);
        MigrateAssetTagPaths(remainingBeforePaths, finalOrderedPaths);
        var fileNameRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var oldIndex = 0; oldIndex < beforeOrderedPaths.Count; oldIndex++)
        {
            if (oldIndex == deletedIndex)
            {
                continue;
            }

            var newIndex = oldIndex < deletedIndex ? oldIndex : oldIndex - 1;
            if (newIndex >= 0 && newIndex < finalOrderedPaths.Count)
            {
                var oldFileName = Path.GetFileName(beforeOrderedPaths[oldIndex]);
                var newFileName = Path.GetFileName(finalOrderedPaths[newIndex]);
                if (!string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    fileNameRenames[oldFileName] = newFileName;
                }
            }
        }

        _characterLayerAssetService.RenameAssets(character, layerKind, fileNameRenames);
        _characterLayerAssetService.SyncAssetOrder(character, layerKind);

        var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, finalOrderedPaths);
        var oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, finalOrderedPaths).OldLabels;
        var newLabels = finalOrderedPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);

        await SyncStoryCharacterLayerIndexesWithProgressAsync(
            library,
            character,
            layerKind,
            indexRemap,
            oldLabels,
            newLabels,
            beforeOrderedPaths.Count,
            deletedAssetIndex: deletedIndex);

        var selectedNewIndex = selectedOldIndex < 0 || selectedOldIndex == deletedIndex
            ? -1
            : selectedOldIndex < deletedIndex ? selectedOldIndex : selectedOldIndex - 1;
        if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
        {
            SelectCharacterLayerAt(layerKind, finalOrderedPaths, selectedNewIndex);
            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(layerKind);
            UpdateCharacterLayerRestoreButton();
        }

        TouchAssetLibraryLastEditedAt(library);
        RequestDelayedRefresh();
        ShowFloatingTip(
            InfoBarSeverity.Success,
            $"{displayName}已删除",
            folderName,
            logMessage: $"已删除{displayName}：{folderName}");
        return true;
    }

    // ---------------- 替换 / 还原 ----------------

    private void UpdateCharacterLayerRestoreButton()
    {
        if (BackgroundImageViewerRestoreButton is null)
        {
            return;
        }

        if (_viewingCharacterLayer is not { } layer)
        {
            BackgroundImageViewerRestoreButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (!IsCharacterLayerAssetEditable(layer.Kind))
        {
            BackgroundImageViewerRestoreButton.Visibility = Visibility.Collapsed;
            return;
        }

        var hasOriginal = HasCharacterLayerOriginal(layer.Kind, layer.Path);
        BackgroundImageViewerRestoreButton.Visibility = Visibility.Visible;
        BackgroundImageViewerRestoreButton.Value = hasOriginal ? "可还原" : "无初始文件";
        BackgroundImageViewerRestoreButton.IsReadOnly = !hasOriginal;
    }

    private async void BackgroundImageViewerRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewingCharacterLayer is { } layer)
        {
            await RestoreCharacterLayerAsync(layer.Kind, layer.Path);
            return;
        }

        // 背景图 / 道具图：同一条「初始文件」制度，覆盖后把备份删掉。
        if (_viewingBackgroundImagePath is { } imagePath)
        {
            await RestoreViewedImageAssetAsync(imagePath);
        }
    }

    private async Task<bool> RestoreCharacterLayerAsync(CharacterLayerKind layerKind, string layerPath)
    {
        if (_currentAssetLibrary is null || _currentCharacter is null || !File.Exists(layerPath))
        {
            return false;
        }

        var library = _currentAssetLibrary;
        var character = _currentCharacter;
        var originalPath = GetCharacterLayerOriginalPath(layerKind, layerPath);
        if (originalPath is null || !File.Exists(originalPath))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有初始文件",
                "这条素材还没有替换过，不需要还原。");
            return false;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            $"还原{GetCharacterLayerDisplayName(layerKind)}",
            $"用初始文件覆盖 {Path.GetFileName(layerPath)} 吗？当前替换后的内容会丢失。",
            "还原",
            "取消"));
        if (!confirmed ||
            _currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            _currentCharacter is null ||
            !PathsEqual(_currentCharacter.Path, character.Path))
        {
            return false;
        }

        if (!RestoreCharacterLayerFromOriginal(layerKind, layerPath, character, out var restoreError))
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "还原失败",
                restoreError,
                logMessage: $"还原{GetCharacterLayerDisplayName(layerKind)}失败：{Path.GetFileName(layerPath)}");
            return false;
        }

        TouchAssetLibraryLastEditedAt(library);
        ReloadCharacterDetailLayersPreservingScroll();
        RefreshCharacterLayerBrowseIfActive(layerKind);
        UpdateCharacterLayerRestoreButton();
        await UpdatePortraitNormalizeButtonAsync();
        ResetBackgroundReferencesUi(IsCharacterLayerAssetEditable(layerKind));
        if (_viewingCharacterLayer is { } viewingLayer &&
            viewingLayer.Kind == layerKind &&
            PathsEqual(viewingLayer.Path, layerPath))
        {
            // 原图和规整图的画布尺寸、缩放基准都可能不同；不重置的话，
            // 查看器会沿用规整时的 3200% 缩放，看起来又糊又偏。
            BackgroundImageViewerImage.Source = null;
            await LoadCharacterLayerViewerImageAsync(layerPath, layerKind);
            ResetBackgroundImageViewerTransform();
            UpdateImageViewerFilmstrip(layerPath, refreshThumbnails: true);
            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        RequestDelayedRefresh();
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "已还原初始文件",
            Path.GetFileName(layerPath),
            logMessage: $"已还原{GetCharacterLayerDisplayName(layerKind)}初始文件：{Path.GetFileName(layerPath)}");
        return true;
    }

    /// <summary>把单张图层从初始文件还原。调用方负责刷新 UI / 进度。</summary>
    private bool RestoreCharacterLayerFromOriginal(
        CharacterLayerKind layerKind,
        string layerPath,
        CharacterInfo character,
        out string error)
    {
        error = string.Empty;
        var originalPath = GetCharacterLayerOriginalPath(layerKind, layerPath);
        if (originalPath is null || !File.Exists(originalPath))
        {
            error = "没有初始文件，已跳过。";
            return false;
        }

        try
        {
            File.Copy(originalPath, layerPath, overwrite: true);
        }
        catch (Exception copyError)
        {
            error = $"覆盖文件失败：{copyError.Message}";
            return false;
        }

        DeleteCharacterLayerOriginal(layerKind, layerPath);
        _characterWorkspaceService.ClearPortraitCheckpoints(character, [layerPath]);
        return true;
    }

    private async void RestoreAllCharacterLayersButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetCurrentCharacterLayerBrowseKind() is { } layerKind)
        {
            await RestoreAllCharacterLayersAsync(layerKind);
        }
    }

    /// <summary>
    /// 批量还原**当前图层列表**（服装/表情/装饰之一），不跨图层。
    /// 没有初始文件的素材跳过，不会把它们当成待还原项。
    /// </summary>
    private async Task<bool> RestoreAllCharacterLayersAsync(CharacterLayerKind layerKind)
    {
        if (_currentAssetLibrary is null || _currentCharacter is null)
        {
            return false;
        }

        var library = _currentAssetLibrary;
        var character = _currentCharacter;
        var displayName = GetCharacterLayerDisplayName(layerKind);
        var paths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        var targets = paths
            .Where(path => HasCharacterLayerOriginal(layerKind, path))
            .ToList();
        var skipped = paths.Count - targets.Count;
        if (targets.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有可还原的初始文件",
                $"当前{displayName}列表里没有带初始文件的素材。");
            return false;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            $"还原{displayName}列表",
            $"将还原当前列表中有初始文件的 {targets.Count} 张素材；没有初始文件的 {skipped} 张会跳过，其他图层不会动。",
            "还原",
            "取消"));
        if (!confirmed ||
            _currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            _currentCharacter is null ||
            !PathsEqual(_currentCharacter.Path, character.Path))
        {
            return false;
        }

        ShowGlobalProgress($"还原{displayName}", $"{targets.Count} 张");
        var restored = 0;
        var failed = 0;
        string? lastError = null;
        try
        {
            foreach (var path in targets)
            {
                var cancellationToken = GetGlobalProgressCancellationToken();
                cancellationToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress(
                    $"正在还原 {Path.GetFileName(path)}",
                    restored * 100d / targets.Count,
                    $"{restored + failed + 1} / {targets.Count}");
                if (RestoreCharacterLayerFromOriginal(layerKind, path, character, out var error))
                {
                    restored++;
                }
                else
                {
                    failed++;
                    lastError = error;
                }
            }
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消", "已还原的素材不会回滚。");
            await HideGlobalProgressAfterDelayAsync();
            FinishRestoreAllCharacterLayers(layerKind, library);
            return false;
        }

        CompleteGlobalProgress(
            failed == 0 ? $"已还原 {restored} 张" : $"还原完成：成功 {restored}，失败 {failed}",
            failed == 0 ? displayName : lastError);
        await HideGlobalProgressAfterDelayAsync();
        FinishRestoreAllCharacterLayers(layerKind, library);

        if (failed == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"{displayName}已还原",
                $"当前列表 {restored} 张已回到初版。");
        }
        else
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "还原完成，但有失败项",
                $"成功 {restored} 张，失败 {failed} 张。{lastError}",
                logMessage: $"{displayName}批量还原：成功 {restored}，失败 {failed}。");
        }

        return restored > 0;
    }

    private void FinishRestoreAllCharacterLayers(CharacterLayerKind layerKind, AssetLibraryInfo library)
    {
        if (_currentAssetLibrary is null || !PathsEqual(_currentAssetLibrary.Path, library.Path))
        {
            return;
        }

        TouchAssetLibraryLastEditedAt(library);
        ReloadCharacterDetailLayersPreservingScroll();
        RefreshCharacterLayerBrowseIfActive(layerKind);
        UpdateCharacterLayerRestoreButton();
        _ = UpdatePortraitNormalizeButtonAsync();
        RequestDelayedRefresh();
    }

    private void SelectCharacterLayerAt(
        CharacterLayerKind layerKind,
        IReadOnlyList<string> orderedPaths,
        int index)
    {
        if (index >= 0 && index < orderedPaths.Count)
        {
            SetSelectedCharacterLayer(layerKind, orderedPaths[index]);
            return;
        }

        if (layerKind == CharacterLayerKind.Cloth)
        {
            foreach (var kind in new[]
            {
                CharacterLayerKind.Cloth,
                CharacterLayerKind.Face,
                CharacterLayerKind.Adorn,
                CharacterLayerKind.Vfx
            })
            {
                SetSelectedCharacterLayerField(kind, null);
            }

            return;
        }

        SetSelectedCharacterLayerField(layerKind, null);
    }

    private void SetCharacterLayerNormalizing(CharacterLayerKind layerKind, bool value)
    {
        switch (layerKind)
        {
            case CharacterLayerKind.Cloth:
                _isNormalizingCharacterClothes = value;
                break;
            case CharacterLayerKind.Face:
                _isNormalizingCharacterFaces = value;
                break;
            case CharacterLayerKind.Adorn:
                _isNormalizingCharacterAdorns = value;
                break;
        }
    }
}
