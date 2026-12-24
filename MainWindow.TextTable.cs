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
