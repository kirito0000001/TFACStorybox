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
/// 计数只填**能立刻核实的**几类（背景图 / 音频三类 / 立绘）；函数、角色滤镜、道具图片
/// 的计数等它们各自那一层迁移时再接（别在这里凭记忆写访问器）。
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

    /// <summary>一个分类卡：key 用来分发到各自的叶子层，count 是卡上的副标题。</summary>
    private sealed record AssetCategoryEntry(string Key, string Title, string CountText);

    private List<AssetCategoryEntry> BuildAssetCategoryEntries(AssetLibraryInfo assetLibrary)
    {
        var entries = new List<AssetCategoryEntry>
        {
            new("backgrounds", "背景图",
                $"{ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary)).Count} 张"),
            new("props", "道具图片", "待迁移"),
            new("portraits", "立绘",
                $"{_characterWorkspaceService.GetCharactersByFolderName(assetLibrary).Count} 个角色"),
            new("music", "音乐",
                $"{AudioAssetService.GetFilePaths(GetMusicFolderPath(assetLibrary)).Count} 首"),
            new("ambient", "环境音",
                $"{AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(assetLibrary)).Count} 个"),
            new("soundeffects", "特殊音效",
                $"{AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(assetLibrary)).Count} 个"),
            new("videos", "视频",
                $"{VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary)).Count} 个"),
            new("functions", "函数",
                $"{StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions).Count} 个"),
            new("filters", "角色滤镜", "待迁移")
        };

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
            cards.Add(card);
        }

        return cards;
    }

    /// <summary>
    /// 点分类卡 → 切到第二层。**目前只有背景图迁好了**，其余分类先给一句"还没迁移"的提示，
    /// 这样第一层可以先立起来看观感，而不会假装它们能用。
    /// </summary>
    private async Task OpenAssetCategoryAsync(string key)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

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
            default:
                AssetLibraryStatusText.Text = "这个分类还没迁移到新骨架。";
                break;
        }

        // 进入分类后决定路径栏的「导入」要不要露出来（分类层与函数/滤镜/立绘都没有）。
        UpdateAssetLibraryImportAvailability();

        // 前进一层：整片内容从右侧滑入。放在 switch 之后 ——
        // 在填充之前播的话，动画跑的是空卡片。
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(AssetBrowserHost, forward: true);
        }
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
        SetAssetLibraryUpEnabled(true);
        browser.SetCardsVisible(true);
        // 从角色详情退回来时要重新露出卡片区（详情是盖在它上面的）。
        browser.SetCardsVisible(true);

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
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameCharacterAsync(character)));
            cards.Add(card);
        }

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
        SetAssetLibraryUpEnabled(true);
        browser.SetCardsVisible(true);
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
    private void FillAssetBrowserWithFunctions(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetFunctionFolderPath(assetLibrary);
        SetAssetLibraryPath(folderPath);
        SetAssetLibraryUpEnabled(true);
        browser.SetCardsVisible(true);

        // 函数的来源是**素材库自己的函数目录**（StoryFunctionService.ReadFunctions），
        // 不是剧情侧那份。**不要在这里同步扫描章节**：进入/退出分类会各扫一遍全部 CSV，
        // 章节多时直接把 UI 卡住（2026-11-24 用户反馈）。收录改成后台一次任务，
        // 见 QueueFunctionCollectionIfNeeded。
        var functions = StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions);
        ConfigureMoveAsset(
            () => StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions)
                .Select(function => (object)new FunctionMoveItem(function.Id, function.Name))
                .ToList(),
            items => ApplyFunctionOrderAsync(
                items.Cast<FunctionMoveItem>().Select(item => item.Id).ToList()));

        var cards = new List<object>();
        for (var index = 0; index < functions.Count; index++)
        {
            cards.Add(CreateFunctionCard(functions[index]));
        }

        cards.Add(CreateAddFunctionCard());
        browser.SetCards(cards);
        QueueFunctionCollectionIfNeeded(assetLibrary);

        AppendLog(LogKind.Info, $"已加载函数卡：{functions.Count} 个。");
    }

    private readonly HashSet<string> _functionCollectionInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _functionCollectionSync = new();

    /// <summary>
    /// 从剧情 Custom 收录函数是一次性的数据初始化，**不能放在进入/退出分类的同步路径上**。
    /// 用目录里的 <c>function-collection.meta.json</c> 记指纹（章节码 + 最后编辑时间）；
    /// 指纹没变直接跳过，变了才在后台扫一遍，扫完刷新函数列表。
    /// </summary>
    private void QueueFunctionCollectionIfNeeded(AssetLibraryInfo assetLibrary)
    {
        lock (_functionCollectionSync)
        {
            if (_functionCollectionInFlight.Contains(assetLibrary.Path))
            {
                return;
            }

            _functionCollectionInFlight.Add(assetLibrary.Path);
        }

        _ = Task.Run(() =>
        {
            var needsRefresh = false;
            try
            {
                var linkedChapters = _projectWorkspaceService.GetProjects(_projectRootPath)
                    .Where(project =>
                        string.Equals(project.AssetLibraryFolderName, assetLibrary.FolderName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(project.AssetLibraryName, assetLibrary.Name, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(_projectWorkspaceService.GetChapters)
                    .ToList();
                var signature = string.Join("|", linkedChapters
                    .Select(chapter => $"{chapter.Code}:{chapter.LastEditedAt.Ticks}")
                    .OrderBy(value => value, StringComparer.Ordinal));
                var metaPath = Path.Combine(GetFunctionFolderPath(assetLibrary), "function-collection.meta.json");
                if (File.Exists(metaPath) &&
                    string.Equals(File.ReadAllText(metaPath).Trim(), signature, StringComparison.Ordinal))
                {
                    return;
                }

                var collected = StoryFunctionService.CollectFunctionsFromChapters(
                    assetLibrary,
                    linkedChapters,
                    _storyDocumentRepository,
                    _jsonOptions);
                Directory.CreateDirectory(Path.GetDirectoryName(metaPath)!);
                File.WriteAllText(metaPath, signature);
                needsRefresh = true;
                if (collected > 0)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        AppendLog(LogKind.Info, $"已从关联项目收录函数：新增 {collected} 个。");
                    });
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"函数收录失败：{assetLibrary.Path}", error);
            }
            finally
            {
                lock (_functionCollectionSync)
                {
                    _functionCollectionInFlight.Remove(assetLibrary.Path);
                }

                // 只有真的扫过并写了指纹才刷新；否则 刷新→队列→再刷新 会死循环。
                if (needsRefresh)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_currentAssetLibrary is not null &&
                            PathsEqual(_currentAssetLibrary.Path, assetLibrary.Path) &&
                            string.Equals(_currentAssetCategoryKey, "functions", StringComparison.Ordinal))
                        {
                            FillAssetBrowserWithFunctions(AssetBrowserHost, assetLibrary);
                        }
                    });
                }
            }
        });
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
            BuildPropImageCards,
            // 「移动素材」的两个零件：取道具图片列表 + 只重排编号（无 CSV 同步）。
            moveItemProvider: () => ImageSetService.GetFilePaths(GetPropImageFolderPath(assetLibrary)).Cast<object>().ToList(),
            moveOrderApplier: items => ApplyPropImageOrderAsync(items.Cast<string>().ToList()));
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
        SetAssetLibraryUpEnabled(true);
        browser.SetCardsVisible(true);
        // 「移动素材」的两个零件：取这一类的路径列表 + 用 ApplyAudioOrderAsync 落地
        //（音乐 BGM、环境音 Scene、特殊音效 Scene_n —— 落地方自己按 kind 分）。
        ConfigureMoveAsset(
            () => AudioAssetService.GetFilePaths(GetAudioFolderPath(assetLibrary, kind)).Cast<object>().ToList(),
            items => ApplyAudioOrderAsync(kind, items.Cast<string>().ToList()));

        var cards = new List<object>();
        foreach (var path in orderedPaths)
        {
            // 和立绘卡同一套读法：上面中文备注，下面小字"代号 · 英文"。
            var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(kind, path);
            var titleStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle(cardTitle),
                    CardShell.CreateSubtitle(cardSubtitle)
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

            var card = CardShell.CreateFlatCard(path, content);
            card.Click += async (_, _) =>
            {
                // 移动模式下：点哪张就放到哪张后面（和背景图同一套交互），点完自动退出。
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
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAudioAsync(kind, path)),
                GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveBackgroundImage(path, card)),
                GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceAudioAsync(kind, path)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteAudioAsync(kind, path)));
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, System.IO.Path.GetFileNameWithoutExtension(path));
            cards.Add(card);
        }

        browser.SetCards(cards);
    }

    /// <summary>
    /// 打开素材库时铺的是**分类文件夹卡**（零境那种：图标 + 名字 + 数量），路径栏显示素材库根目录。
    /// 详情页现在只有这一个浏览器，所以这层就是"第一层"（外层选库那页是最外面那层）。
    /// </summary>
    private void FillAssetBrowserWithCategories(AssetLibraryInfo assetLibrary)
    {
        // 回到分类层 = 离开素材网格，未落地的移动必须取消（卡片马上会被换掉）。
        CancelMoveBackgroundImage();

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
        AssetBrowserHost.SetCardsVisible(true);
        SetAssetLibraryUpEnabled(false);
        AssetBrowserHost.SetCards(BuildAssetCategoryCards(assetLibrary), preserveScroll: false);
        // 回到分类层：只翻层标志，**不清 key**（清了会让功能路径的重铺变成 no-op）。
        _isAssetCategoryLayerOpen = true;
        UpdateAssetLibraryImportAvailability();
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
        var visible = !_isAssetCategoryLayerOpen && IsAssetCategoryImportSupported(_currentAssetCategoryKey);
        AssetLibraryPathBar?.SetImportVisible(visible);
    }

    private async void AssetLibraryPathBar_ImportRequested(object? sender, EventArgs e)
    {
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
        AssetBrowserHost?.SetCardsVisible(true);
        EnsureAssetBrowserHandlers();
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

    /// <summary>回放上一层时置 true：此时不再压栈、也不再播"前进"动画。</summary>
    private bool _suppressAssetLayerPush;

    private bool CanPopAssetLayer => _assetLayerStack.Count > 1;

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
            return;
        }

        // 同一层连着压两次没有意义（比如重复点同一张卡）。
        if (_assetLayerStack.Count > 0 && _assetLayerStack[^1] == entry)
        {
            return;
        }

        _assetLayerStack.Add(entry);
    }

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
        await ReplayAssetLayerAsync(_assetLayerStack[^1]);
    }

    /// <summary>按栈顶那一项重新执行"进入它"的逻辑，并播反向滑入。</summary>
    private async Task ReplayAssetLayerAsync(AssetLibraryLayerEntry entry)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        _suppressAssetLayerPush = true;
        try
        {
            // 先把"上一层可能盖着的东西"收掉，再由目标层自己决定显示什么。
            // 2026-11-09 用户报的退出 BUG 就在这里：从角色详情退回分类/立绘列表时，
            // 目标层只把卡片打开，**没有人把详情面板收起来**，于是它继续盖在最上面。
            if (entry.Kind != AssetLibraryLayerKind.CharacterDetail)
            {
                CharacterDetailPage.Visibility = Visibility.Collapsed;
            }

            if (entry.Kind != AssetLibraryLayerKind.AudioDetail)
            {
                BgmDetailPage.Visibility = Visibility.Collapsed;
            }

            // 图片查看也是"层"：回到别的层时必须把它收起来，否则它会一直盖在最上面。
            if (entry.Kind != AssetLibraryLayerKind.BackgroundDetail)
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

        // 回来是"向左滑入"，方向和前进相反。
        PlayLayerSlide(
            entry.Kind switch
            {
                AssetLibraryLayerKind.CharacterDetail => CharacterDetailPage,
                AssetLibraryLayerKind.AudioDetail => BgmDetailPage,
                AssetLibraryLayerKind.BackgroundDetail => (FrameworkElement)BackgroundImageViewerPage,
                AssetLibraryLayerKind.VideoDetail => (FrameworkElement)VideoDetailPage,
                AssetLibraryLayerKind.FunctionDetail => (FrameworkElement)FunctionDetailPage,
                _ => (FrameworkElement)AssetBrowserHost,
            },
            forward: false);
    }

    private void ReturnToAssetCategoryLayer()
    {
        if (_currentAssetLibrary is not null)
        {
            FillAssetBrowserWithCategories(_currentAssetLibrary);
            PlayLayerSlide(AssetBrowserHost, forward: false);
        }
    }

    /// <summary>事件只挂一次：先 -= 再 += 是幂等的（这个入口会被反复走到）。</summary>
    private void EnsureAssetBrowserHandlers()
    {
        if (AssetBrowserHost is null)
        {
            return;
        }

        // 路径栏已经提升到页面级（AssetLibraryPathBar），事件也挂它。
        AssetLibraryPathBar.BackRequested -= AssetBrowser_BackRequested;
        AssetLibraryPathBar.BackRequested += AssetBrowser_BackRequested;
        AssetLibraryPathBar.UpRequested -= AssetBrowser_UpRequested;
        AssetLibraryPathBar.UpRequested += AssetBrowser_UpRequested;
        AssetLibraryPathBar.OpenFolderRequested -= AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.OpenFolderRequested += AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.ImportRequested -= AssetLibraryPathBar_ImportRequested;
        AssetLibraryPathBar.ImportRequested += AssetLibraryPathBar_ImportRequested;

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

    /// <summary>路径栏文字（页面级 PathBar）。</summary>
    /// <summary>路径栏当前指向的目录（"在资源管理器打开"用它）。</summary>
    private string _currentAssetLibraryPath = string.Empty;

    private void SetAssetLibraryPath(string path)
    {
        AssetLibraryPathBar?.SetPath(path);
        _currentAssetLibraryPath = path;
    }

    private void SetAssetLibraryUpEnabled(bool enabled)
    {
        AssetLibraryPathBar?.SetUpEnabled(enabled);
    }

    private void AssetBrowser_BackRequested(object? sender, EventArgs e)
    {
        // 两级语义（用户最早的设计，2026-11-06 又被提了一次）：
        //   左键「返回」= 回素材主页面（库列表）；
        //   右键「上一层」= 只在当前库里往上退一级。
        // 之前两个按钮都接 ReturnToAssetCategoryLayer，等于重复。
        // 左侧「返回」= 离开这个库，回素材库列表。
        ShowAssetLibraryPage();
    }

    /// <summary>
    /// 在资源管理器里打开路径栏当前指向的目录。
    /// 详情打开时路径指向角色文件夹，所以同一个按钮也顺带能开角色的目录。
    /// </summary>
    private void AssetBrowser_OpenFolderRequested(object? sender, EventArgs e)
    {
        var path = _currentAssetLibraryPath;
        if (path.Length == 0 || !Directory.Exists(path))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "目录不存在", path);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception error)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打开资源管理器失败", path, error);
        }
    }

    private async void AssetBrowser_UpRequested(object? sender, EventArgs e)
    {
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
