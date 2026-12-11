using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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

        _ = LoadTextTableAndShowAsync();
    }

    private async Task LoadTextTableAndShowAsync()
    {
        var totalWatch = Stopwatch.StartNew();

        // ⚠️ 先 flush 再读盘：编辑器压着 900ms 防抖的未保存修改，
        // 不先落盘的话表格读到的是旧文本，用户在表格里改完再回编辑器会发现"改了又变回去"。
        await _storySaveCoordinator.FlushAsync();
        var flushMilliseconds = totalWatch.ElapsedMilliseconds;

        if (_currentProject is not { } project)
        {
            return;
        }

        var chapters = _projectWorkspaceService.GetChapters(project);
        var chaptersMilliseconds = totalWatch.ElapsedMilliseconds - flushMilliseconds;

        // 备份服务要传进去：批量替换动手前会给每一章做一份备份（撤销靠它）。
        _textTableService ??= new TextTableService(_storyDocumentRepository, _folderBackupService);

        // 说话人染色：这份目录读一次就够（和语音页共用同一套判断）。
        if (_speakerDirectory.Count == 0)
        {
            _speakerDirectory = BuildSpeakerDirectory();
        }

        var speakerMilliseconds =
            totalWatch.ElapsedMilliseconds - flushMilliseconds - chaptersMilliseconds;

        // 画刷缓存跟着目录一起换：角色改过颜色的话，这次进来要拿到新的。
        _textTableSpeakerBrushCache.Clear();

        TextTableHost.ProjectWorkspaceService = _projectWorkspaceService;
        TextTableHost.HostWindow = this;

        var initializeWatch = Stopwatch.StartNew();
        TextTableHost.Initialize(
            project,
            chapters,
            _textTableService,
            PickTextTableChapterCode(),
            ResolveTextTableSpeakerBrush);
        var initializeMilliseconds = initializeWatch.ElapsedMilliseconds;

        EnsureTextTableHandlers();
        ShowShellPage(TextTableHost);
        SelectShellNavigationItemByModule(ToolboxModuleKey.Text);
        PlayPageEntrance(TextTableHost);

        // 「读数」= 读当前章 JSON + 起铺表（分帧那段的耗时由页面自己写一行）。
        AppendLog(
            LogKind.Info,
            $"[性能] 打开文本分区：{totalWatch.ElapsedMilliseconds} ms（flush {flushMilliseconds} / 章节 {chaptersMilliseconds} / 角色目录 {speakerMilliseconds} / 读数 {initializeMilliseconds}）");
    }

    /// <summary>
    /// 这次进来该显示哪一章：**剧情编辑器当前那一章优先**，其次才是记忆。
    ///
    /// 「优先当前章」是因为用户 2026-12-08 的要求是"和剧情编辑器章节保持一致，方便来回切换"：
    /// 刚在编辑器里改到 M3，点「文本」就该看到 M3，而不是上次在文本页停的某一章。
    /// </summary>
    private string? PickTextTableChapterCode()
    {
        if (_currentStoryChapter is { } current && !string.IsNullOrWhiteSpace(current.Code))
        {
            return current.Code;
        }

        return ReadProjectViewState().StoryChapterCode;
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

        UpdateProjectViewState(state => state.StoryChapterCode = chapterCode);
        AppendLog(LogKind.User, $"[文本] 切到章节：{chapterCode}");
    }

    /// <summary>「在编辑器中打开这一句」：打开那一章并定位到这一行（认 StableId，不认行号）。</summary>
    private async void TextTablePage_OpenRowRequested(object? sender, TextTableRow row)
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

        try
        {
            await ShowStoryEditorPageAsync(chapter);

            // ⚠️ 左栏必须跟着切到「剧情」。
            // ShowStoryEditorPageAsync 只换页面，不动导航选中项 —— 不补这一下，
            // 左栏还亮着「文本」而正文已经是剧情编辑器（用户 2026-12-08 截图）。
            SyncNavigationToStoryEditor();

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
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打开章节失败", error.Message);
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

        LoadStoryDocument(current);
        // 撤销栈里的快照对应的是改之前的文档，文档都换了就别留着 —— 留着会撤回到对不上的状态。
        ClearStoryUndoStack();
        _storyEditorViewModel.SaveStatusText = "文本分区改过这一章，已重新载入";
    }
}
