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

namespace GalExcleTools;

/// <summary>
/// 素材库的层级导航与顶栏协作：返回栈、层回放、浏览位置记忆、资源管理器定位。
/// 分类与卡片的填充留在 MainWindow.AssetLibrary.Browser.cs。
/// </summary>
public sealed partial class MainWindow
{
    private void PlayLayerSlide(FrameworkElement? element, bool forward)
        => LayerSlideAnimation.Play(element, forward);

    // ---------------- 层级返回栈 ----------------
    //
    // 进入一层就压栈；返回时弹栈，并重新执行目标层的进入方法。
    // 进入方法负责填数据、设路径和切换可见性，沿用同一入口可避免导航状态与界面不一致。

    private enum AssetLibraryLayerKind
    {
        Categories,
        CategoryItems,
        CharacterDetail,
        LayerBrowse,

        /// <summary>BGM 详情：和角色详情同级的"层"，盖在卡片区上。</summary>
        AudioDetail,

        /// <summary>背景图/道具图片查看层。</summary>
        BackgroundDetail,

        /// <summary>立绘单层查看：和背景查看共用同一个查看器，但返回目标不同。</summary>
        CharacterLayerDetail,

        /// <summary>立绘合成预览：从角色详情进入，关闭回角色详情。</summary>
        CharacterCompositeDetail,

        /// <summary>立绘规整整页：不是弹窗，关闭回来源查看器。</summary>
        PortraitNormalize,

        /// <summary>视频详情层。</summary>
        VideoDetail,

        /// <summary>函数详情层。</summary>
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
    // 整条栈记录进入路径，可还原"素材 → 立绘 → 角色 → 图层"这类多层位置；
    // 只保存分类 key 会丢失中间层，因此每层用同一种描述写入项目浏览位置记忆。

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

                    case AssetLibraryLayerKind.FunctionDetail
                        when state.FunctionId is { } functionId:
                        return FunctionExists(functionId)
                            ? new AssetLibraryLayerEntry(kind, FunctionId: functionId)
                            : null;

                    default:
                        return null;
                }
        }
    }

    /// <summary>目录里是否还有这条函数。层栈恢复前用它拦掉已被删除的函数层。</summary>
    private bool FunctionExists(string? functionId)
    {
        return !string.IsNullOrWhiteSpace(functionId) &&
            _currentAssetLibrary is not null &&
            StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions)
                .Any(function => string.Equals(function.Id, functionId, StringComparison.OrdinalIgnoreCase));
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
        // 项目自包含：浏览位置由项目级 last-view.json 恢复，不走独立素材库会话。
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
            while (stack.Count > 0 &&
                   stack[^1].Kind == AssetLibraryLayerKind.FunctionDetail &&
                   (stack[^1].FunctionId is not { } rememberedFunctionId ||
                    !FunctionExists(rememberedFunctionId)))
            {
                stack.RemoveAt(stack.Count - 1);
            }
            if (stack.Count > 0 && stack[^1].Kind == AssetLibraryLayerKind.FunctionDetail)
            {
                stack[^1] = stack[^1] with { IsNewFunction = false };
            }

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
    /// 用途：详情层位于栈顶时不能把底层卡片区重新显示，否则会与详情层重叠。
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

        // 同一个查看器内前后翻图只替换栈顶同类层，避免栈不断加深。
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

    /// <summary>把栈顶音频详情层的文件路径更新为改名后的新路径。</summary>
    private void UpdateCurrentAudioDetailLayerPath(string path, AudioAssetKind kind)
    {
        if (_assetLayerStack.Count == 0 ||
            _assetLayerStack[^1].Kind != AssetLibraryLayerKind.AudioDetail)
        {
            return;
        }

        _assetLayerStack[^1] = _assetLayerStack[^1] with
        {
            AudioPath = path,
            AudioKind = kind
        };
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
    /// 把运行时层栈重置回分类层（根）。只改内存，不写入浏览位置记忆。
    ///
    /// 章节卡页和源文件分区也会借用这块运行时状态并清栈，因此不能顺带覆盖素材分区的记忆。
    /// 记忆只由素材分区自己的导航动作写入：
    /// <see cref="PushAssetLayerEntry"/>（往前走一层）、
    /// <see cref="GoBackOneAssetLayerAsync"/>（退一层）。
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
            if (entry.Kind != AssetLibraryLayerKind.FunctionDetail)
            {
                if (_isCreatingFunction)
                {
                    AppendLog(LogKind.User, "放弃未保存的新函数草稿。");
                }

                _currentFunctionEntry = null;
                _isCreatingFunction = false;
            }

            // 先收起上一层的详情/查看器，再由目标层决定显示内容。
            // 目标是分类层时延后到卡片铺完再收详情：收起 BGM 详情会同步释放 MediaPlayer，
            // 先收可能在慢释放期间留下空白。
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

    private bool _assetBrowserHandlersAttached;

    /// <summary>路径栏与卡片区事件只接线一次。</summary>
    private void EnsureAssetBrowserHandlers()
    {
        if (_assetBrowserHandlersAttached || AssetBrowserHost is null)
        {
            return;
        }

        _assetBrowserHandlersAttached = true;
        AssetLibraryPathBar.RootRequested += AssetBrowser_RootRequested;
        AssetLibraryPathBar.BackRequested += AssetBrowser_BackRequested;
        AssetLibraryPathBar.OpenFolderRequested += AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.ImportRequested += AssetLibraryPathBar_ImportRequested;
        AssetLibraryPathBar.AtlasRequested += AssetLibraryPathBar_AtlasRequested;
        AssetLibraryPathBar.FindDuplicateRequested += AssetLibraryPathBar_FindDuplicateRequested;
        AssetLibraryPathBar.NewWindowRequested += AssetLibraryPathBar_NewWindowRequested;

        var cardsHost = AssetBrowserHost.CardsHost;
        cardsHost.AllowDrop = true;
        cardsHost.DragOver += AssetBrowserCardsHost_DragOver;
        cardsHost.Drop += AssetBrowserCardsHost_Drop;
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

    /// <summary>当前分类是否支持导入素材（路径栏导入按钮与拖入）。</summary>
    private static bool IsAssetCategoryImportSupported(string? key)
    {
        return key is "backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos";
    }

    /// <summary>按当前位置刷新路径栏的导入、图集、查重与新窗口按钮可见性。</summary>
    private void UpdateAssetLibraryImportAvailability()
    {
        // 详情/查看器盖在卡片区上时不显示导入入口。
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
        var importVisible = !detailOpen &&
            (layerBrowseKind is not null ||
                (!_isAssetCategoryLayerOpen &&
                    IsAssetCategoryImportSupported(_currentAssetCategoryKey)));

        // 源文件分区：不在只读的「规整前原件」且内嵌视图可见时允许导入。
        if (_browsingSourceFiles)
        {
            importVisible =
                EmbeddedSourceBrowser is { Visibility: Visibility.Visible } &&
                CanAcceptSourceImport();
        }

        AssetLibraryPathBar?.SetImportVisible(importVisible);
        var atlasVisible = !detailOpen &&
            layerBrowseKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;
        AssetLibraryPathBar?.SetAtlasVisible(atlasVisible);
        AssetLibraryPathBar?.SetFindDuplicateVisible(_browsingSourceFiles);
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
    /// 路径栏 ← / ↑ 的可用状态：当前位置有没有「上一级」可回。
    ///
    /// 根层两个按钮都置灰，离开分区由左栏导航负责：
    ///   · 素材库：分类卡首页是根；进入分类或详情层后两个按钮都可回。
    ///   · 章节卡页：剧情 / 语音 / 本地化的根层，两个都置灰。
    ///   · 源文件分区：根目录两个都置灰，其余交给内嵌的 SourceBrowserView；
    ///     拆到独立窗口后主窗口没有可导航内容，同样置灰。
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
    /// 路径栏 ←：回到本分区的根。
    ///
    /// 根层按钮已经置灰；这里仍按当前层级判断，避免直接调用事件时离开分区。
    /// 素材库逐层弹栈，让每层的查看器关闭、播放停止和详情收起都走同一套回放逻辑。
    /// </summary>
    private async void AssetBrowser_RootRequested(object? sender, EventArgs e)
    {
        if (_browsingSourceFiles)
        {
            if (EmbeddedSourceBrowser is { Visibility: Visibility.Visible } &&
                EmbeddedSourceBrowser.CanGoRoot)
            {
                EmbeddedSourceBrowser.GoRootExternal();
            }

            return;
        }

        if (_chapterBrowserMode is not null || !CanPopAssetLayer)
        {
            return;
        }

        var fromLayer = _currentAssetLayerStackTop?.Kind;
        var poppedCount = 0;
        while (CanPopAssetLayer)
        {
            await GoBackOneAssetLayerAsync();
            poppedCount++;
        }

        AppendLog(LogKind.User, $"[导航] 顶栏 ←：{fromLayer} 返回素材分类首页（退回 {poppedCount} 层）");
    }

    /// <summary>
    /// 路径栏「在资源管理器里打开」：当前层正在展示具体文件时选中该文件
    /// （图片 / 立绘单层 / BGM / 视频 / 函数卡 JSON），否则打开路径栏指向的目录。
    /// 当前层是否正在展示以各详情页的 Visibility 为准，避免使用残留的路径字段。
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
                AppendLog(LogKind.Warning, $"在资源管理器中定位失败：{path}", revealError);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "定位失败",
                    path,
                    revealError,
                    $"在资源管理器中定位失败：{path}");
            }
            else
            {
                AppendLog(LogKind.User, $"[定位] 在资源管理器中选中：{path}");
            }

            return;
        }

        if (!ShellRevealService.TryOpenFolder(path, out var openError))
        {
            AppendLog(LogKind.Warning, $"打开资源管理器失败：{path}", openError);
            ShowFloatingTip(InfoBarSeverity.Error, "打开资源管理器失败", path, openError);
        }
        else
        {
            AppendLog(LogKind.User, $"[打开] 资源管理器：{path}");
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
            var closingName = _viewingBackgroundImagePath is { } imagePath
                ? Path.GetFileName(imagePath)
                : _viewingCharacterLayer is { } layer
                    ? Path.GetFileName(layer.Path)
                    : "立绘预览";
            await CloseBackgroundImageViewerAsync();
            AppendLog(LogKind.User, $"[导航] 顶栏 ↑：关闭图片查看（{closingName}）");
            return;
        }

        if (!CanPopAssetLayer)
        {
            return;
        }

        var fromLayer = _currentAssetLayerStackTop?.Kind;
        await GoBackOneAssetLayerAsync();
        AppendLog(LogKind.User, $"[导航] 顶栏 ↑：{fromLayer} → {_currentAssetLayerStackTop?.Kind}");
    }
}
