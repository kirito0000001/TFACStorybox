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
            bool fromStoryEditor = false)
        {
            if (_currentProject is null)
            {
                return;
            }

            _workbenchReturnPage = WorkbenchReturnPage.ProjectTextTool;
            _textToolOpenedFromStoryEditor = fromStoryEditor;
            if (!fromStoryEditor)
            {
                // 从项目详情 / 会话恢复进来时，没有"回到剧情编辑器"的目标。
                _textToolStoryReturnChapter = null;
                _textToolStoryReturnStableId = null;
                _pendingVoiceLocateRowId = null;
            }

            _projectTextToolMode = mode;
            _selectedTextToolChapter = chapter;
            _selectedVoiceChapter = chapter;
            // 记下各分区上次编辑的章节（语音/本地化分开记）+「停在详情层」，
            // 下次从左栏进来回到**同一层**；本地化顺带把语种记下来。
            UpdateProjectViewState(state =>
            {
                if (mode == ProjectTextToolMode.Voice)
                {
                    state.VoiceChapterCode = chapter.Code;
                    state.VoiceInDetail = true;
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

            // 先把页面立起来（表格里放一句「正在读取」），数据放后台读。
            //
            // 【为什么不能同步读】从章节卡点进来时读的是**全项目每一章**的
            // story.document.json（实际项目 7 章 5.5 MB、约 3800 行）。
            // 同步读就是点一下卡几百毫秒到一秒；铺行那边已经分帧了，
            // 首屏剩下的等待主要就是这一段（2026-12-11 语音页加载卡顿）。
            //
            // 进页这一刻把角色目录缓存清掉：用户可能刚在素材页改过角色颜色。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;

            // 标题下那行常驻小字去掉之后，"当前筛选"在页面上没有提示了。
            // 进页一律回到全部行，免得用户看到少了半张表却不知道为什么。
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;
            ShowProjectTextToolLoadingState();
            PlayPageEntrance(ProjectTextToolPage);

            if (!await LoadProjectTextRowsForToolAsync())
            {
                return;
            }

            // 读盘期间用户已经切到别的页面：这次别再动页面。
            if (ProjectTextToolPage.Visibility != Visibility.Visible)
            {
                return;
            }

            RefreshProjectTextToolPage();
        }

        /// <summary>
        /// 数据读回来之前的占位。
        ///
        /// 只清表格、摆一句说明，**不动**内存里的数据 —— 读失败时调用方保持这个状态，
        /// 用户看到的是「正在读取」而不是一张空表（空表会被当成"语音全丢了"）。
        /// </summary>
        private void ShowProjectTextToolLoadingState()
        {
            // 换代号：上一版还没铺完的批次停手，别往占位下面继续追加旧行。
            _projectTextRowRenderGeneration++;
            _projectTextToolLoading = true;
            _voiceFileExistenceCache.Clear();
            ProjectTextToolTablePanel.Children.Clear();
            ClearVoiceLocateHighlight();
            ResetVoiceLoudnessColumnState();
            ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice
                ? "文本语音"
                : "文本本地化";
            ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("正在读取项目文本…"));
        }

        /// <summary>
        /// 把全项目的文本行读进来（语音页 / 本地化页的数据源）。
        ///
        /// 【为什么需要显式调】2026-11-30 为项目详情页提速，把
        /// <c>LoadProjectTextPanels</c> 从 <c>ShowProjectDetailPage</c> 里删掉了 ——
        /// 当时以为这两个页面自己会加载。实际上它们只调 <c>RefreshProjectTextToolPage()</c>
        /// 渲染，从来没有真正读过 text rows，于是进语音页永远是「显示 0 / 共 0 行」
        /// （2026-12-01 用户报「语音这边信息全丢了」）。
        ///
        /// 详情页那个提速是对的（详情页不显示章节文本）；缺的是**打开文本工具页时读一次**。
        ///
        /// 【为什么整段丢后台】IO + JSON 解析都不碰 UI 状态，只有最后替换列表那一下要在
        /// UI 线程。读盘期间页面显示「正在读取」，窗口仍然能响应（2026-12-11 加载卡顿）。
        /// </summary>
        /// <returns>false = 这次没读成（读盘期间切了项目，或者读失败）；调用方不要拿半截数据去铺行。</returns>
        /// <summary>
        /// 文本工具页数据的「指纹」：项目路径 + 每章 <c>story.document.json</c> 的
        /// 最后写入时间与长度。
        ///
        /// 【为什么需要】用户反复进同一个项目的语音页是常态（切章节、回详情再进来）。
        /// 每次重读 5.5 MB JSON、约 3800 行完全没必要 —— 文档一个都没动过时，
        /// 内存里的 <c>_projectTextRows</c> 就是最新的。
        /// 剧情编辑器保存会改文档时间戳，指纹自然对不上，下一次进来自动重读。
        ///
        /// 只 stat 文件、不读内容：一批 stat 是微秒级，比读 JSON 便宜三个数量级。
        /// 顺序必须和 <see cref="LoadProjectTextRowsForToolAsync"/> 里用的章节顺序一致
        /// （按 Code 排序），否则同一批文件会算出两个指纹。
        /// </summary>
        private string BuildProjectTextRowsFingerprint(ProjectInfo project, IReadOnlyList<ChapterInfo> chapters)
        {
            var builder = new StringBuilder(project.Path);
            foreach (var chapter in chapters)
            {
                var path = _storyDocumentRepository.GetDocumentPath(chapter);
                var info = new FileInfo(path);
                builder.Append('|')
                    .Append(chapter.Code)
                    .Append('=')
                    .Append(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)
                    .Append(':')
                    .Append(info.Exists ? info.Length : 0);
            }

            return builder.ToString();
        }

        private async Task<bool> LoadProjectTextRowsForToolAsync()
        {
            if (_currentProject is null)
            {
                return false;
            }

            var project = _currentProject;
            var generation = ++_projectTextLoadGeneration;
            // 章节枚举很快（只是数目录），留在 UI 线程；慢的是逐章读 JSON。
            var chapters = _projectWorkspaceService.GetChapters(project)
                .OrderBy(chapter => chapter.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // 文档一个都没动过：直接复用上次读进来的行，只重读两个小映射文件
            //（几十 KB，毫秒级）。这是"反复进出语音页"能秒开的关键。
            if (_projectTextRowsFingerprint == BuildProjectTextRowsFingerprint(project, chapters))
            {
                _projectVoiceMapState = _projectTextDataService.ReadVoiceMap(project);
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
                _projectTextRowsFingerprint = null;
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
            _projectLocalizationState = localization;
            // 记下这次的指纹：文件没再动过，下次进页就不再重读 JSON。
            _projectTextRowsFingerprint = BuildProjectTextRowsFingerprint(project, chapters);
            AppendLog(LogKind.Info, $"文本工具页数据已加载：{chapters.Count} 章 / {_projectTextRows.Count} 行。");
            return true;
        }

        private async void BackToProjectDetailFromTextToolButton_Click(object sender, RoutedEventArgs e)
        {
            StopProjectVoicePreview();

            // 从剧情编辑器的「语音」行跳过来的：回去时回到原来那一句，而不是项目详情。
            if (_textToolOpenedFromStoryEditor && _textToolStoryReturnChapter is { } storyChapter)
            {
                PlayNegativeSound();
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

            PlayNegativeSound();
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

            PlaySelectionSound();
            StopProjectVoicePreview();
            _selectedTextToolChapter = selected;
            _selectedVoiceChapter = selected;

            // 筛选是**本章**的视角，不是全局偏好：换章还留着上一章的"夏疏影语音"，
            // 在新章里筛出来是空的，看着像数据没了（2026-11-04 用户反馈）。
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;

            RefreshProjectTextToolPage();
        }

        private async void ReloadProjectTextToolButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            PlaySelectionSound();
            StopProjectVoicePreview();
            // 和进页面同一条路：占位 + 后台读，不再在 UI 线程上重读全项目
            //（2026-12-11 语音页加载卡顿）。
            // 「重新加载」的语义就是全部重来：角色目录缓存也一起作废。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;
            ShowProjectTextToolLoadingState();
            if (!await LoadProjectTextRowsForToolAsync())
            {
                return;
            }

            if (ProjectTextToolPage.Visibility != Visibility.Visible)
            {
                return;
            }

            RefreshProjectTextToolPage();
        }

        /// <summary>语音页的筛选范围。菜单文案不带"只看"——筛选本来就是"只看"。</summary>
        private enum VoiceRowFilter
        {
            All,
            /// <summary>只显示"说话人勾了有语音"的台词（含还没录音的，就看人）。</summary>
            AnyVoicedSpeaker,
            Configured,
            Missing,
            /// <summary>
            /// 「语种缺失」：当前语种没配，但**别的语种**配过这一行。
            ///
            /// 用途是补对仗：先录中文再录日文时，切到日文点这个筛选，
            /// 剩下的就全是"中文有、日文还没有"的行（2026-12-12 用户）。
            /// </summary>
            LanguageMissing,
            Unchecked,
            /// <summary>量过且超标（响度出容差 或 峰值超）—— 包含被峰值卡住的那种。</summary>
            OffSpec,
            /// <summary>说话人那边勾了"应该有语音"，但这行还没配文件（漏配）。</summary>
            MissingVoiced,
            /// <summary>按某个说话人过滤，具体是谁存在 <see cref="_voiceRowFilterSpeaker"/>。</summary>
            Speaker
        }

        private VoiceRowFilter _voiceRowFilter = VoiceRowFilter.All;

        private string? _voiceRowFilterSpeaker;

        // 从剧情编辑器「语音」行跳过来时，记住要定位的 StableId 与"回去"的目标。
        // 定位不用行号：插入 / 删除后行号会漂，猜错行比不跳更糟。
        private string? _pendingVoiceLocateRowId;
        private Border? _voiceLocatedRowHighlight;
        private DispatcherQueueTimer? _voiceLocatedRowHighlightTimer;
        private bool _textToolOpenedFromStoryEditor;
        private ChapterInfo? _textToolStoryReturnChapter;
        private string? _textToolStoryReturnStableId;

        private readonly VoiceTrackSettingsStore _voiceTrackSettingsStore = new();

        private VoiceTrackSettings _voiceTrackSettings = new();

        private void ProjectTextToolVoiceFilterItem_Click(object sender, RoutedEventArgs e)
        {
            if (_projectTextToolMode != ProjectTextToolMode.Voice ||
                sender is not MenuFlyoutItem { Tag: string tag })
            {
                return;
            }

            VoiceRowFilter filter;
            string? speakerKey = null;

            if (tag.StartsWith("Speaker:", StringComparison.Ordinal))
            {
                filter = VoiceRowFilter.Speaker;
                speakerKey = tag["Speaker:".Length..];
            }
            else if (!Enum.TryParse(tag, out filter))
            {
                return;
            }

            if (filter == _voiceRowFilter &&
                string.Equals(speakerKey, _voiceRowFilterSpeaker, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            PlaySelectionSound();
            StopProjectVoicePreview();
            _voiceRowFilter = filter;
            _voiceRowFilterSpeaker = speakerKey;
            // 副标题去掉之后，筛选结果没有常驻说明 —— 点完给一条轻提示。
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                $"筛选：{DescribeVoiceRowFilter()}",
                _voiceRowFilter switch
                {
                    VoiceRowFilter.All => "显示本章全部行。",
                    // 这一项的意思是"别的语种有、当前语种没有"，提示里要说清
                    // 是按哪个语种判的，不然用户不知道在补哪一套。
                    VoiceRowFilter.LanguageMissing =>
                        $"「{VoiceLanguage}」没配、但别的语种已经配过的行。补齐这些就能对仗。",
                    _ => "表格里只剩这一范围的行；切换章节 / 返回会恢复全部。"
                });
            RefreshProjectTextToolPage();
        }

        /// <summary>
        /// 重建筛选菜单。
        ///
        /// 为什么放在代码里生成：最后一组「xxx语音」是按**当前章节的说话人**动态拼的，
        /// XAML 里写不出来；章节一切换，菜单就得跟着换。
        /// </summary>
        private void RebuildVoiceFilterFlyout()
        {
            if (ProjectTextToolVoiceFilterButton is null)
            {
                return;
            }

            var flyout = new MenuFlyout();

            void AddItem(string text, string tag)
            {
                var item = new MenuFlyoutItem { Text = text, Tag = tag };
                if (tag == "LanguageMissing")
                {
                    // 这一项的名字看不出方向，补一句悬停提示：
                    // 判的是**当前语种**缺不缺，别的语种有只是前提。
                    ToolTipService.SetToolTip(
                        item,
                        $"「{VoiceLanguage}」还没配、但别的语种已经配过的行。补次级语种时用它对齐。");
                }

                item.Click += ProjectTextToolVoiceFilterItem_Click;
                flyout.Items.Add(item);
            }

            AddItem("全部行", "All");
            AddItem("说话人语音", "AnyVoicedSpeaker");
            AddItem("已设置语音", "Configured");
            AddItem("未设置语音", "Missing");
            AddItem("语种缺失", "LanguageMissing");

            flyout.Items.Add(new MenuFlyoutSeparator());
            AddItem("未检查", "Unchecked");
            AddItem("不合规语音", "OffSpec");
            AddItem("缺少设置", "MissingVoiced");

            // 只给"有语音"的角色生成 —— 依据就是说话人标识里的勾选。
            // 没勾的角色不出现：这个菜单是拿来找配音的，不是角色字典。
            var speakers = GetChapterSpeakerKeys()
                .Where(key => IsSpeakerVoiced(key))
                .ToList();
            if (speakers.Count > 0)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                // 菜单也用原始写法：和语音设置里的显示保持一致。
                var rawNames = BuildChapterSpeakerRawNames();
                foreach (var key in speakers)
                {
                    AddItem($"{DisplaySpeaker(key, rawNames)}语音", $"Speaker:{key}");
                }
            }

            ProjectTextToolVoiceFilterButton.Flyout = flyout;
        }

        /// <summary>本章出现过的说话人（已归一化、去重、按名字排序）。</summary>
        private List<string> GetChapterSpeakerKeys()
        {
            return _projectTextRows
                .Where(row => _selectedTextToolChapter is not null &&
                    string.Equals(row.ChapterCode, _selectedTextToolChapter.Code, StringComparison.OrdinalIgnoreCase))
                .Select(row => ToSpeakerKey(row.Speaker))
                .Where(key => key.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// 本章「归一化说话人键 → 剧情表里的原始写法」，只给显示用。
        ///
        /// 角色卡查不到时显示原文，而不是归一化之后的键（`？？` → `??`，像乱码）。
        /// </summary>
        private Dictionary<string, string> BuildChapterSpeakerRawNames()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_selectedTextToolChapter is null)
            {
                return map;
            }

            foreach (var row in _projectTextRows)
            {
                if (!string.Equals(row.ChapterCode, _selectedTextToolChapter.Code, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var raw = row.Speaker?.Trim();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                map.TryAdd(ToSpeakerKey(raw), raw);
            }

            return map;
        }

        /// <summary>「语音设置」：音轨数 + 同步播放。走统一弹窗组件（见 Controls/ToolboxDialog.cs）。</summary>
        private async void ProjectTextToolVoiceSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            await ShowProjectTextToolVoiceSettingsAsync();
        }

        private async Task ShowProjectTextToolVoiceSettingsAsync()
        {
            if (_currentProject is null || _projectTextToolMode != ProjectTextToolMode.Voice)
            {
                return;
            }

            // 语种：列表里选一个（保存后生效）+ 一行输入新建。
            //
            // 【为什么不再用「音轨数」】音轨只是数字，切了也不会有第二套文件；
            // 现在每个语种是一个目录（Voice/<章>/<语种>/），换语种就是换一列语音。
            var languages = new List<string>(_voiceTrackSettings.Languages);
            var languagePanel = new StackPanel { Spacing = 2 };
            var languageRadios = new List<(string Language, RadioButton Radio)>();
            var languageErrorText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Foreground = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush
            };

            void RebuildLanguageList()
            {
                languagePanel.Children.Clear();
                languageRadios.Clear();
                var active = _voiceTrackSettings.GetActiveLanguage();
                foreach (var language in languages)
                {
                    var radio = new RadioButton
                    {
                        Content = language,
                        GroupName = "VoiceSettingsLanguage",
                        Tag = language,
                        IsChecked = string.Equals(language, active, StringComparison.OrdinalIgnoreCase)
                    };
                    languageRadios.Add((language, radio));
                    languagePanel.Children.Add(radio);
                }

                // 当前语种被删掉了：第一个顶上，保证总有一个选中。
                if (languageRadios.Count > 0 && languageRadios.All(pair => pair.Radio.IsChecked != true))
                {
                    languageRadios[0].Radio.IsChecked = true;
                }
            }

            RebuildLanguageList();

            var newLanguageBox = new TextBox
            {
                PlaceholderText = "例如：日本語 / English / 粵語",
                Width = 220
            };
            var addLanguageButton = new Button { Content = "添加" };
            void AddLanguage()
            {
                languageErrorText.Visibility = Visibility.Collapsed;
                languageErrorText.Text = string.Empty;

                var name = VoiceTrackSettings.NormalizeLanguageName(newLanguageBox.Text);
                if (name is null)
                {
                    languageErrorText.Text = "语种名不能为空，也不能带 \\ / : * ? \" < > | 或 ..";
                    languageErrorText.Visibility = Visibility.Visible;
                    return;
                }

                if (languages.Any(language => string.Equals(language, name, StringComparison.OrdinalIgnoreCase)))
                {
                    languageErrorText.Text = $"「{name}」已经在列表里了。";
                    languageErrorText.Visibility = Visibility.Visible;
                    return;
                }

                if (languages.Count >= VoiceTrackSettings.MaxLanguageCount)
                {
                    languageErrorText.Text = $"最多 {VoiceTrackSettings.MaxLanguageCount} 个语种。";
                    languageErrorText.Visibility = Visibility.Visible;
                    return;
                }

                languages.Add(name);
                newLanguageBox.Text = string.Empty;
                RebuildLanguageList();
                // 新加的语种默认选中：用户刚输的名字，多半就是要立刻给它配语音。
                languageRadios.First(pair =>
                    string.Equals(pair.Language, name, StringComparison.OrdinalIgnoreCase)).Radio.IsChecked = true;
            }

            addLanguageButton.Click += (_, _) => AddLanguage();
            newLanguageBox.KeyDown += (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    AddLanguage();
                    args.Handled = true;
                }
            };

            var newLanguageRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            newLanguageRow.Children.Add(newLanguageBox);
            newLanguageRow.Children.Add(addLanguageButton);

            var denoiseSwitch = new ToggleSwitch { IsOn = _voiceTrackSettings.UseUvrDenoise };
            var dropPreviewSwitch = new ToggleSwitch { IsOn = _voiceTrackSettings.PlayAfterDropImport };

            var languageSection = ToolboxDialog.BuildSection(
                "语种",
                new TextBlock
                {
                    Text = "每一行语音按语种分开存，选中的语种就是语音页正在编辑的那一列。",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
                },
                new ScrollViewer
                {
                    Content = languagePanel,
                    MaxHeight = 160,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                newLanguageRow,
                languageErrorText);

            // 分组 + 行式布局（2026-12-11）：
            // 原来五个字段竖排、每项"标签 / 控件 / 说明"三行，没有层级，
            // 内容一多就把「清空所有音频处理」挤出视野。现在按用途分组，
            // 每项一行（左标签右控件），说明贴在标签下。
            var form = ToolboxDialog.BuildSectionedForm(
                languageSection,
                ToolboxDialog.BuildSection(
                    "处理与导入",
                    ToolboxDialog.BuildRow(
                        "UVR 降噪",
                        denoiseSwitch,
                        "规整时先用 UVR-DeNoise 去底噪；一条要 1~2 分钟，赶时间可以关。"),
                    ToolboxDialog.BuildRow(
                        "拖入后试听",
                        dropPreviewSwitch,
                        "拖文件到某一行后自动播一遍；关掉则直接标成已设置，不发声。")),
                BuildSpeakerIndicatorSection(out var speakerChecks),
                ToolboxDialog.BuildDivider(),
                BuildVoiceResetField());

            var confirmed = await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                "语音设置",
                form,
                "保存",
                "取消",
                // 分组之后内容比原来高：给到 560，尽量一次看全，剩一点让内容区自己滚。
                contentMaxHeight: 560);
            if (!confirmed)
            {
                return;
            }

            // 选中的语种：列表里一定有勾上的一项（RebuildLanguageList 兜过底）。
            var selectedLanguage = languageRadios.FirstOrDefault(pair => pair.Radio.IsChecked == true).Language
                ?? languages[0];

            _voiceTrackSettings.Languages = languages;
            _voiceTrackSettings.ActiveLanguage = selectedLanguage;
            _voiceTrackSettings.PlayAfterDropImport = dropPreviewSwitch.IsOn;
            _voiceTrackSettings.UseUvrDenoise = denoiseSwitch.IsOn;
            // 只写**当前章**：别的章的勾选原样留着。
            _voiceTrackSettings.SetSpeakers(
                _selectedTextToolChapter?.Code ?? string.Empty,
                speakerChecks
                    .Where(pair => pair.Box.IsChecked == true)
                    .Select(pair => pair.Speaker));
            _voiceTrackSettings.Normalize();
            _voiceTrackSettingsStore.Write(_currentProject, _voiceTrackSettings);
            RefreshProjectTextToolPage();

            // 「清空所有音频处理」是在弹窗里点的，真正执行放到弹窗关掉之后 ——
            // 弹窗是模态的，在里面跑几十秒的还原用户啥也看不到。
            //
            // ⚠️ 这一段必须在**设置写完之后**：这个按钮和"保存"共用同一个主按钮，
            // 早先在这里直接 return，用户在弹窗里改的开关就全丢了（2026-11-09 用户报的）。
            if (_voiceResetRequested)
            {
                await ResetAllVoiceProcessingAsync();
                return;
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "语音设置已保存",
                $"当前语种 {VoiceLanguage}，共 {_voiceTrackSettings.Languages.Count} 个。");
        }

        /// <summary>
        /// 「语种：中文」：点开切语种，或者新建一个。
        ///
        /// 【为什么不用弹窗选】切语种是高频动作（录完中文录日文），
        /// 进一次设置弹窗再保存太绕；这里点一下直接换 ——
        /// 语音列、DB 列、检查 / 规整都跟着换到该语种的文件。
        /// </summary>
        private async void ProjectTextToolVoiceTrackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            foreach (var language in _voiceTrackSettings.Languages)
            {
                var target = language;
                var isActive = string.Equals(target, VoiceLanguage, StringComparison.OrdinalIgnoreCase);
                var item = new MenuFlyoutItem
                {
                    Text = isActive ? $"{target}（当前）" : target,
                    IsEnabled = !isActive
                };
                item.Click += (_, _) => SwitchVoiceLanguage(target);
                flyout.Items.Add(item);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            var addItem = new MenuFlyoutItem { Text = "新建语种…" };
            addItem.Click += async (_, _) =>
            {
                var name = await ShowNameInputDialogAsync("新建语种", "语种名称", string.Empty);
                if (string.IsNullOrWhiteSpace(name))
                {
                    return;
                }

                if (!_voiceTrackSettings.AddLanguage(name))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "没能新建这个语种",
                        "名字为空或带非法字符、和已有语种重名，或者已经有 8 个语种了。");
                    return;
                }

                _voiceTrackSettingsStore.Write(_currentProject, _voiceTrackSettings);
                SwitchVoiceLanguage(_voiceTrackSettings.Languages[^1]);
            };
            flyout.Items.Add(addItem);

            flyout.ShowAt(ProjectTextToolVoiceTrackButton);
        }

        /// <summary>
        /// 切到某个语种：记住选择、停掉试听，然后**就地**刷新和语种有关的三列。
        ///
        /// 【为什么不重铺表格】用户要来回对照听（中文一句、日文一句），
        /// 重铺会把滚动位置打回顶部、行也重新造一遍 —— 对照的锚点就没了
        /// （2026-12-12 用户：「切换语种的时候不要刷新布局，我是要来回对照听的」）。
        /// 所以这里只改：语音按钮文字 / DB 列数字 / 试听按钮可用性，行与滚动一律不动。
        ///
        /// 筛选也刻意不重算：重算会换掉行集合（比如「语种缺失」在新语种下变空），
        /// 同样会跳。提示里会说明筛选范围还是上一个语种的，点一次筛选可按新语种重算。
        /// </summary>
        private void SwitchVoiceLanguage(string language)
        {
            if (_currentProject is null ||
                string.Equals(VoiceLanguage, language, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            StopProjectVoicePreview();
            // 上一条播完留下的绿线属于上一个语种，切过来就收掉，别让它看着像"这条听过"。
            if (_voiceCompletedRowId is { } completedRowId)
            {
                HideVoiceProgressBar(completedRowId);
            }

            _voiceTrackSettings.ActiveLanguage = language;
            _voiceTrackSettingsStore.Write(_currentProject, _voiceTrackSettings);

            // 存在性缓存按路径记，换语种就是换一批路径 —— 清掉，别拿旧结果顶。
            _voiceFileExistenceCache.Clear();
            // DB 数字换成新语种的缓存（Prefill 只读、不测量，和进页时同一套口径）。
            _chapterVoiceLoudness.Clear();
            PrefillVoiceLoudnessFromCache();

            // 就地刷新每一行：按钮文字、DB 列、试听按钮。
            foreach (var rowId in _voiceButtons.Keys.ToList())
            {
                var voicePath = _projectVoiceMapState.GetPath(rowId, VoiceLanguage) ?? string.Empty;
                UpdateProjectVoiceButton(_voiceButtons[rowId], voicePath);
                RebindVoiceDbCell(rowId, voicePath);
                if (_voicePreviewButtons.TryGetValue(rowId, out var previewButton))
                {
                    UpdateProjectVoicePreviewButton(previewButton, voicePath);
                }
            }

            UpdateVoiceTrackButtonState();
            UpdateVoiceNormalizeButtonsState();

            ShowFloatingTip(
                InfoBarSeverity.Informational,
                $"已切到「{language}」语音",
                _voiceRowFilter == VoiceRowFilter.All
                    ? "这一列的语音、DB 列和检查 / 规整都只针对该语种；表格和滚动位置不动。"
                    : "筛选范围还是上一个语种算出来的；点一次筛选可按当前语种重算。");
        }

        private Dictionary<string, CharacterInfo> _speakerDirectory = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 说话人的**归一化键**。
        ///
        /// <para>⚠️ 规则**不在这个文件里** —— 唯一实现是
        /// <see cref="StorySpeakerService.NormalizeKey"/>。以前这里自己写了一份
        /// （NFKC + 折叠空白），而剧情编辑器查角色走的是"只 trim + 忽略大小写"，
        /// 同一个「？」的全角写法和半角写法于是两边判得不一样。
        /// 现在两边都走 Service 那一份，改口径只改一个地方。</para>
        ///
        /// <para>保留这个薄壳是为了让本文件里 7 处调用点不用改（读起来也仍然是
        /// "把这一行的话者算成键"这件事）。</para>
        /// </summary>
        private static string ToSpeakerKey(string? raw) => StorySpeakerService.NormalizeKey(raw);

        /// <summary>
        /// 这一行的说话人是否在**本章**被勾成"有语音"。
        ///
        /// 必须带章节：同名角色在不同章可能不是同一个人，
        /// 全局共用一份勾选会把第二章的"？"当成第一章的"？"（2026-11-04 用户实测）。
        /// </summary>
        private bool IsSpeakerVoiced(string speakerKey)
        {
            if (_selectedTextToolChapter is not { } chapter || string.IsNullOrEmpty(speakerKey))
            {
                return false;
            }

            return _voiceTrackSettings
                .GetSpeakers(chapter.Code)
                .Contains(speakerKey, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>列表里显示的名字：能对上角色就显示中文名，其余原样（`?`、`???`、`梦凪`…）。</summary>
        /// <summary>
        /// 说话人的显示名：登记过角色卡就用中文名，否则退回剧情表里的**原始写法**。
        ///
        /// 【为什么要 rawNames】显示归一化键会把 `？？` 变成 `??`
        ///（NFKC + 折叠空白），看着像乱码（2026-12-11 截图里那一项就是它）。
        /// </summary>
        private string DisplaySpeaker(string key, IReadOnlyDictionary<string, string>? rawNames = null)
        {
            if (_speakerDirectory.TryGetValue(key, out var character))
            {
                return character.Name;
            }

            if (rawNames is not null &&
                rawNames.TryGetValue(key, out var raw) &&
                !string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }

            return key;
        }

        /// <summary>
        /// 说话人标识：把本章出现过、且被勾了「有语音」的角色，在台词行左侧画一条角色色竖线。
        /// 列表放在弹窗内滚动 —— 一章几十个角色，平铺会把弹窗撑成一条长龙。
        /// </summary>
        /// <summary>
        /// 「说话人标识」分组：本章每个说话人一行勾选，勾上的角色台词行左侧会显示色线。
        ///
        /// 【为什么限高 6 行】说话人一多，列表会把整个弹窗撑到需要滚两次 ——
        /// 外层内容滚一次、列表自己再滚一次。限高之后只有列表内部滚，
        /// 弹窗高度稳定（2026-12-11）。
        ///
        /// 【全选 / 清空】限高之后"逐个点"变成体力活，给角色多的章节留两颗小按钮。
        /// </summary>
        private UIElement BuildSpeakerIndicatorSection(out List<(string Speaker, CheckBox Box)> checks)
        {
            // out 参数不能在 lambda 里捕获（CS1628）：先落到局部变量，
            // 列表还是同一个实例，全选 / 清空的 lambda 用 pairs。
            var pairs = new List<(string Speaker, CheckBox Box)>();
            checks = pairs;

            var speakers = GetChapterSpeakerKeys();

            if (speakers.Count == 0)
            {
                return ToolboxDialog.BuildSection(
                    "说话人标识",
                    new TextBlock
                    {
                        Text = "本章的剧情表里还没有填说话人（TalkChar）。",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
                    });
            }

            // 查不到角色卡时显示原文（见 DisplaySpeaker 的注释）。
            var rawNames = BuildChapterSpeakerRawNames();

            var list = new StackPanel { Spacing = 2 };
            foreach (var key in speakers)
            {
                var box = new CheckBox
                {
                    Content = DisplaySpeaker(key, rawNames),
                    Tag = key,
                    IsChecked = IsSpeakerVoiced(key)
                };
                pairs.Add((key, box));
                list.Children.Add(box);
            }

            var selectAllButton = new HyperlinkButton { Content = "全选" };
            var clearAllButton = new HyperlinkButton { Content = "清空" };
            selectAllButton.Click += (_, _) =>
            {
                foreach (var pair in pairs)
                {
                    pair.Box.IsChecked = true;
                }
            };
            clearAllButton.Click += (_, _) =>
            {
                foreach (var pair in pairs)
                {
                    pair.Box.IsChecked = false;
                }
            };

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(selectAllButton);
            actions.Children.Add(clearAllButton);

            // 说明与两颗小按钮同一行：说明占满剩余宽度，按钮靠右，省一行高度。
            var header = new Grid { ColumnSpacing = 8 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = "勾上的角色，台词行左侧会显示专属色竖线。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            });
            Grid.SetColumn(actions, 1);
            header.Children.Add(actions);

            var scroller = new ScrollViewer
            {
                Content = list,
                // 6 行：CheckBox 一行约 32，再多整个弹窗就要靠外层滚了。
                MaxHeight = 192,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            return ToolboxDialog.BuildSection("说话人标识", header, scroller);
        }

        /// <summary>
        /// 角色目录的会话缓存。
        ///
        /// 【为什么缓存】切章节、改筛选、改名 / 移除语音都会重铺表格，
        /// 而角色目录（扫角色文件夹、逐角色读 meta）跟这些操作一点关系都没有。
        /// 每次重铺都重读一遍，切章节就白等几十毫秒（2026-12-11 语音页加载卡顿）。
        ///
        /// 【什么时候清】每次**进**语音页清空（<see cref="OpenProjectTextTool"/>）：
        /// 用户可能刚在素材页改过角色颜色 / 名字，进页那一下要拿到最新的。
        /// 同一页里的切章节 / 切筛选复用即可。
        /// </summary>
        private Dictionary<string, CharacterInfo>? _speakerDirectoryCache;

        private string? _speakerDirectoryCacheProjectPath;

        /// <summary>
        /// 角色目录：把素材库里的角色按**代号**和**中文名**各登记一次（同一角色指向同一份数据）。
        ///
        /// 剧情表里 TalkChar 有的是代号（`Xia`）、有的是中文名（`梦凪`），
        /// 两边都要能查到，否则代号那批会显示成英文、颜色也取不到。
        /// 每次重铺读一次，不逐行读文件。
        /// </summary>
        private Dictionary<string, CharacterInfo> BuildSpeakerDirectory()
        {
            var directory = new Dictionary<string, CharacterInfo>(StringComparer.OrdinalIgnoreCase);
            if (_currentProject is null)
            {
                return directory;
            }

            // 同一页里反复重铺时直接用上次的结果（切章节 / 切筛选都属于这种情况）。
            if (_speakerDirectoryCache is { } cached &&
                string.Equals(_speakerDirectoryCacheProjectPath, _currentProject.Path, StringComparison.OrdinalIgnoreCase))
            {
                return cached;
            }

            try
            {
                var library = _projectWorkspaceService.ResolveProjectAssetLibrary(Settings.ProjectRootPath, _currentProject);
                if (library is null)
                {
                    return directory;
                }

                foreach (var character in _characterWorkspaceService.GetCharactersByName(library))
                {
                    var codeKey = ToSpeakerKey(character.Code);
                    if (codeKey.Length > 0)
                    {
                        directory[codeKey] = character;
                    }

                    var nameKey = ToSpeakerKey(character.Name);
                    if (nameKey.Length > 0)
                    {
                        directory[nameKey] = character;
                    }
                }
            }
            catch (Exception error)
            {
                // 读不到不该让页面开不了 —— 退回按名字算的稳定色、原样显示。
                AppendLog(LogKind.Warning, "读取角色目录失败，说话人将显示原始代号并使用生成色。", error);
                return directory;
            }

            _speakerDirectoryCache = directory;
            _speakerDirectoryCacheProjectPath = _currentProject.Path;
            return directory;
        }

        /// <summary>
        /// 说话人颜色的画刷缓存，key = 归一化后的说话人。
        ///
        /// 同一角色在一屏里往往有几十上百行（每行左侧那条角色色竖线），
        /// 原来每行都 new 一只同色的 SolidColorBrush。颜色是磁盘元数据派生的，
        /// 每次重铺页面时清空 —— 那时角色颜色可能已经改过。
        /// </summary>
        private readonly Dictionary<string, Brush> _speakerBrushCache =
            new(StringComparer.OrdinalIgnoreCase);

        private Brush ResolveSpeakerBrush(string speakerKey)
        {
            if (_speakerBrushCache.TryGetValue(speakerKey, out var cached))
            {
                return cached;
            }

            Brush brush;
            if (_speakerDirectory.TryGetValue(speakerKey, out var character) &&
                TryParseHexColor(character.ColorHex, out var configured))
            {
                brush = new SolidColorBrush(configured);
            }
            else
            {
                // 没设颜色的角色：用名字算一个**稳定**的颜色。
                // 不能用 string.GetHashCode()——.NET 里它每个进程都不一样，重启就换色。
                var hash = 0;
                foreach (var ch in speakerKey)
                {
                    hash = unchecked(hash * 31 + ch) & 0x7FFFFFFF;
                }

                brush = new SolidColorBrush(FromHsl(hash % 360, 0.55, 0.58));
            }

            _speakerBrushCache[speakerKey] = brush;
            return brush;
        }

        private static bool TryParseHexColor(string hex, out Windows.UI.Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(hex))
            {
                return false;
            }

            var text = hex.Trim().TrimStart('#');
            if (text.Length == 8)
            {
                text = text[2..]; // 带 alpha 的写法只取 RGB
            }

            if (text.Length != 6 ||
                !byte.TryParse(text[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
                !byte.TryParse(text[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
                !byte.TryParse(text[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                return false;
            }

            color = Windows.UI.Color.FromArgb(0xFF, r, g, b);
            return true;
        }

        private static Windows.UI.Color FromHsl(double hueDegrees, double saturation, double lightness)
        {
            var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
            var hue = hueDegrees / 60d;
            var x = chroma * (1 - Math.Abs(hue % 2 - 1));
            var (r1, g1, b1) = hue switch
            {
                < 1 => (chroma, x, 0d),
                < 2 => (x, chroma, 0d),
                < 3 => (0d, chroma, x),
                < 4 => (0d, x, chroma),
                < 5 => (x, 0d, chroma),
                _ => (chroma, 0d, x)
            };
            var m = lightness - chroma / 2;
            return Windows.UI.Color.FromArgb(
                0xFF,
                (byte)Math.Round((r1 + m) * 255),
                (byte)Math.Round((g1 + m) * 255),
                (byte)Math.Round((b1 + m) * 255));
        }

        private void UpdateVoiceTrackButtonState()
        {
            if (ProjectTextToolVoiceTrackButton is null)
            {
                return;
            }

            var count = _voiceTrackSettings.Languages.Count;
            ProjectTextToolVoiceTrackButton.Content = $"语种：{VoiceLanguage}";
            // 只有一个语种时也要能点开 —— 菜单里有「新建语种…」。
            ProjectTextToolVoiceTrackButton.IsEnabled = true;
            ToolTipService.SetToolTip(
                ProjectTextToolVoiceTrackButton,
                count > 1
                    ? $"当前语种「{VoiceLanguage}」/ 共 {count} 个，点击切换或新建"
                    : "目前只有「默认」一个语种；点开可以新建语种");
        }

        /// <summary>
        /// 本次重铺里「这个语音路径存在吗」的缓存。
        ///
        /// 同一行会被问三次：筛选一次、建行一次、试听按钮一次。
        /// 一千行的章节就是三千次 <c>File.Exists</c>，而铺行期间文件不会自己长出来、
        /// 也不会被删掉 —— 一次重铺的生命周期内缓存足够。
        /// 每次 <see cref="RefreshProjectTextToolPage"/> 开头清空。
        /// </summary>
        private readonly Dictionary<string, bool> _voiceFileExistenceCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>带缓存的存在性判断，见 <see cref="_voiceFileExistenceCache"/>。</summary>
        private bool VoiceFileExistsCached(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            if (_voiceFileExistenceCache.TryGetValue(path, out var exists))
            {
                return exists;
            }

            exists = File.Exists(path);
            _voiceFileExistenceCache[path] = exists;
            return exists;
        }

        /// <summary>
        /// 按当前筛选范围过滤语音行。
        ///
        /// 「超差 / 未检查」依赖响度数据，只对**已设置语音**的行有意义 ——
        /// 没语音的行放进来只会是一片横线，徒增噪音。
        /// </summary>
        private List<ProjectTextRow> ApplyVoiceRowFilter(List<ProjectTextRow> rows)
        {
            if (_voiceRowFilter == VoiceRowFilter.All)
            {
                return rows;
            }

            // 「语种缺失」要按行问"别的语种有没有配"：判据抽在 VoiceCoverageService
            //（文本分区的语音查账用同一份）；先把"别的语种里真有文件"的行 Id 收成集合，
            // 避免每行都去翻一遍整张映射（一千行 × 几百条）。
            HashSet<string>? rowsVoicedInOtherLanguages = null;
            if (_voiceRowFilter == VoiceRowFilter.LanguageMissing)
            {
                rowsVoicedInOtherLanguages = VoiceCoverageService.CollectRowsVoicedInOtherLanguages(
                    _projectVoiceMapState,
                    VoiceLanguage,
                    VoiceFileExistsCached);
            }

            return rows.Where(row =>
            {
                var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
                // 判据（映射里有这一行 + 文件真在）和文本分区的语音标识共用这一份。
                var hasVoice = VoiceCoverageService.HasVoice(
                    _projectVoiceMapState, VoiceLanguage, row.Id, VoiceFileExistsCached);
                var speakerKey = ToSpeakerKey(row.Speaker);

                switch (_voiceRowFilter)
                {
                    // 「说话人语音」：这个角色的所有台词，不管录没录 ——
                    // 用来按角色过一遍"该配的都在不在"，是最常用的看法。
                    case VoiceRowFilter.AnyVoicedSpeaker:
                        return IsSpeakerVoiced(speakerKey);

                    case VoiceRowFilter.Configured:
                        return hasVoice;

                    case VoiceRowFilter.Missing:
                        return !hasVoice;

                    // 「语种缺失」：当前语种没有，但别的语种有 —— 补对仗用。
                    // 只看当前语种缺不缺，别的语种有没有是**前提**，不是范围。
                    case VoiceRowFilter.LanguageMissing:
                        return VoiceCoverageService.IsLanguageMissing(
                            _projectVoiceMapState,
                            VoiceLanguage,
                            row.Id,
                            rowsVoicedInOtherLanguages!,
                            VoiceFileExistsCached);

                    // 「缺少设置」：说话人那边勾了"该角色有语音"，但这行还没配文件。
                    // 这是唯一能"按预期找出漏配"的筛选 —— 光看"未设置"会把旁白也带上。
                    case VoiceRowFilter.MissingVoiced:
                        return !hasVoice && speakerKey.Length > 0 &&
                            IsSpeakerVoiced(speakerKey);

                    case VoiceRowFilter.Speaker:
                        return speakerKey.Length > 0 &&
                            string.Equals(speakerKey, _voiceRowFilterSpeaker, StringComparison.OrdinalIgnoreCase);
                }

                // 后面两项都要看响度数据，没语音的行不参与。
                if (!hasVoice)
                {
                    return false;
                }

                // voicePath 在上面已经判过非空（hasVoice），这里给个 ! 让编译器也认可。
                var name = Path.GetFileName(voicePath!);
                var measured = _chapterVoiceLoudness.TryGetValue(name, out var item) && item.Measurement.IsUsable;

                if (_voiceRowFilter == VoiceRowFilter.OffSpec)
                {
                    // 包含"被峰值卡住"的：它们确实没合规，只是规整修不了 ——
                    // 筛选要把它们露出来，别让人以为只剩达标的。
                    return measured && item!.NeedsFix;
                }

                // 剩下只有「未检查」：有语音、但这次没量过（DB 列是横线）。
                return !measured;
            }).ToList();
        }

        /// <summary>
        /// 当前筛选范围的中文名（筛选后弹一条轻提示用）。
        ///
        /// 标题下面那行常驻小字已经去掉（2026-12-12 用户：「去掉底下那些小字」），
        /// 筛选状态改成"点了才说一句"，不再常年挂在标题下面。
        /// </summary>
        private string DescribeVoiceRowFilter() =>
            _voiceRowFilter switch
            {
                VoiceRowFilter.AnyVoicedSpeaker => "说话人语音",
                VoiceRowFilter.Configured => "已设置语音",
                VoiceRowFilter.Missing => "未设置语音",
                VoiceRowFilter.LanguageMissing => "语种缺失",
                VoiceRowFilter.Unchecked => "未检查",
                VoiceRowFilter.OffSpec => "不合规语音",
                VoiceRowFilter.MissingVoiced => "缺少设置",
                VoiceRowFilter.Speaker => $"{DisplaySpeaker(_voiceRowFilterSpeaker ?? string.Empty)}的台词",
                _ => "全部行"
            };

        /// <summary>
        /// 只重载当前章节的文本行：从剧情编辑器跳过来时，刚改的文本 / 新插入的行
        /// 还没进 <c>_projectTextRows</c>，不重载就会"定位不到"。
        /// 保留原来的章节顺序，不整项目重读。
        /// </summary>
        private void ReloadProjectTextRowsForChapter(ChapterInfo chapter)
        {
            if (_currentProject is null)
            {
                return;
            }

            var refreshed = _projectTextDataService.LoadTextRows(_currentProject, new[] { chapter });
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

            // 这一章的内存数据刚换成磁盘最新版：指纹跟着重算。
            // 从剧情编辑器跳回语音页时（先 Reload 这一章、再进页），
            // 指纹能对上就不会再白读一遍全项目。
            _projectTextRowsFingerprint = BuildProjectTextRowsFingerprint(
                _currentProject,
                _projectWorkspaceService.GetChapters(_currentProject)
                    .OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList());
        }

        /// <summary>
        /// 在语音表里定位到 StableId 对应的那一行：滚到中间 + 2.5 秒高亮。
        /// 只认 StableId，找不到就明说，不做"按行号猜"。
        /// </summary>
        private void LocateProjectTextVoiceRow(string stableRowId, string chapterCode)
        {
            if (_projectTextToolMode != ProjectTextToolMode.Voice)
            {
                return;
            }

            var target = _projectTextRows.FirstOrDefault(row =>
                string.Equals(row.ChapterCode, chapterCode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(row.StableRowId, stableRowId, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没定位到这一句",
                    "这一句没有文本或还没保存，语音页里没有对应行。");
                return;
            }

            _pendingVoiceLocateRowId = target.Id;
            TryLocatePendingVoiceRow();
        }

        private void TryLocatePendingVoiceRow()
        {
            var rowId = _pendingVoiceLocateRowId;
            if (rowId is null)
            {
                return;
            }

            // 数据还在后台读、表格里只有「正在读取」占位：把定位意图留着，
            // 等 RefreshProjectTextToolPage 铺完行再定位 ——
            // 这里要是当成"找不到"清掉，从剧情编辑器跳过来就永远定位不到
            //（2026-12-11 语音页加载改成后台读之后新增的分支）。
            if (_projectTextToolLoading)
            {
                return;
            }

            var grid = ProjectTextToolTablePanel.Children
                .OfType<Grid>()
                .FirstOrDefault(child => child.Tag is string id &&
                    string.Equals(id, rowId, StringComparison.OrdinalIgnoreCase));
            if (grid is null)
            {
                _pendingVoiceLocateRowId = null;
                ShowFloatingTip(InfoBarSeverity.Warning, "没定位到这一句", "语音页里没有这一行（可能被筛选掉了）。");
                return;
            }

            _pendingVoiceLocateRowId = null;
            ClearVoiceLocateHighlight();

            var highlight = new Border
            {
                BorderBrush = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                IsHitTestVisible = false,
                Margin = new Thickness(2)
            };
            Grid.SetColumnSpan(highlight, grid.ColumnDefinitions.Count);
            grid.Children.Add(highlight);
            _voiceLocatedRowHighlight = highlight;

            grid.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.5
            });

            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2.5);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                ClearVoiceLocateHighlight();
            };
            _voiceLocatedRowHighlightTimer = timer;
            timer.Start();
        }

        private void ClearVoiceLocateHighlight()
        {
            _voiceLocatedRowHighlightTimer?.Stop();
            _voiceLocatedRowHighlightTimer = null;

            var highlight = _voiceLocatedRowHighlight;
            _voiceLocatedRowHighlight = null;
            if (highlight?.Parent is Panel parent)
            {
                parent.Children.Remove(highlight);
            }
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

            PlaySelectionSound();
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

            var chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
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

        /// <summary>
        /// 上一次读进 <c>_projectTextRows</c> 时算的指纹（见
        /// <see cref="BuildProjectTextRowsFingerprint"/>）。相同就说明磁盘上的
        /// 章节文档一个都没动过，可以直接复用内存里的行。
        /// </summary>
        private string? _projectTextRowsFingerprint;

        /// <summary>首帧先铺多少行：铺完这批页面立刻有内容，其余分帧补。</summary>
        private const int ProjectTextFirstBatchRows = 40;

        /// <summary>之后每帧铺多少行。一帧二十来行，滚轮和点击不会明显掉帧。</summary>
        private const int ProjectTextNextBatchRows = 20;

        private void RefreshProjectTextToolPage()
        {
            // 数据已经到了、页面开始铺行：加载态在这里结束。
            _projectTextToolLoading = false;
            // 每重铺一版就换一个代号：上一版还没铺完的批次看到代号变了会自己收手
            //（见 RenderProjectTextRows），不会往新表格里追加旧章节的行。
            var renderGeneration = ++_projectTextRowRenderGeneration;
            // 文件存在性缓存只活一次重铺：上一版铺行时的结果不能带到这一版
            //（用户可能在两次重铺之间换了 / 删了语音）。
            _voiceFileExistenceCache.Clear();
            ProjectTextToolTablePanel.Children.Clear();
            // 重铺会把定位高亮一起清掉；定时器也在这里收，别让它对着旧行操作。
            ClearVoiceLocateHighlight();
            // 重铺会把行控件全部新造一遍，旧的 DB 单元格引用必须一起作废，
            // 否则后台测量回来会往已经不在界面上的 TextBlock 里写字（改了也看不见）。
            ResetVoiceLoudnessColumnState();
            // 缓存**在铺行之前**就读进来：这样第一屏画出来就带着数字，
            // 不会先闪一片「…」再被后台填上（那看起来像在卡）。
            PrefillVoiceLoudnessFromCache();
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

            // 音轨设置跟着项目走（{项目}/Tools/voice.settings.json）。每次重铺读一遍：
            // 文件很小，换来的是"改了设置不用重启、也不会和磁盘对不上"。
            if (_currentProject is not null)
            {
                _voiceTrackSettings = _voiceTrackSettingsStore.Read(_currentProject);

                // 旧值可能存的是原始写法（`？`、`Xia`）——读进来先按**本章**归一化一遍，
                // 否则勾选框会因为按键比对不上而全部变成未勾选。
                if (_selectedTextToolChapter is { } chapter)
                {
                    var normalized = _voiceTrackSettings
                        .GetSpeakers(chapter.Code)
                        .Select(ToSpeakerKey)
                        .Where(key => key.Length > 0)
                        .ToList();
                    _voiceTrackSettings.SetSpeakers(chapter.Code, normalized);
                }

                // 角色目录一次读齐，逐行判断时只查字典（否则每行都会去读角色文件）。
                _speakerDirectory = _projectTextToolMode == ProjectTextToolMode.Voice
                    ? BuildSpeakerDirectory()
                    : new Dictionary<string, CharacterInfo>(StringComparer.OrdinalIgnoreCase);

                // 说话人颜色画刷也跟着重算：重铺时角色颜色可能刚被改过。
                _speakerBrushCache.Clear();
            }

            UpdateVoiceTrackButtonState();
            // 菜单最后那组「xxx语音」依赖本章说话人，章节一换就得重建。
            RebuildVoiceFilterFlyout();
            if (_selectedTextToolChapter is null)
            {
                ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice ? "文本语音" : "文本本地化";
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("暂无可显示文本。"));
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
            _visibleVoiceRows = rows;
            ProjectTextToolTitleText.Text = _projectTextToolMode == ProjectTextToolMode.Voice
                ? $"文本语音 {_selectedTextToolChapter.Name}"
                : $"文本本地化 {_selectedTextToolChapter.Name}";

            ProjectTextToolTablePanel.Children.Add(CreateProjectTextTableHeader(
                _projectTextToolMode == ProjectTextToolMode.Voice ? "语音文件" : _selectedLocalizationLanguage,
                _projectTextToolMode == ProjectTextToolMode.Voice,
                _projectTextToolMode == ProjectTextToolMode.Voice));
            if (rows.Count == 0)
            {
                ProjectTextToolTablePanel.Children.Add(CreateProjectTextEmptyRow("这个章节还没有可编辑的文本。"));
                return;
            }

            RenderProjectTextRows(rows, chapterRows.Count, renderGeneration, 0);
        }

        /// <summary>
        /// 分帧把当前章节的行铺进表格。
        ///
        /// 【为什么不再一口气铺完】语音页是 <c>StackPanel</c> + <c>ScrollViewer</c>，
        /// 没有虚拟化：一章最多能到一千行（WHK-M5-00 实测 1008 行），每行十几个控件，
        /// 一次性 <c>Children.Add</c> 上千行要卡好几秒 —— 这段时间窗口是白的、
        /// 滚轮也没反应（用户 2026-12-11 反馈「加载卡顿」）。
        /// 拆成每帧一批之后，首帧只铺 <see cref="ProjectTextFirstBatchRows"/> 行：
        /// 页面立刻可见，剩下的在后续帧里补，界面始终能响应。
        ///
        /// 收尾动作（规整按钮状态、跨页定位）必须等**最后一批**铺完再做：
        /// 它们要按"整张表"判断，早做会拿到半张表的结果。
        /// </summary>
        private void RenderProjectTextRows(
            List<ProjectTextRow> rows,
            int chapterRowCount,
            int generation,
            int startIndex)
        {
            // 这一批铺到一半用户切了章节 / 切回本地化页：旧批次自己停下，
            // 否则会往已经被清空的表格里继续追加上一章的行。
            if (generation != _projectTextRowRenderGeneration)
            {
                return;
            }

            var batchSize = startIndex == 0 ? ProjectTextFirstBatchRows : ProjectTextNextBatchRows;
            var endIndex = Math.Min(rows.Count, startIndex + batchSize);
            var isVoice = _projectTextToolMode == ProjectTextToolMode.Voice;
            // 本地化页每一行都要用同一份语言映射：提到循环外取一次，
            // 而不是像原来那样在循环里反复 GetCurrentLocalizationLanguageMap()。
            Dictionary<string, string>? languageMap = isVoice ? null : GetCurrentLocalizationLanguageMap();

            for (var index = startIndex; index < endIndex; index++)
            {
                var row = rows[index];
                if (isVoice)
                {
                    var value = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage) ?? string.Empty;
                    ProjectTextToolTablePanel.Children.Add(CreateProjectTextVoiceTableRow(row, value, chapterRowCount));
                }
                else
                {
                    var value = languageMap!.TryGetValue(row.Id, out var localizedText) ? localizedText : string.Empty;
                    ProjectTextToolTablePanel.Children.Add(CreateProjectTextLocalizationTableRow(row, value, languageMap));
                }
            }

            if (endIndex < rows.Count)
            {
                // 让当前帧先完成布局和绘制，再排下一批 —— 每帧只吃一小段 CPU。
                // Low 优先级：用户在这期间的滚轮 / 点击永远排在铺行前面。
                if (!DispatcherQueue.TryEnqueue(
                        DispatcherQueuePriority.Low,
                        () => RenderProjectTextRows(rows, chapterRowCount, generation, endIndex)))
                {
                    // 排不进队列（窗口正在关闭等）：就地同步补完，别留半张表。
                    // 这条分支里 TryEnqueue 仍可能失败，所以只继续铺，不再递归排帧。
                    RenderRemainingProjectTextRows(rows, chapterRowCount, generation, endIndex, isVoice, languageMap);
                }

                return;
            }

            // 「规整语音」的可用性只取决于 DB 列里有没有超差项。行铺完之后才判一次：
            // 缓存里带回来的旧结果也算数，所以「什么都没点、但上次查出有问题」时它是能点的。
            UpdateVoiceNormalizeButtonsState();

            // 从剧情编辑器跳过来时，行是这次才铺的：铺完再定位。
            if (_pendingVoiceLocateRowId is not null)
            {
                TryLocatePendingVoiceRow();
            }
        }

        /// <summary>
        /// <see cref="RenderProjectTextRows"/> 的同步兜底：队列排不进时一口气铺完。
        /// 只用于窗口关闭边缘这种一次性的极端情况，正常路径永远走分帧。
        /// </summary>
        private void RenderRemainingProjectTextRows(
            List<ProjectTextRow> rows,
            int chapterRowCount,
            int generation,
            int startIndex,
            bool isVoice,
            Dictionary<string, string>? languageMap)
        {
            for (var index = startIndex; index < rows.Count; index++)
            {
                if (generation != _projectTextRowRenderGeneration)
                {
                    return;
                }

                var row = rows[index];
                if (isVoice)
                {
                    var value = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage) ?? string.Empty;
                    ProjectTextToolTablePanel.Children.Add(CreateProjectTextVoiceTableRow(row, value, chapterRowCount));
                }
                else
                {
                    var value = languageMap!.TryGetValue(row.Id, out var localizedText) ? localizedText : string.Empty;
                    ProjectTextToolTablePanel.Children.Add(CreateProjectTextLocalizationTableRow(row, value, languageMap));
                }
            }

            UpdateVoiceNormalizeButtonsState();
            if (_pendingVoiceLocateRowId is not null)
            {
                TryLocatePendingVoiceRow();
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

            // 和立绘图层、背景图、道具、音效、视频、滤镜统一走同一个两段式弹窗（英文 / 中文）。
            // 以前这里是单字段「备注」，是项目里最后几处还没统一的重命名入口之一。
            //
            // 预览按语音的真实命名走：`Vo-02-备注.wav`（key 是 Vo-02，用连字符接备注），
            // 不是下划线 —— 写错预览就和实际改出来的名字对不上。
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

            var updatedPath = _projectVoiceAssetService.UpdateRemark(
                _currentProject,
                row,
                rowCount,
                remarkInput,
                _projectVoiceMapState,
                VoiceLanguage);

            // 改名换掉了文件名，而响度缓存是**按文件名索引**的 —— 不把它一起搬，
            // 这一行的「时长 / DB」立刻变成横线（用户看到的就是"数据丢了"）。
            CarryVoiceLoudnessToRenamedFile(voicePath, updatedPath);

            _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);
            TouchProjectLastEditedAt(_currentProject);
            if (button is not null)
            {
                UpdateProjectVoiceButton(button, updatedPath);
                if (previewButton is not null)
                {
                    UpdateProjectVoicePreviewButton(previewButton, updatedPath);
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

        /// <param name="skipConfirm">
        /// 批量操作时用：确认框由调用方统一弹一次，这里不再逐条问，
        /// 也不再逐条重铺页面（533 行重铺一次约 1 秒，批量会等到崩溃）。
        /// </param>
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

            var removedPath = _projectVoiceAssetService.RemoveVoice(
                _currentProject, row, _projectVoiceMapState, VoiceLanguage);
            StopProjectVoicePreview();
            _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);
            TouchProjectLastEditedAt(_currentProject);
            if (button is not null)
            {
                UpdateProjectVoiceButton(button, string.Empty);
                // 移除后清掉查询键，别让那一行继续挂着上一条的数字。
                RebindVoiceDbCell(row.Id, string.Empty);
                if (previewButton is not null)
                {
                    UpdateProjectVoicePreviewButton(previewButton, string.Empty);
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

        private static UIElement CreateProjectTextTableHeader(
            string valueHeader,
            bool includeVoicePreview,
            bool includeLoudness)
        {
            var grid = CreateProjectTextGrid(includeVoicePreview, includeLoudness);
            grid.Background = Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"] as Brush;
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

        private static UIElement CreateProjectTextEmptyRow(string text)
        {
            var border = new Border
            {
                Padding = new Thickness(12),
                BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            return border;
        }

        /// <summary>
        /// 语音行里三个只起装饰作用、颜色永远不变的画刷。
        ///
        /// 【为什么提到字段里共享】原来每建一行就 new 一只：透明命中背景、
        /// 播放进度条的白条、批量选择的渐变条。一千行就是三千只 Brush 白扔
        /// （2026-12-11 语音页加载卡顿）。Brush 本来就允许在多个元素间共享，
        /// 资源字典里的画刷也是这么用的；这三只的颜色不会被行状态改动。
        /// </summary>
        private readonly SolidColorBrush _voiceRowTransparentHitBrush =
            new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        private readonly SolidColorBrush _voiceProgressTrackBrush =
            new(Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));

        private readonly LinearGradientBrush _voiceSelectOverlayBrush = new()
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x7C, 0x3A, 0xED), Offset = 0.0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x63, 0x66, 0xF1), Offset = 0.5 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6), Offset = 1.0 }
            }
        };

        private Grid CreateProjectTextVoiceTableRow(ProjectTextRow row, string value, int rowCount)
        {
            var grid = CreateProjectTextGrid(includeVoicePreview: true, includeLoudness: true);
            grid.Children.Add(CreateProjectTextSourceCell(row));
            var hasVoice = VoiceFileExistsCached(value);
            var button = new Button
            {
                // 520 → 240：语音列砍半之后，520 会把这一列顶回去，DB 列就没地方站了。
                MinWidth = 240,
                Margin = new Thickness(8),
                Tag = row.Id
            };
            UpdateProjectVoiceButton(button, hasVoice ? value : string.Empty);
            // 批量规范命名时要就地改按钮文字，这里登记一份（见 NormalizeVoiceFileNames）。
            _voiceButtons[row.Id] = button;
            var previewButton = CreateProjectVoicePreviewButton(row, hasVoice ? value : string.Empty);
            // 右键菜单**延迟到第一次悬停 / 聚焦时再建**（2026-12-11，语音页加载卡顿）。
            //
            // 每行 7 项菜单 + 7 个闭包，一章最多一千行就是七千个对象白建在内存里，
            // 而绝大多数行用户一次右键都不会点。悬停一定发生在右键之前
            //（触摸长按同样会先触发 PointerEntered），键盘操作走 GotFocus，
            // 所以真要弹菜单的时候它已经建好了。
            //
            // 不共享同一只 Flyout 实例：同一个 MenuFlyout 挂在多个元素上，
            // 一边还开着的时候打开另一边会抛未处理异常（microsoft-ui-xaml#9504），
            // 这种坑不值得为了省几个对象去踩。
            void EnsureVoiceRowMenu()
            {
                if (button.ContextFlyout is not null)
                {
                    return;
                }

                // 「从其他语种复制」：有些语音多语种通用（语气词 / 拟声 / 非语言短音），
                // 直接拷一份到当前语种，不必每个语种各录一遍。
                // 别的语种也没有这一行时置灰，免得点了只能看到一句"没有"。
                var copySources = GetVoiceSourcesInOtherLanguages(row.Id);
                var copyFromOtherLanguageItem = GridViewItemFactory.CreateMenuItem(
                    "从其他语种复制",
                    async (_, _) => await CopyVoiceFromOtherLanguageAsync(row, rowCount));
                copyFromOtherLanguageItem.IsEnabled = copySources.Count > 0;
                if (copySources.Count == 0)
                {
                    ToolTipService.SetToolTip(copyFromOtherLanguageItem, "别的语种也没有这一行的语音");
                }

                // 「编辑音频」做成次级菜单（2026-12-12，参考文本分区的「打开」子菜单）：
                // 两个外部编辑器各一项 —— 语音默认用 SoundCraft，需要精细处理时用 AU。
                var editAudioMenu = new MenuFlyoutSubItem { Text = "编辑音频" };
                var editWithAudition = new MenuFlyoutItem { Text = "Adobe Audition" };
                editWithAudition.Click += (_, _) => EditProjectVoiceAudio(row, AuditionAudioEditorPath);
                var editWithSoundCraft = new MenuFlyoutItem { Text = "SoundCraft" };
                editWithSoundCraft.Click += (_, _) => EditProjectVoiceAudio(row, SoundCraftAudioEditorPath);
                editAudioMenu.Items.Add(editWithAudition);
                editAudioMenu.Items.Add(editWithSoundCraft);

                button.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("在编辑器中打开", async (_, _) => await OpenProjectTextRowInStoryEditorAsync(row)),
                    GridViewItemFactory.CreateMenuItem("更改备注", async (_, _) => await SetProjectVoiceRemarkAsync(row, rowCount, button, previewButton)),
                    copyFromOtherLanguageItem,
                    GridViewItemFactory.CreateMenuItem("定位文件", (_, _) => RevealProjectVoiceFile(row)),
                    editAudioMenu,
                    GridViewItemFactory.CreateMenuItem("后期处理", async (_, _) => await ShowVoicePostProcessDialogAsync(row)),
                    GridViewItemFactory.CreateMenuItem("还原最初版", async (_, _) => await RestoreProjectVoiceOriginalAsync(row)),
                    GridViewItemFactory.CreateMenuItem("移除", async (_, _) => await RemoveProjectVoiceAsync(row, button, previewButton)));
            }

            button.PointerEntered += (_, _) => EnsureVoiceRowMenu();
            button.GotFocus += (_, _) => EnsureVoiceRowMenu();
            button.Click += async (_, _) =>
            {
                // 批量模式下，点这个按钮是"选中/取消"，不是换文件。
                if (_voiceBatchSelectMode)
                {
                    ToggleVoiceBatchSelection(row.Id);
                    return;
                }

                var selectedPath = await PickReplacementFileAsync(
                    ProjectVoiceAssetService.Extensions, PickerLocationId.MusicLibrary);
                if (string.IsNullOrWhiteSpace(selectedPath))
                {
                    return;
                }

                var isReplacing = !string.IsNullOrWhiteSpace(_projectVoiceMapState.GetPath(row.Id, VoiceLanguage));

                if (await ImportVoiceIntoRowAsync(row, rowCount, selectedPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Success,
                        isReplacing ? "语音文件已更换" : "语音文件已设置",
                        Path.GetFileName(selectedPath));
                }
            };

            // 整行都能接文件：拖放目标是这一行的 Grid，不是那个小按钮。
            // 按钮只有 240px 宽，而拖文件时视线落在整行上。
            //
            // 必须给透明背景：Grid 默认没有背景就不参与命中测试，
            // 空白处根本收不到 DragOver，只有字和按钮那一小块能接。
            // 画刷共享（见 _voiceRowTransparentHitBrush）：颜色和命中测试行为都一样。
            grid.Background = _voiceRowTransparentHitBrush;
            grid.AllowDrop = true;
            grid.Tag = row.Id;
            grid.DragOver += (_, args) =>
            {
                if (!args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    args.AcceptedOperation = DataPackageOperation.None;
                    return;
                }

                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = "设为这一行的语音";
                args.DragUIOverride.IsCaptionVisible = true;

                // 悬停即预览：亮出这一行的进度条（白条那 220ms 入场动画），
                // 同时收掉上一条悬停白条 —— 靠"当前悬停是谁"来收，
                // 不指望 DragLeave（它在行与行之间经常不触发，会留一串白条）。
                SetVoiceDropHover(row.Id);
            };
            grid.DragLeave += (_, args) =>
            {
                // 指针只是移到这一行的子元素（文字、按钮）上时也会收到 DragLeave，
                // 那种情况不该收线 —— 用位置判断有没有真的离开这一行的范围。
                var position = args.GetPosition(grid);
                if (position.X < 0 || position.Y < 0 ||
                    position.X > grid.ActualWidth || position.Y > grid.ActualHeight)
                {
                    ClearVoiceDropHover(row.Id);
                }
            };
            grid.Drop += async (_, args) =>
            {
                // DragOver 里没法 await（拿不到文件列表），所以"是不是音频"只能在落地时判。
                if (!args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    return;
                }

                var items = await args.DataView.GetStorageItemsAsync();
                var files = items
                    .OfType<StorageFile>()
                    .Select(item => item.Path)
                    .Where(path => ProjectVoiceAssetService.IsValidVoicePath(path))
                    .ToList();

                if (files.Count == 0)
                {
                    // 拖了不支持的东西：把悬停时亮起来的线收回去，别留一条空的。
                    if (!string.Equals(_voicePlayingRowId, row.Id, StringComparison.Ordinal))
                    {
                        HideVoiceProgressBar(row.Id);
                    }

                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "不是支持的音频格式",
                        "支持：" + string.Join(" / ", ProjectVoiceAssetService.Extensions));
                    return;
                }

                await HandleVoiceFilesDroppedAsync(row, rowCount, files);
            };

            grid.Children.Add(CreateProjectTextScrollableCell(button, 1, hasRightBorder: true));
            // 时长列（DB 前面）+ DB 列：两格都是「测量后才知道」的信息，
            // 一起登记、一起回填，见 MainWindow.VoiceTool.cs。
            var (durationCell, loudnessCell) = CreateVoiceMetricsCells(row, hasVoice ? value : string.Empty);
            grid.Children.Add(durationCell);
            grid.Children.Add(loudnessCell);
            grid.Children.Add(CreateProjectVoicePreviewCell(previewButton));

            // 说话人竖线：勾了「有语音」的角色，台词行左侧一条角色色竖线。
            // 宽度和底部那条播放标记线一致，只是方向不同；**没有动画** ——
            // 它是常驻标识，不是一次性反馈，动起来反而吵。
            var speakerKey = ToSpeakerKey(row.Speaker);
            if (speakerKey.Length > 0 &&
                IsSpeakerVoiced(speakerKey))
            {
                grid.Children.Add(new Border
                {
                    Width = 2,
                    Margin = new Thickness(0, 4, 0, 4),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = ResolveSpeakerBrush(speakerKey),
                    IsHitTestVisible = false
                });
            }

            // 批量选择标记：叠在角色色竖线上的一层炫彩条。
            // 用渐变而不是纯色，是为了和"角色颜色"一眼分得开 ——
            // 用户看的是"我选了谁"，不是"这行是谁说的"。
            // 紫→蓝（violet-600 #7C3AED → indigo-500 #6366F1 → blue-500 #3B82F6）。
            // 选这三档是因为它们在深色/浅色背景上都够亮，且和角色色（暖色系）不撞。
            //
            // 初始 ScaleY = 0、Opacity = 0：选中时「从中间向两边长开 + 淡入」，
            // 和底部那条播放线同一套语言（用户要的就是这个手势）。
            var selectOverlay = new Border
            {
                Width = 4,
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransform = new ScaleTransform { ScaleX = 1, ScaleY = 0 },
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                // 渐变画刷共享（见 _voiceSelectOverlayBrush）：颜色是固定的紫→蓝。
                Background = _voiceSelectOverlayBrush
            };
            grid.Children.Add(selectOverlay);
            _voiceSelectOverlays[row.Id] = selectOverlay;

            // 播放进度条：一条 2px 的轨道（白）+ 一条从左侧生长的绿线。
            //
            // 两个细节是刻意的：
            // · 靠下对齐放在第 0 行里，**不新增行** —— 新增一行会让每行都长高 2px，
            //   而它只是指示，不该改变排版；
            // · 必须**最后**加，否则会被后面的单元格盖住（同级子元素按添加顺序叠）。
            var progressTrack = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                // 白条画刷共享（见 _voiceProgressTrackBrush）。
                Background = _voiceProgressTrackBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                // 白条是"从中间向两边铺开"的：原点放在正中，ScaleX 0→1 就是从中心长出来。
                Opacity = 0,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0, ScaleY = 1 }
            };
            Grid.SetColumnSpan(progressTrack, grid.ColumnDefinitions.Count);
            grid.Children.Add(progressTrack);

            var progressFill = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush,
                IsHitTestVisible = false,
                // 从头往右长：原点是左边中点，ScaleX 直接从 0 到 1。
                RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0 },
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumnSpan(progressFill, grid.ColumnDefinitions.Count);
            grid.Children.Add(progressFill);
            _voiceProgressBars[row.Id] = new VoiceProgressBar(progressTrack, progressFill);

            return grid;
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

        private static Grid CreateProjectTextGrid(bool includeVoicePreview = false, bool includeLoudness = false)
        {
            var grid = new Grid
            {
                BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };

            if (includeLoudness)
            {
                // 语音页（2026-11-02 二次改版）：文本 3 : 语音 2 : 时长 96 : DB 230 : 试听 64。
                // 起因是用户看完第一版截图后要求「文本再缩 1/3、语音再缩 2/5，并在 DB 前面加一列时长」。
                // 必须知道的账：星号列永远吃满剩余，所以「两列同时绝对变窄」只有把空间让给固定列才成立
                // —— 这一版让出的就是新增的时长列（DB 反而按用户要求收紧了 90）。
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 200 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 180 });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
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

        /// <summary>
        /// 文本工具里那句「章节 / 第 N 小节 / 行 M」的位置文字。
        ///
        /// 小节号必须走 <see cref="StorySectionDisplay"/> 的**显示口径（0 起）**。
        /// 这里原来直接印内部的 1 起号，于是同一句话在剧情编辑器里是「第 6 小节」、
        /// 到文本语音/本地化里变成「小节 7」—— 两边对不上，用户没法确认自己看的是不是同一节。
        /// （2026-08-23 那次「统一成 0 起」的改动漏了这里，还有 TODO 备注列表。）
        ///
        /// 顺带删掉了一个没人调用的 CreateProjectTextSourceContent —— 它拼的是同一段文字，
        /// 留着就是第二份口径，迟早各自漂。
        /// </summary>
        private static string CreateProjectTextRowLocation(ProjectTextRow row)
        {
            return $"{row.ChapterCode} / {StorySectionDisplay.FormatName(row.Section)} / 行 {row.RowName}";
        }

        private static Border CreateProjectTextSourceCell(ProjectTextRow row)
        {
            var panel = new StackPanel
            {
                Spacing = 4
            };
            panel.Children.Add(new TextBlock
            {
                Text = row.Text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            });
            panel.Children.Add(new TextBlock
            {
                Text = CreateProjectTextRowLocation(row),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            });

            var border = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = panel
            };
            Grid.SetColumn(border, 0);
            return border;
        }

        private static void UpdateProjectVoiceButton(Button button, string voicePath)
        {
            var hasVoice = !string.IsNullOrWhiteSpace(voicePath);
            button.Content = hasVoice ? Path.GetFileName(voicePath) : "点击/拖入 设置语音文件";
            button.Foreground = Application.Current.Resources[
                hasVoice ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush"] as Brush;
            button.FontWeight = hasVoice
                ? Microsoft.UI.Text.FontWeights.Normal
                : Microsoft.UI.Text.FontWeights.Normal;
            button.Opacity = hasVoice ? 1 : 0.72;
            ToolTipService.SetToolTip(button, hasVoice ? voicePath : "未设置语音文件");
        }

        private Button CreateProjectVoicePreviewButton(ProjectTextRow row, string voicePath)
        {
            var button = new Button
            {
                Width = 40,
                Height = 36,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new SymbolIcon(Symbol.Play),
                Tag = row.Id
            };
            UpdateProjectVoicePreviewButton(button, voicePath);
            // 播放/暂停要换图标，按钮得留个引用（见 SetVoicePreviewButtonGlyph）。
            _voicePreviewButtons[row.Id] = button;
            button.Click += async (_, _) => await ToggleProjectVoicePreviewAsync(row);
            return button;
        }

        /// <summary>
        /// 刷一次试听按钮的可用性。
        ///
        /// 存在性走 <see cref="VoiceFileExistsCached"/>：建行时已经查过同一条路径，
        /// 这里不该再 stat 一次（一千行就是一千次多余的文件系统调用）。
        /// 改名 / 移除之后传进来的是新路径或空串，缓存里没有或者直接为 false，结果仍然正确。
        /// </summary>
        private void UpdateProjectVoicePreviewButton(Button button, string voicePath)
        {
            var canPreview = VoiceFileExistsCached(voicePath);
            button.IsEnabled = canPreview;
            ToolTipService.SetToolTip(button, canPreview ? "播放语音测试" : "当前行没有可播放的语音");
        }

        /// <summary>
        /// 试听按钮：**播放 / 暂停切换**。
        ///
        /// 以前不管什么状态都重设 Source 再 Play，所以点第二次等于"从头再播"，
        /// 想暂停根本没门（2026-11-04 用户实测）。现在分三种情况：
        /// · 正在播这一行 → 暂停（进度停在原地，绿条也停住）
        /// · 暂停的就是这一行 → 从原位置继续
        /// · 其它情况（换了一行 / 上一条已播完）→ 换源，从头播
        /// </summary>
        private async Task ToggleProjectVoicePreviewAsync(ProjectTextRow row)
        {
            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音无法播放", "当前行没有可用的语音文件。");
                return;
            }

            var isSameRow = string.Equals(_voicePlayingRowId, row.Id, StringComparison.Ordinal);
            var state = _projectVoicePreviewPlayer.PlaybackSession.PlaybackState;

            if (isSameRow && state == MediaPlaybackState.Playing)
            {
                _projectVoicePreviewPlayer.Pause();
                StopVoiceProgressTimer();
                _voicePreviewPaused = true;
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: false);
                return;
            }

            if (isSameRow && _voicePreviewPaused && state == MediaPlaybackState.Paused)
            {
                // 续播不用再等缓冲，直接接着走。
                _voiceAwaitingPlayback = false;
                _projectVoicePreviewPlayer.Play();
                StartVoiceProgressTimer();
                _voicePreviewPaused = false;
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: true);
                return;
            }

            // 换一条：先清掉上一条的进度与图标，再装新的。
            ResetVoicePreviewProgress();

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(voicePath);
                _projectVoicePreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
                _projectVoicePreviewPlayer.Play();

                // 别急着推进度：声音要解码缓冲，这段时间绿条不该动
                // （白条那 220ms 入场动画正好当加载指示）。
                AwaitVoicePlaybackStart();

                _voicePlayingRowId = row.Id;
                _voicePreviewPaused = false;
                ShowVoiceProgressBar(row.Id);
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: true);
                AppendLog(LogKind.Info, $"试听语音：{Path.GetFileName(voicePath)}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "语音播放失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"试听语音失败：{Path.GetFileName(voicePath)}");
            }
        }

        private void StopProjectVoicePreview()
        {
            _projectVoicePreviewPlayer.Pause();
            _projectVoicePreviewPlayer.Source = null;
            // 停播也要把进度条和图标复位，否则那一行会永远停在"正在播"的样子。
            ResetVoicePreviewProgress();
        }

        private static Border CreateProjectVoicePreviewCell(Button button)
        {
            var border = new Border
            {
                Child = button
            };
            // 列 4：语音页现在的列序是 文本 / 语音 / 时长 / DB / 试听。
            Grid.SetColumn(border, 4);
            return border;
        }

        private static Border CreateProjectTextCell(
            string text,
            int column,
            bool isHeader = false,
            bool hasRightBorder = false,
            bool centerContent = false)
        {
            var border = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
                BorderThickness = hasRightBorder ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Child = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = centerContent ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
                    FontWeight = isHeader ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = Application.Current.Resources[isHeader ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"] as Brush
                }
            };
            Grid.SetColumn(border, column);
            return border;
        }

        private static Border CreateProjectTextScrollableCell(FrameworkElement content, int column, bool hasRightBorder = false)
        {
            var border = new Border
            {
                BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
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
