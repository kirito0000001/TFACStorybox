using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools;

/// <summary>
/// 「文本」分区的宿主接线：什么时候显示、显示哪一章、页面上那几个动作落到哪儿。
///
/// <para>
/// 【和剧情编辑器的关系】只共享**记忆**（<c>last-view.json</c> 的 <c>StoryChapterCode</c>），
/// 不碰编辑器的活动状态。这一点是刻意的：
/// <c>_currentStoryChapter</c> 一旦在这里被改，编辑器内存里那份旧章节文档就可能被
/// 当成"当前章节"存出去 —— 那是数据损坏级别的错。所以：
/// 换章节只写记忆，编辑器下次进来自己按记忆加载。
/// </para>
///
/// <para>
/// 【写文本之后为什么要动编辑器】如果编辑器内存里还压着同一章的旧文档，
/// 它下一次保存会把这次修改**盖回去**。所以改完让编辑器重新读一次磁盘
/// （顺带清撤销栈 —— 快照已经对不上新文档了）。
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    private TextTableService? _textTableService;

    /// <summary>打开「文本」分区（左栏入口 / 启动恢复共用）。</summary>
    private void ShowTextTablePage()
    {
        if (_currentProject is null || TextTableHost is null)
        {
            return;
        }

        // 记下这一拍属于哪次整页切换：如果等 flush 期间用户已经去了别的页，这次就不该再打开文本页。
        _ = LoadTextTableAndShowAsync(_shellPageGeneration);
    }

    private async Task LoadTextTableAndShowAsync(int pageGeneration)
    {
        var totalWatch = Stopwatch.StartNew();

        // ⚠️ 先 flush 再读盘：编辑器压着 900ms 防抖的未保存修改，
        // 不先落盘的话表格读到的是旧文本，用户在表格里改完再回编辑器会发现"改了又变回去"。
        try
        {
            await _storySaveCoordinator.FlushAsync();
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "没能打开文本分区",
                "当前剧情有修改没能保存成功，先看 Log 处理后再试。",
                error,
                "打开文本分区前保存当前剧情失败");
            return;
        }

        // 等 flush 期间用户可能已经切到别的页：这次打开已经过期，不能再把页面抢回文本分区。
        if (pageGeneration != _shellPageGeneration)
        {
            return;
        }

        var flushMilliseconds = totalWatch.ElapsedMilliseconds;

        if (_currentProject is not { } project)
        {
            return;
        }

        try
        {
            var chapters = _projectWorkspaceService.GetChapters(project);
            var chaptersMilliseconds = totalWatch.ElapsedMilliseconds - flushMilliseconds;

            // 备份服务要传进去：批量替换动手前会给每一章做一份备份（撤销靠它）。
            _textTableService ??= new TextTableService(_storyDocumentRepository, _folderBackupService);

            // 说话人目录 / 画刷缓存：每次进分区重建（和语音页同一套判断）。
            // 用户可能刚在素材页改过角色名 / 颜色；也不能把上一个项目的目录带过来 ——
            // 旧目录会把中文名翻成旧代号写进 TalkChar（2026-12-23 复查发现）。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;
            _speakerBrushCache.Clear();
            _speakerDirectory = BuildSpeakerDirectory();

            var speakerMilliseconds =
                totalWatch.ElapsedMilliseconds - flushMilliseconds - chaptersMilliseconds;

            // 画刷缓存跟着目录一起换：角色改过颜色的话，这次进来要拿到新的。
            _textTableSpeakerBrushCache.Clear();

            // 语音标识 / 查账要按语种判"这一句配了没有"：
            // 映射和语种设置每次进来读一遍（映射几十 KB、设置几行），
            // 换来的是"语音页刚改过语种 / 刚配完音，这边马上对得上"。
            _projectVoiceMapState = _projectTextDataService.ReadVoiceMap(project);
            _voiceTrackSettings = _voiceTrackSettingsStore.Read(project);
            _textTableVoiceExistsCache.Clear();
            _textTableVoicedSpeakerCache.Clear();
            var voiceIndicator = new TextVoiceIndicatorSource(
                _voiceTrackSettings.Languages.ToList(),
                _projectVoiceMapState,
                VoiceFileExistsForTextTable,
                IsTextTableSpeakerVoiced);

            TextTableHost.ProjectWorkspaceService = _projectWorkspaceService;
            TextTableHost.HostWindow = this;

            var initializeWatch = Stopwatch.StartNew();
            TextTableHost.Initialize(
                project,
                chapters,
                _textTableService,
                PickTextTableChapterCode(),
                ResolveTextTableSpeakerBrush,
                ResolveTextTableSpeakerName,
                ResolveTextTableSpeakerStorageValue,
                voiceIndicator);
            var initializeMilliseconds = initializeWatch.ElapsedMilliseconds;

            EnsureTextTableHandlers();
            ShowShellPage(TextTableHost, TextNavItem);
            PlayPageEntrance(TextTableHost);

            // 「读数」= 读当前章 JSON + 起铺表（分帧那段的耗时由页面自己写一行）。
            AppendLog(
                LogKind.Info,
                $"[性能] 打开文本分区：{totalWatch.ElapsedMilliseconds} ms（flush {flushMilliseconds} / 章节 {chaptersMilliseconds} / 角色目录 {speakerMilliseconds} / 读数 {initializeMilliseconds}）");
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打开文本分区失败",
                "读取章节或语音数据时出错，详情已写入 Log。",
                error,
                "打开文本分区失败");
        }
    }

    /// <summary>
    /// 这次进来该显示哪一章：**共享记忆里最近选的那一章优先**，记忆里没有才用编辑器内存中的当前章。
    ///
    /// 「和剧情编辑器章节保持一致」的诉求仍由这份共享记忆满足：编辑器打开 / 切章同样会写
    /// <c>StoryChapterCode</c>，所以刚在编辑器里改到 M3，点「文本」仍会看到 M3。
    ///
    /// 【为什么以 last-view 记忆为先】编辑器每次打开 / 切章都会写
    /// <c>StoryChapterCode</c>（<see cref="ShowStoryEditorPageAsync"/>），文本页换章也写同一项。
    /// 反过来优先内存里的 <c>_currentStoryChapter</c> 会让文本页换过的章在重进时被编辑器
    /// 还压着的旧章盖回去（2026-12-23 复查发现）。记忆里没有才退回编辑器当前章。
    /// </summary>
    private string? PickTextTableChapterCode()
    {
        var remembered = ReadProjectViewState().StoryChapterCode;
        if (!string.IsNullOrWhiteSpace(remembered))
        {
            return remembered;
        }

        return _currentStoryChapter is { } current && !string.IsNullOrWhiteSpace(current.Code)
            ? current.Code
            : null;
    }

    /// <summary>
    /// 语音文件存在性缓存（路径 → 还在不在）。
    ///
    /// 【为什么要缓存】语音标识打开后，分帧铺表会给同一行问好几次
    ///（标记、统计、查账判据各一次），每次都 <c>File.Exists</c> 就是逐行打盘。
    /// 每次进分区清空；右键「设置语音」写完之后也清一次（文件刚落地）。
    /// </summary>
    private readonly Dictionary<string, bool> _textTableVoiceExistsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private bool VoiceFileExistsForTextTable(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (_textTableVoiceExistsCache.TryGetValue(path, out var exists))
        {
            return exists;
        }

        try
        {
            exists = File.Exists(path);
        }
        catch (IOException)
        {
            exists = false;
        }

        _textTableVoiceExistsCache[path] = exists;
        return exists;
    }

    /// <summary>
    /// 某一章里"该有语音"的说话人键集合（语音设置里勾了『有语音』的角色）。
    ///
    /// 【为什么要缓存在宿主】页面每一行都会问一次「这一句该配吗」；
    /// 每次去翻设置 + 归一化会把逐行开销放大。进分区清空 ——
    /// 用户在语音页改了勾选，回到文本分区就是新的。
    /// </summary>
    private readonly Dictionary<string, HashSet<string>> _textTableVoicedSpeakerCache =
        new(StringComparer.OrdinalIgnoreCase);

    private bool IsTextTableSpeakerVoiced(string chapterCode, string speakerKey)
    {
        if (string.IsNullOrWhiteSpace(chapterCode) || string.IsNullOrWhiteSpace(speakerKey))
        {
            return false;
        }

        if (!_textTableVoicedSpeakerCache.TryGetValue(chapterCode, out var keys))
        {
            keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 设置里存的可能是原始写法（`？`、`Xia`），和语音页一样先归一化再比。
            foreach (var raw in _voiceTrackSettings.GetSpeakers(chapterCode))
            {
                var normalized = ToSpeakerKey(raw);
                if (normalized.Length > 0)
                {
                    keys.Add(normalized);
                }
            }

            _textTableVoicedSpeakerCache[chapterCode] = keys;
        }

        return keys.Contains(speakerKey);
    }

    /// <summary>
    /// 说话人显示名：`Xia` → 夏疏影。
    ///
    /// 目录键已经按 NFKC 归一过（见 <see cref="BuildSpeakerDirectory"/>），这里同样先归一化再查；
    /// 查不到返回 null，页面退回原始写法 —— `？`、`店员` 这类临时名字本来就没有角色卡。
    /// </summary>
    private string? ResolveTextTableSpeakerName(string rawSpeaker)
    {
        var key = ToSpeakerKey(rawSpeaker);
        if (key.Length == 0)
        {
            return null;
        }

        return _speakerDirectory.TryGetValue(key, out var character) &&
            !string.IsNullOrWhiteSpace(character.Name)
            ? character.Name
            : null;
    }

    /// <summary>
    /// 说话人存储值：用户输入的中文名 / 代号 → 角色卡代号；对不上返回 null（调用方原样存）。
    ///
    /// 和剧情编辑器同一口径（<c>StorySpeakerService.ResolveStorageValue</c>）：
    /// 能对上角色就把代号写进 <c>TalkChar</c>（引擎侧才认得出立绘 / 语音），
    /// `？`、`店员`、`梦凪` 这类临时名字原样保留。
    /// </summary>
    private string? ResolveTextTableSpeakerStorageValue(string input)
    {
        var key = ToSpeakerKey(input);
        if (key.Length == 0)
        {
            return null;
        }

        return _speakerDirectory.TryGetValue(key, out var character) &&
            !string.IsNullOrWhiteSpace(character.Code)
            ? character.Code
            : null;
    }

    /// <summary>
    /// 说话人画刷缓存。一行一个画刷的话，一千行就是一千个颜色一样的
    /// <c>SolidColorBrush</c>（用户 2026-12-11 报的加载卡顿，这笔账顺手收掉）。
    /// 按说话人键缓存，每次进分区清空 —— 角色颜色改过要能反映出来。
    /// </summary>
    private readonly Dictionary<string, Brush> _textTableSpeakerBrushCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>说话人染色：表格里给的是原始 <c>TalkChar</c>，先归一化成说话人键再查。</summary>
    private Brush? ResolveTextTableSpeakerBrush(string rawSpeaker)
    {
        var key = ToSpeakerKey(rawSpeaker);
        if (key.Length == 0)
        {
            return null;
        }

        if (_textTableSpeakerBrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var brush = ResolveSpeakerBrush(key);
        _textTableSpeakerBrushCache[key] = brush;
        return brush;
    }

    /// <summary>事件只挂一次（这个入口会被反复走到）。</summary>
    private void EnsureTextTableHandlers()
    {
        TextTableHost.ChapterChanged -= TextTablePage_ChapterChanged;
        TextTableHost.ChapterChanged += TextTablePage_ChapterChanged;
        TextTableHost.OpenRowRequested -= TextTablePage_OpenRowRequested;
        TextTableHost.OpenRowRequested += TextTablePage_OpenRowRequested;
        TextTableHost.OpenVoiceRequested -= TextTablePage_OpenVoiceRequested;
        TextTableHost.OpenVoiceRequested += TextTablePage_OpenVoiceRequested;
        TextTableHost.SetVoiceRequested -= TextTablePage_SetVoiceRequested;
        TextTableHost.SetVoiceRequested += TextTablePage_SetVoiceRequested;
        TextTableHost.TextSaved -= TextTablePage_TextSaved;
        TextTableHost.TextSaved += TextTablePage_TextSaved;
    }

    /// <summary>
    /// 在文本页换了章节：**只写记忆**，不动编辑器状态（见类注释）。
    /// 这样下次打开「剧情」时，编辑器按记忆直接落在这一章。
    /// </summary>
    private void TextTablePage_ChapterChanged(object? sender, string chapterCode)
    {
        if (_currentProject is null || string.IsNullOrWhiteSpace(chapterCode))
        {
            return;
        }

        var stateWatch = Stopwatch.StartNew();
        UpdateProjectViewState(state => state.StoryChapterCode = chapterCode);
        var stateWriteMilliseconds = stateWatch.ElapsedMilliseconds;
        AppendLog(LogKind.User, $"[文本] 切到章节：{chapterCode}");
        if (stateWriteMilliseconds >= 20)
        {
            AppendLog(
                LogKind.Info,
                $"[性能] 文本分区：切章节写 last-view.json {stateWriteMilliseconds} ms（{chapterCode}）");
        }
    }

    /// <summary>「打开 → 编辑器」：打开那一章并定位到这一行（认 StableId，不认行号）。</summary>
    private async void TextTablePage_OpenRowRequested(object? sender, TextTableRow row)
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        try
        {
            var chapter = _projectWorkspaceService.GetChapters(project)
                .FirstOrDefault(item => string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
            if (chapter is null)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "章节已经不在了", row.ChapterCode);
                return;
            }

            await ShowStoryEditorPageAsync(chapter);

            // 左栏跟着切到「剧情」这件事由 ShowShellPage 一起做了（导航项是必填参数）。

            var index = _storyRows.FindIndex(item =>
                string.Equals(item.StableId, row.StableRowId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                NavigateToStoryRow(index, rebuildPersistentState: true);
            }
            else
            {
                // 行被删了（或 StableId 对不上）：至少把人送到那一章，不要停在原地什么都不发生。
                ShowFloatingTip(
                    InfoBarSeverity.Informational,
                    "这一句已经不在了",
                    $"已打开 {chapter.Code}，可能刚被删掉或改过。");
            }
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打开章节失败",
                error.Message,
                error,
                "从文本分区打开章节编辑器失败");
        }
    }

    /// <summary>
    /// 右键「打开 → 语音」：打开语音页并定位到这一句。
    ///
    /// 【顺序照抄剧情编辑器那条路】（<c>MainWindow.Story.Media.cs</c> 的
    /// <c>OpenVoiceToolForCurrentStoryRowAsync</c>）：先 flush → 只重载这一章 →
    /// 清筛选 / 退批量模式 → 开页 → 定位。语音页读的是磁盘上的
    /// <c>story.document.json</c>，文本分区刚改过的正文不落盘就会「定位不到」。
    /// </summary>
    private async void TextTablePage_OpenVoiceRequested(object? sender, TextTableRow row)
    {
        try
        {
            await OpenVoiceToolForTextTableRowAsync(row);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打开语音页失败",
                error.Message,
                error,
                "从文本分区打开语音页失败");
        }
    }

    /// <summary>右键「设置语音」：就地挂 wav，不跳页面（用户 2026-12-11）。</summary>
    private async void TextTablePage_SetVoiceRequested(object? sender, TextVoiceSetRequest request)
    {
        try
        {
            await SetVoiceForTextTableRowAsync(request.Row, request.Language);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "设置语音失败",
                error.Message,
                error,
                "从文本分区设置语音失败");
        }
    }

    private async Task OpenVoiceToolForTextTableRowAsync(TextTableRow row)
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        var chapter = _projectWorkspaceService.GetChapters(project)
            .FirstOrDefault(item => string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "章节已经不在了", row.ChapterCode);
            return;
        }

        // 老数据里 StableId 可能是空串：那样"按 id 找行"会落到同章第一条空 id 的行上，
        // 定位 / 挂语音都会错位。宁可不做，也不猜（和 TODO 备注那条口径一致）。
        if (string.IsNullOrWhiteSpace(row.StableRowId))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这一句还不能定位",
                "它没有稳定行号（老数据），先保存一次这一章再试。");
            return;
        }

        // 语音页读磁盘：文本分区的行内编辑虽然是立即落盘的，但剧情编辑器那边
        // 可能还压着 900ms 防抖的未保存修改 —— 不先 flush 就会定位到旧行甚至定位不到。
        await _storySaveCoordinator.FlushAsync();

        // 只重载这一章：语音页要按 StableId 找它，整个项目重读要好几百毫秒。
        ReloadProjectTextRowsForChapter(chapter);

        // ⚠️ 局部重载之后必须把整项目指纹作废。
        // 指纹只回答"磁盘上的文档变没变"，不回答"_projectTextRows 里是不是每一章都在"。
        // 留着它，语音页下次进页会以为数据齐了而跳过整读 —— 没打开过语音页时
        // 内存里只有这一章，别的章节就整片空了。
        _projectTextRowsFingerprint = null;

        // 筛选 / 批量模式是上一次留在语音页的状态：目标行被筛掉、或者点击变成
        // "批量选中"，都会让人以为「跳过去了但什么都没发生」。
        _voiceRowFilter = VoiceRowFilter.All;
        _voiceRowFilterSpeaker = null;
        ExitVoiceBatchMode();

        // 不是从剧情编辑器来的：语音页返回时回章节卡页，不回编辑器。
        _textToolStoryReturnChapter = null;
        _textToolStoryReturnStableId = null;
        _pendingVoiceLocateRowId = null;

        OpenProjectTextTool(ProjectTextToolMode.Voice, chapter, fromStoryEditor: false);

        // 左栏跟到「语音」由 ShowShellPage 一并处理，这里不再单独补。

        // 定位不要无脑调：语音页现在是分帧铺行 / 后台读数据，
        // 这一下如果目标行还没铺出来，LocateProjectTextVoiceRow 会误报
        // 「没定位到这一行」并把定位意图清掉。所以分三种情况：
        //   ① 数据里就没有这一句（空文本 / 刚删）：当场说清楚；
        //   ② 已经铺出来了：立刻定位；
        //   ③ 还没铺出来：把 pending 立起来，让语音页铺完最后一批时自己跟上
        //      （RenderProjectTextRows 收尾会调 TryLocatePendingVoiceRow）。
        var targetId = ProjectTextDataService.BuildStableTextRowId(chapter.Code, row.StableRowId);
        if (!_projectTextRows.Any(item => string.Equals(item.Id, targetId, StringComparison.OrdinalIgnoreCase)))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没定位到这一句",
                "这一句没有正文或还没保存，语音页里没有对应行。");
            return;
        }

        _pendingVoiceLocateRowId = targetId;
        var rendered = ProjectTextToolTablePanel.Children
            .OfType<Grid>()
            .Any(grid => grid.Tag is string id &&
                string.Equals(id, targetId, StringComparison.OrdinalIgnoreCase));
        if (rendered)
        {
            TryLocatePendingVoiceRow();
        }
    }

    /// <summary>
    /// 给文本分区的一行挂语音：复用语音页的导入路径（<c>ImportVoiceIntoRowAsync</c>），
    /// 命名规则、转码、原始版归档、映射落盘都只有一份。
    ///
    /// 【为什么按 ProjectTextRow 找】语音映射的键是
    /// <c>{章节}#id#{StableId}</c>，文件名补零位数又按「这一章有多少条有正文的行」算 ——
    /// 两样都得从语音页那份行模型里取，文本分区的 <see cref="TextTableRow"/> 不带这些。
    /// </summary>
    /// <param name="row">要挂语音的那一句。</param>
    /// <param name="requestedLanguage">
    /// 多语种时用户在「设置语音」子菜单里选定的语种；null = 菜单没分支（只有一个语种 /
    /// 没有语种数据），沿用原规则：标识开着就用标识语种，否则用当前语种。
    /// </param>
    private async Task SetVoiceForTextTableRowAsync(TextTableRow row, string? requestedLanguage)
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        var chapter = _projectWorkspaceService.GetChapters(project)
            .FirstOrDefault(item => string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "章节已经不在了", row.ChapterCode);
            return;
        }

        if (string.IsNullOrWhiteSpace(row.StableRowId))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这一句还不能挂语音",
                "它没有稳定行号（老数据），先保存一次这一章再试。");
            return;
        }

        await _storySaveCoordinator.FlushAsync();

        // 语音页可能还没打开过：_projectTextRows 里没有这一章，先只把这一章读进来。
        ReloadProjectTextRowsForChapter(chapter);

        // 同上：局部重载后整项目指纹作废，别让语音页下次误以为数据已齐。
        _projectTextRowsFingerprint = null;

        var textRow = _projectTextRows.FirstOrDefault(item =>
            string.Equals(item.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.StableRowId, row.StableRowId, StringComparison.OrdinalIgnoreCase));
        if (textRow is null)
        {
            // 语音页只收有正文的行（空行同步到引擎也是错的）：这里跟它同一口径。
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这一句没有正文",
                "语音页只收有正文的行；空行没法挂语音。");
            return;
        }

        var rowCount = _projectTextRows.Count(item =>
            string.Equals(item.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase));

        var selectedPath = await PickReplacementFileAsync(
            ProjectVoiceAssetService.Extensions,
            PickerLocationId.MusicLibrary);
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        // 多语种：右键菜单的子菜单已经明确选了语种 —— 以它为准，清楚写进哪一套。
        // 单语种：菜单没有分支（requestedLanguage = null），沿用原规则：
        // 标识开着就配标识那个语种，否则用当前语种。
        var targetLanguage = string.IsNullOrWhiteSpace(requestedLanguage)
            ? TextTableHost.VoiceIndicatorLanguage
            : requestedLanguage;

        if (!string.IsNullOrWhiteSpace(targetLanguage))
        {
            if (!_voiceTrackSettings.Languages.Any(item =>
                    string.Equals(item, targetLanguage, StringComparison.OrdinalIgnoreCase)))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "语种已经不在了",
                    $"「{targetLanguage}」不在项目的语种列表里，请刷新文本分区后再试。");
                return;
            }

            // 语种是项目级偏好（语音页读同一份），写盘后语音页下次进来就是它。
            if (!string.Equals(
                    targetLanguage,
                    _voiceTrackSettings.GetActiveLanguage(),
                    StringComparison.OrdinalIgnoreCase))
            {
                _voiceTrackSettings.ActiveLanguage = targetLanguage;
                _voiceTrackSettingsStore.Write(project, _voiceTrackSettings);
                AppendLog(LogKind.Info, $"[文本] 语音设置目标语种切到「{targetLanguage}」");
            }
        }

        // 映射不在这里重读：进分区时已经读过一次，而且**页面拿的是同一个实例**
        //（语音标识就是靠它判 ✅ 的）。这里再读会换一个新对象，页面那份立刻变成旧的，
        // 设置完语音 ✅ 也不会亮。
        var language = _voiceTrackSettings.GetActiveLanguage();
        var isReplacing = !string.IsNullOrWhiteSpace(_projectVoiceMapState.GetPath(textRow.Id, language));

        if (await ImportVoiceIntoRowAsync(textRow, rowCount, selectedPath))
        {
            // 刚落地一个文件：存在性缓存作废，✅ 和统计跟着刷新。
            _textTableVoiceExistsCache.Clear();

            // 标识开着的话切到刚设置的语种：选择的语种和眼前看到的 ✅ 保持一致。
            if (!string.IsNullOrWhiteSpace(targetLanguage))
            {
                TextTableHost.ShowVoiceIndicatorLanguage(language);
            }

            TextTableHost.RefreshVoiceState();

            ShowFloatingTip(
                InfoBarSeverity.Success,
                isReplacing ? "语音已更换" : "语音已设置",
                $"{chapter.Code} 第 {row.RowName} 句 · {language} · {Path.GetFileName(selectedPath)}");
        }
    }

    /// <summary>
    /// 文本页改了一行的正文。
    ///
    /// 编辑器内存里如果还压着同一章的旧文档，必须让它重新读盘 ——
    /// 否则它下一次保存会把这次修改盖掉（这是最容易"改了又没了"的一条路）。
    /// </summary>
    private void TextTablePage_TextSaved(object? sender, string chapterCode)
    {
        AppendLog(LogKind.User, $"[文本] 修改正文：{chapterCode}");

        if (_currentStoryChapter is not { } current ||
            !string.Equals(current.Code, chapterCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            LoadStoryDocument(current);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "剧情编辑器同步失败",
                "文本已经保存，但编辑器内存里的旧文档没能换新；先不要回编辑器保存这一章，先看 Log。",
                error,
                "文本分区修改后重载剧情编辑器文档失败");
            return;
        }

        // 撤销栈里的快照对应的是改之前的文档，文档都换了就别留着 —— 留着会撤回到对不上的状态。
        ClearStoryUndoStack();
        _storyEditorViewModel.SaveStatusText = "文本分区改过这一章，已重新载入";
    }
}
