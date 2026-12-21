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
/// 素材页新骨架的**第一层**：分类卡列表（照隔壁零境那张"一个库一张卡"的页）。
///
/// 用户 2026-10-17：素材页骨架整体换成零境那套 ——
///   第一层：页头（页名 + 说明）+ 素材库元数据 + **分类卡**（这张表就是分类卡的数据）；
///   第二层：点进某个分类 → Controls/AssetBrowser（路径栏 + 卡片网格）。
/// 旧的 Expander 那一套先**隐藏不删**，方便对照与回退；叶子层按分类一个一个迁
/// （背景图 → 音频三类 → 道具/函数/滤镜 → 立绘两级）。
///
/// 计数覆盖九个分类：背景图、道具图片、立绘、音频三类、视频、函数、角色滤镜。
/// 不在分类卡这里凭记忆写访问器：每类都从自己的目录/JSON 读当前数量。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>当前正开着的分类 key —— 改备注 / 替换 / 删除 / 导入那些功能路径靠它决定重铺谁。
    /// ⚠️ **回到分类层时不再清空**（原来是清空的 ✗）：清空后重铺就变成 no-op，
    /// 于是"改完备注/移动完素材后卡片没刷新"（用户 2026-10-17 反馈）。现在它表示
    /// "最近打开过的分类"，是否真的在分类里由下面的 _isAssetCategoryLayerOpen 决定。</summary>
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
        var backgroundCount = ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary)).Count;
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

    /// <summary>把分类卡造出来（280×76 扁平卡：标题 + 数量，照零境的库卡）。</summary>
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
    /// 【为什么单独列一份】<see cref="OpenAssetCategoryAsync"/> 是一个 switch，
    /// 外面需要「这个 key 还认不认」时没法从 switch 里问。
    /// 恢复上次分类、筛掉已改名/已删的 key 都要用。
    /// <c>Scripts/Test-AssetCategoryNavigation.ps1</c> 会核对它和 switch 是否一致。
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
    /// 点分类卡 → 切到第二层。**目前只有背景图迁好了**，其余分类先给一句"还没迁移"的提示，
    /// 这样第一层可以先立起来看观感，而不会假装它们能用。
    /// </summary>
    /// <summary>
    /// 进入分类第二层：**唯一**压 <see cref="AssetLibraryLayerKind.CategoryItems"/> 的地方。
    ///
    /// 【分类页契约（2026-11-24 定，改分类前先看这里）】
    /// 1. 每个 <c>FillAssetBrowserWith*</c> 只做视图：读自己分类的目录/JSON、建卡、设路径；
    /// 2. **不扫别的域**（章节/剧情/项目）、不写盘、不压栈、不用后台任务刷新自己；
    ///    跨域收录/同步必须是显式动作或建库迁移；
    /// 3. 返回上一层只走 <see cref="GoBackOneAssetLayerAsync"/>，Fill 不碰返回栈；
    /// 4. 异步回调要判断当前栈顶，不能只看 <see cref="_currentAssetCategoryKey"/>
    ///    —— 它退回分类层时故意不清空，过期 key 会把别的页面盖掉。
    /// 5. Fill 里**不许**改卡片区可见性（`SetCardsVisible`）：可见性只归导航层
    ///    （`ShowAssetBrowserLayer` / 分类页）决定。否则"详情页里编辑完刷新"会把底层卡片区
    ///    重新翻出来，和详情页叠在一起（2026-11-25 用户报的界面重叠）。
    /// 违反以上几条时，<c>Scripts/Test-AssetCategoryNavigation.ps1</c> 会报错。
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

        // 换分类 / 从查看器回来时，上一次没落地的"移动素材"必须作废 ——
        // 否则新卡片一被点就拿着旧身份去移动（2026-11-24 用户反馈）。
        CancelMoveBackgroundImage();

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
    /// 为什么需要它：改备注 / 替换素材 / 删除 / 导入这些**功能路径**（共 12 处）
    /// 以前是重铺旧网格的；旧网格退休后它们得重铺新骨架，但它们只知道文件路径或音频 kind，
    /// 不知道用户此刻在哪个分类 —— 所以按 key 在这里统一分发，各处只调这一个方法。
    /// （返回分类层时 key 会被清空，这时什么都不用做。）
    /// </summary>
    private async Task RefreshCurrentAssetCategoryAsync()
    {
        // 重铺卡片会把移动模式里的旧卡片换掉 —— 状态留着就会"点新卡片却移动旧身份"。
        CancelMoveBackgroundImage();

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
    ///
    /// 用户 2026-10-17 定的口径："也做成小卡片，只需要显示角色中文名字和英文代号就行了，
    /// 点开就是之前的详情，很容易复用" —— 所以这里只做入口：
    /// 点击直接调 <c>ShowCharacterDetailPage</c>，图层管理 / 小预览 / 重命名全在那边，
    /// 一行都不用重写。
    ///
    /// 缺小预览的角色：旧卡是**角标覆盖**在卡上，扁平卡塞角标会花 —— 改成放进 ToolTip。
    /// 立绘没有排序需求（角色顺序不是剧情索引），所以**不需要**「移动素材」。
    /// </summary>
    private void FillAssetBrowserWithCharacters(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetCharacterFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);
        // ⚠️ 这里**不要**再显示卡片区（SetCardsVisible）：可见性归导航层
        //（ShowAssetBrowserLayer / 分类页）管。填充函数一旦顺手打开卡片区，
        //"详情页里编辑完刷新"就会把底下那层重新翻上来、和详情页重叠（2026-11-25 的重叠 BUG）。

        // ⚠️ 顺序要和旧界面一致：旧立绘网格用的是 GetCharactersByName
        // （我一开始写成 GetCharactersByFolderName，两者顺序可能不同 → 用户会看到"立绘顺序变了"）。
        var characters = _characterWorkspaceService.GetCharactersByName(assetLibrary);
        var cards = new List<object>();
        for (var index = 0; index < characters.Count; index++)
        {
            var character = characters[index];
            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    // 只给名字染色（用户 2026-11-06）：整卡染色会盖掉卡片自己的描边与悬停态，
                    // 一行彩色文字已经足够把角色区分开。
                    CardShell.CreateTitle(character.Name, ResolveCharacterTitleColor(character)),
                    CardShell.CreateSubtitle(character.Code)
                }
            };

            var card = CardShell.CreateFlatCard(character, content);
            var warning = GetCharacterPortraitPreviewWarningMessage(character);
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                card,
                warning is null
                    ? $"{character.Name}（{character.Code}）"
                    : $"{character.Name}（{character.Code}）{Environment.NewLine}{warning}");
            card.Click += (_, _) =>
            {
                PlaySelectionSound();
                ShowCharacterDetailPage(character);
            };
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameCharacterAsync(character)),
                GridViewItemFactory.CreateMenuItem("删除角色", async (_, _) => await DeleteCharacterAsync(character)));
            cards.Add(card);
        }

        cards.Add(CreateAddCharacterCard());
        browser.SetCards(cards);
    }

    /// <summary>
    /// 角色滤镜铺进浏览器：卡片直接复用 <c>CreateCharacterFilterCard</c>（VFX 编号 + 备注）
    /// 与 <c>CreateAddCharacterFilterCard</c>（一枚居中加号）。
    ///
    /// 列表来源与旧界面**完全一致**：<c>ReadStored</c> → <c>CharacterFilterService.Normalize</c>，
    /// 下标就是 VFX 序号（0 起；VFX00 固定为空，和旧界面同一套口径）。
    ///
    /// ⚠️ 滤镜**有顺序**（顺序就是 VFX 索引），排序要同步剧情里的 VFX 列 ——
    /// 这一步还没接（要先读旧拖拽处理器里标签映射怎么算的），所以暂时没有「移动素材」。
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
        // 旧加载器末尾藏着一步"回写修复"：规范化若改动过内容（数量或顺序不同），就把清单写回。
        // 这是非显示行为，删旧网格时不能连它一起丢 —— 原样搬过来（含两个守卫判断）。
        if (!_isRepairingCharacterFilters &&
            !_isReorderingCharacterFilters &&
            (filters.Count != storedFilters.Count || !filters.SequenceEqual(storedFilters)))
        {
            _ = RepairStoredCharacterFiltersAsync(assetLibrary, storedFilters, filters);
        }

        var cards = new List<object>();
        // 不用 LINQ：这个文件没有 using System.Linq（用下标循环，顺便和旧界面的
        // Select((filter, index) => (filter, index)) 是同一个口径）。
        for (var index = 0; index < filters.Count; index++)
        {
            var filterCard = CreateCharacterFilterCard(filters[index], index);
            // 滤镜卡自己**没有任何点击处理**（查过），所以挂"移动模式点击"不会双重触发：
            // 不在移动模式时这里什么都不做，右键菜单与删除照旧。
            filterCard.Tapped += async (_, _) =>
            {
                if (filterCard.Tag is { } identity)
                {
                    await TryCompleteMoveBackgroundImageAsync(identity);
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
    /// 函数铺进浏览器：卡片**直接复用**已经迁到新样式的
    /// <c>CreateFunctionCard</c>（280×76 扁平卡：名称 + 目录摘要，介绍与选项备注在 ToolTip 里）
    /// 与 <c>CreateAddFunctionCard</c>（一枚居中加号、用途走 ToolTip）。
    ///
    /// 顺序由每条的 <c>Order</c> 元数据维护（拖动式「移动素材」），卡片点击进函数详情页。
    /// </summary>
    /// <summary>
    /// 项目图标分类：头图与 ICON（用户 2026-11-30：「这个也算是项目的素材」）。
    ///
    /// 目录是 <c>&lt;项目&gt;/Assets/项目图标</c>，和其它分类同一套规则：
    /// 只读自己这个目录、不扫别的域、不写盘（契约见 <see cref="OpenAssetCategoryAsync"/>）。
    /// 这里只做「看」——更换入口在项目详情页的「操作」里。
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
        // 和背景图/道具图/立绘统一：走同一个大图查看器，不再单独弹窗
        //（2026-12-01 用户：「挪走吧」）。项目图标是素材页里最后一个例外。
        card.Click += (_, _) => ShowBackgroundImageViewerPage(path);
        return card;
    }

    private void FillAssetBrowserWithFunctions(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);

        // 函数的来源是**素材库自己的函数目录**（StoryFunctionService.ReadFunctions）。
        // 函数只管自己的 JSON：**不扫剧情章节、不自动收录、不后台刷新** ——
        // 进入/退出分类不应该有任何跨章节 IO（2026-11-24 用户反馈卡顿与返回被盖）。
        // 契约见 OpenAssetCategoryAsync 的注释。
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
        // 只重铺新骨架那一份（另外三个排序方法上一轮都清了，道具这个当时漏了）。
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

        // 首帧 ActualWidth 可能还是 0/旧值；等这一轮布局落定后再校一次卡宽。
        QueuePropCardWidthRefresh(browser);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 音频三类（音乐 / 环境音 / 特殊音效）铺进浏览器：扁平卡（音符图标 + 文件名）。
    /// 点击进播放器页、右键三项与旧卡**完全同一批方法**（按 kind 分发，所以三类共用这一个方法）。
    ///
    /// ⚠️ 这三类的「移动素材」还没接：它们的顺序同样要同步剧情（BGM / Scene / Scene_n），
    /// 得把 MoveAsset 那套按 kind 泛化一次；在那之前，旧网格里的拖拽仍是可用的退路。
    /// </summary>
    private void FillAssetBrowserWithAudio(Controls.AssetBrowser browser, AudioAssetKind kind, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetAudioFolderPath(assetLibrary, kind);
        // 旧填充里藏着一步"清理被忽略的旁挂文件"（AudioAssetService.DeleteIgnoredSidecarFiles）——
        // 那不是显示行为，删旧网格时不能连它一起丢，所以搬到这里。
        AudioAssetService.DeleteIgnoredSidecarFiles(kind, folderPath);
        var orderedPaths = AudioAssetService.GetFilePaths(folderPath);
        AppendLog(LogKind.Info, $"已加载{AudioAssetService.GetDisplayName(kind)}：{orderedPaths.Count} 个文件。");
        SetAssetLibraryPath(folderPath);
        // 「移动素材」的两个零件：取这一类的路径列表 + 用 ApplyAudioOrderAsync 落地
        //（音乐 BGM、环境音 Scene、特殊音效 Scene_n —— 落地方自己按 kind 分）。
        ConfigureMoveAsset(
            () => AudioAssetService.GetFilePaths(GetAudioFolderPath(assetLibrary, kind)).Cast<object>().ToList(),
            items => ApplyAudioOrderAsync(kind, items.Cast<string>().ToList()));

        var categoryKey = kind switch
        {
            AudioAssetKind.Music => "music",
            AudioAssetKind.Ambient => "ambient",
            _ => "soundeffects"
        };
        var groups = IsVariantsExpanded(categoryKey)
            ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
            : AssetVariantGroupingService.BuildGroups(
                orderedPaths,
                path => AudioAssetService.ParseFileName(kind, path).Remark);

        var cards = new List<object>();
        foreach (var group in groups)
        {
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
            if (IsVariantsExpanded(categoryKey) || !group.IsVariantGroup)
            {
                // 展开模式，或本来就只有一条：单张音频保持原来的右键四项、移动、详情全目录翻页。
                card.Click += async (_, _) =>
                {
                    if (await TryCompleteMoveBackgroundImageAsync(path))
                    {
                        return;
                    }

                    PlaySelectionSound();
                    await ShowBgmDetailPageAsync(path, kind);
                };
                card.PointerMoved += Card_PointerMoved;
                card.ContextRequested += Card_ContextRequested;
                card.RightTapped += Card_RightTapped;
                var menuItems = new List<MenuFlyoutItem>
                {
                    GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAudioAsync(kind, path)),
                    GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveBackgroundImage(path, card)),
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

                card.ContextFlyout = GridViewItemFactory.CreateMenu(menuItems.ToArray());
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, System.IO.Path.GetFileNameWithoutExtension(path));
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
        browser.SetCards(cards);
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
    /// 打开素材库时铺的是**分类文件夹卡**（零境那种：图标 + 名字 + 数量），路径栏显示素材库根目录。
    /// 详情页现在只有这一个浏览器，所以这层就是"第一层"（外层选库那页是最外面那层）。
    /// </summary>
    private void FillAssetBrowserWithCategories(AssetLibraryInfo assetLibrary)
    {
        // 回到分类层 = 离开素材网格：未落地的移动取消，搜索/标签筛选也收起。
        CancelMoveBackgroundImage();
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
        EnsureAssetBrowserHandlers();
    }

    /// <summary>当前分类是否支持"导入素材"（路径栏按钮 + 拖入）。</summary>
    private static bool IsAssetCategoryImportSupported(string? key)
    {
        return key is "backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos";
    }

    /// <summary>路径栏「导入」只在支持导入的分类里出现；分类层一律藏掉。</summary>
    private void UpdateAssetLibraryImportAvailability()
    {
        // 立绘不按整个分类导入：只有进到某一层（服装/表情/装饰）才露导入。
        // 任何详情/查看器盖着时都不露导入，避免路径已经指到文件还在导入。
        var detailOpen =
            BackgroundImageViewerPage.Visibility == Visibility.Visible ||
            BgmDetailPage.Visibility == Visibility.Visible ||
            VideoDetailPage.Visibility == Visibility.Visible ||
            FunctionDetailPage.Visibility == Visibility.Visible ||
            CharacterDetailPage.Visibility == Visibility.Visible ||
            PortraitNormalizePage.Visibility == Visibility.Visible;
        var layerBrowseKind = _viewingCharacterLayer is null
            ? GetCurrentCharacterLayerBrowseKind()
            : null;
        var visible = !detailOpen &&
            (layerBrowseKind is not null ||
                (!_isAssetCategoryLayerOpen &&
                    IsAssetCategoryImportSupported(_currentAssetCategoryKey)));

        // 源文件分区：只要不在只读的「规整前原件」里就露出来（设计 §9.7 反向约束）。
        // 已拆到独立窗口时主窗口只剩提示，不能再露出一个会落到隐藏旧网格上的入口。
        if (_browsingSourceFiles)
        {
            visible =
                EmbeddedSourceBrowser is { Visibility: Visibility.Visible } &&
                CanAcceptSourceImport();
        }

        AssetLibraryPathBar?.SetImportVisible(visible);

        // 「图集」只在服装 / 表情 / 装饰的图层浏览层出现：这三类都是
        // "同一组差分要合并成一张贴图 + 坐标"的场景；单张素材不打包，
        // 具体由 CharacterLayerAtlasService 按合集过滤。
        var atlasVisible = !detailOpen &&
            layerBrowseKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;
        AssetLibraryPathBar?.SetAtlasVisible(atlasVisible);

        // 「查重」只在源文件分区出现（设计 §9.6）：它比的是源文件区 ↔ 素材区。
        AssetLibraryPathBar?.SetFindDuplicateVisible(_browsingSourceFiles);
        // 「在新窗口打开」同理，只给源文件区（用户 2026-12-01：双屏对照用）。
        AssetLibraryPathBar?.SetNewWindowVisible(_browsingSourceFiles);
    }

    private void AssetLibraryPathBar_NewWindowRequested(object? sender, EventArgs e)
    {
        OpenSourceBrowserWindow();
    }

    private void AssetLibraryPathBar_FindDuplicateRequested(object? sender, EventArgs e)
    {
        _ = RunSourceDuplicateScanAsync();
    }

    private async void AssetLibraryPathBar_AtlasRequested(object? sender, EventArgs e)
    {
        await PackCurrentLayerCollectionsAtlasAsync();
    }

    private async void AssetLibraryPathBar_ImportRequested(object? sender, EventArgs e)
    {
        // 源文件分区：选文件（不限格式）落到当前目录，和拖入共用同一个落点。
        // 内嵌视图在显示时，落点和进度都在它里面 —— 从它那儿走，
        // 免得"按钮走旧路径（主窗口进度条）、拖入走新路径（视图进度条）"出现两种观感。
        if (_browsingSourceFiles)
        {
            if (EmbeddedSourceBrowser is { Visibility: Visibility.Visible } view)
            {
                await view.PickAndImportAsync();
                return;
            }

            await PickAndImportSourceFilesAsync();
            return;
        }

        await ImportFilesIntoCurrentAssetCategoryAsync(filePaths: null);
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
        // 从查看器/详情返回时卡片区可能被藏起来了。这里不恢复的话，「返回上一页」会只剩
        // 一条路径栏、下面一片空白（2026-11-24 用户反馈）。每个分类进入时都走这里，最稳。
        //
        // ⚠️ 不在这里收详情页：BGM 详情 Collapsed 会同步释放 MediaPlayer，偶尔卡住几百毫秒到几秒。
        // 先让新分类的卡片铺好，再 CollapseAssetDetailLayers 收上层，期间用户看到的是旧详情而不是空白。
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

    /// <summary>退回分类层（路径栏的「上一层」与左侧返回箭头都走这里；已在分类层时等于重铺一次）。</summary>
    /// <summary>
    /// 整层切换的入场动画：内容从右（前进）或从左（后退）滑入 + 淡入。
    ///
    /// 为什么不是 PlayPageEntrance：素材库内部的"分类 → 素材"根本不切页面，
    /// 只是重铺卡片；只用页面级动画的话，中间这层永远是"啪"地换掉（用户 2026-11-06）。
    /// 参数与页面入场对齐：28px、220ms、EaseOut。
    /// </summary>
    private void PlayLayerSlide(FrameworkElement? element, bool forward)
    {
        if (element is null || element.Visibility != Visibility.Visible)
        {
            return;
        }

        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;

        var easing = compositor.CreateCubicBezierEasingFunction(
            new System.Numerics.Vector2(0.1f, 0.9f),
            new System.Numerics.Vector2(0.2f, 1f));

        visual.Offset = new System.Numerics.Vector3(forward ? 28f : -28f, 0f, 0f);
        visual.Opacity = 0.82f;

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, easing);
        slide.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Offset", slide);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 1f, easing);
        fade.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
    }

    // ---------------- 层级返回栈 ----------------
    //
    // 用户 2026-11-06："逻辑应该是一个箭头式的啊，回到上一个页面不就行了？"
    // 之前用三个布尔（_isAssetCategoryLayerOpen / _currentAssetCategoryKey /
    // _browsingCharacterLayer）推断"现在在哪一层"，漏一个就错位。
    //
    // 现在：**进入哪一层就把那一层压栈**，返回 = 弹栈，然后重新执行"进入上一层"的同一个方法。
    // 之所以不重写一套渲染，是因为进入方法本来就负责"填数据 + 设路径 + 摆可见性" ——
    // 复用它，就不会出现"两个地方各说各话"的错位。

    private enum AssetLibraryLayerKind
    {
        Categories,
        CategoryItems,
        CharacterDetail,
        LayerBrowse,

        /// <summary>BGM 详情：和角色详情同级的"层"，盖在卡片区上。</summary>
        AudioDetail,

        /// <summary>背景图/道具图片查看：和角色详情同级的"层"，不再切整页（2026-11-24）。</summary>
        BackgroundDetail,

        /// <summary>立绘单层查看：和背景查看共用同一个查看器，但返回目标不同。</summary>
        CharacterLayerDetail,

        /// <summary>立绘合成预览：从角色详情进入，关闭回角色详情。</summary>
        CharacterCompositeDetail,

        /// <summary>立绘规整整页：不是弹窗，关闭回来源查看器。</summary>
        PortraitNormalize,

        /// <summary>视频详情：库内播放层（2026-11-24）。</summary>
        VideoDetail,

        /// <summary>函数详情：左行编辑、右信息（2026-11-24）。</summary>
        FunctionDetail
    }

    private sealed record AssetLibraryLayerEntry(
        AssetLibraryLayerKind Kind,
        string? CategoryKey = null,
        CharacterInfo? Character = null,
        CharacterLayerKind? LayerKind = null,
        string? AudioPath = null,
        AudioAssetKind? AudioKind = null,
        string? ImagePath = null,
        string? VideoPath = null,
        string? FunctionId = null,
        bool IsNewFunction = false);

    private readonly List<AssetLibraryLayerEntry> _assetLayerStack = [];

    // ---------------- 层栈持久化（写进 last-view.json） ----------------
    //
    // 【为什么要把整条栈存下来】以前只存 AssetCategoryKey，于是"素材 → 立绘 → 某个角色
    // → 某一层"这种位置，从别的分区回来只能落回角色列表（用户 2026-12-03：
    // 「立绘的页面记录也没有」—— 截图正停在角色卡列表）。
    // 栈本身就是"我怎么走到这儿的"，把它原样存下来最省事，也不用再为每种层各加字段。

    /// <summary>运行时层栈 → 可存描述。路径全部折成**相对项目根**（换机器也对得上）。</summary>
    private List<AssetLayerState> CaptureAssetLayers()
    {
        var states = new List<AssetLayerState>(_assetLayerStack.Count);
        foreach (var entry in _assetLayerStack)
        {
            states.Add(new AssetLayerState(
                Kind: entry.Kind.ToString(),
                CategoryKey: entry.CategoryKey,
                CharacterCode: entry.Character?.Code,
                LayerKind: entry.LayerKind is { } layerKind ? (int)layerKind : null,
                RelativePath: ToProjectRelative(entry.ImagePath ?? entry.VideoPath ?? entry.AudioPath),
                FunctionId: entry.FunctionId,
                AudioKind: entry.AudioKind is { } audioKind ? (int)audioKind : null,
                IsNewFunction: entry.IsNewFunction));
        }

        return states;
    }

    /// <summary>
    /// 可存描述 → 运行时层栈。**解析不出来的层连同它后面的全部丢弃** ——
    /// 栈必须是连通的，中间断一层就没法回放了（比如角色被删，后面的图层浏览也没有意义）。
    /// </summary>
    private List<AssetLibraryLayerEntry> ResolveAssetLayers(IReadOnlyList<AssetLayerState>? states)
    {
        var entries = new List<AssetLibraryLayerEntry>();
        if (states is null || _currentAssetLibrary is null)
        {
            return entries;
        }

        foreach (var state in states)
        {
            if (!Enum.TryParse<AssetLibraryLayerKind>(state.Kind, ignoreCase: true, out var kind))
            {
                break;
            }

            var entry = BuildLayerEntry(kind, state);
            if (entry is null)
            {
                break;
            }

            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>把一条存下来的描述还原成运行时 entry；还原不出来返回 null。</summary>
    private AssetLibraryLayerEntry? BuildLayerEntry(AssetLibraryLayerKind kind, AssetLayerState state)
    {
        switch (kind)
        {
            case AssetLibraryLayerKind.Categories:
                return new AssetLibraryLayerEntry(kind);

            case AssetLibraryLayerKind.CategoryItems:
                // 分类可能被改名/删掉：白名单不认就把栈截在这里（回到上一层的分类卡页），
                // 免得回放出一个已经不存在的分类。
                return state.CategoryKey is { } key && IsKnownAssetCategoryKey(key)
                    ? new AssetLibraryLayerEntry(kind, CategoryKey: key)
                    : null;

            case AssetLibraryLayerKind.CharacterDetail:
            {
                // 角色按**代号**找，不按路径：项目挪过了，代号仍然对得上。
                if (state.CharacterCode is not { } code || FindCharacterByCode(code) is not { } character)
                {
                    return null;
                }

                return new AssetLibraryLayerEntry(kind, Character: character);
            }

            case AssetLibraryLayerKind.LayerBrowse when state.LayerKind is { } layerBrowseValue:
            {
                if (state.CharacterCode is not { } code || FindCharacterByCode(code) is not { } character)
                {
                    return null;
                }

                return new AssetLibraryLayerEntry(
                    kind,
                    Character: character,
                    LayerKind: (CharacterLayerKind)layerBrowseValue);
            }

            default:
                // 详情类层（图片 / 音频 / 视频 / 函数 / 规整）靠路径或 id 还原；
                // 文件被删就返回 null，栈在那里截断。
                var absolutePath = FromProjectRelative(state.RelativePath);
                switch (kind)
                {
                    case AssetLibraryLayerKind.BackgroundDetail:
                        return absolutePath is not null && File.Exists(absolutePath)
                            ? new AssetLibraryLayerEntry(kind, ImagePath: absolutePath)
                            : null;

                    case AssetLibraryLayerKind.CharacterLayerDetail:
                    case AssetLibraryLayerKind.PortraitNormalize:
                    {
                        if (absolutePath is null || !File.Exists(absolutePath) ||
                            state.CharacterCode is not { } code || state.LayerKind is not { } layerValue ||
                            FindCharacterByCode(code) is not { } character)
                        {
                            return null;
                        }

                        return new AssetLibraryLayerEntry(
                            kind,
                            Character: character,
                            LayerKind: (CharacterLayerKind)layerValue,
                            ImagePath: absolutePath);
                    }

                    case AssetLibraryLayerKind.CharacterCompositeDetail:
                        return state.CharacterCode is { } compositeCode &&
                               FindCharacterByCode(compositeCode) is { } compositeCharacter
                            ? new AssetLibraryLayerEntry(kind, Character: compositeCharacter)
                            : null;

                    case AssetLibraryLayerKind.AudioDetail:
                        return absolutePath is not null && File.Exists(absolutePath)
                            ? new AssetLibraryLayerEntry(
                                kind,
                                AudioPath: absolutePath,
                                AudioKind: state.AudioKind is { } audioValue
                                    ? (AudioAssetKind)audioValue
                                    : AudioAssetKind.Music)
                            : null;

                    case AssetLibraryLayerKind.VideoDetail:
                        return absolutePath is not null && File.Exists(absolutePath)
                            ? new AssetLibraryLayerEntry(kind, VideoPath: absolutePath)
                            : null;

                    case AssetLibraryLayerKind.FunctionDetail:
                        return state.FunctionId is { } functionId
                            ? new AssetLibraryLayerEntry(
                                kind,
                                FunctionId: functionId,
                                IsNewFunction: state.IsNewFunction)
                            : null;

                    default:
                        return null;
                }
        }
    }

    /// <summary>绝对路径 → 相对项目根（`/` 分隔）。已经在项目外或为空时返回 null。</summary>
    private string? ToProjectRelative(string? absolutePath)
    {
        if (_currentProject is null || string.IsNullOrWhiteSpace(absolutePath))
        {
            return null;
        }

        try
        {
            var relative = Path.GetRelativePath(_currentProject.Path, absolutePath);
            // ".." 开头 = 跑到项目外面去了，那种路径不该进项目自己的记忆。
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            {
                return null;
            }

            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>相对项目根 → 绝对路径；空值返回 null。</summary>
    private string? FromProjectRelative(string? relativePath)
    {
        if (_currentProject is null || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var combined = Path.Combine(
            _currentProject.Path,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        // GetFullPath 顺手把 ".." 折平，防止存进去的路径把记录指到项目外面。
        return Path.GetFullPath(combined);
    }

    /// <summary>按英文代号找角色（层栈恢复用）。</summary>
    private CharacterInfo? FindCharacterByCode(string code)
    {
        if (_currentAssetLibrary is null)
        {
            return null;
        }

        return _characterWorkspaceService
            .GetCharactersByName(_currentAssetLibrary)
            .FirstOrDefault(character => string.Equals(character.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 恢复素材分区上次停的位置：把层栈整条回放，一层都不重走，直接回到栈顶。
    ///
    /// <para>
    /// 【唯一真相就是这条栈】分类信息跟着 <c>CategoryItems</c> 那一层走，不再另存分类 key。
    /// 栈首不是 Categories 时视为记录不可用（停在分类卡首页），不去猜别的字段。
    /// </para>
    /// </summary>
    private async Task RestoreAssetLocationAsync()
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var state = ReadProjectViewState();
        var entries = ResolveAssetLayers(state.AssetLayers);

        // 栈必须从分类层开始 —— 中途解析断掉时 entries 会比存的短，这没关系；
        // 但第一层不是 Categories 说明这条记录压根不能用。
        if (entries.Count > 0 && entries[0].Kind == AssetLibraryLayerKind.Categories)
        {
            var target = entries[^1];
            _assetLayerStack.Clear();
            _assetLayerStack.AddRange(entries);
            _currentAssetCategoryKey = target.CategoryKey
                ?? entries.LastOrDefault(item => item.CategoryKey is not null)?.CategoryKey;
            _isAssetCategoryLayerOpen = target.Kind == AssetLibraryLayerKind.Categories;

            // 回放期间别再往记忆里写（正在读它，会互相踩）。
            _suppressAssetLayerPush = true;
            try
            {
                await ReplayAssetLayerAsync(target);
            }
            finally
            {
                _suppressAssetLayerPush = false;
            }

            AppendLog(LogKind.User, $"已恢复素材分区位置：{_assetLayerStack[^1].Kind}（{_assetLayerStack.Count} 层）");
        }
    }

    /// <summary>
    /// 每次真正换页/回放一层都 +1，异步详情在 await 回来时对不上就自己退出，
    /// 否则慢的 AudioDetail 恢复会把刚恢复好的分类网格重新盖住（空白界面）。
    /// </summary>
    private int _assetLibraryNavigationVersion;

    // 切到别的模块（项目/设置/同步）再切回素材库时，恢复上次的库 + 层 + 卡片滚动位置。
    // 和返回栈共用同一份 AssetLibraryLayerEntry，不另造导航状态。
    private AssetLibraryInfo? _rememberedAssetLibrary;
    private List<AssetLibraryLayerEntry> _rememberedAssetLayerStack = [];
    private string? _rememberedAssetCategoryKey;
    private double _rememberedAssetScrollOffset;

    private void RememberAssetLibrarySession()
    {
        if (_currentAssetLibrary is null ||
            AssetLibraryDetailPage.Visibility != Visibility.Visible ||
            _assetLayerStack.Count == 0)
        {
            return;
        }

        _rememberedAssetLibrary = _currentAssetLibrary;
        _rememberedAssetLayerStack = _assetLayerStack.ToList();
        _rememberedAssetCategoryKey = _currentAssetCategoryKey;
        _rememberedAssetScrollOffset = AssetBrowserHost?.VerticalScrollOffset ?? 0;
    }

    private void ClearRememberedAssetLibrarySession()
    {
        _rememberedAssetLibrary = null;
        _rememberedAssetLayerStack = [];
        _rememberedAssetCategoryKey = null;
        _rememberedAssetScrollOffset = 0;
    }

    /// <summary>
    /// 切回素材库模块时，恢复上次的库、返回栈和滚动位置。
    /// 只回放栈顶一层，不重新走一遍分类首页。
    /// </summary>
    private async Task<bool> RestoreRememberedAssetLibraryAsync()
    {
        // 项目自包含：没有"某个独立素材库的会话"可恢复，但**分类位置要记住**。
        // 之前这里直接 return false，等于把素材页的位置记忆整个关掉了（2026-11-30 修）。
        // 现在走项目级的 last-view.json，由 ShowAssetLibraryPage 负责恢复分类。
        if (_currentProject is not null &&
            Directory.Exists(WorkspacePathUtility.GetProjectAssetsFolderPath(_currentProject)))
        {
            ClearRememberedAssetLibrarySession();
            return false;
        }

        if (_rememberedAssetLibrary is null || _rememberedAssetLayerStack.Count == 0)
        {
            return false;
        }

        var rememberedLibrary = _rememberedAssetLibrary;
        var library = _projectWorkspaceService.GetAssetLibraries(_projectRootPath)
            .FirstOrDefault(item => PathsEqual(item.Path, rememberedLibrary.Path));
        if (library is null && Directory.Exists(rememberedLibrary.Path))
        {
            library = rememberedLibrary;
        }

        if (library is null)
        {
            ClearRememberedAssetLibrarySession();
            return false;
        }

        var stack = _rememberedAssetLayerStack.ToList();
        var categoryKey = _rememberedAssetCategoryKey;
        var scrollOffset = _rememberedAssetScrollOffset;
        ClearRememberedAssetLibrarySession();

        try
        {
            // 复用正常打开路径做目录/默认素材/页面可见性，但不铺分类首页、不跑规范化。
            ShowAssetLibraryDetailPage(library, restoreSession: true);
            _assetLayerStack.Clear();
            _assetLayerStack.AddRange(stack);
            _currentAssetCategoryKey = categoryKey;

            _suppressAssetLayerPush = true;
            try
            {
                await ReplayAssetLayerAsync(_assetLayerStack[^1]);
            }
            finally
            {
                _suppressAssetLayerPush = false;
            }

            _isAssetCategoryLayerOpen = _assetLayerStack[^1].Kind == AssetLibraryLayerKind.Categories;
            if (_assetLayerStack[^1].Kind == AssetLibraryLayerKind.CategoryItems && scrollOffset > 0)
            {
                AssetBrowserHost?.RestoreScrollOffset(scrollOffset);
            }

            AppendLog(LogKind.User, $"已恢复素材库上次位置：{library.Name}（{_assetLayerStack[^1].Kind}）");
            return true;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("恢复素材库上次位置失败，退回库列表。", error);
            ClearRememberedAssetLibrarySession();
            ShowAssetLibraryPage();
            return false;
        }
    }

    /// <summary>回放上一层时置 true：此时不再压栈、也不再播"前进"动画。</summary>
    private bool _suppressAssetLayerPush;

    private bool CanPopAssetLayer => _assetLayerStack.Count > 1;

    /// <summary>当前栈顶层；空栈返回 null。图层浏览层的导入/移动判断都靠它。</summary>
    private AssetLibraryLayerEntry? _currentAssetLayerStackTop =>
        _assetLayerStack.Count == 0 ? null : _assetLayerStack[^1];

    /// <summary>
    /// 栈顶是不是"盖在卡片区上面的详情 / 查看器层"。
    /// 栈底固定是 <c>Categories</c>，分类层是 <c>CategoryItems</c>；其余种类都盖在卡片区上。
    ///
    /// 用途：决定"一次刷新能不能把卡片区露出来"。详情页里编辑完触发的刷新
    /// 如果顺手把底层卡片区翻出来，就会和详情页叠在一起（2026-11-25 用户报的重叠 BUG）。
    /// </summary>
    private bool IsAssetDetailLayerOnTop =>
        _assetLayerStack.Count > 0 &&
        _assetLayerStack[^1].Kind is not (AssetLibraryLayerKind.Categories or AssetLibraryLayerKind.CategoryItems);

    private void PushAssetLayerEntry(AssetLibraryLayerEntry entry, bool replaceSameKind = false)
    {
        if (_suppressAssetLayerPush)
        {
            return;
        }

        // 同一个查看器里前后翻图不该把栈越压越深：栈顶已经是同类层时**替换**它（2026-11-24）。
        if (replaceSameKind && _assetLayerStack.Count > 0 && _assetLayerStack[^1].Kind == entry.Kind)
        {
            _assetLayerStack[^1] = entry;
            UpdateAssetLibraryPathBarNavigation();
            RememberAssetLayerStack();
            return;
        }

        // 同一层连着压两次没有意义（比如重复点同一张卡）。
        if (_assetLayerStack.Count > 0 && _assetLayerStack[^1] == entry)
        {
            return;
        }

        _assetLayerStack.Add(entry);
        UpdateAssetLibraryPathBarNavigation();
        UpdateAssetLibraryFilterAvailability();
        RememberAssetLayerStack();
    }

    /// <summary>
    /// 把当前层栈写进项目记忆（<c>last-view.json</c>）。
    ///
    /// 【为什么在 Push 里立刻写，不等切分区时写】切分区前不一定走得到某个统一出口
    ///（左栏、返回、直接关窗…），漏一处就少记一层。Push 是所有"往前走一层"的唯一入口，
    /// 在这儿写最不容易漏；内容没变时 <see cref="ProjectViewStateService"/> 不会真写盘，
    /// 所以代价只是一次内存比较。
    /// </summary>
    private void RememberAssetLayerStack()
    {
        if (_currentProject is null || _suppressAssetLayerPush)
        {
            return;
        }

        var layers = CaptureAssetLayers();
        UpdateProjectViewState(state => state.AssetLayers = layers);
    }

    /// <summary>
    /// 把运行时层栈重置回分类层（根）。**只动内存，不写记忆。**
    ///
    /// 【为什么不写】这条栈不止素材分区在用 —— 章节卡页、源文件分区切过来时也会把它清掉，
    /// 它们只是**借用**这块运行时状态，跟"素材分区上次停在哪"没有关系。
    /// 以前这里顺手写了 `last-view.json`，于是"点进背景图 → 去看了眼剧情 → 回来"，
    /// 素材位置就被抹成根层了（用户 2026-12-05 报的正是这个）。
    ///
    /// 【那记忆由谁写】只由素材分区**自己的导航动作**写：
    /// <see cref="PushAssetLayerEntry"/>（往前走一层）、
    /// <see cref="GoBackOneAssetLayerAsync"/>（退一层）、
    /// <see cref="ReturnToAssetCategoryLayer"/>（显式回根）。
    /// 这样"运行时重置"和"记忆"彻底分开，别的分区再怎么清栈也影响不到记忆。
    /// </summary>
    private void ResetAssetLayerStack()
    {
        _assetLayerStack.Clear();
        _assetLayerStack.Add(new AssetLibraryLayerEntry(AssetLibraryLayerKind.Categories));
    }

    /// <summary>弹一层并回放上一层。</summary>
    private async Task GoBackOneAssetLayerAsync()
    {
        if (!CanPopAssetLayer)
        {
            return;
        }

        _assetLayerStack.RemoveAt(_assetLayerStack.Count - 1);
        UpdateAssetLibraryPathBarNavigation();
        // 退回上一层也是换位置：记忆要跟着退，不然下次回来又跳进刚才那层。
        RememberAssetLayerStack();
        await ReplayAssetLayerAsync(_assetLayerStack[^1]);

        // 退到分类卡首页时把运行时的分类 key 清掉。
        // 记忆不用额外清 —— 上面 RememberAssetLayerStack 已经把栈写成根层了。
        if (_assetLayerStack[^1].Kind == AssetLibraryLayerKind.Categories)
        {
            _currentAssetCategoryKey = null;
        }

        UpdateAssetLibraryFilterAvailability();
    }

    /// <summary>按栈顶那一项重新执行"进入它"的逻辑，并播反向滑入。</summary>
    private async Task ReplayAssetLayerAsync(AssetLibraryLayerEntry entry)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var replayWatch = Stopwatch.StartNew();
        var navigationVersion = ++_assetLibraryNavigationVersion;
        _suppressAssetLayerPush = true;
        try
        {
            // 先把"上一层可能盖着的东西"收掉，再由目标层自己决定显示什么。
            // 2026-11-09 用户报的退出 BUG 就在这里：从角色详情退回分类/立绘列表时，
            // 目标层只把卡片打开，**没有人把详情面板收起来**，于是它继续盖在最上面。
            //
            // 目标是分类层时例外：等新卡片铺完再收详情（CollapseAssetDetailLayers）。
            // BGM 详情 Collapsed 会同步释放 MediaPlayer，偶尔卡住几秒；先收会留下空白。
            var targetIsCategory =
                entry.Kind is AssetLibraryLayerKind.Categories or AssetLibraryLayerKind.CategoryItems;
            if (!targetIsCategory)
            {
                if (entry.Kind != AssetLibraryLayerKind.CharacterDetail)
                {
                    CharacterDetailPage.Visibility = Visibility.Collapsed;
                }

                if (entry.Kind != AssetLibraryLayerKind.AudioDetail)
                {
                    BgmDetailPage.Visibility = Visibility.Collapsed;
                }

                // 图片查看也是"层"：回到别的层时必须把它收起来，否则它会一直盖在最上面。
                // 立绘单层/合成和背景共用这个查看器，回放自己时要保留状态。
                if (entry.Kind is not (
                    AssetLibraryLayerKind.BackgroundDetail or
                    AssetLibraryLayerKind.CharacterLayerDetail or
                    AssetLibraryLayerKind.CharacterCompositeDetail))
                {
                    BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
                    _viewingBackgroundImagePath = null;
                    _viewingCharacterLayer = null;
                    _isViewingCharacterComposite = false;
                }

                if (entry.Kind != AssetLibraryLayerKind.VideoDetail)
                {
                    VideoDetailPage.Visibility = Visibility.Collapsed;
                    StopVideoPlayback();
                }

                if (entry.Kind != AssetLibraryLayerKind.FunctionDetail)
                {
                    FunctionDetailPage.Visibility = Visibility.Collapsed;
                }
            }

            if (navigationVersion != _assetLibraryNavigationVersion)
            {
                return;
            }

            switch (entry.Kind)
            {
                case AssetLibraryLayerKind.Categories:
                    FillAssetBrowserWithCategories(_currentAssetLibrary);
                    break;

                case AssetLibraryLayerKind.CategoryItems when entry.CategoryKey is { } key:
                    await OpenAssetCategoryAsync(key);
                    break;

                case AssetLibraryLayerKind.CharacterDetail when entry.Character is { } character:
                    ShowCharacterDetailPage(character);
                    break;

                case AssetLibraryLayerKind.AudioDetail when entry.AudioPath is { } audioPath:
                    await ShowBgmDetailPageAsync(audioPath, entry.AudioKind ?? AudioAssetKind.Music);
                    break;

                case AssetLibraryLayerKind.LayerBrowse when entry.LayerKind is { } layer:
                    OpenCharacterLayerBrowse(layer);
                    break;

                case AssetLibraryLayerKind.BackgroundDetail when entry.ImagePath is { } imagePath:
                    ShowBackgroundImageViewerPage(imagePath);
                    break;

                case AssetLibraryLayerKind.CharacterLayerDetail
                    when entry.Character is { } layerCharacter &&
                        entry.LayerKind is { } layerKind &&
                        entry.ImagePath is { } layerPath:
                    _currentCharacter = layerCharacter;
                    ShowCharacterLayerViewerPage(layerPath, layerKind);
                    break;

                case AssetLibraryLayerKind.CharacterCompositeDetail when entry.Character is { } compositeCharacter:
                    _currentCharacter = compositeCharacter;
                    await ShowCharacterCompositeViewerPageAsync();
                    break;

                case AssetLibraryLayerKind.PortraitNormalize
                    when entry.Character is { } normalizeCharacter &&
                        entry.LayerKind is { } normalizeKind &&
                        entry.ImagePath is { } normalizePath:
                    _currentCharacter = normalizeCharacter;
                    await ShowPortraitNormalizePageAsync(normalizePath, normalizeKind);
                    break;

                case AssetLibraryLayerKind.VideoDetail when entry.VideoPath is { } videoPath:
                    await ShowVideoDetailPageAsync(videoPath);
                    break;

                case AssetLibraryLayerKind.FunctionDetail:
                    await ShowFunctionDetailPageAsync(entry.FunctionId, entry.IsNewFunction);
                    break;
            }
        }
        finally
        {
            _suppressAssetLayerPush = false;
        }

        if (navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        UpdateAssetLibraryPathBarNavigation();
        // 回来是"向左滑入"，方向和前进相反。
        PlayLayerSlide(
            entry.Kind switch
            {
                AssetLibraryLayerKind.CharacterDetail => CharacterDetailPage,
                AssetLibraryLayerKind.AudioDetail => BgmDetailPage,
                AssetLibraryLayerKind.BackgroundDetail => (FrameworkElement)BackgroundImageViewerPage,
                AssetLibraryLayerKind.CharacterLayerDetail => (FrameworkElement)BackgroundImageViewerPage,
                AssetLibraryLayerKind.CharacterCompositeDetail => (FrameworkElement)BackgroundImageViewerPage,
                AssetLibraryLayerKind.PortraitNormalize => PortraitNormalizePage,
                AssetLibraryLayerKind.VideoDetail => (FrameworkElement)VideoDetailPage,
                AssetLibraryLayerKind.FunctionDetail => (FrameworkElement)FunctionDetailPage,
                _ => (FrameworkElement)AssetBrowserHost,
            },
            forward: false);
        UpdateAssetLibraryFilterAvailability();
        AppendLog(LogKind.Info, $"[性能] 回放层 {entry.Kind}：{replayWatch.ElapsedMilliseconds} ms");
    }

    private void ReturnToAssetCategoryLayer()
    {
        if (_currentAssetLibrary is not null)
        {
            // 回到分类卡首页 = 记住「我在根层」。
            // 之前这里靠清 AssetCategoryKey 来表达"在根"，那个字段删掉之后，
            // 表达方式就只有一种：把层栈写成根层（下面显式 Remember）。
            _currentAssetCategoryKey = null;
            FillAssetBrowserWithCategories(_currentAssetLibrary);
            // 这是素材分区**自己的**导航动作（用户点了"回到分类层"），
            // 所以记忆要跟着写回根层。ResetAssetLayerStack 只清内存，写由这里显式做。
            RememberAssetLayerStack();
            PlayLayerSlide(AssetBrowserHost, forward: false);
        }
    }

    /// <summary>事件只挂一次：先 -= 再 += 是幂等的（这个入口会被反复走到）。</summary>
    private void EnsureAssetBrowserHandlers()    {
        if (AssetBrowserHost is null)
        {
            return;
        }

        // 路径栏已经提升到页面级（AssetLibraryPathBar），事件也挂它。
        AssetLibraryPathBar.RootRequested -= AssetBrowser_RootRequested;
        AssetLibraryPathBar.RootRequested += AssetBrowser_RootRequested;
        AssetLibraryPathBar.BackRequested -= AssetBrowser_BackRequested;
        AssetLibraryPathBar.BackRequested += AssetBrowser_BackRequested;
        AssetLibraryPathBar.OpenFolderRequested -= AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.OpenFolderRequested += AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.ImportRequested -= AssetLibraryPathBar_ImportRequested;
        AssetLibraryPathBar.ImportRequested += AssetLibraryPathBar_ImportRequested;
        AssetLibraryPathBar.AtlasRequested -= AssetLibraryPathBar_AtlasRequested;
        AssetLibraryPathBar.AtlasRequested += AssetLibraryPathBar_AtlasRequested;
        AssetLibraryPathBar.FindDuplicateRequested -= AssetLibraryPathBar_FindDuplicateRequested;
        AssetLibraryPathBar.FindDuplicateRequested += AssetLibraryPathBar_FindDuplicateRequested;
        AssetLibraryPathBar.NewWindowRequested -= AssetLibraryPathBar_NewWindowRequested;
        AssetLibraryPathBar.NewWindowRequested += AssetLibraryPathBar_NewWindowRequested;

        // 拖入导入：接在卡片网格上（GridView 的 DragOver/Drop 会从子项冒泡上来）。
        var cardsHost = AssetBrowserHost.CardsHost;
        cardsHost.AllowDrop = true;
        cardsHost.DragOver -= AssetBrowserCardsHost_DragOver;
        cardsHost.DragOver += AssetBrowserCardsHost_DragOver;
        cardsHost.Drop -= AssetBrowserCardsHost_Drop;
        cardsHost.Drop += AssetBrowserCardsHost_Drop;
        cardsHost.RightTapped -= AssetBrowserCardsHost_RightTapped;
        cardsHost.RightTapped += AssetBrowserCardsHost_RightTapped;
    }

    /// <summary>路径栏当前指向的目录或文件（"在资源管理器打开/定位"用它）。</summary>
    private string _currentAssetLibraryPath = string.Empty;

    private void SetAssetLibraryPath(string path)
    {
        AssetLibraryPathBar?.SetPath(path);
        AssetLibraryPathBar?.SetOpenFolderToolTip(
            File.Exists(path)
                ? "在资源管理器中定位文件"
                : "在资源管理器中打开文件夹");
        _currentAssetLibraryPath = path;
        UpdateAssetLibraryPathBarNavigation();
    }

    private void SetAssetLibraryBackEnabled(bool enabled)
    {
        AssetLibraryPathBar?.SetBackEnabled(enabled);
    }

    /// <summary>
    /// 路径栏 ← / ↑ 的可用状态：当前位置有没有「上一级」可回。
    ///
    /// 【唯一口径】根层两个按钮都置灰，并且**不承担"离开分区"**的职责：
    ///   · 素材库：分类卡首页是根；进入分类 / 任何详情层后两个按钮可点（← 回分类卡首页，↑ 退一层）。
    ///   · 章节卡页：它自己就是剧情 / 语音 / 本地化的根，两个都置灰。
    ///   · 源文件分区：根目录两个都置灰，其余交给内嵌的 SourceBrowserView。
    ///     （已经拆到独立窗口时主窗口没有可导航内容，同样置灰。）
    /// 离开分区走左栏导航 —— 以前根层 ← 还能按，按了会直接跳到分区一（项目概览）。
    /// </summary>
    private void UpdateAssetLibraryPathBarNavigation()
    {
        if (AssetLibraryPathBar is null)
        {
            return;
        }

        if (_browsingSourceFiles)
        {
            var embeddedVisible = EmbeddedSourceBrowser is { Visibility: Visibility.Visible };
            AssetLibraryPathBar.SetRootEnabled(embeddedVisible && EmbeddedSourceBrowser.CanGoRoot);
            AssetLibraryPathBar.SetBackEnabled(embeddedVisible && EmbeddedSourceBrowser.CanGoUp);
            return;
        }

        var hasParentLayer =
            _chapterBrowserMode is null &&
            _assetLayerStack.Count > 0 &&
            _assetLayerStack[^1].Kind != AssetLibraryLayerKind.Categories;
        AssetLibraryPathBar.SetRootEnabled(hasParentLayer);
        AssetLibraryPathBar.SetBackEnabled(hasParentLayer);
    }

    /// <summary>
    /// 路径栏 ←：回到**本分区的根**（用户 2026-12-01 的口径）。
    ///
    /// 根层按钮已经置灰（见 <see cref="UpdateAssetLibraryPathBarNavigation"/>）；
    /// 这里仍然按当前层级判断，避免别处误触发事件时把用户带离分区。
    /// 素材库在分类层之上就一层一层退回去：查看器要关、播放要停、详情页要收，
    /// 这些都在各层自己的回放里，跳着退会留下"卡片藏起来了但详情还挂着"的半截状态。
    /// </summary>
    private async void AssetBrowser_RootRequested(object? sender, EventArgs e)
    {
        // 源文件区已经交给 SourceBrowserView：层级状态在它里面。
        if (_browsingSourceFiles)
        {
            if (EmbeddedSourceBrowser is { Visibility: Visibility.Visible } &&
                EmbeddedSourceBrowser.CanGoRoot)
            {
                EmbeddedSourceBrowser.GoRootExternal();
            }

            return;
        }

        // 章节卡页是剧情 / 语音 / 本地化的根层：根上不承担离开分区的职责。
        if (_chapterBrowserMode is not null)
        {
            return;
        }

        // 素材库：在分类层之上就一层一层退回分类层；已经在分类卡首页就什么都不做。
        while (CanPopAssetLayer)
        {
            await GoBackOneAssetLayerAsync();
        }
    }

    /// <summary>
    /// 路径栏「在资源管理器里打开」。
    ///
    /// 【优先选中当前正在看的那个文件】用户 2026-12-13：「能顺便选中素材吗，
    /// 现在只是单纯打开文件夹，还得找素材」。
    /// 详情页都有"正在看的具体文件"（图片 / 立绘单层 / BGM / 视频 / 函数卡 JSON），
    /// 直接把那一条选中；只有停在分类页、角色目录这种"没有单个文件"的层级，
    /// 才退回打开路径栏指向的目录。
    ///
    /// 判定要带上"这一层现在是不是真的开着"（<c>*Page.Visibility</c>）：
    /// <see cref="_playingMusicPath"/> 这类字段在离开详情后可能还留着，
    /// 只看字段会出现"在分类页点文件夹，结果选中了半小时前那首 BGM"。
    /// </summary>
    private void AssetBrowser_OpenFolderRequested(object? sender, EventArgs e)
    {
        if (ResolveExplorerRevealPath() is { } revealPath)
        {
            OpenInExplorer(revealPath, selectFile: true);
            return;
        }

        var path = _currentAssetLibraryPath;
        if (path.Length == 0)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "路径不存在", path);
            return;
        }

        if (File.Exists(path))
        {
            OpenInExplorer(path, selectFile: true);
            return;
        }

        if (Directory.Exists(path))
        {
            OpenInExplorer(path, selectFile: false);
            return;
        }

        ShowFloatingTip(InfoBarSeverity.Warning, "路径不存在", path);
    }

    /// <summary>
    /// 当前界面「具体打开的那个文件」；没有就返回 null（分类页 / 角色目录 / 还没落盘的新函数）。
    /// </summary>
    private string? ResolveExplorerRevealPath()
    {
        if (BackgroundImageViewerPage.Visibility == Visibility.Visible)
        {
            if (_viewingBackgroundImagePath is { } imagePath && File.Exists(imagePath))
            {
                return imagePath;
            }

            // 立绘单层/合成也共用这个查看器：单层时 _viewingCharacterLayer 指向那一张图。
            if (_viewingCharacterLayer is { } layer && File.Exists(layer.Path))
            {
                return layer.Path;
            }
        }

        if (BgmDetailPage.Visibility == Visibility.Visible &&
            _playingMusicPath is { } musicPath &&
            File.Exists(musicPath))
        {
            return musicPath;
        }

        if (VideoDetailPage.Visibility == Visibility.Visible &&
            _playingVideoPath is { } videoPath &&
            File.Exists(videoPath))
        {
            return videoPath;
        }

        // 函数卡：界面上看的是卡片，磁盘上是 <函数代号>__<Id前8>.json。
        if (FunctionDetailPage.Visibility == Visibility.Visible &&
            _currentAssetLibrary is not null &&
            _currentFunctionEntry is { } function &&
            !string.IsNullOrWhiteSpace(function.Id))
        {
            var functionPath = StoryFunctionService.GetFunctionFilePath(_currentAssetLibrary, function);
            if (File.Exists(functionPath))
            {
                return functionPath;
            }
        }

        return null;
    }

    /// <summary>
    /// 资源管理器打开：<paramref name="selectFile"/> 时在父目录里**选中**这个文件。
    /// 定位走 <see cref="ShellRevealService"/>（SHOpenFolderAndSelectItems），
    /// 不用 explorer.exe /select —— 后者会被 Explorer 在某些场合忽略成"只打开文件夹"。
    /// </summary>
    private void OpenInExplorer(string path, bool selectFile)
    {
        if (selectFile)
        {
            if (!ShellRevealService.TryRevealFile(path, out var revealError))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "定位失败",
                    path,
                    revealError,
                    $"在资源管理器中定位失败：{path}");
            }

            return;
        }

        if (!ShellRevealService.TryOpenFolder(path, out var openError))
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打开资源管理器失败", path, openError);
        }
    }

    /// <summary>
    /// 路径栏 ↑：返回上一层。素材库退一层层栈，源文件区退一级目录。
    /// </summary>
    private async void AssetBrowser_BackRequested(object? sender, EventArgs e)
    {
        // 源文件区已经交给 SourceBrowserView：层级在它里面。
        if (_browsingSourceFiles && EmbeddedSourceBrowser is { Visibility: Visibility.Visible })
        {
            if (EmbeddedSourceBrowser.CanGoUp)
            {
                EmbeddedSourceBrowser.GoUpExternal();
            }

            return;
        }

        // 源文件分区：层级自己管，不走素材层栈。
        if (_browsingSourceFiles)
        {
            if (!string.IsNullOrEmpty(_sourceRelativePath))
            {
                AppendLog(LogKind.Info, $"[导航] ↑ 上一级（移动模式={_sourceMoveSession is not null}，选中={_sourceSelection.Count}）");
                var slash = _sourceRelativePath.LastIndexOf('/');
                _sourceRelativePath = slash < 0 ? string.Empty : _sourceRelativePath[..slash];
                // 换目录：选中作废（不重铺，下面马上 Fill）。
                ClearSourceSelection(refresh: false);
                FillSourceFileFolder();
                // ↑ 也是换层：落盘，下次进分区回到这一层。
                RememberSourceFolder(_sourceRelativePath);
                // 「上一层」也是后退，方向和「返回第一层」一致。
                PlayLayerSlide(AssetBrowserHost, forward: false);
            }

            return;
        }

        // 查看器开着时，「上一层」= 关查看器并回刚才那个网格（带滚动定位）。
        // 不能直接走通用弹栈：查看器关闭要清状态、还要滚回那张卡，走两套会打架。
        if (BackgroundImageViewerPage.Visibility == Visibility.Visible)
        {
            CloseBackgroundImageViewer();
            return;
        }

        await GoBackOneAssetLayerAsync();
    }
}
