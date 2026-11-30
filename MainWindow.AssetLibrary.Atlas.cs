using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 立绘表情图集：把当前角色的 FC_Face 图层打成一张图集 + 坐标 json。
///
/// 走 <c>Tools/Atlas/ue_atlas.py</c> ＋ 内置 Python（和源工具箱同一套打包器）。
/// 产物落在 <c>&lt;素材库&gt;/Tools/Atlas/&lt;图集名&gt;/</c>，和别的一次性输出分开。
///
/// **精灵名用图层备注**（不是序号）：表情是 <c>Xia_FC00（微笑）</c> 这种可读名字，
/// 打图集后按名字就能对上是哪张脸，同步时也照这个名字切 sprite。
/// </summary>
public sealed partial class MainWindow
{
    private readonly AtlasFolderPackService _atlasFolderPackService = new();

    /// <summary>
    /// 打当前角色表情图集。
    ///
    /// 只在表情图层浏览层可用：它是唯一「一组同画布小图要合并成一张贴图」的场景。
    /// </summary>
    private async Task PackCurrentFaceLayerAtlasAsync()
    {
        if (_currentAssetLibrary is null ||
            _currentCharacter is not { } character ||
            GetCurrentCharacterLayerBrowseKind() != CharacterLayerKind.Face)
        {
            return;
        }

        var facePaths = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Face);
        if (facePaths.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有可打包的表情",
                "这个角色还没有表情图层。");
            return;
        }

        var atlasName = $"{character.Code}_Face";
        var outputDirectory = AtlasFolderPackService.ResolveDefaultOutputFolder(
            _currentAssetLibrary.Path,
            atlasName);

        // 精灵名用「图层名_序号」之外的可读名字：直接拿备注（括号里的中文）。
        // 拿不到备注时退回图层名，保证每个格子都有唯一名字。
        var spriteNames = facePaths
            .Select((path, index) => (path, index, remark: CharacterLayerAssetService
                .ParseFileName(path, CharacterLayerKind.Face, string.Empty).Remark))
            .ToDictionary(
                item => item.index,
                item => string.IsNullOrWhiteSpace(item.remark)
                    ? Path.GetFileNameWithoutExtension(item.path)
                    : $"{character.Code}_FC{item.index:00}_{item.remark}");

        var request = new AtlasCreateRequest(
            Path.GetDirectoryName(facePaths[0]) ?? string.Empty,
            outputDirectory,
            atlasName,
            AtlasFolderPackService.PackMode,
            Columns: 0,
            Padding: 2,
            Trim: true,
            MaxSize: AtlasFolderPackService.DefaultMaxSize)
        {
            SourceImages = facePaths
        };

        ShowGlobalProgress("打包表情图集", $"{facePaths.Count} 张");
        try
        {
            var progress = new Progress<AtlasPackProgress>(update =>
                UpdateGlobalProgress(update.Message, 0, atlasName, update.Stage != AtlasPackStage.Finished));
            var result = await _atlasFolderPackService.PackAsync(
                request,
                configuredPythonPath: null,
                progress,
                GetGlobalProgressCancellationToken(),
                // 打包器给的序号从 1 起，这里转成「下标 → 名字」。
                spriteNameForIndex: ordinal => spriteNames.TryGetValue(ordinal - 1, out var name)
                    ? name
                    : $"{atlasName}_{ordinal:00}",
                sourceImages: facePaths);

            CompleteGlobalProgress($"表情图集已生成：{result.FrameCount} 张", result.OutputDirectory);
            await HideGlobalProgressAfterDelayAsync(900);

            AppendLog(
                LogKind.User,
                $"打包表情图集：{Path.GetFileName(result.AtlasImagePath)}"
                + $"（{result.FrameCount} 张，{result.SizeText}"
                + (result.MaxSizeWasRaised ? $"，最大边长自动调到 {result.MaxSizeUsed}" : string.Empty)
                + $"）→ {result.OutputDirectory}");

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "表情图集已生成",
                $"{result.FrameCount} 张 → {result.SizeText}");

            try
            {
                OpenFolderInExplorer(result.OutputDirectory);
            }
            catch (Exception openError)
            {
                AppendLog(LogKind.Warning, "图集已生成，但没能自动打开输出目录。", openError);
            }
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("打包已取消", atlasName);
            await HideGlobalProgressAfterDelayAsync();
        }
        catch (Exception error)
        {
            CompleteGlobalProgress("打包失败", atlasName);
            await HideGlobalProgressAfterDelayAsync();
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打包表情图集失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"打包表情图集失败：{character.Name}");
        }
    }
}
