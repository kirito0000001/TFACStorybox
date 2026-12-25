using System;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 立绘合集图集：把当前图层类型里**每个合集**打成一张图集 + 坐标文件。
///
/// <para>「合集」就是卡片上折叠的那组差分（<see cref="AssetVariantGroup"/>）。
/// 单张素材不是合集，不进图集；服装 / 表情 / 装饰三类都走这里。</para>
///
/// <para>产物落在 <c>&lt;素材库&gt;/Tools/Atlas/&lt;图集名&gt;/</c>，
/// 图集名是 <c>&lt;代号&gt;_&lt;Cloth|Face|Adorn&gt;_&lt;组名&gt;</c>。
/// 精灵名带**全局图层下标**（不是组内序号），同步时才能把拆出来的类型放回
/// <c>Cloth/Face/Adorn</c> 数组的对应位置。</para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>设置里填了图集 Python 就只认它；留空交给定位器按随包 → PATH 探测。</summary>
    private string? ConfiguredAtlasPythonPath =>
        string.IsNullOrWhiteSpace(_appSettings.AtlasPythonPath) ? null : _appSettings.AtlasPythonPath;

    /// <summary>
    /// 打当前图层类型的**全部合集**图集。
    ///
    /// <para>按钮在路径栏，只在服装 / 表情 / 装饰的图层浏览层出现；
    /// 别名角色走不到这里（<see cref="GetCurrentCharacterLayerBrowseKind"/> 对别名返回 null），
    /// 因为别名目录里没有图层，素材归属本体。</para>
    /// </summary>
    private async Task PackCurrentLayerCollectionsAtlasAsync()
    {
        if (_currentAssetLibrary is null ||
            _currentCharacter is not { } character ||
            GetCurrentCharacterLayerBrowseKind() is not { } layerKind ||
            !CharacterLayerAtlasService.IsSupportedKind(layerKind))
        {
            return;
        }

        var plans = CharacterLayerAtlasService.BuildPlans(character, layerKind);
        if (plans.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有可打包的合集",
                "图集只打包同一组差分（至少两张 PNG）。把同一套动作 / 表情的图按"
                + "「组名-差分名」或「English(中文)」命名，它们会折叠成合集。");
            return;
        }

        var layerName = GetCharacterLayerDisplayName(layerKind);
        var libraryRootPath = _currentAssetLibrary.Path;
        var outputRoot = AtlasFolderPackService.ResolveDefaultOutputFolder(libraryRootPath, atlasName: null);

        ShowGlobalProgress("打包合集图集", $"{layerName} · {plans.Count} 个合集");
        try
        {
            var progress = new Progress<AtlasPackProgress>(update =>
                UpdateGlobalProgress(
                    update.Message,
                    0,
                    plans.Count > 1 ? $"{plans.Count} 个合集" : plans[0].AtlasName,
                    update.Stage != AtlasPackStage.Finished));
            var results = await CharacterLayerAtlasService.PackAllAsync(
                character,
                layerKind,
                AtlasDestination.Export,
                libraryRootPath,
                configuredPythonPath: ConfiguredAtlasPythonPath,
                progress,
                GetGlobalProgressCancellationToken());

            var frameCount = results.Sum(result => result.Packed.FrameCount);
            CompleteGlobalProgress(
                $"合集图集已生成：{results.Count} 个",
                $"共 {frameCount} 张 → {outputRoot}");
            await HideGlobalProgressAfterDelayAsync(900);

            foreach (var result in results)
            {
                AppendLog(
                    LogKind.User,
                    $"打包合集图集：{result.Plan.AtlasName}"
                    + $"（{result.Packed.FrameCount} 张，{result.Packed.SizeText}"
                    + (result.Packed.MaxSizeWasRaised
                        ? $"，最大边长自动调到 {result.Packed.MaxSizeUsed}"
                        : string.Empty)
                    + $"）→ {result.Packed.OutputDirectory}");
            }

            AppendLog(
                LogKind.User,
                $"本场合集图集：{layerName} {results.Count} 个，共 {frameCount} 张 → {outputRoot}");

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "合集图集已生成",
                $"{results.Count} 个合集，共 {frameCount} 张");

            try
            {
                OpenFolderInExplorer(outputRoot);
            }
            catch (Exception openError)
            {
                AppendLog(LogKind.Warning, "图集已生成，但没能自动打开输出目录。", openError);
            }
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("打包已取消", layerName);
            await HideGlobalProgressAfterDelayAsync();
        }
        catch (Exception error)
        {
            CompleteGlobalProgress("打包失败", layerName);
            await HideGlobalProgressAfterDelayAsync();
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打包合集图集失败",
                "错误详情已复制到剪贴板，并写入 Log。",
                error,
                $"打包合集图集失败：{character.Name} · {layerName}");
        }
    }
}
