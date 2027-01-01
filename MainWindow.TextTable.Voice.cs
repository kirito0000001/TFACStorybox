using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 右键「打开 → 语音」：先 flush 当前修改，只重载这一章，清掉语音页的筛选 / 批量状态，
    /// 打开语音页并请求定位到该行。
    /// </summary>
    private async void TextTablePage_OpenVoiceRequested(object? sender, TextTableRow row)
    {
        AppendLog(LogKind.User, $"[文本] 打开语音：{row.ChapterCode} 第 {row.RowName} 句");
        try
        {
            await OpenVoiceToolForTextTableRowAsync(row);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, $"[文本] 打开语音页失败：{row.Key}", error);
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打开语音页失败",
                error.Message,
                error,
                "从文本分区打开语音页失败");
        }
    }

    /// <summary>右键「设置语音」：给指定行挂 wav，不切换页面。</summary>
    private async void TextTablePage_SetVoiceRequested(object? sender, TextVoiceSetRequest request)
    {
        var languageLabel = string.IsNullOrWhiteSpace(request.Language) ? "按当前规则" : request.Language;
        AppendLog(LogKind.User, $"[文本] 设置语音：{request.Row.Key}（{languageLabel}）");
        try
        {
            await SetVoiceForTextTableRowAsync(request.Row, request.Language);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, $"[文本] 设置语音失败：{request.Row.Key}", error);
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

        LoadVoiceFileLocks(project);

        var chapter = FindTextTableChapter(project, row.ChapterCode);
        if (chapter is null)
        {
            AppendLog(LogKind.Warning, $"[文本] 打开语音失败：章节已不存在（{row.ChapterCode}）");
            ShowFloatingTip(InfoBarSeverity.Warning, "章节已经不在了", row.ChapterCode);
            return;
        }

        // StableId 为空时按 id 定位会落到同章第一条空 id 的行上，不能猜测。
        if (string.IsNullOrWhiteSpace(row.StableRowId))
        {
            AppendLog(LogKind.Warning, $"[文本] 打开语音失败：该行没有 StableId（{row.Key}）");
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这一句还不能定位",
                "它没有稳定行号（老数据），先保存一次这一章再试。");
            return;
        }

        // 语音页从磁盘读取章节文档，先等剧情编辑器把待保存修改写完。
        await _storySaveCoordinator.FlushAsync();

        // 只重载这一章：语音页要按 StableId 找它，其余章节沿用已有行与指纹。
        await ReloadProjectTextRowsForChapterAsync(chapter);

        // 清掉语音页上一次留下的筛选 / 批量状态，避免目标行被筛掉或点击变成批量选中。
        _voiceRowFilter = VoiceRowFilter.All;
        _voiceRowFilterSpeaker = null;
        ExitVoiceBatchMode();

        // 不是从剧情编辑器来的：语音页返回时回章节卡页，不回编辑器。
        _textToolStoryReturnChapter = null;
        _textToolStoryReturnStableId = null;
        _pendingVoiceLocateTextRowId = null;

        OpenProjectTextTool(
            ProjectTextToolMode.Voice,
            chapter,
            fromStoryEditor: false,
            restoreViewState: false);

        // 目标行已铺出时立即定位；尚未铺出时先挂 pending，由语音页铺完后继续定位。
        var targetId = ProjectTextDataService.BuildStableTextRowId(chapter.Code, row.StableRowId);
        if (!_projectTextRows.Any(item => string.Equals(item.Id, targetId, StringComparison.OrdinalIgnoreCase)))
        {
            AppendLog(LogKind.Warning, $"[文本] 打开语音：目标行没有正文，未定位（{row.Key}）");
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没定位到这一句",
                "这一句没有正文或还没保存，语音页里没有对应行。");
            return;
        }

        _pendingVoiceLocateTextRowId = targetId;
        // 页面还挂在后台读取时，等 RefreshProjectTextToolPage 把行列表就位后再定位；
        // 已经就位（指纹命中、无需再读盘）则直接走同一套定位入口。
        if (_projectTextToolLoading)
        {
            AppendLog(LogKind.Info, $"[文本] 打开语音：等待语音页铺出目标行（{row.Key}）");
        }
        else
        {
            TryLocatePendingVoiceRow();
        }
    }

    /// <summary>
    /// 给文本分区的一行挂语音：复用语音页的导入路径，保证命名、转码、归档与映射一致。
    /// 语音映射键和文件序号规则由语音页行模型决定，因此先按 StableId 找到对应的 ProjectTextRow。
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

        var chapter = FindTextTableChapter(project, row.ChapterCode);
        if (chapter is null)
        {
            AppendLog(LogKind.Warning, $"[文本] 设置语音失败：章节已不存在（{row.ChapterCode}）");
            ShowFloatingTip(InfoBarSeverity.Warning, "章节已经不在了", row.ChapterCode);
            return;
        }

        if (string.IsNullOrWhiteSpace(row.StableRowId))
        {
            AppendLog(LogKind.Warning, $"[文本] 设置语音失败：该行没有 StableId（{row.Key}）");
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这一句还不能挂语音",
                "它没有稳定行号（老数据），先保存一次这一章再试。");
            return;
        }

        await _storySaveCoordinator.FlushAsync();

        // 语音页可能还没打开过：_projectTextRows 里没有这一章，先只把这一章读进来。
        await ReloadProjectTextRowsForChapterAsync(chapter);

        var textRow = _projectTextRows.FirstOrDefault(item =>
            string.Equals(item.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.StableRowId, row.StableRowId, StringComparison.OrdinalIgnoreCase));
        if (textRow is null)
        {
            AppendLog(LogKind.Warning, $"[文本] 设置语音失败：该行没有正文（{row.Key}）");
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
            AppendLog(LogKind.Info, $"[文本] 取消设置语音：{row.Key}");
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
                AppendLog(LogKind.Warning, $"[文本] 设置语音失败：语种不存在（{targetLanguage} / {row.Key}）");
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

        // 映射不在重读：页面持有的是进分区时读到的同一个实例，重新读会换成新对象，
        // 页面就看不到刚设置的结果。
        var language = _voiceTrackSettings.GetActiveLanguage();
        var existingVoicePath = _projectVoiceMapState.GetPath(textRow.Id, language);
        if (IsVoiceFileLocked(existingVoicePath))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "语音文件已锁定",
                "先解除文件锁再更换语音。");
            AppendLog(LogKind.Info, $"[文本] 设置语音被文件锁拦截：{row.Key}（{language}）");
            return;
        }

        var isReplacing = !string.IsNullOrWhiteSpace(existingVoicePath);

        if (await ImportVoiceIntoRowAsync(textRow, rowCount, selectedPath))
        {
            // 新文件已落地：清存在性缓存，刷新页面标记和统计。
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
            AppendLog(
                LogKind.User,
                $"[文本] 设置语音完成：{chapter.Code} 第 {row.RowName} 句 · {language} · {Path.GetFileName(selectedPath)}");
        }
    }
}
