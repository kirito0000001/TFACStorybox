using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using static GalExcleTools.Services.FileSystemUtility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 立绘「规整图片」：把当前图层（或同角色全部图层）按 5282×4500 画布重新输出。
///
/// 画布变换会写进 character.json：
///   Scale / OffsetX / OffsetY / ReferencePreset
/// 以后新增单个服装、表情或装饰时，可以沿用同一组参考，避免和旧图层错位。
/// </summary>
public sealed partial class MainWindow
{
    private readonly PortraitCanvasNormalizationService _portraitCanvasNormalizationService = new();
    private int _portraitNormalizeRequest;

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
        if (_currentAssetLibrary is null || _currentCharacter is null || _viewingCharacterLayer is not { } viewingLayer)
        {
            return;
        }

        var size = await ReadImagePixelSizeAsync(viewingLayer.Path);
        if (size is null)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "无法读取图片", Path.GetFileName(viewingLayer.Path));
            return;
        }

        var character = _currentCharacter;
        var profile = _characterWorkspaceService.GetPortraitCanvasProfile(character);
        // 已经是目标尺寸的图视为“已经规整过”：再次打开用恒等变换，
        // 避免把上次的缩放/偏移重复套一遍。只有非目标尺寸才沿用角色变换。
        if (profile is not null &&
            size.Value.Width == PortraitCanvasSpec.Width &&
            size.Value.Height == PortraitCanvasSpec.Height)
        {
            profile = new CharacterPortraitCanvasProfile
            {
                Scale = 1,
                OffsetX = 0,
                OffsetY = 0,
                ReferencePreset = profile.ReferencePreset
            };
        }

        var content = new PortraitNormalizeDialogContent(
            viewingLayer.Path,
            size.Value.Width,
            size.Value.Height,
            profile);
        var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
            "规整图片",
            content.Content,
            "应用",
            "取消",
            DefaultButton: ContentDialogButton.Primary,
            PrimarySound: DialogSoundIntent.Positive,
            CloseSound: DialogSoundIntent.Negative,
            ConfigureDialog: dialog =>
            {
                dialog.MinWidth = 1000;
                dialog.MaxWidth = 1080;
                dialog.MaxHeight = 780;
            }));
        if (result != DialogResultKind.Primary)
        {
            return;
        }

        var transform = content.ReadTransform();
        var targets = CollectPortraitNormalizeTargets(character, viewingLayer, transform.ApplyAll);
        if (targets.Count == 0)
        {
            return;
        }

        ShowGlobalProgress("规整立绘图片", $"{targets.Count} 张");
        var completed = 0;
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

                await _portraitCanvasNormalizationService.NormalizeAsync(
                    target.Path,
                    target.Path,
                    transform.Scale,
                    transform.OffsetX,
                    transform.OffsetY,
                    cancellationToken);
                completed++;
                UpdateGlobalProgress(
                    $"已规整 {Path.GetFileName(target.Path)}",
                    completed * 100d / targets.Count,
                    $"{completed} / {targets.Count}");
            }

            _characterWorkspaceService.SavePortraitCanvasProfile(character, new CharacterPortraitCanvasProfile
            {
                Scale = transform.Scale,
                OffsetX = transform.OffsetX,
                OffsetY = transform.OffsetY,
                ReferencePreset = transform.ReferencePreset
            });

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(viewingLayer.Kind);
            if (_viewingCharacterLayer is { } currentLayer &&
                PathsEqual(currentLayer.Path, viewingLayer.Path))
            {
                await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, viewingLayer.Path);
                _ = RefreshBackgroundImageViewerInfoAsync();
            }

            _ = UpdatePortraitNormalizeButtonAsync();
            UpdateCharacterLayerRestoreButton();
            RequestDelayedRefresh();
            CompleteGlobalProgress("立绘已规整", $"{completed} 张");
            _ = HideGlobalProgressAfterDelayAsync();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "立绘已规整",
                $"已输出 {completed} 张 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height} 图片。");
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消", $"{completed} 张已完成");
            _ = HideGlobalProgressAfterDelayAsync();
        }
        catch (Exception error)
        {
            CompleteGlobalProgress("规整失败", $"{completed} 张已完成");
            _ = HideGlobalProgressAfterDelayAsync();
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "规整图片失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"规整立绘图片失败：{Path.GetFileName(viewingLayer.Path)}");
        }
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
