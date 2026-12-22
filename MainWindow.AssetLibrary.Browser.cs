using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 素材页的分类卡与分类网格填充：第一层是九个分类的入口卡，第二层是各分类的素材卡。
/// 分类数量从各自的目录或 JSON 读取；层级导航、返回栈和路径栏在 MainWindow.AssetLibrary.Navigation.cs。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 最近打开过的分类 key：改备注、替换、删除、导入等功能路径据此决定重铺哪个分类。
    /// 回到分类卡层时不清空，是否真的在分类内由 <see cref="_isAssetCategoryLayerOpen"/> 决定。
    /// </summary>
    private string? _currentAssetCategoryKey;

    /// <summary>true = 现在停在分类层（铺分类卡）；false = 已进到某个分类里（铺素材卡）。
    /// 重铺时按这个决定铺哪一层 —— 这样在分类层也能刷新（计数会跟着变）。</summary>
    private bool _isAssetCategoryLayerOpen = true;

    /// <summary>
    /// 一个分类卡：key 用来分发到各自的叶子层，count 是卡上的副标题。
    /// <paramref name="SupportsTags"/> 决定右键菜单里有没有「标签」——
    /// 立绘、函数、角色滤镜不走文件标签体系，先不露。
    /// </summary>
    private sealed record AssetCategoryEntry(
        string Key,
        string Title,
        string CountText,
        bool SupportsTags = false);

    private List<AssetCategoryEntry> BuildAssetCategoryEntries(AssetLibraryInfo assetLibrary)
    {
        var totalWatch = Stopwatch.StartNew();

        var backgroundWatch = Stopwatch.StartNew();
        var backgroundCount = ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary))
            .Count(path => !DefaultAssetService.IsDefaultBackgroundPath(path));
        var backgroundMilliseconds = backgroundWatch.ElapsedMilliseconds;

        var propWatch = Stopwatch.StartNew();
        var propCount = ImageSetService.GetFilePaths(GetPropImageFolderPath(assetLibrary)).Count;
        var propMilliseconds = propWatch.ElapsedMilliseconds;

        var characterWatch = Stopwatch.StartNew();
        var characterCount = _characterWorkspaceService.GetCharactersByFolderName(assetLibrary).Count;
        var characterMilliseconds = characterWatch.ElapsedMilliseconds;

        var audioWatch = Stopwatch.StartNew();
        var musicCount = AudioAssetService.GetFilePaths(GetMusicFolderPath(assetLibrary)).Count;
        var ambientCount = AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(assetLibrary)).Count;
        var soundEffectCount = AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(assetLibrary)).Count;
        var audioMilliseconds = audioWatch.ElapsedMilliseconds;

        var videoWatch = Stopwatch.StartNew();
        var videoCount = VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary)).Count;
        var videoMilliseconds = videoWatch.ElapsedMilliseconds;

        var functionWatch = Stopwatch.StartNew();
        var functionCount = StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions).Count;
        var functionMilliseconds = functionWatch.ElapsedMilliseconds;

        var filterWatch = Stopwatch.StartNew();
        var filterCount = CharacterFilterService.Normalize(
            _characterFilterService.ReadStored(assetLibrary)).Count;
        var filterMilliseconds = filterWatch.ElapsedMilliseconds;

        var entries = new List<AssetCategoryEntry>
        {
            new("backgrounds", "背景图", $"{backgroundCount} 张", SupportsTags: true),
            new("props", "道具图片", $"{propCount} 张", SupportsTags: true),
            new("portraits", "立绘", $"{characterCount} 个角色"),
            new("music", "音乐", $"{musicCount} 首", SupportsTags: true),
            new("ambient", "环境音", $"{ambientCount} 个", SupportsTags: true),
            new("soundeffects", "特殊音效", $"{soundEffectCount} 个", SupportsTags: true),
            new("videos", "视频", $"{videoCount} 个", SupportsTags: true),
            new("functions", "函数", $"{functionCount} 个"),
            new("filters", "角色滤镜", $"{filterCount} 个")
        };

        AppendLog(
            LogKind.Info,
            $"[性能] 分类计数：背景 {backgroundMilliseconds} / 道具 {propMilliseconds} / 立绘 {characterMilliseconds} / 音频 {audioMilliseconds} / 视频 {videoMilliseconds} / 函数 {functionMilliseconds} / 滤镜 {filterMilliseconds} ms，总计 {totalWatch.ElapsedMilliseconds} ms");
        return entries;
    }

    /// <summary>把分类卡造出来（280×76 扁平卡：标题 + 数量）。</summary>
    /// <summary>
    /// 角色主题色。取不到就返回 null（继承主题前景色），
    /// **绝不**塞一个默认灰 —— 那会在夜间模式下变成看不清的深色。
    /// </summary>
    private static Windows.UI.Color? ResolveCharacterTitleColor(CharacterInfo character)
    {
        if (string.IsNullOrWhiteSpace(character.ColorHex))
        {
            return null;
        }

        var hex = ColorUtility.NormalizeColorHex(character.ColorHex);
        if (hex.Length != 7)
        {
            return null;
        }

        try
        {
            return Windows.UI.Color.FromArgb(
                255,
                Convert.ToByte(hex.Substring(1, 2), 16),
                Convert.ToByte(hex.Substring(3, 2), 16),
                Convert.ToByte(hex.Substring(5, 2), 16));
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            return null;
        }
    }

    private List<object> BuildAssetCategoryCards(AssetLibraryInfo assetLibrary)
    {
        var cards = new List<object>();
        foreach (var entry in BuildAssetCategoryEntries(assetLibrary))
        {
            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle(entry.Title),
                    CardShell.CreateSubtitle(entry.CountText)
                }
            };

            var card = CardShell.CreateFlatCard(entry.Key, content);
            var key = entry.Key;
            card.Click += async (_, _) => await OpenAssetCategoryAsync(key);
            if (entry.SupportsTags)
            {
                // 分类卡 = 文件夹：右键第一项是「标签」，以后有别的分类级功能继续往这里加。
                card.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem(
                        "标签",
                        async (_, _) => await ShowAssetCategoryTagManagerAsync(entry)));
            }

            cards.Add(card);
        }

        return cards;
    }

    /// <summary>
    /// 合法的素材分类 key。
    ///
    /// 与 <see cref="OpenAssetCategoryAsync"/> 的分发 switch 保持一致；
    /// 恢复上次分类、筛掉已改名或已删除的 key 时使用。
    /// </summary>
    private static readonly string[] KnownAssetCategoryKeys =
    [
        "backgrounds", "props", "portraits", "music", "ambient",
        "soundeffects", "videos", "functions", "filters", "projecticons"
    ];

    private static bool IsKnownAssetCategoryKey(string? key)
    {
        return !string.IsNullOrWhiteSpace(key) &&
               KnownAssetCategoryKeys.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 进入分类第二层：**唯一**压 <see cref="AssetLibraryLayerKind.CategoryItems"/> 的地方。
    ///
    /// 分类页契约：
    /// 1. 每个 <c>FillAssetBrowserWith*</c> 只做视图：读自己分类的目录/JSON、建卡、设路径；
    /// 2. **不扫别的域**（章节/剧情/项目）、不写盘、不压栈、不用后台任务刷新自己；
    ///    跨域收录/同步必须是显式动作或建库迁移；
    /// 3. 返回上一层只走 <see cref="GoBackOneAssetLayerAsync"/>，Fill 不碰返回栈；
    /// 4. 异步回调要判断当前栈顶，不能只看 <see cref="_currentAssetCategoryKey"/>
    ///    —— 它退回分类层时不清空，过期 key 会把别的页面盖掉。
    /// 5. Fill 里**不许**改卡片区可见性（`SetCardsVisible`）：可见性只归导航层
    ///    （`ShowAssetBrowserLayer` / 分类页）决定，否则详情页刷新时会把底层卡片区翻出来。
    /// </summary>
    private async Task OpenAssetCategoryAsync(string key)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var openWatch = Stopwatch.StartNew();
        // 新进一个分类：从顶部开始；回放上一层（从查看器/详情返回）时保留原位。
        if (!_suppressAssetLayerPush)
        {
            AssetBrowserHost?.ResetScroll();
        }

        // 换分类 / 从查看器回来时，取消未落地的移动状态，避免用旧身份操作新卡片。
        CancelMoveAsset();

        // 记下"现在开着哪个分类"：改备注 / 替换 / 删除 / 导入那些功能路径靠它决定重铺谁。
        // （这个 key 在回到分类层时**不清空**，只把下面的层标志翻回分类层。）
        _currentAssetCategoryKey = key;
        _isAssetCategoryLayerOpen = false;
        PrepareAssetFilterForCategory(key);
        // 分类位置**只**由这次压栈写进记忆（CategoryItems 这一层带着 key）——
        // 不再单独存一个 AssetCategoryKey，避免"栈说在根、key 说在分类"的分裂。
        PushAssetLayerEntry(new AssetLibraryLayerEntry(AssetLibraryLayerKind.CategoryItems, CategoryKey: key));

        switch (key)
        {
            case "backgrounds" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                await FillAssetBrowserWithBackgroundsAsync(AssetBrowserHost, _currentAssetLibrary);
                break;

            case "music" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.Music, _currentAssetLibrary);
                break;
            case "ambient" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.Ambient, _currentAssetLibrary);
                break;
            case "soundeffects" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.SoundEffect, _currentAssetLibrary);
                break;
            case "props" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                await FillAssetBrowserWithPropImagesAsync(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "functions" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithFunctions(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "filters" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithCharacterFilters(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "portraits" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithCharacters(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "videos" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                await FillAssetBrowserWithVideosAsync(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "projecticons" when AssetBrowserHost is not null:
                ShowAssetBrowserLayer();
                FillAssetBrowserWithProjectIcons(AssetBrowserHost, _currentAssetLibrary);
                break;
            default:
                AssetLibraryStatusText.Text = "这个分类还没迁移到新骨架。";
                break;
        }

        // 卡片已经铺好，再收掉上层详情（BGM 释放播放器可能慢，不能挡在铺卡之前）。
        CollapseAssetDetailLayers();

        // 进入分类后决定路径栏的「导入」要不要露出来（立绘要再进具体图层才露）。
        UpdateAssetLibraryImportAvailability();
        UpdateAssetLibraryFilterAvailability();
        if (AssetBrowserHost is not null)
        {
            AppendLog(
                LogKind.Info,
                $"[素材库] 分类 {key}：卡片 {AssetBrowserHost.CardsHost.Items.Count} 张，网格 {AssetBrowserHost.CardsHost.Visibility}，视口 {AssetBrowserHost.ViewportWidth:0}×{AssetBrowserHost.ViewportHeight:0}，偏移 {AssetBrowserHost.VerticalScrollOffset:0}/{AssetBrowserHost.ScrollableHeight:0}，详情 {BgmDetailPage.Visibility}/{BackgroundImageViewerPage.Visibility}/{VideoDetailPage.Visibility}/{FunctionDetailPage.Visibility}/{CharacterDetailPage.Visibility}，筛选 {(_assetFilterText.Length > 0 || _selectedAssetFilterTags.Count > 0 ? "开" : "关")}");
        }

        // 前进一层：整片内容从右侧滑入。放在 switch 之后 ——
        // 在填充之前播的话，动画跑的是空卡片。
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(AssetBrowserHost, forward: true);
        }

        AppendLog(LogKind.Info, $"[性能] 进入分类 {key}：{openWatch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// 重铺"当前正开着的那个分类"的卡片。
    ///
    /// 改备注、替换素材、删除、导入等功能路径只持有文件路径或音频 kind，
    /// 由这里按当前分类 key 统一分发重铺逻辑；停在分类卡层时重铺分类卡。
    /// </summary>
    private async Task RefreshCurrentAssetCategoryAsync()
    {
        // 重铺会替换卡片实例，先取消未落地的移动状态。
        CancelMoveAsset();

        if (AssetBrowserHost is null || _currentAssetLibrary is null)
        {
            return;
        }

        // 分类网格的刷新（导入/标签/重排后的延迟刷新）也必须保证卡片区是露出来的；
        // 详情/查看器还盖在上面时不能抢显示，否则会重叠。
        if (!_isAssetCategoryLayerOpen && !IsAssetDetailLayerOnTop)
        {
            ShowAssetBrowserLayer();
        }

        // 停在分类层时重铺分类卡（计数会跟着变）；进在某个分类里时重铺那个分类的素材卡。
        // 这样"改完备注 / 移动完素材后没刷新"就不会再发生（原来 key 被清空 → 整个重铺 no-op）。
        if (_isAssetCategoryLayerOpen || _currentAssetCategoryKey is null)
        {
            FillAssetBrowserWithCategories(_currentAssetLibrary);
            return;
        }

        switch (_currentAssetCategoryKey)
        {
            case "backgrounds":
                await FillAssetBrowserWithBackgroundsAsync(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "props":
                await FillAssetBrowserWithPropImagesAsync(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "portraits":
                FillAssetBrowserWithCharacters(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "videos":
                await FillAssetBrowserWithVideosAsync(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "music":
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.Music, _currentAssetLibrary);
                break;
            case "ambient":
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.Ambient, _currentAssetLibrary);
                break;
            case "soundeffects":
                FillAssetBrowserWithAudio(AssetBrowserHost, AudioAssetKind.SoundEffect, _currentAssetLibrary);
                break;
            case "functions":
                FillAssetBrowserWithFunctions(AssetBrowserHost, _currentAssetLibrary);
                break;
            case "filters":
                FillAssetBrowserWithCharacterFilters(AssetBrowserHost, _currentAssetLibrary);
                break;
        }
    }

    /// <summary>
    /// 立绘分类：**角色小卡**（扁平卡 280×76：中文名 + 英文代号）。
    /// 点击直接进入角色详情；图层管理、小预览与重命名都在详情页。
    /// 缺少小预览的提示放在 ToolTip，不叠加角标；角色顺序不是剧情索引，因此不提供移动素材。
    /// </summary>
    private void FillAssetBrowserWithCharacters(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var warningRequest = ++_characterPortraitPreviewWarningRequest;
        var folderPath = GetCharacterFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);
        // 卡片区可见性只归导航层（ShowAssetBrowserLayer / 分类页），填充函数不修改。

        // 角色顺序沿用 GetCharactersByName，与立绘列表的显示顺序保持一致。
        var readWatch = Stopwatch.StartNew();
        var characters = _characterWorkspaceService.GetCharactersByName(assetLibrary);
        readWatch.Stop();

        var buildWatch = Stopwatch.StartNew();
        var cards = new List<object>();
        var characterCards = new List<Button>(characters.Count);
        for (var index = 0; index < characters.Count; index++)
        {
            var character = characters[index];
            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    // 只给名字染色，避免整卡底色覆盖卡片描边和悬停态。
                    CardShell.CreateTitle(character.Name, ResolveCharacterTitleColor(character)),
                    CardShell.CreateSubtitle(character.Code)
                }
            };

            var card = CardShell.CreateFlatCard(character, content);
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                card,
                BuildCharacterCardToolTip(character, null));
            card.Click += (_, _) =>
            {
                PlaySelectionSound();
                ShowCharacterDetailPage(character);
            };
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameCharacterAsync(character)),
                GridViewItemFactory.CreateMenuItem("删除角色", async (_, _) => await DeleteCharacterAsync(character)));
            cards.Add(card);
            characterCards.Add(card);
        }

        cards.Add(CreateAddCharacterCard());
        buildWatch.Stop();
        var setCardsWatch = Stopwatch.StartNew();
        browser.SetCards(cards);
        setCardsWatch.Stop();
        AppendLog(
            LogKind.Info,
            $"[性能] 立绘分类：读角色 {readWatch.ElapsedMilliseconds} ms / 建卡 {buildWatch.ElapsedMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{characters.Count} 个角色）");
        if (assetLibrary.IsPortraitPreviewEnabled)
        {
            _ = UpdateCharacterPortraitPreviewWarningsAsync(
                assetLibrary,
                characters,
                characterCards,
                warningRequest);
        }
    }

    private int _characterPortraitPreviewWarningRequest;

    /// <summary>
    /// 角色卡的小预览缺失提示不在进入分类时同步扫描：先铺卡，再后台检查并回填 ToolTip。
    /// 这样冷盘上的目录枚举不会卡住立绘分类入口。
    /// </summary>
    private async Task UpdateCharacterPortraitPreviewWarningsAsync(
        AssetLibraryInfo assetLibrary,
        IReadOnlyList<CharacterInfo> characters,
        IReadOnlyList<Button> cards,
        int request)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var missingLists = await Task.Run(() =>
                characters
                    .Select(character => _characterLayerAssetService.GetMissingPortraitPreviewLayerNames(character))
                    .ToList());
            if (request != _characterPortraitPreviewWarningRequest ||
                _currentAssetLibrary is null ||
                !PathsEqual(_currentAssetLibrary.Path, assetLibrary.Path) ||
                !_currentAssetLibrary.IsPortraitPreviewEnabled)
            {
                return;
            }

            for (var index = 0; index < characters.Count && index < cards.Count; index++)
            {
                var warning = BuildCharacterPortraitPreviewWarningMessage(characters[index], missingLists[index]);
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                    cards[index],
                    BuildCharacterCardToolTip(characters[index], warning));
            }

            AppendLog(
                LogKind.Info,
                $"[性能] 立绘分类预览检查：{watch.ElapsedMilliseconds} ms（{characters.Count} 个角色，后台）");
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, "立绘分类预览检查失败。", error);
        }
    }

    private static string BuildCharacterCardToolTip(CharacterInfo character, string? warning)
    {
        return warning is null
            ? $"{character.Name}（{character.Code}）"
            : $"{character.Name}（{character.Code}）{Environment.NewLine}{warning}";
    }

    private static string? BuildCharacterPortraitPreviewWarningMessage(
        CharacterInfo character,
        IReadOnlyList<string> missing)
    {
        return missing.Count == 0
            ? null
            : $"{character.Name} 有 {missing.Count} 个立绘素材还没有设置小预览：{string.Join(", ", missing.Take(8))}{(missing.Count > 8 ? "..." : string.Empty)}";
    }

    /// <summary>
    /// 角色滤镜铺进浏览器：卡片直接复用 <c>CreateCharacterFilterCard</c>（VFX 编号 + 备注）
    /// 与 <c>CreateAddCharacterFilterCard</c>（一枚居中加号）。
    ///
    /// 列表来源为 <c>ReadStored</c> → <c>CharacterFilterService.Normalize</c>，
    /// 下标即 VFX 序号（0 起，VFX00 固定为空）。
    /// 滤镜顺序对应 VFX 索引，排序需要同步到剧情的 VFX 列。
    /// </summary>
    private void FillAssetBrowserWithCharacterFilters(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetCharacterFilterFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);
        // 「移动素材」的两个零件：滤镜的条目身份就是 CharacterFilterEntry（卡片 Tag 也是它），
        // 落地走 ApplyCharacterFilterOrderAsync（写清单 + 同步所有章节的 VFX 索引）。
        ConfigureMoveAsset(
            () => CharacterFilterService.Normalize(_characterFilterService.ReadStored(assetLibrary)).Cast<object>().ToList(),
            items => ApplyCharacterFilterOrderAsync(items.Cast<CharacterFilterEntry>().ToList()));

        var storedFilters = _characterFilterService.ReadStored(assetLibrary);
        var filters = CharacterFilterService.Normalize(storedFilters);
        // 规范化若改动了数量或顺序，异步写回清单；重排或修复期间不重复触发。
        if (!_isRepairingCharacterFilters &&
            !_isReorderingCharacterFilters &&
            (filters.Count != storedFilters.Count || !filters.SequenceEqual(storedFilters)))
        {
            _ = RepairStoredCharacterFiltersAsync(assetLibrary, storedFilters, filters);
        }

        var cards = new List<object>();
        // 下标循环同时提供滤镜序号。
        for (var index = 0; index < filters.Count; index++)
        {
            var filterCard = CreateCharacterFilterCard(filters[index], index);
            // 滤镜卡自己**没有任何点击处理**（查过），所以挂"移动模式点击"不会双重触发：
            // 不在移动模式时这里什么都不做，右键菜单与删除照旧。
            filterCard.Tapped += async (_, _) =>
            {
                if (filterCard.Tag is { } identity)
                {
                    await TryCompleteMoveAssetAsync(identity);
                }
            };
            filterCard.PointerMoved += Card_PointerMoved;
            filterCard.ContextRequested += Card_ContextRequested;
            filterCard.RightTapped += Card_RightTapped;
            cards.Add(filterCard);
        }

        cards.Add(CreateAddCharacterFilterCard());
        browser.SetCards(cards);
    }

    /// <summary>
    /// 项目图标分类：头图与 ICON。
    ///
    /// 目录为 <c>&lt;项目&gt;/Assets/项目图标</c>，只读展示；
    /// 更换入口在项目详情页的「操作」里。
    /// </summary>
    private void FillAssetBrowserWithProjectIcons(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetProjectIconFolderPath(assetLibrary.Path);
        SetAssetLibraryPath(folderPath);

        var images = Directory.Exists(folderPath)
            ? Directory.EnumerateFiles(folderPath)
                .Where(path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                               || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                               || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                               || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        var cards = new List<object>();
        foreach (var path in images)
        {
            cards.Add(CreateProjectIconCard(path));
        }

        if (cards.Count == 0)
        {
            cards.Add(CardShell.CreateFlatCard(
                null,
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        CardShell.CreateTitle("还没有头图和 ICON", null, 14),
                        CardShell.CreateSubtitle("到项目详情的「操作」里更换")
                    }
                }));
        }

        browser.SetCards(cards);
    }

    /// <summary>项目图标卡：缩略图 + 文件名，点开看大图。</summary>
    private Button CreateProjectIconCard(string path)
    {
        var preview = new Image
        {
            Width = 140,
            Height = 140,
            Stretch = Stretch.UniformToFill
        };
        _ = ThumbnailFactory.LoadThumbnailFromFileAsync(preview, path, ProjectThumbnailDecodePixelWidth);

        var content = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                preview,
                CardShell.CreateTitle(Path.GetFileNameWithoutExtension(path), null, 14)
            }
        };

        var card = CardShell.CreateImageCard(path, content);
        // 项目图标与其他图片分类共用大图查看器。
        card.Click += (_, _) => ShowBackgroundImageViewerPage(path);
        return card;
    }

    /// <summary>
    /// 函数分类：复用 <c>CreateFunctionCard</c> 与 <c>CreateAddFunctionCard</c> 生成卡片；
    /// 顺序由条目的 <c>Order</c> 元数据维护，点击卡片进入函数详情。
    /// </summary>
    private void FillAssetBrowserWithFunctions(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);

        // 只读取素材库自己的函数 JSON，不扫描剧情章节，也不在分类切换时产生跨章节 IO。
        var readWatch = Stopwatch.StartNew();
        var functions = StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions);
        var readMilliseconds = readWatch.ElapsedMilliseconds;
        ConfigureMoveAsset(
            () => StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions)
                .Select(function => (object)new FunctionMoveItem(function.Id, function.Name))
                .ToList(),
            items => ApplyFunctionOrderAsync(
                items.Cast<FunctionMoveItem>().Select(item => item.Id).ToList()));

        var cardWatch = Stopwatch.StartNew();
        var cards = new List<object>();
        for (var index = 0; index < functions.Count; index++)
        {
            cards.Add(CreateFunctionCard(functions[index]));
        }

        cards.Add(CreateAddFunctionCard());
        var cardMilliseconds = cardWatch.ElapsedMilliseconds;
        var setCardsWatch = Stopwatch.StartNew();
        browser.SetCards(cards);
        AppendLog(LogKind.Info, $"[性能] 函数分类：读 JSON {readMilliseconds} ms / 建卡 {cardMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{functions.Count} 个）");

        AppendLog(LogKind.Info, $"已加载函数卡：{functions.Count} 个。");
    }

    /// <summary>
    /// 道具图片的"顺序落地"：**只按新顺序重命名**，没有同步步骤 ——
    /// 道具图片不进剧情 CSV、编号没有外部含义（ImageSetService.GetAssetIndex 的注释写明了），
    /// 排序纯属素材库内部顺序。前缀用 <c>ImageSetPrefix.Prop</c>，png 转换复用背景图那支。
    /// </summary>
    private async Task ApplyPropImageOrderAsync(IReadOnlyList<string> orderedPaths)
    {
        if (_currentAssetLibrary is null || orderedPaths.Count == 0)
        {
            return;
        }

        var folderPath = GetPropImageFolderPath(_currentAssetLibrary);
        var beforeOrderedPaths = ImageSetService.GetFilePaths(folderPath);
        LogAssetIndexRemapEvidence("道具图片", beforeOrderedPaths, orderedPaths);

        await _imageSetService.NormalizeFilesAsync(
            folderPath,
            ImportBackgroundImageAsPngAsync,
            orderedPaths,
            ImageSetPrefix.Prop);

        var finalOrderedPaths = ImageSetService.GetFilePaths(folderPath);
        MigrateAssetTagPaths(beforeOrderedPaths, finalOrderedPaths, orderedPaths);
        // 初始文件按位置跟着改名：重排只换编号，图还是同一张。
        MigrateImageAssetOriginalsByPosition(beforeOrderedPaths, finalOrderedPaths);
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        if (AssetBrowserHost is not null)
        {
            await FillAssetBrowserWithPropImagesAsync(AssetBrowserHost, _currentAssetLibrary);
        }

        RequestDelayedRefresh();
        AppendLog(LogKind.User, "已调整道具图片顺序（不进剧情 CSV，只重排编号）。");
    }

    /// <summary>
    /// 道具图片铺进浏览器：和背景图**共用同一套填充逻辑**（FillImageSetBrowser）——
    /// 列表、点击看图、右键四项、移动素材、缩略图回填都走同一份代码，
    /// 这里只声明"目录 + 卡片长什么样 + 排序怎么落地"三处差异。
    /// </summary>
    private Task FillAssetBrowserWithPropImagesAsync(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetPropImageFolderPath(assetLibrary);
        FillImageSetBrowser(
            browser,
            folderPath,
            "道具图片",
            paths => BuildPropImageCards(browser, paths),
            // 「移动素材」的两个零件：取道具图片列表 + 只重排编号（无 CSV 同步）。
            moveItemProvider: () => ImageSetService.GetFilePaths(GetPropImageFolderPath(assetLibrary)).Cast<object>().ToList(),
            moveOrderApplier: items => ApplyPropImageOrderAsync(items.Cast<string>().ToList()));

        // 首帧 ActualWidth 可能仍是 0，等本轮布局完成后再校正卡宽。
        QueuePropCardWidthRefresh(browser);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 音频三类（音乐 / 环境音 / 特殊音效）铺进浏览器：扁平卡（音符图标 + 文件名）。
    /// 点击进播放器页、右键菜单按 kind 分发；顺序调整会同步到剧情索引。
    /// </summary>
    private void FillAssetBrowserWithAudio(Controls.AssetBrowser browser, AudioAssetKind kind, AssetLibraryInfo assetLibrary)
    {
        var displayName = AudioAssetService.GetDisplayName(kind);
        var folderPath = GetAudioFolderPath(assetLibrary, kind);
        var readWatch = Stopwatch.StartNew();
        // 清理被忽略的旁挂文件，避免其进入音频卡片与计数。
        AudioAssetService.DeleteIgnoredSidecarFiles(kind, folderPath);
        var orderedPaths = AudioAssetService.GetFilePaths(folderPath);
        var readMilliseconds = readWatch.ElapsedMilliseconds;
        AppendLog(LogKind.Info, $"已加载{displayName}：{orderedPaths.Count} 个文件。");
        var cacheWatch = Stopwatch.StartNew();
        // 缓存条目是按文件名索引的：改名 / 删除移位漏迁留下的孤儿按指纹认领回来，避免"有数据却不显示"。
        var recoveredCacheEntries = BgmLoudnessCacheService.ReconcileFolder(
            assetLibrary.Path,
            displayName,
            folderPath,
            orderedPaths);
        var cacheMilliseconds = cacheWatch.ElapsedMilliseconds;
        if (recoveredCacheEntries > 0)
        {
            AppendLog(LogKind.Info, $"响度缓存按指纹找回 {recoveredCacheEntries} 条（{displayName}）。");
        }

        SetAssetLibraryPath(folderPath);
        // 移动素材：读取当前类路径列表，并由 ApplyAudioOrderAsync 按 kind 落位。
        ConfigureMoveAsset(
            () => AudioAssetService.GetFilePaths(GetAudioFolderPath(assetLibrary, kind)).Cast<object>().ToList(),
            items => ApplyAudioOrderAsync(kind, items.Cast<string>().ToList()));

        var categoryKey = kind switch
        {
            AudioAssetKind.Music => "music",
            AudioAssetKind.Ambient => "ambient",
            _ => "soundeffects"
        };
        var variantsExpanded = IsVariantsExpanded(categoryKey);
        var groupWatch = Stopwatch.StartNew();
        var groups = variantsExpanded
            ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
            : AssetVariantGroupingService.BuildGroups(
                orderedPaths,
                path => AudioAssetService.ParseFileName(kind, path).Remark);
        var groupMilliseconds = groupWatch.ElapsedMilliseconds;

        var buildWatch = Stopwatch.StartNew();
        var cards = new List<object>();
        var variantGroupCount = 0;
        foreach (var group in groups)
        {
            if (group.IsVariantGroup)
            {
                variantGroupCount++;
            }

            var path = group.CoverPath;
            // 和立绘卡同一套读法：上面中文备注，下面小字"代号 · 英文"。
            var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(kind, path);
            var titleStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle(group.IsVariantGroup ? group.Key : cardTitle),
                    CardShell.CreateSubtitle(
                        group.IsVariantGroup ? $"{group.Paths.Count} 个版本" : cardSubtitle)
                }
            };
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        FontSize = 16,
                        Glyph = "\uE8D6",
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    titleStack
                }
            };

            var card = CardShell.CreateFlatCard(group, content);
            if (variantsExpanded || !group.IsVariantGroup)
            {
                // 展开模式，或本来就只有一条：单张音频保持原来的右键四项、移动、详情全目录翻页。
                AttachAudioCardInteractions(card, kind, path);
            }
            else
            {
                // 只有真正的差分组才是组入口，单张不在这里。
                AttachVariantCardInteractions(
                    card,
                    group,
                    coverPath => _ = ShowBgmDetailPageAsync(coverPath, kind),
                    categoryKey);
            }

            cards.Add(card);
        }

        cards.Add(CreateAddAudioPlaceholderCard(kind));
        var buildMilliseconds = buildWatch.ElapsedMilliseconds;
        var setCardsWatch = Stopwatch.StartNew();
        browser.SetCards(cards);
        AppendLog(
            LogKind.Info,
            $"[性能] {displayName}分类：读目录+清旁挂 {readMilliseconds} ms / 缓存对账 {cacheMilliseconds} ms / 分组 {groupMilliseconds} ms / 建卡 {buildMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{orderedPaths.Count} 个文件，{cards.Count} 张卡，{variantGroupCount} 个差分组合）");
    }

    /// <summary>
    /// 单张音频卡的交互：点开详情 / 移动落位；右键菜单延迟到首次悬停或获得焦点时才创建，
    /// 避免进入特殊音效分类时一次把几十张卡的 4–5 个菜单项全建出来（同背景图 / 道具的做法）。
    /// </summary>
    private void AttachAudioCardInteractions(Button card, AudioAssetKind kind, string path)
    {
        card.Click += async (_, _) =>
        {
            if (await TryCompleteMoveAssetAsync(path))
            {
                return;
            }

            PlaySelectionSound();
            await ShowBgmDetailPageAsync(path, kind);
        };
        card.PointerMoved += Card_PointerMoved;
        card.ContextRequested += Card_ContextRequested;
        card.RightTapped += Card_RightTapped;

        void EnsureContextMenu()
        {
            if (IsMovingAsset || card.ContextFlyout is not null)
            {
                return;
            }

            card.ContextFlyout = CreateAudioCardMenu(card, kind, path);
        }

        card.PointerEntered += (_, _) => EnsureContextMenu();
        card.GotFocus += (_, _) => EnsureContextMenu();
        card.ContextRequested += (_, _) => EnsureContextMenu();
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
            card,
            Path.GetFileNameWithoutExtension(path));
    }

    private MenuFlyout CreateAudioCardMenu(Button card, AudioAssetKind kind, string path)
    {
        var menuItems = new List<MenuFlyoutItem>
        {
            GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAudioAsync(kind, path)),
            GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(path, card)),
            GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceAudioAsync(kind, path)),
            GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteAudioAsync(kind, path))
        };
        if (kind == AudioAssetKind.SoundEffect)
        {
            // 副本插入在源文件后面；Scene_n 是位置索引，所以复制后要整体重排 + 同步剧情。
            menuItems.Insert(1, GridViewItemFactory.CreateMenuItem(
                "创建副本",
                async (_, _) => await DuplicateSoundEffectAsync(path)));
        }

        return GridViewItemFactory.CreateMenu(menuItems.ToArray());
    }

    private Button CreateAddAudioPlaceholderCard(AudioAssetKind kind)
    {
        var content = new FontIcon
        {
            FontSize = 20,
            Glyph = "\uE710",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var card = CardShell.CreateFlatCard(null, content);
        card.HorizontalContentAlignment = HorizontalAlignment.Center;
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
            card,
            $"新建{AudioAssetService.GetDisplayName(kind)}占位（复制 SoundAir 静音音频，之后用替换素材实装）");
        card.Click += async (_, _) => await AddAudioPlaceholderAsync(kind);
        return card;
    }

    /// <summary>
    /// 打开素材库时铺分类入口卡（标题 + 数量），路径栏显示素材库根目录。
    /// </summary>
    private void FillAssetBrowserWithCategories(AssetLibraryInfo assetLibrary)
    {
        // 回到分类层 = 离开素材网格：未落地的移动取消，搜索/标签筛选也收起。
        CancelMoveAsset();
        ResetAssetFilterForLanding();

        if (AssetBrowserHost is null)
        {
            return;
        }

        // 路径栏事件只挂一次；分类层是每次打开库的必经之路，最稳的接线点。
        EnsureAssetBrowserHandlers();

        // 分类层就是栈底。回放它时栈已经在正确状态，不要重置（否则会把上面的层清掉）。
        if (!_suppressAssetLayerPush)
        {
            ResetAssetLayerStack();
        }

        SetAssetLibraryPath(assetLibrary.Path);
        // 分类页是导航动作，通常该露出卡片区；但如果此刻栈顶还盖着详情/查看器（比如从详情里
        // 触发的刷新走到这里），就不能把卡片区翻出来 —— 否则会和详情页重叠。
        AssetBrowserHost.SetCardsVisible(!IsAssetDetailLayerOnTop);
        var buildWatch = Stopwatch.StartNew();
        var categoryCards = BuildAssetCategoryCards(assetLibrary);
        var buildMilliseconds = buildWatch.ElapsedMilliseconds;
        var setCardsWatch = Stopwatch.StartNew();
        AssetBrowserHost.SetCards(categoryCards, preserveScroll: false);
        AppendLog(LogKind.Info, $"[性能] 分类卡：构建 {buildMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{categoryCards.Count} 张）");
        if (!IsAssetDetailLayerOnTop)
        {
            CollapseAssetDetailLayers();
        }

        // 回到分类层：只翻层标志，**不清 key**（清了会让功能路径的重铺变成 no-op）。
        _isAssetCategoryLayerOpen = true;
        UpdateAssetLibraryImportAvailability();
        UpdateAssetLibraryFilterAvailability();
    }

    /// <summary>
    /// 把文件导入当前分类。路径为 null = 弹文件选择器；非 null = 从资源管理器拖入的路径。
    /// 两个入口共用一个落点，省得出现"按钮能导、拖入不能导"的分叉。
    /// </summary>
    private async Task ImportFilesIntoCurrentAssetCategoryAsync(IReadOnlyList<string>? filePaths)
    {
        if (_currentAssetLibrary is null || _currentAssetCategoryKey is null)
        {
            return;
        }

        if (GetCurrentCharacterLayerBrowseKind() is { } layerBrowseKind)
        {
            if (filePaths is null)
            {
                await PickAndImportCharacterLayerAsync(
                    layerBrowseKind,
                    $"导入{GetCharacterLayerDisplayName(layerBrowseKind)}失败。");
            }
            else
            {
                await ImportCharacterLayerFilesAsync(
                    layerBrowseKind,
                    filePaths,
                    $"导入{GetCharacterLayerDisplayName(layerBrowseKind)}失败。");
            }

            return;
        }

        switch (_currentAssetCategoryKey)
        {
            case "backgrounds":
                if (filePaths is null)
                {
                    await ImportBackgroundImagesFromPickerAsync();
                }
                else
                {
                    ShowDragImportResultTip("背景图", await ImportBackgroundImagesAsync(filePaths));
                }

                break;

            case "props":
                if (filePaths is null)
                {
                    await ImportPropImagesFromPickerAsync();
                }
                else
                {
                    ShowDragImportResultTip("道具图片", await ImportPropImagesAsync(filePaths));
                }

                break;

            case "music":
            case "ambient":
            case "soundeffects":
                var kind = _currentAssetCategoryKey switch
                {
                    "music" => AudioAssetKind.Music,
                    "ambient" => AudioAssetKind.Ambient,
                    _ => AudioAssetKind.SoundEffect
                };
                if (filePaths is null)
                {
                    await AddAudioFilesAsync(kind);
                }
                else
                {
                    ShowDragImportResultTip(AudioAssetService.GetDisplayName(kind), await ImportAudioFilesAsync(kind, filePaths));
                }

                break;

            case "videos":
                if (filePaths is null)
                {
                    await ImportVideosFromPickerAsync();
                }
                else
                {
                    ShowDragImportResultTip("视频", await ImportVideosAsync(filePaths));
                }

                break;

            default:
                ShowFloatingTip(
                    InfoBarSeverity.Informational,
                    "这个分类没有导入入口",
                    "函数、角色滤镜、立绘在各自的卡片里新增/导入。");
                break;
        }
    }

    private void ShowDragImportResultTip(string label, int importedCount)
    {
        ShowFloatingTip(
            importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
            importedCount > 0 ? $"{label}已导入" : $"没有导入{label}",
            importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "拖入的文件没有可导入内容。",
            logMessage: $"拖入导入{label}：{importedCount} 个文件。");
    }

    /// <summary>进到某个分类里：把卡片区恢复可见，并挂好事件（卡片内容由各分类自己的填充方法负责）。</summary>
    private void ShowAssetBrowserLayer()
    {
        // 从查看器/详情返回时卡片区可能被隐藏，进入分类时统一恢复可见。
        //
        // 不在这里收详情页：BGM 详情 Collapsed 会同步释放 MediaPlayer，可能阻塞数百毫秒到数秒。
        // 先铺新分类的卡片，再由调用方通过 CollapseAssetDetailLayers 收起上层。
        AssetBrowserHost?.SetCardsVisible(true);
        EnsureAssetBrowserHandlers();
    }

    /// <summary>分类页铺好之后收掉所有上层详情。放在填充之后，避免先藏卡片、后卡在释放播放器上。</summary>
    private void CollapseAssetDetailLayers()
    {
        CharacterDetailPage.Visibility = Visibility.Collapsed;
        BgmDetailPage.Visibility = Visibility.Collapsed;
        BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
        VideoDetailPage.Visibility = Visibility.Collapsed;
        FunctionDetailPage.Visibility = Visibility.Collapsed;
        PortraitNormalizePage.Visibility = Visibility.Collapsed;
        StopVideoPlayback();
        _viewingBackgroundImagePath = null;
        _viewingCharacterLayer = null;
        _isViewingCharacterComposite = false;
    }
}
