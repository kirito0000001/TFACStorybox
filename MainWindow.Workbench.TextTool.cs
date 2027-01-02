using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async void OpenProjectTextTool(
            ProjectTextToolMode mode,
            ChapterInfo chapter,
            bool fromStoryEditor = false,
            bool restoreViewState = true)
        {
            if (_currentProject is null)
            {
                return;
            }

            // 当前正停在语音页时先记下筛选与滚动位置（例如切去本地化后再回来）。
            RememberProjectTextVoiceViewState();

            // 必须在本函数把 VoiceChapterCode 改成新章节之前读取，才能判断记录是不是这一章的。
            var savedVoiceViewState = mode == ProjectTextToolMode.Voice && restoreViewState
                ? ReadProjectViewState()
                : null;

            _workbenchReturnPage = WorkbenchReturnPage.ProjectTextTool;
            _textToolOpenedFromStoryEditor = fromStoryEditor;
            if (!fromStoryEditor)
            {
                // 从项目详情 / 会话恢复进来时，没有"回到剧情编辑器"的目标。
                _textToolStoryReturnChapter = null;
                _textToolStoryReturnStableId = null;
                _pendingVoiceLocateTextRowId = null;
            }

            _projectTextToolMode = mode;
            _selectedTextToolChapter = chapter;
            _selectedVoiceChapter = chapter;
            LoadVoiceTrackSettingsForCurrentChapter();
            AppendLog(
                LogKind.User,
                $"打开文本工具页（{(mode == ProjectTextToolMode.Voice ? "语音" : "本地化")}）：{chapter.Code}");
            // 记下各分区上次编辑的章节（语音/本地化分开记）+「停在详情层」，
            // 下次从左栏进来回到**同一层**；本地化顺带把语种记下来。
            UpdateProjectViewState(state =>
            {
                if (mode == ProjectTextToolMode.Voice)
                {
                    state.VoiceChapterCode = chapter.Code;
                    state.VoiceInDetail = true;
                    state.VoiceScriptOpen = false;
                }
                else
                {
                    state.LocalizationChapterCode = chapter.Code;
                    state.LocalizationLanguage = _selectedLocalizationLanguage;
                    state.LocalizationInDetail = true;
                }
            });
            ToolTipService.SetToolTip(
                ProjectTextToolBackButton,
                fromStoryEditor ? "返回剧情编辑器（回到刚才那一句）" : "返回项目");
            // 语音 / 本地化共用这一页：左栏按当前 mode 拨到各自的分区。
            ShowShellPage(
                ProjectTextToolPage,
                _projectTextToolMode == ProjectTextToolMode.Voice ? VoiceNavItem : LocalizationNavItem);
            // 同上：进了文本工具页就不算"停在章节卡页"了。
            _chapterBrowserMode = null;

            // 先显示占位再后台读取全项目文本；进页时清掉角色目录缓存。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;

            // 同一章从导航回来时恢复上次筛选；从剧情 / 文本页按本句定位跳转时强制全部行，
            // 否则旧筛选会把目标行挡住。滚动位置等列表铺完后再恢复。
            if (savedVoiceViewState is not null)
            {
                RestoreProjectTextVoiceViewState(savedVoiceViewState, chapter);
            }
            else
            {
                _voiceRowFilter = VoiceRowFilter.All;
                _voiceRowFilterSpeaker = null;
                _pendingVoiceScrollRestoreOffset = null;
            }

            ShowProjectTextToolLoadingState();
            PlayPageEntrance(ProjectTextToolPage);

            // 语音页的响度预填要读缓存 JSON + 逐个文件查大小 / 修改时间，慢盘上会卡百来毫秒；
            // 与后台读行并行预取，目标页显示占位期间 UI 线程不再被它阻塞。
            Task<VoiceLoudnessPrefillResult?>? voicePrefillTask = null;
            var prefillProjectPath = _currentProject?.Path;
            if (_projectTextToolMode == ProjectTextToolMode.Voice && _currentProject is { } prefillProject)
            {
                voicePrefillTask = StartVoiceLoudnessPrefillTask(prefillProject, chapter, VoiceLanguage);
            }

            if (!await LoadProjectTextRowsForToolAsync())
            {
                return;
            }

            // 读盘期间用户已经切到别的页面：这次别再动页面。
            if (ProjectTextToolPage.Visibility != Visibility.Visible)
            {
                return;
            }

            if (voicePrefillTask is not null &&
                !await AdoptVoiceLoudnessPrefillAsync(voicePrefillTask, prefillProjectPath))
            {
                return;
            }

            RefreshProjectTextToolPage();
        }

        /// <summary>数据读回前显示占位，不修改内存中的项目数据。</summary>
        private void ShowProjectTextToolLoadingState()
        {
            // 换代号：上一版还没铺完的批次停手，别往占位下面继续追加旧行。
            _projectTextRowRenderGeneration++;
            _projectTextToolLoading = true;
            _voiceFileExistenceCache.Clear();
            // 语音表先摘掉旧数据源：旧视觉在回收回调里按引用清理，不会误删新视图的登记。
            ProjectTextVoiceRepeater.ItemsSource = null;
            _voiceTableRenderLogPending = false;
            ClearVoiceLocateHighlight();
            ResetVoiceLoudnessColumnState();
            ResetProjectTextBrushCache();
            UpdateProjectTextToolTableVisibility();
            ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice
                ? "文本语音"
                : "文本本地化";
            if (_projectTextToolMode == ProjectTextToolMode.Voice)
            {
                ProjectTextVoiceHeaderHost.Children.Clear();
                ProjectTextToolTablePanel.Children.Clear();
                SetProjectTextVoicePlaceholder("正在读取项目文本…");
            }
            else
            {
                ProjectTextVoiceHeaderHost.Children.Clear();
                SetProjectTextVoicePlaceholder(null);
                ProjectTextToolTablePanel.Children.Clear();
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("正在读取项目文本…"));
            }
        }

        /// <summary>读取项目各章文本行、语音映射、文件锁与本地化数据；IO 与解析在后台完成。</summary>
        /// <returns>false 表示读取失败或项目已切换，调用方不要用半截数据铺行。</returns>
        /// <summary>章节文档指纹：只包含路径、长度与最后写入时间，用于判断内存行是否仍有效。</summary>
        private string BuildChapterTextRowsFingerprint(ProjectInfo project, ChapterInfo chapter)
        {
            var path = _storyDocumentRepository.GetDocumentPath(chapter);
            var info = new FileInfo(path);
            return $"{project.Path}|{chapter.Code}|{path}|"
                + $"{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}:{(info.Exists ? info.Length : 0)}";
        }

        private bool HasCurrentChapterTextFingerprints(ProjectInfo project, IReadOnlyList<ChapterInfo> chapters)
        {
            if (!string.Equals(_projectTextFingerprintProjectPath, project.Path, StringComparison.OrdinalIgnoreCase) ||
                _projectTextChapterFingerprints.Count != chapters.Count)
            {
                return false;
            }

            foreach (var chapter in chapters)
            {
                if (!_projectTextChapterFingerprints.TryGetValue(chapter.Code, out var fingerprint) ||
                    !string.Equals(fingerprint, BuildChapterTextRowsFingerprint(project, chapter), StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private void RememberChapterTextFingerprints(ProjectInfo project, IReadOnlyList<ChapterInfo> chapters)
        {
            _projectTextFingerprintProjectPath = project.Path;
            _projectTextChapterFingerprints.Clear();
            foreach (var chapter in chapters)
            {
                _projectTextChapterFingerprints[chapter.Code] = BuildChapterTextRowsFingerprint(project, chapter);
            }
        }

        private void ClearChapterTextFingerprints()
        {
            _projectTextFingerprintProjectPath = null;
            _projectTextChapterFingerprints.Clear();
        }

        private async Task<bool> LoadProjectTextRowsForToolAsync()
        {
            if (_currentProject is null)
            {
                return false;
            }

            var project = _currentProject;
            var generation = ++_projectTextLoadGeneration;
            // 章节枚举只读目录；逐章 JSON 读取放到后台。
            var chapters = _projectWorkspaceService.GetChapters(project);

            // 文档指纹未变时复用内存行，只重读语音映射、文件锁与本地化数据。
            if (HasCurrentChapterTextFingerprints(project, chapters))
            {
                _projectVoiceMapState = _projectTextDataService.ReadVoiceMap(project);
                LoadVoiceFileLocks(project);
                _projectLocalizationState = _projectTextDataService.ReadLocalization(project);
                AppendLog(
                    LogKind.Info,
                    $"文本工具页数据没有变化，直接复用：{chapters.Count} 章 / {_projectTextRows.Count} 行。");
                return true;
            }

            List<ProjectTextRow> rows;
            ProjectVoiceMapState voiceMap;
            ProjectLocalizationState localization;
            try
            {
                (rows, voiceMap, localization) = await Task.Run(() =>
                {
                    var textRows = _projectTextDataService.LoadTextRows(project, chapters);
                    return (textRows,
                        _projectTextDataService.ReadVoiceMap(project),
                        _projectTextDataService.ReadLocalization(project));
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // 指纹作废：下次进来必须重新读，别因为"上次记过"而一直复用坏数据。
                ClearChapterTextFingerprints();
                if (generation == _projectTextLoadGeneration)
                {
                    AppendLog(LogKind.Error, "读取文本工具页数据失败。", error);
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        "读取文本失败",
                        "错误详情已写入 Log；这一页暂时没有数据，可以点「重新加载」再试。");
                }

                return false;
            }

            // 读盘期间用户切了项目 / 又点了一次入口：这次结果直接丢掉，别覆盖新界面。
            if (generation != _projectTextLoadGeneration || !ReferenceEquals(_currentProject, project))
            {
                return false;
            }

            _projectTextRows.Clear();
            _projectTextRows.AddRange(rows);
            _projectVoiceMapState = voiceMap;
            LoadVoiceFileLocks(project);
            _projectLocalizationState = localization;
            // 记下这次各章指纹：文件没再动过时，下次进页直接复用行。
            RememberChapterTextFingerprints(project, chapters);
            AppendLog(LogKind.Info, $"文本工具页数据已加载：{chapters.Count} 章 / {_projectTextRows.Count} 行。");
            return true;
        }

        private async void BackToProjectDetailFromTextToolButton_Click(object sender, RoutedEventArgs e)
        {
            StopProjectVoicePreview();

            // 从剧情编辑器的「语音」行跳过来的：回去时回到原来那一句，而不是项目详情。
            if (_textToolOpenedFromStoryEditor && _textToolStoryReturnChapter is { } storyChapter)
            {
                var stableId = _textToolStoryReturnStableId;
                _textToolOpenedFromStoryEditor = false;
                _textToolStoryReturnChapter = null;
                _textToolStoryReturnStableId = null;
                try
                {
                    await ShowStoryEditorPageAsync(storyChapter);
                    // 左栏跟到「剧情」由 ShowShellPage 一并处理。
                    if (!string.IsNullOrWhiteSpace(stableId))
                    {
                        var index = _storyRows.FindIndex(row =>
                            string.Equals(row.StableId, stableId, StringComparison.OrdinalIgnoreCase));
                        if (index >= 0)
                        {
                            NavigateToStoryRow(index, rebuildPersistentState: true);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        "返回剧情编辑器失败",
                        "错误详情已复制到剪贴板，并写入 Log。",
                        ex,
                        "从语音页返回剧情编辑器失败");
                }

                return;
            }

            if (_currentProject is null)
            {
                ShowWorkbenchPage();
                return;
            }

            // 语音/本地化的上一级是**章节卡页**（对应分区），不是项目详情。
            // 跳到项目详情会一次退两级，把"章节卡"这层绕过去。
            ShowChapterBrowser(_projectTextToolMode == ProjectTextToolMode.Voice
                ? ChapterBrowserMode.Voice
                : ChapterBrowserMode.Localization);
        }

        private async void SwitchProjectTextToolChapterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            var selected = await SelectProjectChapterAsync("切换章节", _selectedTextToolChapter);
            if (selected is null)
            {
                return;
            }

            StopProjectVoicePreview();
            _selectedTextToolChapter = selected;
            _selectedVoiceChapter = selected;
            AppendLog(
                LogKind.User,
                $"切换文本工具章节：{selected.Name}（{selected.Code}）");

            // 筛选是本章视角，换章后重置，避免沿用上一章说话人。
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;
            _pendingVoiceScrollRestoreOffset = null;
            if (_projectTextToolMode == ProjectTextToolMode.Voice)
            {
                // 换章也是浏览位置的一部分：否则切去别的分区再回语音，会跳回上一章。
                UpdateProjectViewState(state =>
                {
                    state.VoiceChapterCode = selected.Code;
                    state.VoiceInDetail = true;
                    state.VoiceScriptOpen = false;
                    state.VoiceFilter = VoiceRowFilter.All.ToString();
                    state.VoiceFilterSpeaker = null;
                    state.VoiceScrollOffset = 0d;
                });
            }

            RefreshProjectTextToolPage();
        }

        private async void ReloadProjectTextToolButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            StopProjectVoicePreview();
            // 和进页面同一条路：先占位，再后台重读数据。
            // 「重新加载」的语义就是全部重来：角色目录缓存也一起作废。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;
            ShowProjectTextToolLoadingState();
            LoadVoiceTrackSettingsForCurrentChapter();
            AppendLog(
                LogKind.User,
                $"重新加载文本工具页（{(_projectTextToolMode == ProjectTextToolMode.Voice ? "语音" : "本地化")}）："
                + $"{_selectedTextToolChapter?.Code ?? "无章节"}");

            Task<VoiceLoudnessPrefillResult?>? voicePrefillTask = null;
            var prefillProjectPath = _currentProject?.Path;
            if (_projectTextToolMode == ProjectTextToolMode.Voice &&
                _currentProject is { } prefillProject &&
                _selectedTextToolChapter is { } prefillChapter)
            {
                voicePrefillTask = StartVoiceLoudnessPrefillTask(prefillProject, prefillChapter, VoiceLanguage);
            }

            if (!await LoadProjectTextRowsForToolAsync())
            {
                return;
            }

            if (ProjectTextToolPage.Visibility != Visibility.Visible)
            {
                return;
            }

            if (voicePrefillTask is not null &&
                !await AdoptVoiceLoudnessPrefillAsync(voicePrefillTask, prefillProjectPath))
            {
                return;
            }

            RefreshProjectTextToolPage();
        }

        /// <summary>在后台重载指定章节的文本行，替换内存中该章数据并更新它的指纹。</summary>
        private async Task ReloadProjectTextRowsForChapterAsync(ChapterInfo chapter)
        {
            if (_currentProject is not { } project)
            {
                return;
            }

            var refreshed = await Task.Run(() =>
                _projectTextDataService.LoadTextRows(project, new[] { chapter }));
            if (!ReferenceEquals(_currentProject, project))
            {
                return;
            }

            var firstIndex = _projectTextRows.FindIndex(row =>
                string.Equals(row.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase));
            if (firstIndex >= 0)
            {
                _projectTextRows.RemoveAll(row =>
                    string.Equals(row.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase));
                _projectTextRows.InsertRange(firstIndex, refreshed);
            }
            else
            {
                _projectTextRows.AddRange(refreshed);
            }

            // 只更新这一章的指纹；其他章节是否仍与磁盘一致，由完整基线决定。
            if (!string.Equals(_projectTextFingerprintProjectPath, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                ClearChapterTextFingerprints();
                _projectTextFingerprintProjectPath = project.Path;
            }

            _projectTextChapterFingerprints[chapter.Code] =
                BuildChapterTextRowsFingerprint(project, chapter);
        }

        private async void SwitchProjectTextToolLanguageButton_Click(object sender, RoutedEventArgs e)
        {
            if (await SwitchProjectTextToolLanguageAsync())
            {
                RefreshProjectTextToolPage();
            }
        }

        private async Task<bool> SwitchProjectTextToolLanguageAsync()
        {
            var language = await ShowNameInputDialogAsync("切换语言", "目标语言", _selectedLocalizationLanguage);
            if (string.IsNullOrWhiteSpace(language))
            {
                return false;
            }

            _selectedLocalizationLanguage = language.Trim();
            // 语种属于项目的浏览位置：换机器/重装后还该是同一个语言。
            UpdateProjectViewState(state => state.LocalizationLanguage = _selectedLocalizationLanguage);
            return true;
        }

        private async Task<ChapterInfo?> SelectProjectChapterAsync(string title, ChapterInfo? selectedChapter)
        {
            if (_currentProject is null)
            {
                return null;
            }

            var chapters = _projectWorkspaceService.GetChapters(_currentProject);
            if (chapters.Count == 0)
            {
                ShowChapterStatus(InfoBarSeverity.Warning, "没有可切换章节", "当前项目还没有章节。");
                return null;
            }

            var selected = await _dialogService.SelectAsync(new SelectionDialogRequest<ChapterInfo>(
                title,
                "选择要显示文本表格的章节。",
                chapters
                    .Select(chapter => new SelectionDialogItem<ChapterInfo>($"{chapter.Name} / {chapter.Code}", chapter))
                    .ToList(),
                "确定",
                "取消",
                460,
                420,
                chapter => selectedChapter is not null && PathsEqual(chapter.Path, selectedChapter.Path)));
            return selected;
        }

        /// <summary>
        /// 每次重铺页面递增一次，<see cref="RenderProjectTextRows"/> 用它判断
        /// "这一批还算不算当前这一版表格"。铺一千行要几十帧，这期间用户完全可能
        /// 切章节 / 切本地化 / 点重新加载 —— 旧批次必须自己收手。
        /// </summary>
        private int _projectTextRowRenderGeneration;

        /// <summary>
        /// 文本工具页后台读取的批次号：切项目 / 重新加载时递增，
        /// 旧的一次读回来看到号变了就丢掉，不覆盖新界面。
        /// </summary>
        private int _projectTextLoadGeneration;

        /// <summary>
        /// 数据还在后台读（表格里只有「正在读取」占位）。
        ///
        /// 跨页定位要先看它：从剧情编辑器跳过来时，数据可能还没回来，
        /// 这时不能把定位意图当成"这一行不存在"清掉，得留着等铺完行再定位。
        /// </summary>
        private bool _projectTextToolLoading;

        private readonly Dictionary<string, string> _projectTextChapterFingerprints =
            new(StringComparer.OrdinalIgnoreCase);
        private string? _projectTextFingerprintProjectPath;

        /// <summary>本地化页首帧先铺多少行：铺完这批页面立刻有内容，其余分帧补。</summary>
        private const int ProjectTextFirstBatchRows = 40;

        /// <summary>本地化页之后每帧铺多少行。一帧二十来行，滚轮和点击不会明显掉帧。</summary>
        private const int ProjectTextNextBatchRows = 20;

        /// <summary>语音页与本地化页共用页壳：只显示当前模式对应的表格宿主。</summary>
        private void UpdateProjectTextToolTableVisibility()
        {
            var isVoice = _projectTextToolMode == ProjectTextToolMode.Voice;
            ProjectTextVoiceHost.Visibility = isVoice ? Visibility.Visible : Visibility.Collapsed;
            ProjectTextLocalizationScrollViewer.Visibility = isVoice ? Visibility.Collapsed : Visibility.Visible;
        }

        // 资源画刷缓存：滚动实例化语音行时不再逐行查资源字典，每次重铺页面开头清一次。
        private readonly Dictionary<string, Brush?> _projectTextBrushCache = new(StringComparer.Ordinal);

        private Brush? ProjectTextBrush(string key)
        {
            if (_projectTextBrushCache.TryGetValue(key, out var brush))
            {
                return brush;
            }

            brush = TextTableRowFactory.ResolveBrush(key);
            _projectTextBrushCache[key] = brush;
            return brush;
        }

        private void ResetProjectTextBrushCache() => _projectTextBrushCache.Clear();

        private void RefreshProjectTextToolPage()
        {
            // 数据已经到了、页面开始铺行：加载态在这里结束。
            _projectTextToolLoading = false;
            var prepareWatch = Stopwatch.StartNew();
            // 预填与按钮都按当前语种取文件，必须在铺行前先读设置。
            LoadVoiceTrackSettingsForCurrentChapter();
            // 每重铺一版就换一个代号：上一版还没铺完的本地化批次看到代号变了会自己收手
            //（见 RenderProjectTextRows），不会往新表格里追加旧章节的行。
            var renderGeneration = ++_projectTextRowRenderGeneration;
            // 文件存在性缓存只活一次重铺：上一版铺行时的结果不能带到这一版
            //（用户可能在两次重铺之间换了 / 删了语音）。
            _voiceFileExistenceCache.Clear();
            // 语音表先摘旧 ItemsSource（旧视觉在回收回调里按引用清理）；占位与高亮一起复位。
            ProjectTextVoiceRepeater.ItemsSource = null;
            // 重铺（切章 / 改筛选）先回到顶部；从导航回来待恢复的滚动位置在列表铺完后单独滚回去。
            if (ProjectTextVoiceScrollViewer.VerticalOffset > 0)
            {
                ProjectTextVoiceScrollViewer.ChangeView(null, 0d, null, true);
            }
            _voiceTableRenderLogPending = false;
            ClearVoiceLocateHighlight();
            // 重铺会把行控件全部新造一遍，旧的 DB 单元格引用必须一起作废，
            // 否则后台测量回来会往已经不在界面上的 TextBlock 里写字（改了也看不见）。
            ResetVoiceLoudnessColumnState();
            ResetProjectTextBrushCache();
            // 缓存**在铺行之前**就读进来：这样第一屏画出来就带着数字，
            // 不会先闪一片「…」再被后台填上（那看起来像在卡）。
            var prefillWatch = Stopwatch.StartNew();
            PrefillVoiceLoudnessFromCache();
            _voiceTablePrefillMilliseconds = prefillWatch.Elapsed.TotalMilliseconds;
            _voiceTableSpeakerMilliseconds = 0;
            ProjectTextToolSwitchLanguageButton.Visibility = _projectTextToolMode == ProjectTextToolMode.Localization
                ? Visibility.Visible
                : Visibility.Collapsed;
            // 语音模式的三个按钮一起藏：过滤、检查DB规范、规整语音。
            // 本地化页没有音频可查/可规整，露出来只会让人点出一句「没有可检查的语音」。
            var voiceToolVisibility = _projectTextToolMode == ProjectTextToolMode.Voice
                ? Visibility.Visible
                : Visibility.Collapsed;
            ProjectTextToolVoiceFilterButton.Visibility = voiceToolVisibility;
            ProjectTextToolVoiceSettingsButton.Visibility = voiceToolVisibility;
            ProjectTextToolVoiceTrackButton.Visibility = voiceToolVisibility;
            VoiceLoudnessCheckButton.Visibility = voiceToolVisibility;
            VoiceLoudnessNormalizeButton.Visibility = voiceToolVisibility;

            if (_currentProject is not null)
            {
                // 角色目录一次读齐，逐行判断时只查字典（否则每行都会去读角色文件）。
                var speakerWatch = Stopwatch.StartNew();
                _speakerDirectory = _projectTextToolMode == ProjectTextToolMode.Voice
                    ? BuildSpeakerDirectory()
                    : new Dictionary<string, CharacterInfo>(StringComparer.OrdinalIgnoreCase);
                _voiceTableSpeakerMilliseconds = speakerWatch.Elapsed.TotalMilliseconds;

                // 说话人颜色画刷也跟着重算：重铺时角色颜色可能刚被改过。
                _speakerBrushCache.Clear();
            }

            UpdateVoiceTrackButtonState();
            // 菜单最后那组「xxx语音」依赖本章说话人，章节一换就得重建。
            RebuildVoiceFilterFlyout();
            UpdateProjectTextToolTableVisibility();
            if (_selectedTextToolChapter is null)
            {
                _pendingVoiceScrollRestoreOffset = null;
                ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice ? "文本语音" : "文本本地化";
                SetVisibleVoiceRows([]);
                _voiceChapterRowCount = 0;
                if (_projectTextToolMode == ProjectTextToolMode.Voice)
                {
                    ProjectTextVoiceHeaderHost.Children.Clear();
                    ProjectTextToolTablePanel.Children.Clear();
                    SetProjectTextVoicePlaceholder("暂无可显示文本。");
                    UpdateVoiceNormalizeButtonsState();
                }
                else
                {
                    ProjectTextVoiceHeaderHost.Children.Clear();
                    SetProjectTextVoicePlaceholder(null);
                    ProjectTextToolTablePanel.Children.Clear();
                    ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("暂无可显示文本。"));
                }

                return;
            }

            var chapterRows = _projectTextRows
                .Where(row => string.Equals(row.ChapterCode, _selectedTextToolChapter.Code, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var rows = _projectTextToolMode == ProjectTextToolMode.Voice
                ? ApplyVoiceRowFilter(chapterRows)
                : chapterRows;

            // 记下"当前屏幕上这一屏到底是哪些行、什么顺序"：
            // 批量拖放要按这个顺序落位（用户看到什么就填什么），
            // 而不是去猜文件名里的行号。
            SetVisibleVoiceRows(rows);
            _voiceChapterRowCount = chapterRows.Count;
            UpdateVoiceRowPoolCapacity(_voiceChapterRowCount);
            ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice
                ? $"文本语音 {_selectedTextToolChapter.Name}"
                : $"文本本地化 {_selectedTextToolChapter.Name}";

            if (_projectTextToolMode == ProjectTextToolMode.Voice)
            {
                ProjectTextVoiceHeaderHost.Children.Clear();
                ProjectTextVoiceHeaderHost.Children.Add(CreateProjectTextTableHeader(
                    "语音文件",
                    includeVoicePreview: true,
                    includeLoudness: true));
                ProjectTextToolTablePanel.Children.Clear();
                if (rows.Count == 0)
                {
                    _pendingVoiceScrollRestoreOffset = null;
                    SetProjectTextVoicePlaceholder("这个章节还没有可编辑的文本。");
                    QueueUpdateVoiceNormalizeButtonsState();
                    return;
                }

                SetProjectTextVoicePlaceholder(null);
                _voiceTableRenderTotalRows = rows.Count;
                _voiceTableRealizedRows = 0;
                _voiceTableRealizedBuildMilliseconds = 0;
                _voiceScrollRealizedRows = 0;
                _voiceScrollRealizedBuildMilliseconds = 0;
                _voiceRowPoolHits = 0;
                _voiceRowPoolMisses = 0;
                _voiceScrollLayoutWatch.Reset();
                _voiceScrollLayoutWatchRunning = false;
                _voiceScrollGcBaseline1 = GC.CollectionCount(1);
                _voiceScrollGcBaseline2 = GC.CollectionCount(2);
                _voiceTablePrepareMilliseconds = prepareWatch.Elapsed.TotalMilliseconds;
                _voiceTableRenderWatch.Restart();
                _voiceTableRenderLogPending = true;
                var sourceWatch = Stopwatch.StartNew();
                ProjectTextVoiceRepeater.ItemsSource = rows;
                _voiceTableSourceSetMilliseconds = sourceWatch.Elapsed.TotalMilliseconds;

                // 「规整语音」的可用性只取决于 DB 列里有没有超差项（还要扫一遍目录格式）。
                // 放到首帧之后再做，不挡住表格第一屏。
                QueueUpdateVoiceNormalizeButtonsState();

                // 从剧情编辑器 / 文本分区跳过来：行列表就位后定位。
                if (_pendingVoiceLocateTextRowId is not null)
                {
                    _pendingVoiceScrollRestoreOffset = null;
                    TryLocatePendingVoiceRow();
                }
                else if (_pendingVoiceScrollRestoreOffset is double restoreOffset)
                {
                    _pendingVoiceScrollRestoreOffset = null;
                    QueueRestoreProjectTextVoiceScroll(restoreOffset, renderGeneration);
                }

                return;
            }

            ProjectTextVoiceHeaderHost.Children.Clear();
            SetProjectTextVoicePlaceholder(null);
            ProjectTextToolTablePanel.Children.Clear();
            ProjectTextToolTablePanel.Children.Add(CreateProjectTextTableHeader(
                _selectedLocalizationLanguage,
                includeVoicePreview: false,
                includeLoudness: false));
            if (rows.Count == 0)
            {
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("这个章节还没有可编辑的文本。"));
                return;
            }

            RenderProjectTextRows(rows, GetCurrentLocalizationLanguageMap(), renderGeneration, 0);
        }

        /// <summary>把「规整语音」可用性判定排到下一拍（它要遍历当前语种语音目录的文件头）。</summary>
        private void QueueUpdateVoiceNormalizeButtonsState()
        {
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateVoiceNormalizeButtonsState))
            {
                UpdateVoiceNormalizeButtonsState();
            }
        }

        /// <summary>
        /// 本地化页分帧把当前章节的行铺进表格。
        ///
        /// 语音页已改为 ItemsRepeater 虚拟化（见 <see cref="InitializeProjectTextVoiceTable"/>），
        /// 只实例化视口附近的行；本地化页每行带可编辑 TextBox，仍保留整表分帧铺设。
        /// </summary>
        private void RenderProjectTextRows(
            List<ProjectTextRow> rows,
            Dictionary<string, string> languageMap,
            int generation,
            int startIndex)
        {
            // 这一批铺到一半用户切了章节 / 切回语音页：旧批次自己停下，
            // 否则会往已经被清空的表格里继续追加上一章的行。
            if (generation != _projectTextRowRenderGeneration)
            {
                return;
            }

            var batchSize = startIndex == 0 ? ProjectTextFirstBatchRows : ProjectTextNextBatchRows;
            var endIndex = Math.Min(rows.Count, startIndex + batchSize);
            for (var index = startIndex; index < endIndex; index++)
            {
                var row = rows[index];
                var value = languageMap.TryGetValue(row.Id, out var localizedText) ? localizedText : string.Empty;
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextLocalizationTableRow(row, value, languageMap));
            }

            if (endIndex < rows.Count)
            {
                // 让当前帧先完成布局和绘制，再排下一批 —— 每帧只吃一小段 CPU。
                // Low 优先级：用户在这期间的滚轮 / 点击永远排在铺行前面。
                if (!DispatcherQueue.TryEnqueue(
                        DispatcherQueuePriority.Low,
                        () => RenderProjectTextRows(rows, languageMap, generation, endIndex)))
                {
                    // 排不进队列（窗口正在关闭等）：就地同步补完，别留半张表。
                    RenderRemainingProjectTextRows(rows, languageMap, generation, endIndex);
                }
            }
        }

        /// <summary>
        /// <see cref="RenderProjectTextRows"/> 的同步兜底：队列排不进时一口气铺完。
        /// 只用于窗口关闭边缘这种一次性的极端情况，正常路径永远走分帧。
        /// </summary>
        private void RenderRemainingProjectTextRows(
            List<ProjectTextRow> rows,
            Dictionary<string, string> languageMap,
            int generation,
            int startIndex)
        {
            for (var index = startIndex; index < rows.Count; index++)
            {
                if (generation != _projectTextRowRenderGeneration)
                {
                    return;
                }

                var row = rows[index];
                var value = languageMap.TryGetValue(row.Id, out var localizedText) ? localizedText : string.Empty;
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextLocalizationTableRow(row, value, languageMap));
            }
        }

        private Dictionary<string, string> GetCurrentLocalizationLanguageMap()
        {
            if (!_projectLocalizationState.Languages.TryGetValue(_selectedLocalizationLanguage, out var languageMap))
            {
                languageMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _projectLocalizationState.Languages[_selectedLocalizationLanguage] = languageMap;
            }

            return languageMap;
        }

        private UIElement CreateProjectTextTableHeader(
            string valueHeader,
            bool includeVoicePreview,
            bool includeLoudness)
        {
            var grid = CreateProjectTextGrid(includeVoicePreview, includeLoudness);
            grid.Background = ProjectTextBrush("SolidBackgroundFillColorSecondaryBrush");
            grid.Children.Add(CreateProjectTextCell("文本", 0, isHeader: true, hasRightBorder: true));
            grid.Children.Add(CreateProjectTextCell(valueHeader, 1, isHeader: true, hasRightBorder: true));
            if (includeLoudness)
            {
                grid.Children.Add(CreateVoiceDurationHeaderCell());
                grid.Children.Add(CreateVoiceDbHeaderCell());
            }

            if (includeVoicePreview)
            {
                grid.Children.Add(CreateProjectTextCell(
                    "试听",
                    includeLoudness ? 4 : 2,
                    isHeader: true,
                    centerContent: true));
            }

            return grid;
        }

        private UIElement CreateProjectTextEmptyRow(string text)
        {
            var border = new Border
            {
                Padding = new Thickness(12),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = ProjectTextBrush("TextFillColorSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap
                }
            };
            return border;
        }

        private Grid CreateProjectTextLocalizationTableRow(
            ProjectTextRow row,
            string value,
            Dictionary<string, string> languageMap)
        {
            var grid = CreateProjectTextGrid();
            grid.Children.Add(CreateProjectTextSourceCell(row));
            var textBox = new TextBox
            {
                Text = value,
                PlaceholderText = "填写目标语言文本",
                AcceptsReturn = false,
                MinWidth = 520,
                Margin = new Thickness(8),
                Tag = row.Id
            };
            textBox.TextChanged += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(textBox.Text))
                {
                    languageMap.Remove(row.Id);
                }
                else
                {
                    languageMap[row.Id] = textBox.Text;
                }

                if (_currentProject is not null)
                {
                    _projectTextDataService.WriteLocalization(_currentProject, _projectLocalizationState);
                }
            };
            grid.Children.Add(CreateProjectTextScrollableCell(textBox, 1));
            return grid;
        }

        private Grid CreateProjectTextGrid(bool includeVoicePreview = false, bool includeLoudness = false)
        {
            var grid = new Grid
            {
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };

            if (includeLoudness)
            {
                // 语音页列宽：文本 3 : 语音 2 : 时长 64 : DB 176 : 试听 64。
                // 时长 / DB 数字改为居中显示，固定列收窄后余量留给左侧文本列。
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 200 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 180 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
                if (includeVoicePreview)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
                }

                return grid;
            }

            // 文本本地化页维持原来的 1:1（这次只动语音页）。
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            if (includeVoicePreview)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            }

            return grid;
        }

        /// <summary>文本工具页显示的「章节 / 小节 / 行」位置文字；小节采用 0 起显示口径。</summary>
        private static string CreateProjectTextRowLocation(ProjectTextRow row)
        {
            return $"{row.ChapterCode} / {StorySectionDisplay.FormatName(row.Section)} / 行 {row.RowName}";
        }

        private Border CreateProjectTextSourceCell(ProjectTextRow row)
        {
            var panel = new StackPanel
            {
                Spacing = 4
            };
            panel.Children.Add(new TextBlock
            {
                Text = row.Text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ProjectTextBrush("TextFillColorSecondaryBrush")
            });
            panel.Children.Add(new TextBlock
            {
                Text = CreateProjectTextRowLocation(row),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = ProjectTextBrush("TextFillColorSecondaryBrush")
            });

            var border = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = panel
            };
            Grid.SetColumn(border, 0);
            return border;
        }

        private Border CreateProjectTextCell(
            string text,
            int column,
            bool isHeader = false,
            bool hasRightBorder = false,
            bool centerContent = false)
        {
            var border = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = hasRightBorder ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Child = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = centerContent ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
                    FontWeight = isHeader ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = ProjectTextBrush(isHeader ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush")
                }
            };
            Grid.SetColumn(border, column);
            return border;
        }

        /// <summary>本地化页的单元格（可编辑 TextBox 需要横向滚动查看长文本）。</summary>
        private Border CreateProjectTextScrollableCell(FrameworkElement content, int column, bool hasRightBorder = false)
        {
            var border = new Border
            {
                BorderBrush = ProjectTextBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = hasRightBorder ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollMode = ScrollMode.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollMode = ScrollMode.Disabled,
                    Content = content
                }
            };
            Grid.SetColumn(border, column);
            return border;
        }

    }
}
