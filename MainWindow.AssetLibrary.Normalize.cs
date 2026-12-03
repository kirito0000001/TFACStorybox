using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using static GalExcleTools.Services.FileSystemUtility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 立绘「规整图片」：把当前图层（或同角色全部图层）按 5282×4500 画布重新输出。
///
/// 编辑器是独立页（PortraitNormalizePage），不是弹窗；关闭/上一层走统一层栈。
/// 画布变换写进 character.json：
///   Scale / OffsetX / OffsetY / ReferencePreset
/// 以后新增单个服装、表情或装饰时，可以沿用同一组参考，避免和旧图层错位。
/// </summary>
public sealed partial class MainWindow
{
    private readonly PortraitCanvasNormalizationService _portraitCanvasNormalizationService = new();
    private readonly PhotoshopPortraitNormalizationService _photoshopPortraitNormalizationService = new();
    private int _portraitNormalizeRequest;
    private CharacterInfo? _portraitNormalizeCharacter;
    private CharacterLayerKind _portraitNormalizeLayerKind;
    private string? _portraitNormalizePath;
    private bool _portraitNormalizeApplying;

    private async Task UpdatePortraitNormalizeButtonAsync()
    {
        if (BackgroundImageViewerNormalizeButton is null)
        {
            return;
        }

        var viewingLayer = _viewingCharacterLayer;
        if (viewingLayer is null || !IsCharacterLayerAssetEditable(viewingLayer.Kind))
        {
            BackgroundImageViewerNormalizeButton.Visibility = Visibility.Collapsed;
            return;
        }

        var request = ++_portraitNormalizeRequest;
        BackgroundImageViewerNormalizeButton.Visibility = Visibility.Visible;
        BackgroundImageViewerNormalizeButton.Value = "检查中…";
        BackgroundImageViewerNormalizeButton.IsReadOnly = true;
        var size = await ReadImagePixelSizeAsync(viewingLayer.Path);
        if (request != _portraitNormalizeRequest ||
            _viewingCharacterLayer is not { } currentLayer ||
            !PathsEqual(currentLayer.Path, viewingLayer.Path))
        {
            return;
        }

        var compliant = size is { } sizeValue &&
            sizeValue.Width == PortraitCanvasSpec.Width &&
            sizeValue.Height == PortraitCanvasSpec.Height;
        BackgroundImageViewerNormalizeButton.Value = compliant ? "已合规" : "需要规整";
        BackgroundImageViewerNormalizeButton.IsReadOnly = false;
        ToolTipService.SetToolTip(
            BackgroundImageViewerNormalizeButton,
            compliant
                ? $"当前文件已是 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height}，点开仍可重新定位。"
                : $"当前文件不是 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height}，点开拖动/缩放后输出。");
    }

    private async void BackgroundImageViewerNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCharacter is null || _viewingCharacterLayer is not { } viewingLayer)
        {
            return;
        }

        await ShowPortraitNormalizePageAsync(viewingLayer.Path, viewingLayer.Kind);
    }

    private async Task ShowPortraitNormalizePageAsync(string imagePath, CharacterLayerKind layerKind)
    {
        if (_currentCharacter is null || _currentAssetLibrary is null || !File.Exists(imagePath))
        {
            return;
        }

        var size = await ReadImagePixelSizeAsync(imagePath);
        if (size is null)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "无法读取图片", Path.GetFileName(imagePath));
            return;
        }

        var character = _currentCharacter;
        var checkpoint = _characterWorkspaceService.GetPortraitCheckpoint(character, imagePath);
        var profile = _characterWorkspaceService.GetPortraitCanvasProfile(character);
        if (checkpoint is not null)
        {
            // 上次未应用的调整优先恢复，程序意外关闭也能接上。
            profile = new CharacterPortraitCanvasProfile
            {
                Scale = checkpoint.Scale,
                OffsetX = checkpoint.OffsetX,
                OffsetY = checkpoint.OffsetY,
                ReferencePreset = checkpoint.ReferencePreset
            };
        }
        else if (profile is not null &&
            size.Value.Width == PortraitCanvasSpec.Width &&
            size.Value.Height == PortraitCanvasSpec.Height)
        {
            // 已经 5282×4500 的文件视为“已规整过”；再打开用恒等变换，避免重复套缩放/偏移。
            profile = new CharacterPortraitCanvasProfile
            {
                Scale = 1,
                OffsetX = 0,
                OffsetY = 0,
                ReferencePreset = profile.ReferencePreset
            };
        }

        _portraitNormalizeCharacter = character;
        _portraitNormalizeLayerKind = layerKind;
        _portraitNormalizePath = imagePath;
        await PortraitNormalizePage.LoadAsync(
            imagePath,
            size.Value.Width,
            size.Value.Height,
            layerKind,
            profile,
            CollectPortraitReferenceOptions(character, imagePath),
            checkpoint is not null,
            checkpoint?.SavedAt);

        CollapseAssetDetailLayers();
        AssetBrowserHost?.SetCardsVisible(false);
        PortraitNormalizePage.Visibility = Visibility.Visible;
        SetAssetLibraryPath(imagePath);
        SetAssetLibraryBackEnabled(true);
        PushAssetLayerEntry(new AssetLibraryLayerEntry(
            AssetLibraryLayerKind.PortraitNormalize,
            Character: character,
            LayerKind: layerKind,
            ImagePath: imagePath),
            replaceSameKind: true);
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(PortraitNormalizePage, forward: true);
        }

        AppendLog(LogKind.User, $"打开立绘规整：{Path.GetFileName(imagePath)}");
    }

    private void PortraitNormalizePage_SaveCheckpointRequested(object? sender, EventArgs e)
    {
        if (_portraitNormalizeCharacter is not { } character || _portraitNormalizePath is not { } imagePath)
        {
            return;
        }

        try
        {
            var transform = PortraitNormalizePage.ReadTransform();
            var savedAt = DateTime.Now;
            _characterWorkspaceService.SavePortraitCheckpoint(character, imagePath, new CharacterPortraitCheckpoint
            {
                Scale = transform.Scale,
                OffsetX = transform.OffsetX,
                OffsetY = transform.OffsetY,
                ReferencePreset = transform.ReferencePreset,
                SavedAt = savedAt
            });
            PortraitNormalizePage.MarkCheckpointSaved(savedAt);
            ShowFloatingTip(InfoBarSeverity.Success, "标签坐标已保存", "按 Ctrl+Z 可回到保存时的位置和缩放。");
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "保存标签坐标失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"保存立绘标签坐标失败：{Path.GetFileName(imagePath)}");
        }
    }

    private async void PortraitNormalizePage_CancelRequested(object? sender, EventArgs e)
    {
        await GoBackOneAssetLayerAsync();
    }

    private async void PortraitNormalizePage_ApplyCurrentRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(applyAll: false);
    }

    private async void PortraitNormalizePage_ApplyAllRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(applyAll: true);
    }

    private async Task ApplyPortraitNormalizePageAsync(bool applyAll)
    {
        if (_portraitNormalizeApplying ||
            _portraitNormalizeCharacter is not { } character ||
            _portraitNormalizePath is not { } imagePath)
        {
            return;
        }

        _portraitNormalizeApplying = true;
        try
        {
            var transform = PortraitNormalizePage.ReadTransform();
            var applied = await ApplyPortraitNormalizationAsync(
                character,
                _portraitNormalizeLayerKind,
                imagePath,
                transform,
                applyAll);
            if (applied)
            {
                await GoBackOneAssetLayerAsync();
            }
        }
        finally
        {
            _portraitNormalizeApplying = false;
        }
    }

    /// <summary>
    /// 规整前决定走 Photoshop 还是内置。只有在 PS 没启动时才弹选择；
    /// PS 已经在跑就直接用，避免每次点应用都多一个确认。
    /// </summary>
    private async Task<bool?> ChoosePortraitNormalizeBackendAsync()
    {
        if (PhotoshopPortraitNormalizationService.IsRunning())
        {
            return true;
        }

        var choice = await _dialogService.ShowAsync(new DialogRequest(
            "Photoshop 未运行",
            "立绘规整可以使用 Photoshop 的 Bicubic Sharper 重采样，也可以直接使用内置算法。要现在启动 Photoshop 吗？",
            "打开 Photoshop",
            "取消",
            "使用内置"));
        if (choice == DialogResultKind.Secondary)
        {
            return false;
        }

        if (choice != DialogResultKind.Primary)
        {
            return null;
        }

        ShowGlobalProgress("启动 Photoshop", "正在等待 Photoshop 就绪…");
        (bool Success, string Message) startResult;
        try
        {
            startResult = await PhotoshopPortraitNormalizationService.EnsureStartedAsync(
                GetGlobalProgressCancellationToken());
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消", "没有启动 Photoshop。");
            await HideGlobalProgressAfterDelayAsync();
            return null;
        }

        CompleteGlobalProgress(
            startResult.Success ? "Photoshop 已启动" : "Photoshop 启动失败",
            startResult.Success ? "继续规整" : startResult.Message);
        await HideGlobalProgressAfterDelayAsync();
        if (startResult.Success)
        {
            return true;
        }

        var fallback = await _dialogService.ConfirmAsync(new DialogRequest(
            "Photoshop 启动失败",
            $"{startResult.Message}\n要改用内置重采样继续吗？",
            "使用内置",
            "取消"));
        return fallback ? false : null;
    }

    private async Task<bool> ApplyPortraitNormalizationAsync(
        CharacterInfo character,
        CharacterLayerKind currentKind,
        string currentPath,
        PortraitNormalizeTransform transform,
        bool applyAll)
    {
        var currentLayer = new CharacterLayerViewerState(currentKind, currentPath);
        var targets = CollectPortraitNormalizeTargets(character, currentLayer, applyAll);
        if (targets.Count == 0)
        {
            return false;
        }

        var usePhotoshop = await ChoosePortraitNormalizeBackendAsync();
        if (usePhotoshop is null)
        {
            return false;
        }

        var rollbackFolder = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "PortraitNormalizeRollback",
            Guid.NewGuid().ToString("N"));
        var rollbackFiles = new List<(string Target, string Backup)>();
        try
        {
            Directory.CreateDirectory(rollbackFolder);
            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index];
                var backupPath = Path.Combine(
                    rollbackFolder,
                    $"{index:D3}_{Path.GetFileName(target.Path)}");
                File.Copy(target.Path, backupPath, overwrite: true);
                rollbackFiles.Add((target.Path, backupPath));
            }
        }
        catch (Exception error)
        {
            DeleteRollbackFolder(rollbackFolder);
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "规整未开始",
                "创建回滚备份失败，原文件未改动。",
                error,
                "创建立绘规整回滚备份失败。");
            return false;
        }

        ShowGlobalProgress("规整立绘图片", $"{targets.Count} 张");
        var completed = 0;
        var photoshopCount = 0;
        try
        {
            foreach (var target in targets)
            {
                var cancellationToken = GetGlobalProgressCancellationToken();
                cancellationToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress(
                    $"正在规整 {Path.GetFileName(target.Path)}",
                    completed * 100d / targets.Count,
                    $"{completed + 1} / {targets.Count}");

                if (!BackupCharacterLayerOriginal(target.Kind, target.Path))
                {
                    throw new IOException($"备份初始文件失败：{Path.GetFileName(target.Path)}");
                }

                var normalizedByPhotoshop = usePhotoshop == true &&
                    await _photoshopPortraitNormalizationService.TryNormalizeAsync(
                        target.Path,
                        target.Path,
                        transform.Scale,
                        transform.OffsetX,
                        transform.OffsetY,
                        cancellationToken);
                if (normalizedByPhotoshop)
                {
                    photoshopCount++;
                }
                else
                {
                    await _portraitCanvasNormalizationService.NormalizeAsync(
                        target.Path,
                        target.Path,
                        transform.Scale,
                        transform.OffsetX,
                        transform.OffsetY,
                        cancellationToken);
                }

                completed++;
                UpdateGlobalProgress(
                    $"已规整 {Path.GetFileName(target.Path)}",
                    completed * 100d / targets.Count,
                    $"{completed} / {targets.Count}");
            }

            _characterWorkspaceService.ClearPortraitCheckpoints(
                character,
                targets.Select(target => target.Path).ToList());
            _characterWorkspaceService.SavePortraitCanvasProfile(character, new CharacterPortraitCanvasProfile
            {
                Scale = transform.Scale,
                OffsetX = transform.OffsetX,
                OffsetY = transform.OffsetY,
                ReferencePreset = transform.ReferencePreset
            });

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(currentKind);
            UpdateCharacterLayerRestoreButton();
            await UpdatePortraitNormalizeButtonAsync();
            RequestDelayedRefresh();
            DeleteRollbackFolder(rollbackFolder);
            CompleteGlobalProgress("立绘已规整", $"{completed} 张");
            _ = HideGlobalProgressAfterDelayAsync();
            var backendNote = photoshopCount > 0
                ? $"，其中 Photoshop {photoshopCount} 张、内置 {completed - photoshopCount} 张"
                : "，使用内置重采样";
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "立绘已规整",
                $"已输出 {completed} 张 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height} 图片{backendNote}。");
            return true;
        }
        catch (OperationCanceledException)
        {
            var restored = RestoreRollback(rollbackFiles, out var rollbackError);
            DeleteRollbackFolder(rollbackFolder);
            CompleteGlobalProgress(restored ? "已取消并还原" : "取消后还原失败", $"{completed} 张已处理");
            _ = HideGlobalProgressAfterDelayAsync();
            if (!restored)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "回滚失败",
                    "部分文件可能仍处于中间状态。",
                    rollbackError,
                    "立绘规整取消后回滚失败。");
            }

            return false;
        }
        catch (Exception error)
        {
            var restored = RestoreRollback(rollbackFiles, out var rollbackError);
            DeleteRollbackFolder(rollbackFolder);
            CompleteGlobalProgress(restored ? "规整失败，已回滚" : "规整失败，回滚失败", $"{completed} 张已处理");
            _ = HideGlobalProgressAfterDelayAsync();
            ShowFloatingTip(
                InfoBarSeverity.Error,
                restored ? "规整失败，已还原" : "规整失败，回滚失败",
                restored
                    ? "本次已处理的所有图层都已恢复。"
                    : "部分文件可能仍处于中间状态。",
                restored ? error : rollbackError ?? error,
                $"规整立绘图片失败：{Path.GetFileName(currentPath)}");
            return false;
        }
    }

    private static bool RestoreRollback(
        List<(string Target, string Backup)> rollbackFiles,
        out Exception? error)
    {
        error = null;
        var success = true;
        foreach (var (target, backup) in rollbackFiles)
        {
            try
            {
                if (File.Exists(backup))
                {
                    File.Copy(backup, target, overwrite: true);
                }
            }
            catch (Exception exception)
            {
                success = false;
                error = exception;
            }
        }

        return success;
    }

    private static void DeleteRollbackFolder(string folderPath)
    {
        try
        {
            if (Directory.Exists(folderPath))
            {
                Directory.Delete(folderPath, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理失败不影响主流程。
        }
    }

    private List<PortraitReferenceOption> CollectPortraitReferenceOptions(
        CharacterInfo character,
        string currentPath)
    {
        var options = new List<PortraitReferenceOption>();
        foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
            {
                if (PathsEqual(path, currentPath))
                {
                    continue;
                }

                options.Add(new PortraitReferenceOption(
                    $"{GetCharacterLayerDisplayName(kind)} · {Path.GetFileName(path)}",
                    path));
            }
        }

        return options;
    }

    private List<(CharacterLayerKind Kind, string Path)> CollectPortraitNormalizeTargets(
        CharacterInfo character,
        CharacterLayerViewerState currentLayer,
        bool applyAll)
    {
        var targets = new List<(CharacterLayerKind Kind, string Path)>();
        if (!applyAll)
        {
            targets.Add((currentLayer.Kind, currentLayer.Path));
            return targets;
        }

        foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
            {
                if (!targets.Any(item => PathsEqual(item.Path, path)))
                {
                    targets.Add((kind, path));
                }
            }
        }

        if (!targets.Any(item => PathsEqual(item.Path, currentLayer.Path)))
        {
            targets.Add((currentLayer.Kind, currentLayer.Path));
        }

        return targets;
    }
}
