using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using static GalExcleTools.Services.FileSystemUtility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 规整应用的范围，对应界面上的当前图片 / 当前合集 / 当前套装 / 整个角色。
/// 直接列出各范围，避免多个布尔位组合出难读的状态。
/// </summary>
internal enum PortraitNormalizeScope
{
    /// <summary>应用当前图片：只这一张。</summary>
    Current,

    /// <summary>应用当前合集：同一组差分（同一次动作 / 同一套表情位）。</summary>
    Group,

    /// <summary>
    /// 应用当前套装：合集 + **配套的那一套**。
    ///
    /// 套装是合集加上配套的另一类（例如当前服装及其适配表情），
    /// 一起规整，避免衣服换了动作、配套表情没跟上而错位。
    /// </summary>
    Outfit,

    /// <summary>应用整个角色：服装、表情、装饰三类全部。</summary>
    Character
}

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
    private int _portraitNormalizeOpenRequest;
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

        // 显隐归 UpdateBackgroundImageViewerEditCard 管（整张卡片一起判），
        // 这里只管"值显示什么" —— 一个判据只写一遍，才不会出现
        // "卡片出来了、这行还是藏着的"不一致。
        if (_viewingCharacterLayer is not { } viewingLayer ||
            !IsCharacterLayerAssetEditable(viewingLayer.Kind))
        {
            return;
        }

        var request = ++_portraitNormalizeRequest;
        BackgroundImageViewerNormalizeButton.Value = "检查中…";
        BackgroundImageViewerNormalizeButton.IsReadOnly = true;
        var size = await AssetImageNormalizationService.TryReadSizeAsync(viewingLayer.Path);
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

    /// <summary>
    /// 《编辑》卡片的显隐 —— **唯一**的判据就在这里。
    ///
    /// 这张卡片只出现在可编辑的立绘图层详情（服装 / 表情 / 装饰）以及可规整的图集素材；
    /// 源文件区、项目图标、立绘合成预览都没有"这张图"这个概念，所以那三处整张收起。
    ///
    /// 背景图和道具图也能规整（只限宽度 1920）和用画图软件打开；
    /// 它们没有可编辑图层那一套动作，所以卡片对它们只留「规整图片」和三个「用 xx 打开」。
    /// 判据仍然只有这里一处。
    ///
    /// 【为什么整张卡片一起判、里面几行不再各自设 Visibility】
    /// 两张卡片分工是固定的：
    ///   《操作》= 文件层面的增删改查（改名 / 替换 / 还原 / 查找引用 / 删除）；
    ///   《编辑》= 拿这张图去干什么（规整 / 换软件继续画）。
    /// 只要"这张图能不能编辑"这一件事成立，里面该有的行就都该在 ——
    /// 让每行各判一次，就会出现"卡片出来了、某行还藏着"的不一致。
    /// </summary>
    private void UpdateBackgroundImageViewerEditCard()
    {
        if (BackgroundImageViewerEditCard is null)
        {
            return;
        }

        var editableLayer = _viewingCharacterLayer is { } layer &&
            IsCharacterLayerAssetEditable(layer.Kind);
        // 背景图 / 道具图也有「规整图片」：复用同一个按钮，但点下去是**直接规整**
        //（只限宽度 1920），不开立绘那套拖动定位页 —— 它们没有画布对齐的需求。
        var normalizableImage = _viewingCharacterLayer is null &&
            _viewingBackgroundImagePath is { } imagePath &&
            GetImageAssetCategoryName(imagePath) is not null;
        var hasEditEntry = editableLayer || normalizableImage;
        var isProtectedDefault = _viewingCharacterLayer is null &&
            _viewingBackgroundImagePath is { } viewedImagePath &&
            DefaultAssetService.IsProtectedDefault(viewedImagePath);

        BackgroundImageViewerEditCard.Visibility = hasEditEntry
            ? Visibility.Visible
            : Visibility.Collapsed;
        BackgroundImageViewerNormalizeButton.Visibility = hasEditEntry
            ? Visibility.Visible
            : Visibility.Collapsed;
        // 「用画世界 / PS / SAI 打开」立绘图层和背景图 / 道具图都有；
        // 源文件区 / 项目图标不算 hasEditEntry，自然不露。
        var openWithVisibility = hasEditEntry && !isProtectedDefault
            ? Visibility.Visible
            : Visibility.Collapsed;
        BackgroundImageViewerOpenWithHuashijieButton.Visibility = openWithVisibility;
        BackgroundImageViewerOpenWithPhotoshopButton.Visibility = openWithVisibility;
        BackgroundImageViewerOpenWithSaiButton.Visibility = openWithVisibility;

        if (!hasEditEntry)
        {
            // 收起来时把过期请求作废，免得看不见的按钮还在背后读尺寸。
            _portraitNormalizeRequest++;
            _imageAssetNormalizeStatusRequest++;
        }
    }

    private async void BackgroundImageViewerNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        // 立绘图层：开 5282×4500 的规整页（拖动/缩放定位）。
        if (_currentCharacter is not null && _viewingCharacterLayer is { } viewingLayer)
        {
            await ShowPortraitNormalizePageAsync(viewingLayer.Path, viewingLayer.Kind);
            return;
        }

        // 背景图 / 道具图：直接规整（宽度上限 1920，等比缩、不裁切）。
        if (_viewingBackgroundImagePath is { } imagePath)
        {
            await NormalizeViewedImageAssetAsync(imagePath);
        }
    }

    // ---------------- 编辑：交给画图软件打开 ----------------

    /*
     * 这里的「统一」= 出现条件统一，不是三行按钮各判一次：
     * 整张《编辑》卡片跟「规整图片」用同一个判据（IsCharacterLayerAssetEditable），
     * 由本文件的 UpdateBackgroundImageViewerEditCard 一处显隐；这里只负责"点了之后干什么"。
     *
     * 【为什么复用 PaintingAppLauncher，不再写一套启动逻辑】
     * 那个服务已经处理掉三个坑：
     *   1. 不改系统文件关联（.psd 的关联是机器级副作用，而且只能有一个默认值）；
     *   2. 记过的 exe 路径写在独立的 painting-apps.json，不会被 settings.json 整份写回冲掉；
     *   3. 自动探测覆盖 App Paths 注册表 / .psd 当前关联 / Program Files 扫描。
     * 再写一套等于把这些重新踩一遍。
     *
     * 和源文件区右键菜单的区别只在入口：那边是右键，这边是右栏整行按钮。
     */

    private async void BackgroundImageViewerOpenWithHuashijieButton_Click(
        object sender,
        RoutedEventArgs e) =>
        await OpenViewedLayerWithPaintingAppAsync(PaintingApp.Huashijie);

    private async void BackgroundImageViewerOpenWithPhotoshopButton_Click(
        object sender,
        RoutedEventArgs e) =>
        await OpenViewedLayerWithPaintingAppAsync(PaintingApp.Photoshop);

    private async void BackgroundImageViewerOpenWithSaiButton_Click(
        object sender,
        RoutedEventArgs e) =>
        await OpenViewedLayerWithPaintingAppAsync(PaintingApp.Sai);

    /// <summary>
    /// 把当前正在看的这张图交给指定画图软件。
    ///
    /// 路径从当前查看状态现取，而不是复用按钮上缓存的字符串 ——
    /// 立绘图层是 <see cref="_viewingCharacterLayer"/>，背景图 / 道具图是
    /// <see cref="_viewingBackgroundImagePath"/>；前后翻图/改完图层名之后字段才是那一刻的真相。
    /// </summary>
    private async Task OpenViewedLayerWithPaintingAppAsync(PaintingApp app)
    {
        var path = _viewingCharacterLayer?.Path ?? _viewingBackgroundImagePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "无法打开", "当前没有可打开的文件。");
            return;
        }

        if (_viewingCharacterLayer is null && DefaultAssetService.IsProtectedDefault(path))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "默认素材不能编辑",
                $"{Path.GetFileName(path)} 是随程序走的默认背景，不需要交给画图软件修改。");
            return;
        }

        var result = await PaintingAppLauncher.OpenAsync(this, app, path);
        if (result == PaintingAppOpenResult.Opened)
        {
            AppendLog(LogKind.User, $"用 {PaintingAppLauncher.DisplayName(app)} 打开：{Path.GetFileName(path)}");
            return;
        }

        var name = PaintingAppLauncher.DisplayName(app);
        if (result == PaintingAppOpenResult.Cancelled)
        {
            // 取消不是错误，只是这次没配。别弹"失败"，用 Info 档。
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                $"还没有指定 {name}",
                $"再点一次「用 {name} 打开」，选它的 exe 即可，之后会记住。");
            return;
        }

        ShowFloatingTip(InfoBarSeverity.Warning, $"打开失败：{name}", "详情已写入 Log。");
    }

    private async Task ShowPortraitNormalizePageAsync(
        string imagePath,
        CharacterLayerKind layerKind,
        bool fromReplay = false)
    {
        if (_currentCharacter is not { } character ||
            _currentAssetLibrary is not { } library ||
            !File.Exists(imagePath))
        {
            return;
        }

        var navigationVersion = fromReplay
            ? _assetLibraryNavigationVersion
            : BeginAssetLibraryNavigation();
        var openRequest = ++_portraitNormalizeOpenRequest;
        bool IsCurrent() =>
            openRequest == _portraitNormalizeOpenRequest &&
            navigationVersion == _assetLibraryNavigationVersion &&
            _currentAssetLibrary is not null &&
            PathsEqual(_currentAssetLibrary.Path, library.Path) &&
            _currentCharacter is not null &&
            PathsEqual(_currentCharacter.Path, character.Path);

        // 先摘掉处理器：载入期的默认预设不应按“切换体型”写盘。
        PortraitNormalizePage.PresetChanged -= PortraitNormalizePage_PresetChanged;
        var size = await AssetImageNormalizationService.TryReadSizeAsync(imagePath);
        if (size is null)
        {
            if (IsCurrent())
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "无法读取图片", Path.GetFileName(imagePath));
            }

            return;
        }

        if (!IsCurrent())
        {
            return;
        }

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

        await PortraitNormalizePage.LoadAsync(
            imagePath,
            size.Value.Width,
            size.Value.Height,
            layerKind,
            profile,
            CollectPortraitReferenceOptions(character, imagePath),
            checkpoint is not null,
            checkpoint?.SavedAt);
        if (!IsCurrent())
        {
            return;
        }

        _portraitNormalizeCharacter = character;
        _portraitNormalizeLayerKind = layerKind;
        _portraitNormalizePath = imagePath;
        // 载入完成后再接收体型切换，界面操作时立即写盘。
        PortraitNormalizePage.PresetChanged += PortraitNormalizePage_PresetChanged;

        CollapseAssetDetailLayers();
        AssetBrowserHost?.SetCardsVisible(false);
        PortraitNormalizePage.Visibility = Visibility.Visible;
        SetAssetLibraryPath(imagePath);
        if (!fromReplay)
        {
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.PortraitNormalize,
                Character: character,
                LayerKind: layerKind,
                ImagePath: imagePath),
                replaceSameKind: true);
        }
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush && !fromReplay)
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
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "标签坐标已保存",
                "按 Ctrl+Z 可回到保存时的位置和缩放。",
                logMessage: $"保存立绘标签坐标：{Path.GetFileName(imagePath)}");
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

    /// <summary>
    /// 体型下拉切换后立即写入 character.json。
    ///
    /// <para><c>ReferencePreset</c> 若只在执行规整时落盘，切换后未规整会丢失；
    /// 剧情编辑器的说话人卡依赖它计算头部在画布上的高度。</para>
    ///
    /// <para>只写 <c>ReferencePreset</c>，保留 <c>Scale/OffsetX/OffsetY</c>，不改变已有排版。</para>
    /// </summary>
    /// <param name="presetId">新体型的 id（<c>child</c> / <c>teen</c> …）。
    /// 用 id 而不是 <see cref="PortraitCanvasGuidePreset"/>：那个类型是 internal，
    /// 放进页面的 public 事件签名会报 CS7025。</param>
    private void PortraitNormalizePage_PresetChanged(object? sender, string presetId)
    {
        if (_portraitNormalizeCharacter is not { } character || string.IsNullOrWhiteSpace(presetId))
        {
            return;
        }

        try
        {
            var preset = PortraitCanvasGuidePresets.Find(presetId);
            var existing = _characterWorkspaceService.GetPortraitCanvasProfile(character);
            _characterWorkspaceService.SavePortraitCanvasProfile(character, new CharacterPortraitCanvasProfile
            {
                // 没跑过规整的角色：Scale/Offset 就是默认值，保持不动。
                Scale = existing?.Scale ?? 1,
                OffsetX = existing?.OffsetX ?? 0,
                OffsetY = existing?.OffsetY ?? 0,
                ReferencePreset = preset.Id
            });
            AppendLog(LogKind.User, $"角色体型：{character.Name} → {preset.DisplayName}");
        }
        catch (Exception error)
        {
            // 存不下不该打断规整操作 —— 那只是一个界面提示用的标注。
            AppendLog(LogKind.Warning, $"保存角色体型失败：{character.Name}", error);
        }
    }

    private async void PortraitNormalizePage_CancelRequested(object? sender, EventArgs e)
    {
        AppendLog(LogKind.User, "取消立绘规整。");
        await GoBackOneAssetLayerAsync();
    }

    private async void PortraitNormalizePage_ApplyCurrentRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(PortraitNormalizeScope.Current);
    }

    private async void PortraitNormalizePage_ApplyGroupRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(PortraitNormalizeScope.Group);
    }

    private async void PortraitNormalizePage_ApplyOutfitRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(PortraitNormalizeScope.Outfit);
    }

    private async void PortraitNormalizePage_ApplyAllRequested(object? sender, EventArgs e)
    {
        await ApplyPortraitNormalizePageAsync(PortraitNormalizeScope.Character);
    }

    private async Task ApplyPortraitNormalizePageAsync(PortraitNormalizeScope scope)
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
            var normalizeCharacterPath = character.Path;
            var applied = await ApplyPortraitNormalizationAsync(
                character,
                _portraitNormalizeLayerKind,
                imagePath,
                transform,
                scope);
            if (applied &&
                _portraitNormalizeCharacter is { } currentCharacter &&
                PathsEqual(currentCharacter.Path, normalizeCharacterPath) &&
                _portraitNormalizePath is { } currentPath &&
                PathsEqual(currentPath, imagePath) &&
                PortraitNormalizePage.Visibility == Visibility.Visible)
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
        PortraitNormalizeScope scope)
    {
        var currentLayer = new CharacterLayerViewerState(currentKind, currentPath);
        var targets = CollectPortraitNormalizeTargets(character, currentLayer, scope);
        if (targets.Count == 0)
        {
            return false;
        }

        var library = _currentAssetLibrary;
        if (library is null)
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
            await Task.Run(() =>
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
            });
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

                if (!await Task.Run(() => BackupCharacterLayerOriginal(target.Kind, target.Path, library, character)))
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

            TouchAssetLibraryLastEditedAt(library);

            if (_currentCharacter is not null && PathsEqual(_currentCharacter.Path, character.Path))
            {
                ReloadCharacterDetailLayersPreservingScroll();
                RefreshCharacterLayerBrowseIfActive(currentKind);
                UpdateCharacterLayerRestoreButton();
                await UpdatePortraitNormalizeButtonAsync();
            }

            RequestDelayedRefresh();
            DeleteRollbackFolder(rollbackFolder);
            CompleteGlobalProgress("立绘已规整", $"{completed} 张");
            _ = HideGlobalProgressAfterDelayAsync();
            var backendNote = photoshopCount > 0
                ? $"，其中 Photoshop {photoshopCount} 张、内置 {completed - photoshopCount} 张"
                : "，使用内置重采样";
            var scopeNote = scope switch
            {
                PortraitNormalizeScope.Current => "当前图片",
                PortraitNormalizeScope.Group => "当前合集",
                PortraitNormalizeScope.Outfit => "当前套装",
                _ => "整个角色"
            };
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"立绘已规整（{scopeNote}）",
                $"已输出 {completed} 张 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height} 图片{backendNote}。",
                logMessage: $"立绘规整（{scopeNote}）：{completed} 张");
            return true;
        }
        catch (OperationCanceledException)
        {
            var (restored, rollbackError) = await Task.Run(() =>
            {
                var success = RestoreRollback(rollbackFiles, out var error);
                return (success, error);
            });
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
            var (restored, rollbackError) = await Task.Run(() =>
            {
                var success = RestoreRollback(rollbackFiles, out var restoreError);
                return (success, restoreError);
            });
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

    /// <summary>
    /// 这次规整要落到哪些图层上。
    ///
    /// <see cref="PortraitNormalizeScope.Current"/> 只当前这张；
    /// <see cref="PortraitNormalizeScope.Group"/> 只**当前这张所在的差分合集**；
    /// <see cref="PortraitNormalizeScope.Outfit"/> 当前套装（合集 + 配套服装/表情）；
    /// <see cref="PortraitNormalizeScope.Character"/> 整个角色三类全部。
    /// </summary>
    private List<(CharacterLayerKind Kind, string Path)> CollectPortraitNormalizeTargets(
        CharacterInfo character,
        CharacterLayerViewerState currentLayer,
        PortraitNormalizeScope scope)
    {
        var targets = new List<(CharacterLayerKind Kind, string Path)>();
        if (scope == PortraitNormalizeScope.Current)
        {
            targets.Add((currentLayer.Kind, currentLayer.Path));
            return targets;
        }

        if (scope == PortraitNormalizeScope.Group)
        {
            targets.AddRange(CollectPortraitGroupTargets(character, currentLayer));
            return targets;
        }

        if (scope == PortraitNormalizeScope.Outfit)
        {
            targets.AddRange(CollectPortraitOutfitTargets(character, currentLayer));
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

    /// <summary>
    /// 当前这张图所在的**套装**：合集本身 + 配套的那一类。
    ///
    /// 【口径】先把当前合集整组收进来（和「应用当前合集」完全一样），
    /// 再看它是服装还是表情，把**配套的另一类**找齐：
    ///
    ///   · 点的是一套服装 → 带上所有"适配这套服装"的表情。
    ///   · 点的是一张表情 → 带上它适配的服装。
    ///   · 装饰同理（和表情一样是"挂在服装上的部件"）。
    ///
    /// 【适配关系哪来】asset-map.json 的 PartOutfits，就是详情页「范围适配」写的那份。
    /// 这里**只读不写**：规整一整套不改适配配置。
    /// </summary>
    private List<(CharacterLayerKind Kind, string Path)> CollectPortraitOutfitTargets(
        CharacterInfo character,
        CharacterLayerViewerState currentLayer)
    {
        // 合集先整组收进来，后面的配套项再往里加。
        var targets = CollectPortraitGroupTargets(character, currentLayer);

        void Add(CharacterLayerKind kind, string path)
        {
            if (!targets.Any(item => PathsEqual(item.Path, path)))
            {
                targets.Add((kind, path));
            }
        }

        if (currentLayer.Kind == CharacterLayerKind.Cloth)
        {
            // 服装侧：把"适配这套衣服"的表情/装饰找出来。
            // 判定走 IsCompatible —— 它就是详情页预览时用的同一个口径
            // （AppliesToAllOutfits 直接放行，否则查 PartOutfits）。
            foreach (var kind in new[] { CharacterLayerKind.Face, CharacterLayerKind.Adorn })
            {
                foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
                {
                    if (_characterLayerAssetService.IsCompatibleWithCloth(
                        character,
                        currentLayer.Path,
                        path))
                    {
                        Add(kind, path);
                    }
                }
            }

            return targets;
        }

        if (currentLayer.Kind is CharacterLayerKind.Face or CharacterLayerKind.Adorn)
        {
            // 表情/装饰侧：找它适配的服装。合集里可能不止一张，每一张都要算，
            // 因为同一组的差分（微笑 / 微笑(闭眼)）可能被配到不同服装上。
            var clothPaths = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Cloth);
            foreach (var partPath in targets.Select(item => item.Path).ToList())
            {
                foreach (var clothPath in clothPaths)
                {
                    if (_characterLayerAssetService.IsCompatibleWithCloth(
                        character,
                        clothPath,
                        partPath))
                    {
                        Add(CharacterLayerKind.Cloth, clothPath);
                    }
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// 当前这张图所在的**差分合集**。
    ///
    /// 一个变换只套到同一套动作上，不是整个角色。
    ///
    /// 【怎么算同组】复用卡片折叠那套规则（<see cref="AssetVariantGroupingService.BuildGroups"/>），
    /// 所以"界面上折叠成一张组卡的那些图"就是这里要规整的范围，视觉和操作完全对得上。
    /// 备注里用 - 或括号分隔的（JK(十指交叉) / Kimona-抬手）会归到同名组；
    /// 单张没有分组的，就只有它自己（这时和「应用当前图片」等价，符合直觉）。
    ///
    /// 【只在本图层类型里找】不会跨到别的类型去：服装的组不会把表情一起规整。
    /// </summary>
    private List<(CharacterLayerKind Kind, string Path)> CollectPortraitGroupTargets(
        CharacterInfo character,
        CharacterLayerViewerState currentLayer)
    {
        var targets = new List<(CharacterLayerKind Kind, string Path)>();
        var paths = CharacterLayerAssetService.GetLayerPaths(character, currentLayer.Kind);
        if (paths.Count == 0)
        {
            targets.Add((currentLayer.Kind, currentLayer.Path));
            return targets;
        }

        var groups = AssetVariantGroupingService.BuildGroups(
            paths,
            path => CharacterLayerAssetService.ParseFileName(path, currentLayer.Kind, string.Empty).Remark);
        var currentGroup = groups.FirstOrDefault(
            group => group.Paths.Any(path => PathsEqual(path, currentLayer.Path)));
        if (currentGroup is null)
        {
            targets.Add((currentLayer.Kind, currentLayer.Path));
            return targets;
        }

        foreach (var path in currentGroup.Paths)
        {
            targets.Add((currentLayer.Kind, path));
        }

        return targets;
    }

    // ---------------- 合规状态：整角色还原原件 ----------------

    /*
     * 合规状态行：没有带初版的图层时只读；有初版时可点击，
     * 确认后把服装 / 表情 / 装饰三类带初版的图层覆盖回去。
     *
     * 统计口径与还原口径都是整个角色，避免只还原一类后状态仍不合规。
     * 初版在规整前或首次替换前备份，已有初版不覆盖。
     */

    private async void CharacterPortraitComplianceRow_Click(object sender, RoutedEventArgs e)
    {
        if (_currentAssetLibrary is null || _currentCharacter is null || _currentCharacter.IsLinked)
        {
            return;
        }

        var library = _currentAssetLibrary;
        var character = _currentCharacter;

        // 先把"有几张带初版"数清楚，确认框里要报实数 —— 只说"全部还原"会让人以为一定能成。
        var targets = new List<(CharacterLayerKind Kind, string Path)>();
        var withoutOriginal = 0;
        foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
            {
                if (HasCharacterLayerOriginal(kind, path))
                {
                    targets.Add((kind, path));
                }
                else
                {
                    withoutOriginal++;
                }
            }
        }

        if (targets.Count == 0)
        {
            // 兜底：正常点不到这里（"有没有初版"已经决定这一行可不可点），
            // 但统计到点击之间文件可能被外部删掉，那就要如实说，别装作还原成功。
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有初始文件可还原",
                "这个角色的服装 / 表情 / 装饰都还没有保存过初版。");
            return;
        }

        var message = withoutOriginal == 0
            ? $"将把这个角色的 {targets.Count} 张图层全部还原成初始文件，当前已规整/替换的内容会丢失。"
            : $"将把这个角色的 {targets.Count} 张图层还原成初始文件；另有 {withoutOriginal} 张没有初版会跳过。当前已规整/替换的内容会丢失。";

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "全部还原原件",
            message,
            "还原",
            "取消"));
        if (!confirmed ||
            _currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            _currentCharacter is null ||
            !PathsEqual(_currentCharacter.Path, character.Path))
        {
            return;
        }

        ShowGlobalProgress("还原立绘原件", $"{targets.Count} 张");
        var restored = 0;
        var failed = 0;
        string? lastError = null;
        try
        {
            foreach (var target in targets)
            {
                var cancellationToken = GetGlobalProgressCancellationToken();
                cancellationToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress(
                    $"正在还原 {Path.GetFileName(target.Path)}",
                    restored * 100d / targets.Count,
                    $"{restored + failed + 1} / {targets.Count}");

                if (RestoreCharacterLayerFromOriginal(target.Kind, target.Path, character, out var error))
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
            CompleteGlobalProgress("已取消", "已还原的图层不会回滚。");
            await HideGlobalProgressAfterDelayAsync();
            FinishRestorePortraitOriginals(library);
            AppendLog(LogKind.User, $"立绘整角色还原原件：已取消（已还原 {restored} 张）");
            return;
        }

        CompleteGlobalProgress(
            failed == 0 ? $"已还原 {restored} 张" : $"还原完成：成功 {restored}，失败 {failed}",
            failed == 0 ? "全部回到初始文件" : lastError);
        await HideGlobalProgressAfterDelayAsync();
        FinishRestorePortraitOriginals(library);

        if (failed == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已全部还原原件",
                withoutOriginal == 0
                    ? $"{restored} 张图层已回到初始文件。"
                    : $"{restored} 张已回到初始文件，{withoutOriginal} 张没有初版已跳过。",
                logMessage: withoutOriginal == 0
                    ? $"立绘整角色还原原件：成功 {restored} 张。"
                    : $"立绘整角色还原原件：成功 {restored} 张，跳过无初版 {withoutOriginal} 张。");
        }
        else
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "还原完成，但有失败项",
                $"成功 {restored} 张，失败 {failed} 张。{lastError}",
                logMessage: $"立绘整角色还原原件：成功 {restored}，失败 {failed}。");
        }
    }

    /// <summary>
    /// 整角色还原之后的收尾：把详情页、提到的那几处、合规状态都重新算一遍。
    ///
    /// 和单类的 FinishRestoreAllCharacterLayers 的差别就在这里 ——
    /// 那个只管一种图层的浏览列表，这个要同时照顾服装 / 表情 / 装饰三者，
    /// 所以逐个 RefreshCharacterLayerBrowseIfActive（它自己会判断当前停在哪个列表）。
    /// </summary>
    private void FinishRestorePortraitOriginals(AssetLibraryInfo library)
    {
        if (_currentAssetLibrary is null || !PathsEqual(_currentAssetLibrary.Path, library.Path))
        {
            return;
        }

        TouchAssetLibraryLastEditedAt(library);
        ReloadCharacterDetailLayersPreservingScroll();
        foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            RefreshCharacterLayerBrowseIfActive(kind);
        }

        UpdateCharacterLayerRestoreButton();
        _ = UpdatePortraitNormalizeButtonAsync();
        if (_currentCharacter is { } character)
        {
            _ = UpdateCharacterPortraitComplianceAsync(character);
        }

        // 查看器正开着的话，尺寸和内容都变了：清掉旧图重载，并重置缩放，
        // 否则会沿用规整后的缩放基准，看起来又糊又偏（和单张还原里那段同一个道理）。
        if (_viewingCharacterLayer is { } viewingLayer)
        {
            BackgroundImageViewerImage.Source = null;
            _ = LoadCharacterLayerViewerImageAsync(viewingLayer.Path, viewingLayer.Kind);
            ResetBackgroundImageViewerTransform();
            UpdateImageViewerFilmstrip(viewingLayer.Path, refreshThumbnails: true);
            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        RequestDelayedRefresh();
    }
}
