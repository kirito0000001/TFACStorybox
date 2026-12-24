using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace GalExcleTools;

public sealed partial class MainWindow
{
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
}
