using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Playback;
using Windows.Storage.Pickers;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 改名或复制出新工作文件后，把已有响度结果同步到新文件名上，避免重新测量。
        /// 旧文件仍被其它行引用时保留旧条目的缓存与单元格键。
        /// </summary>
        private void CarryVoiceLoudnessToRenamedFile(
            string oldPath,
            string newPath,
            bool keepOldNameForOtherRows)
        {
            var oldName = Path.GetFileName(oldPath);
            var newName = Path.GetFileName(newPath);
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) ||
                string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_chapterVoiceLoudness.Remove(oldName, out var measured))
            {
                _chapterVoiceLoudness[newName] = measured with { SourcePath = newPath };
                if (keepOldNameForOtherRows)
                {
                    _chapterVoiceLoudness[oldName] = measured;
                }

                WriteVoiceLoudnessCache(GetCurrentChapterVoiceFiles(), VoiceLoudnessPreset.GameDialogue);
            }

            if (keepOldNameForOtherRows)
            {
                return;
            }

            // 原文件已改名时，所有引用该文件的 DB 单元格都要切到新文件名。
            var touched = false;
            foreach (var key in _voiceDbCells.Keys.ToList())
            {
                var cell = _voiceDbCells[key];
                if (string.Equals(cell.FileName, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    _voiceDbCells[key] = cell with { FileName = newName };
                    touched = true;
                }
            }

            if (touched)
            {
                UpdateVoiceDbCells();
            }
        }

        /// <summary>
        /// 把映射表里指向 <paramref name="oldPath"/> 的条目改到 <paramref name="newPath"/>。
        /// 改名不同步映射，等于把那一行的语音"弄丢" —— 重启后就找不回来了。
        /// </summary>
        private void UpdateVoiceMapPath(string oldPath, string newPath)
        {
            var oldName = Path.GetFileName(oldPath);
            foreach (var (rowId, language, current) in _projectVoiceMapState.EnumeratePaths().ToList())
            {
                if (string.IsNullOrWhiteSpace(current))
                {
                    continue;
                }

                // 内存里的映射在读入时已经解析成绝对路径（见 ProjectTextDataService.ResolveVoiceMapPaths），
                // 所以先直接比全路径；再退一步比"同目录 + 同名"，兜住分隔符/大小写的差异。
                var samePath = string.Equals(
                    current, oldPath, StringComparison.OrdinalIgnoreCase);
                var sameNameInSameFolder =
                    string.Equals(Path.GetFileName(current), oldName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(
                        Path.GetDirectoryName(Path.GetFullPath(current)),
                        Path.GetDirectoryName(Path.GetFullPath(oldPath)),
                        StringComparison.OrdinalIgnoreCase);

                if (samePath || sameNameInSameFolder)
                {
                    _projectVoiceMapState.SetPath(rowId, language, newPath);
                }
            }
        }

        /// <summary>
        /// 「在编辑器中打开」：跳到剧情编辑器，并**定位到这一句**。
        ///
        /// 用途是"听着不对 → 立刻回去改台词"，省掉「切页 → 找章节 → 翻行」三步。
        /// 定位优先用 StableId（行内容可以改、Id 不变），找不到再提示，不做模糊匹配 ——
        /// 猜错行比不跳更糟：用户会以为改错了地方。
        /// </summary>
        private async Task OpenProjectTextRowInStoryEditorAsync(ProjectTextRow row)
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            var chapter = _selectedTextToolChapter;
            try
            {
                await ShowStoryEditorPageAsync(chapter);

                // 左栏跟到「剧情」由 ShowShellPage 一并处理。

                var index = _storyRows.FindIndex(item =>
                    string.Equals(item.StableId, row.StableRowId, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "没定位到那一句",
                        $"「{chapter.Code}」里找不到对应行（表格可能被改过）。已打开编辑器，请手动翻一下。");
                    return;
                }

                NavigateToStoryRow(index, rebuildPersistentState: true);
                AppendLog(
                    LogKind.User,
                    $"从语音页打开剧情编辑器：{chapter.Code} / {row.StableRowId}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "打开编辑器失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "从语音页打开剧情编辑器失败");
            }
        }

        /// <summary>
        /// 「定位文件」：在资源管理器里**选中**这条语音（不是只打开文件夹）。
        /// 找不到文件就说清楚，不弹一个空窗口让人自己找。
        /// </summary>
        private void RevealProjectVoiceFile(ProjectTextRow row)
        {
            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可定位的文件", "这一行还没有有效的语音文件。");
                return;
            }

            if (!ShellRevealService.TryRevealFile(voicePath, out var revealError))
            {
                ShowFloatingTip(InfoBarSeverity.Error, "打开资源管理器失败", voicePath, revealError, "定位语音文件失败");
                return;
            }

            AppendLog(LogKind.User, $"定位语音文件：{Path.GetFileName(voicePath)}");
        }

        /// <summary>按菜单标识取当前配置的外部音频编辑器路径；空串 = 还没在整体设置里配置。</summary>
        private string ResolveAudioEditorPath(string? editorTag) => editorTag switch
        {
            "soundcraft" => Settings.AudioSoundCraftEditorPath,
            "audition" => Settings.AudioAuditionEditorPath,
            _ => string.Empty
        };

        /// <summary>
        /// 用指定的外部编辑器打开这一行的语音。
        ///
        /// 编辑器由调用方给（右键「编辑音频 → Adobe Audition / SoundCraft」）：
        /// 语音默认用 SoundCraft，需要精细处理（频谱修复、批量效果）时用 AU。
        /// </summary>
        private void EditProjectVoiceAudio(ProjectTextRow row, string editorTag)
        {
            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可编辑的语音", "这一行还没有有效的语音文件。");
                return;
            }

            if (IsVoiceFileLocked(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再编辑音频。");
                return;
            }

            OpenInExternalAudioEditor(voicePath, ResolveAudioEditorPath(editorTag));
        }

        /// <summary>用外部音频编辑器打开一条音频；语音页与素材库音频详情共用此入口。</summary>
        private void OpenInExternalAudioEditor(string audioPath, string editorPath)
        {
            if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可编辑的音频", audioPath);
                return;
            }

            if (string.IsNullOrWhiteSpace(editorPath) || !File.Exists(editorPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "外部音频编辑器不可用",
                    string.IsNullOrWhiteSpace(editorPath)
                        ? "还没有连结这个编辑器。请到「整体设置 → 工具连结」选择它的安装文件夹。"
                        : $"路径不存在：{editorPath}{Environment.NewLine}"
                            + "请到「整体设置 → 工具连结」重新选择安装文件夹。");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = editorPath,
                    // UseShellExecute=true 时不能用 ArgumentList，只能自己拼引号；
                    // 路径里常有空格，这一层引号不能省。
                    Arguments = $"\"{audioPath}\"",
                    UseShellExecute = true
                });

                AppendLog(
                    LogKind.User,
                    $"用外部编辑器打开音频：{Path.GetFileName(audioPath)}（{Path.GetFileName(editorPath)}）");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "打开编辑器失败",
                    editorPath,
                    error,
                    $"打开外部音频编辑器失败：{Path.GetFileName(audioPath)}");
            }
        }

        /// <summary>把原始版复制回工作文件，并作废旧响度结论与跳过记录。</summary>
        /// <param name="skipConfirm">批量操作时为 true，确认框由调用方统一弹出。</param>
        private async Task RestoreProjectVoiceOriginalAsync(ProjectTextRow row, bool skipConfirm = false)
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可还原的语音", "这一行还没有有效的语音文件。");
                return;
            }

            if (IsVoiceFileLocked(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再还原最初版。");
                return;
            }

            if (!_voiceOriginalArchive.HasOriginal(
                _currentProject, _selectedTextToolChapter.Code, VoiceLanguage, voicePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "这条语音没有原始版",
                    "它是在原始版机制之前导入的。下次点「规整语音」会自动把当前状态补存成原始版。");
                return;
            }

            if (!skipConfirm)
            {
                var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                    "还原最初版",
                    $"把「{Path.GetFileName(voicePath)}」还原成导入时的原始版本？\n"
                    + "当前的响度处理结果会被覆盖（文件名、备注、映射都不变）。",
                    "还原",
                    "取消"));
                if (!confirmed)
                {
                    return;
                }
            }

            StopProjectVoicePreview();
            try
            {
                if (!_voiceOriginalArchive.TryRestore(
                    _currentProject, _selectedTextToolChapter.Code, VoiceLanguage, voicePath))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "还原失败", "原始版文件已经不在了。");
                    return;
                }

                var restoredName = Path.GetFileName(voicePath);
                InvalidateVoiceFormatScanCache();
                _chapterVoiceLoudness.Remove(restoredName);
                // 还原等于"这条又能修了"：必须解除拉黑，否则「规整语音」会一直是灰的。
                SetVoiceNormalizeBlocked(voicePath, false);
                UpdateVoiceDbCells();
                UpdateVoiceNormalizeButtonsState();
                if (skipConfirm)
                {
                    AppendLog(LogKind.User, $"已还原语音原始版：{Path.GetFileName(voicePath)}");
                }
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已还原为最初版",
                    $"{Path.GetFileName(voicePath)}，重新点「检查DB规范」可刷新 DB 列。");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "还原失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"还原语音原始版失败：{Path.GetFileName(voicePath)}");
            }
        }

        /// <summary>
        /// 这一行在**别的语种**里已经配好的语音（文件真实存在的那些）。
        ///
        /// 「从其他语种复制」拿它当来源列表，也用来判断菜单项能不能点。
        /// </summary>
        private List<(string Language, string Path)> GetVoiceSourcesInOtherLanguages(string rowId)
        {
            var sources = new List<(string Language, string Path)>();
            foreach (var (id, language, path) in _projectVoiceMapState.EnumeratePaths())
            {
                if (!string.Equals(id, rowId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(language, VoiceLanguage, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(path))
                {
                    continue;
                }

                sources.Add((language, path));
            }

            return sources;
        }

        /// <summary>把这一行在别的语种的语音复制到当前语种，复用导入流程完成命名、归档与刷新。</summary>
        private async Task CopyVoiceFromOtherLanguageAsync(ProjectTextRow row, int rowCount)
        {
            if (_currentProject is null)
            {
                return;
            }

            var sources = GetVoiceSourcesInOtherLanguages(row.Id);
            if (sources.Count == 0)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "别的语种也没有这条语音",
                    "这一行在当前语种和其它语种里都还没配语音。");
                return;
            }

            (string Language, string Path) source;
            if (sources.Count == 1)
            {
                // 只有一个来源就别弹窗：多一次选择只是多一次点击。
                source = sources[0];
            }
            else
            {
                // 选择结果可能为 null，因此使用路径字符串而非值类型元组。
                var selectedPath = await _dialogService.SelectAsync(
                    new SelectionDialogRequest<string>(
                        "从其他语种复制",
                        "这一行在下面这些语种里已经有语音，选一个复制到当前语种。",
                        sources
                            .Select(item => new SelectionDialogItem<string>(
                                $"{item.Language} · {Path.GetFileName(item.Path)}",
                                item.Path))
                            .ToList(),
                        "复制",
                        "取消",
                        460,
                        360,
                        path => FileSystemUtility.PathsEqual(path, sources[0].Path)));
                if (string.IsNullOrWhiteSpace(selectedPath))
                {
                    return;
                }

                source = sources.First(item =>
                    string.Equals(item.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
            }

            // 当前语种已经有语音时，复制等于覆盖 —— 说清楚再动手。
            var existing = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (IsVoiceFileLocked(existing))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "语音文件已锁定",
                    "先解除文件锁，再替换当前语种的语音。");
                return;
            }

            if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing))
            {
                var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                    "覆盖当前语种的语音？",
                    $"这一行在「{VoiceLanguage}」已经有语音（{Path.GetFileName(existing)}）。\n"
                    + $"继续会把「{source.Language}」的那份复制过来覆盖它。",
                    "覆盖",
                    "取消"));
                if (!confirmed)
                {
                    return;
                }
            }

            if (!await ImportVoiceIntoRowAsync(row, rowCount, source.Path))
            {
                return;
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已从其他语种复制",
                $"{source.Language} → {VoiceLanguage}：{Path.GetFileName(source.Path)}");
        }

        /// <summary>把一份音频设为某一行的语音；点击选择与拖放共用此路径，保证格式转换、归档、映射与刷新一致。</summary>
        private async Task<bool> ImportVoiceIntoRowAsync(ProjectTextRow row, int rowCount, string sourcePath)
        {
            if (_currentProject is null)
            {
                return false;
            }

            var existingVoicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (IsVoiceFileLocked(existingVoicePath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "语音文件已锁定",
                    $"{Path.GetFileName(existingVoicePath)} 已锁定；先解除文件锁再更换。");
                AppendLog(LogKind.Info, $"文件锁拦截更换语音：{row.Id}（{VoiceLanguage}）");
                return false;
            }

            var isReplacing = !string.IsNullOrWhiteSpace(existingVoicePath);

            try
            {
                // 统一规格 wav 直接复制；其它格式才需要转码并解析 ffmpeg。
                string? importFfmpegPath = null;
                if (!VoiceAudioFormat.IsCanonicalWav(sourcePath))
                {
                    importFfmpegPath = await ResolveFfmpegPathAsync();
                    if (importFfmpegPath is null)
                    {
                        return false;
                    }
                }

                var importedPath = _projectVoiceAssetService.ImportVoice(
                    _currentProject, row, rowCount, sourcePath, _projectVoiceMapState, VoiceLanguage, importFfmpegPath);
                _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);
                TouchProjectLastEditedAt(_currentProject);
                InvalidateVoiceFormatScanCache();
                _voiceFileExistenceCache[Path.GetFullPath(importedPath)] = true;

                if (_voiceButtons.TryGetValue(row.Id, out var button))
                {
                    UpdateProjectVoiceButton(button, importedPath);
                }

                if (_voicePreviewButtons.TryGetValue(row.Id, out var previewButton))
                {
                    UpdateProjectVoicePreviewButton(previewButton, importedPath);
                }

                RebindVoiceDbCell(row.Id, importedPath);

                AppendLog(
                    LogKind.Info,
                    $"{(isReplacing ? "更换" : "设置")}语音文件：{row.Id} <- {Path.GetFileName(sourcePath)}");
                return true;
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    isReplacing ? "语音文件更换失败" : "语音文件设置失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"{(isReplacing ? "更换" : "设置")}语音文件失败：{row.Id}");
                return false;
            }
        }

        /// <summary>
        /// 处理拖入的音频：1 个直接设给目标行；多个从目标行起按当前筛选后的显示顺序依次落位。
        /// </summary>
        private async Task HandleVoiceFilesDroppedAsync(
            ProjectTextRow row,
            int rowCount,
            IReadOnlyList<string> files)
        {
            if (files.Count == 1)
            {
                if (!await ImportVoiceIntoRowAsync(row, rowCount, files[0]))
                {
                    return;
                }

                // 落定：先收掉其它行的线，只留这一条。
                HideAllVoiceProgressBarsExcept(row.Id);

                if (_voiceTrackSettings.PlayAfterDropImport)
                {
                    // 播一遍：绿条跟着走，播完自然停在满格 —— 和"点试听"完全一致。
                    await PlayVoicePreviewFromStartAsync(row);
                }
                else
                {
                    // 不播：线直接变绿，标识"这条已经设好了"。
                    MarkVoiceProgressComplete(row.Id);
                }

                ShowFloatingTip(InfoBarSeverity.Success, "语音已设置", Path.GetFileName(files[0]));
                return;
            }

            var visible = _visibleVoiceRows;
            var startIndex = visible.FindIndex(item => string.Equals(item.Id, row.Id, StringComparison.Ordinal));
            if (startIndex < 0)
            {
                startIndex = 0;
            }

            var slot = startIndex;
            var placed = 0;
            var failed = 0;
            var overflow = 0;
            var lockedSkipped = 0;

            foreach (var file in files)
            {
                if (slot >= visible.Count)
                {
                    overflow++;
                    continue;
                }

                // 每个文件都占一个位置：失败也往下走，
                // 否则"中间错一条、后面全体错位"更难查。
                var target = visible[slot];
                slot++;

                if (IsVoiceRowLocked(target))
                {
                    lockedSkipped++;
                    continue;
                }

                if (await ImportVoiceIntoRowAsync(target, rowCount, file))
                {
                    placed++;
                }
                else
                {
                    failed++;
                }
            }

            // 落定后只留一条线，而且只处理**拖到的那一行** —— 它才是这次操作的落点。
            // 二十条全绿会把"刚才听的是哪条"这个信号淹掉。
            if (placed > 0 && VoiceRowHasFile(row.Id))
            {
                HideAllVoiceProgressBarsExcept(row.Id);

                if (_voiceTrackSettings.PlayAfterDropImport)
                {
                    await PlayVoicePreviewFromStartAsync(row);
                }
                else
                {
                    MarkVoiceProgressComplete(row.Id);
                }
            }
            else
            {
                // 一条都没落成 / 落点那行没文件：把悬停时的白条收掉，别留个空壳。
                HideVoiceProgressBar(row.Id);
            }

            var message = $"从当前行起，按显示顺序设置 {placed} 条";
            if (failed > 0)
            {
                message += $"；{failed} 条导入失败（详见 Log）";
            }

            if (overflow > 0)
            {
                message += $"；{overflow} 个文件超出列表末尾没放下";
            }
            if (lockedSkipped > 0)
            {
                message += $"；{lockedSkipped} 条已锁定跳过";
            }

            ShowFloatingTip(
                failed > 0 || overflow > 0 || lockedSkipped > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                failed > 0 || overflow > 0 || lockedSkipped > 0 ? "批量导入完成（有未落位的）" : "批量导入完成",
                message,
                logMessage: $"拖放批量导入（{_selectedTextToolChapter?.Code}）：{message}");
        }

        private async Task SetProjectVoiceRemarkAsync(
            ProjectTextRow row,
            int rowCount,
            Button? button = null,
            Button? previewButton = null)
        {
            if (_currentProject is null)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "没有可修改的语音", "请先为这一行选择 wav 语音文件。");
                return;
            }

            if (IsVoiceFileLocked(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再更改备注。");
                return;
            }

            // 预览按实际命名规则生成：Vo-02-备注.wav。
            var voiceKey = ProjectVoiceAssetService.GetVoiceRowKey(voicePath);
            var remarkInput = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                "更改语音备注",
                ProjectVoiceAssetService.ParseRemark(voicePath),
                remark => string.IsNullOrWhiteSpace(remark)
                    ? $"{voiceKey}{Path.GetExtension(voicePath)}"
                    : $"{voiceKey}-{remark}{Path.GetExtension(voicePath)}",
                "例如：NoS3",
                "例如：不要S3");
            if (remarkInput is null)
            {
                return;
            }

            string updatedPath;
            try
            {
                updatedPath = _projectVoiceAssetService.UpdateRemark(
                    _currentProject,
                    row,
                    rowCount,
                    remarkInput,
                    _projectVoiceMapState,
                    VoiceLanguage);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "更改语音备注失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"更改语音备注失败：{Path.GetFileName(voicePath)}");
                return;
            }
            InvalidateVoiceFormatScanCache();

            // 改名或复制新文件后，把响度缓存同步到新文件名；被其它行共用时保留旧条目。
            var stillShared = _projectVoiceMapState.EnumeratePaths().Any(pair =>
                !(string.Equals(pair.RowId, row.Id, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(pair.Language, VoiceLanguage, StringComparison.OrdinalIgnoreCase)) &&
                FileSystemUtility.PathsEqual(pair.Path, voicePath));
            CarryVoiceLoudnessToRenamedFile(voicePath, updatedPath, stillShared);
            _voiceDenoiseCacheService.RenameDenoised(
                _currentProject, row.ChapterCode, VoiceLanguage, voicePath, updatedPath, stillShared);

            _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);
            TouchProjectLastEditedAt(_currentProject);
            if (button is not null)
            {
                if (_voiceButtons.TryGetValue(row.Id, out var currentButton))
                {
                    UpdateProjectVoiceButton(currentButton, updatedPath);
                }
                if (_voicePreviewButtons.TryGetValue(row.Id, out var currentPreviewButton))
                {
                    UpdateProjectVoicePreviewButton(currentPreviewButton, updatedPath);
                }

                // 改名后单元格的查询键也要跟着换，否则这一行立刻变横线。
                RebindVoiceDbCell(row.Id, updatedPath);
            }
            else
            {
                RefreshProjectTextToolPage();
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "语音备注已保存",
                Path.GetFileName(updatedPath),
                logMessage: $"已更改语音备注：{Path.GetFileName(updatedPath)}");
        }

        /// <param name="skipConfirm">批量操作时为 true，确认框由调用方统一弹出，且不逐条刷新页面。</param>
        private async Task RemoveProjectVoiceAsync(
            ProjectTextRow row,
            Button? button = null,
            Button? previewButton = null,
            bool skipConfirm = false)
        {
            if (_currentProject is null)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath))
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "没有可移除的语音", "这一行还没有设置语音文件。");
                return;
            }

            if (IsVoiceFileLocked(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再移除语音。");
                return;
            }

            if (!skipConfirm)
            {
                var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                    "移除语音映射",
                    $"确定移除 {Path.GetFileName(voicePath)} 吗？项目 Voice 文件夹中的对应文件也会删除。",
                    "移除",
                    "取消",
                    PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
                if (!confirmed)
                {
                    return;
                }
            }

            string? removedPath;
            try
            {
                removedPath = _projectVoiceAssetService.RemoveVoice(
                    _currentProject, row, _projectVoiceMapState, VoiceLanguage);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "移除语音失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"移除语音失败：{Path.GetFileName(voicePath)}");
                return;
            }
            InvalidateVoiceFormatScanCache();
            StopProjectVoicePreview();
            _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);
            TouchProjectLastEditedAt(_currentProject);
            if (button is not null)
            {
                if (_voiceButtons.TryGetValue(row.Id, out var currentButton))
                {
                    UpdateProjectVoiceButton(currentButton, string.Empty);
                }
                // 移除后清掉查询键，别让那一行继续挂着上一条的数字。
                RebindVoiceDbCell(row.Id, string.Empty);
                if (_voicePreviewButtons.TryGetValue(row.Id, out var currentPreviewButton))
                {
                    UpdateProjectVoicePreviewButton(currentPreviewButton, string.Empty);
                }
            }
            else if (!skipConfirm)
            {
                RefreshProjectTextToolPage();
            }

            if (skipConfirm)
            {
                // 批量：逐条弹提示会刷屏，调用方最后统一给一条。
                AppendLog(LogKind.Info, $"已移除语音映射：{Path.GetFileName(removedPath ?? voicePath)}");
                return;
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "语音文件已移除",
                Path.GetFileName(removedPath ?? voicePath),
                logMessage: $"已移除语音映射：{Path.GetFileName(removedPath ?? voicePath)}");
        }

        /// <summary>
        /// 切换某个语音文件的「文件锁」：锁定后的 wav 不参与任何改动
        ///（改名 / 替换 / 移除 / 规整 / 格式统一 / 去噪 / 影视化 / 还原全部跳过）。
        /// 锁集合单独写 Tools/voice-locks.json，不碰语音映射表。
        /// </summary>
        private void SetProjectVoiceFileLocked(ProjectTextRow row, bool locked)
        {
            if (_currentProject is not { } project)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可锁定的语音", "这一行还没有设置语音文件。");
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(voicePath);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "不能锁定这个语音", "语音路径无效。");
                return;
            }

            if (locked && !File.Exists(fullPath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可锁定的语音文件", "语音文件已经不在了。");
                return;
            }

            // 以磁盘现状与当前页内存状态取并集再改一条，避免覆盖其它实例 / 导入刚写入的锁。
            var updated = _voiceFileLockStore.Read(project);
            updated.UnionWith(_lockedVoiceFiles);
            var changed = locked ? updated.Add(fullPath) : updated.Remove(fullPath);
            if (changed && !_voiceFileLockStore.Write(project, updated))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "文件锁保存失败",
                    "文件锁状态没有改变；详情已写入 Log。");
                return;
            }

            _lockedVoiceFiles.Clear();
            foreach (var path in updated)
            {
                _lockedVoiceFiles.Add(path);
            }

            if (changed)
            {
                TouchProjectLastEditedAt(project);
            }
            InvalidateVoiceFormatScanOnly();
            UpdateVoiceNormalizeButtonsState();

            // 右键菜单 / 悬浮提示都要按新状态重画；不重铺表格（保住滚动位置）。
            foreach (var (rowId, button) in _voiceButtons)
            {
                if (_projectVoiceMapState.GetPath(rowId, VoiceLanguage) is { } mappedPath)
                {
                    UpdateProjectVoiceButton(button, mappedPath);
                }
            }

            var fileName = Path.GetFileName(fullPath);
            ShowFloatingTip(
                InfoBarSeverity.Success,
                locked ? "文件已锁定" : "文件已解锁",
                locked
                    ? $"{fileName}：不参与规整 / 去噪 / 改名 / 移除 / 替换等任何变更"
                    : fileName,
                logMessage: $"{(locked ? "锁定" : "解锁")}语音文件：{fileName}");
        }

    }
}
