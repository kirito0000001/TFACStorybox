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

            StopProjectVoicePreview();
            _voiceRowFilter = filter;
            _voiceRowFilterSpeaker = speakerKey;
            _pendingVoiceScrollRestoreOffset = null;
            // 筛选一变就会重铺并回到顶部，浏览位置记录也跟着归零。
            RememberProjectTextVoiceViewState(scrollOffsetOverride: 0d);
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
                    _ => "表格里只剩这一范围的行；离开再回来会保留，切章会重置。"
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

        /// <summary>打开语音设置：语种、处理开关、说话人标识与清空音频处理。</summary>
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

            // 语种：列表选择保存后生效，另可输入名称新建。每个语种对应独立目录。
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

            // 按用途分组，每项一行（左标签、右控件），说明贴在标签下方。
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

            // 列表重建时保证至少有一项被选中。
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

            // 「清空所有音频处理」在设置写盘后执行，避免模态弹窗期间长时间阻塞界面或丢失设置。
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

        /// <summary>「语种」下拉：直接切换当前语种，或新建语种。</summary>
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

        /// <summary>读取当前项目的语音设置，并把本章说话人键统一成归一化形式。</summary>
        private void LoadVoiceTrackSettingsForCurrentChapter()
        {
            if (_currentProject is null)
            {
                return;
            }

            _voiceTrackSettings = _voiceTrackSettingsStore.Read(_currentProject);
            if (_selectedTextToolChapter is not { } chapter)
            {
                return;
            }

            var normalized = _voiceTrackSettings
                .GetSpeakers(chapter.Code)
                .Select(ToSpeakerKey)
                .Where(key => key.Length > 0)
                .ToList();
            _voiceTrackSettings.SetSpeakers(chapter.Code, normalized);
        }

        private string GetExistingVoicePath(string? path) =>
            VoiceFileExistsCached(path) ? path! : string.Empty;

        /// <summary>
        /// 切语种：只就地刷新语音按钮、DB 列与试听按钮，不重铺表格、不改筛选和滚动位置。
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
                var voicePath = GetExistingVoicePath(_projectVoiceMapState.GetPath(rowId, VoiceLanguage));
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

        /// <summary>把说话人原文转成归一化键；规则统一由 <see cref="StorySpeakerService.NormalizeKey"/> 提供。</summary>
        private static string ToSpeakerKey(string? raw) => StorySpeakerService.NormalizeKey(raw);

        /// <summary>这一行的说话人是否在本章被标记为“有语音”；标记按章节隔离。</summary>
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

        /// <summary>说话人显示名：角色卡有中文名时优先用中文名，否则退回剧情表原始写法。</summary>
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

        /// <summary>「说话人标识」分组：本章每个说话人一行勾选，列表限高并带全选 / 清空。</summary>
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

        /// <summary>当前筛选范围的中文名，用于筛选后的轻提示。</summary>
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

        /// <summary>按章节与 StableId 在语音表中定位行：滚动居中并高亮 2.5 秒。</summary>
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

            _pendingVoiceLocateTextRowId = target.Id;
            TryLocatePendingVoiceRow();
        }

        private void TryLocatePendingVoiceRow()
        {
            var rowId = _pendingVoiceLocateTextRowId;
            if (rowId is null)
            {
                return;
            }

            // 数据仍在后台读取：保留定位目标，等待铺行完成后继续。
            if (_projectTextToolLoading)
            {
                return;
            }

            if (_projectTextToolMode != ProjectTextToolMode.Voice)
            {
                return;
            }

            // 虚拟化后目标行可能还没实例化：按当前显示行列表找下标，再让 ItemsRepeater 取元素。
            if (!_visibleVoiceRowsById.ContainsKey(rowId))
            {
                _pendingVoiceLocateTextRowId = null;
                ShowFloatingTip(InfoBarSeverity.Warning, "没定位到这一句", "语音页里没有这一行（可能被筛选掉了）。");
                return;
            }

            _pendingVoiceLocateTextRowId = null;
            ClearVoiceLocateHighlight();
            _voiceLocatedTextRowId = rowId;

            // 等这一拍布局结算后再取元素；期间换了定位目标 / 重铺列表的旧回调会作废。
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!string.Equals(_voiceLocatedTextRowId, rowId, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var index = _visibleVoiceRows.FindIndex(row =>
                    string.Equals(row.Id, rowId, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    ClearVoiceLocateHighlight();
                    return;
                }

                // 与文本分区同一条定位路径：GetOrCreateElement 先实体化目标行，
                // 再交给 StartBringIntoView 按真实布局滚动并垂直居中。
                ProjectTextVoiceScrollViewer.UpdateLayout();
                var target = ProjectTextVoiceRepeater.GetOrCreateElement(index);
                target.UpdateLayout();
                var before = ProjectTextVoiceScrollViewer.VerticalOffset;
                if (target is Grid grid)
                {
                    ApplyVoiceLocateHighlight(grid);
                }

                AppendLog(
                    LogKind.Info,
                    $"[语音] 定位请求滚动：{rowId} → 第 {index + 1} 行，StartBringIntoView(0.5)（当前偏移 {before:F0}，" +
                    $"可滚 {ProjectTextVoiceScrollViewer.ScrollableHeight:F0} / 视口 {ProjectTextVoiceScrollViewer.ViewportHeight:F0}）");

                target.StartBringIntoView(new BringIntoViewOptions
                {
                    AnimationDesired = false,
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
            });
        }

        /// <summary>把定位高亮挂到目标行上（行被回收再实例化时也由创建路径重新调用）。</summary>
        private void ApplyVoiceLocateHighlight(Grid grid)
        {
            if (_voiceLocatedRowHighlight is { } previous && previous.Parent is Panel previousParent)
            {
                previousParent.Children.Remove(previous);
            }

            var highlight = new Border
            {
                BorderBrush = ProjectTextBrush("AccentFillColorDefaultBrush"),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                IsHitTestVisible = false,
                Margin = new Thickness(2)
            };
            Grid.SetColumnSpan(highlight, Math.Max(1, grid.ColumnDefinitions.Count));
            grid.Children.Add(highlight);
            _voiceLocatedRowHighlight = highlight;
        }

        private void ClearVoiceLocateHighlight()
        {
            _voiceLocatedTextRowId = null;
            _voiceLocatedRowHighlightTimer?.Stop();
            _voiceLocatedRowHighlightTimer = null;

            var highlight = _voiceLocatedRowHighlight;
            _voiceLocatedRowHighlight = null;
            if (highlight?.Parent is Panel parent)
            {
                parent.Children.Remove(highlight);
            }
        }

        private void InitializeProjectTextVoiceTable()
        {
            if (ProjectTextVoiceRepeater is null)
            {
                return;
            }

            // 只造视口附近的行：数据行直接给 ItemsRepeater，自定义 IElementFactory 负责
            // 造行 / 回收；StackLayout 启用 UI 虚拟化（和文本分区同一套路径）。
            ProjectTextVoiceRepeater.Layout = new StackLayout { Orientation = Orientation.Vertical };
            ProjectTextVoiceRepeater.ItemTemplate = new VoiceRowElementFactory(this);
            ProjectTextVoiceRepeater.LayoutUpdated += (_, _) =>
            {
                LogVoiceTableRenderFirstFrameIfPending();
                LogVoiceScrollBuildIfPending();
            };
        }

        private void LogVoiceTableRenderFirstFrameIfPending()
        {
            if (!_voiceTableRenderLogPending)
            {
                return;
            }

            _voiceTableRenderLogPending = false;
            AppendLog(
                LogKind.Info,
                $"[性能] 语音分区：铺表 {_voiceTableRenderTotalRows} 行（准备 {_voiceTablePrepareMilliseconds:F0} ms" +
                $"（预填 {_voiceTablePrefillMilliseconds:F1} / 角色 {_voiceTableSpeakerMilliseconds:F1}）/ " +
                $"池容量 {_voiceRowPoolCapacity} / 设源 {_voiceTableSourceSetMilliseconds:F1} ms / " +
                $"已绑定行 {_voiceTableRealizedRows} 个，造行 {_voiceTableRealizedBuildMilliseconds:F1} ms / " +
                $"首帧共 {_voiceTableRenderWatch.ElapsedMilliseconds} ms）");
            _voiceScrollGcBaseline1 = GC.CollectionCount(1);
            _voiceScrollGcBaseline2 = GC.CollectionCount(2);
        }

        private void LogVoiceScrollBuildIfPending()
        {
            if (_voiceTableRenderLogPending)
            {
                return;
            }

            var rows = _voiceScrollRealizedRows;
            var milliseconds = _voiceScrollRealizedBuildMilliseconds;
            _voiceScrollRealizedRows = 0;
            _voiceScrollRealizedBuildMilliseconds = 0;
            var layoutMilliseconds = 0d;
            if (_voiceScrollLayoutWatchRunning)
            {
                layoutMilliseconds = _voiceScrollLayoutWatch.Elapsed.TotalMilliseconds;
                _voiceScrollLayoutWatch.Reset();
                _voiceScrollLayoutWatchRunning = false;
            }

            var gc1 = GC.CollectionCount(1);
            var gc2 = GC.CollectionCount(2);
            var gc1Delta = gc1 - _voiceScrollGcBaseline1;
            var gc2Delta = gc2 - _voiceScrollGcBaseline2;
            _voiceScrollGcBaseline1 = gc1;
            _voiceScrollGcBaseline2 = gc2;
            if (rows <= 0 && gc2Delta <= 0 && layoutMilliseconds < 25)
            {
                return;
            }

            if (milliseconds < 20 && gc2Delta <= 0 && layoutMilliseconds < 25)
            {
                return;
            }

            AppendLog(
                LogKind.Info,
                $"[性能] 语音分区：补行 {rows} 个，造行 {milliseconds:F1} ms，布局跨度 {layoutMilliseconds:F1} ms" +
                $"（GC1 +{gc1Delta} / GC2 +{gc2Delta}；池 命中 {_voiceRowPoolHits} / 新建 {_voiceRowPoolMisses}；" +
                $"累计 {_voiceTableRealizedRows} 个 / {_voiceTableRealizedBuildMilliseconds:F1} ms）");
        }

        /// <summary>语音表的占位文案（读取中 / 无章节 / 空章节）；null = 收起占位。</summary>
        private void SetProjectTextVoicePlaceholder(string? text)
        {
            ProjectTextVoiceEmptyHost.Children.Clear();
            if (string.IsNullOrEmpty(text))
            {
                ProjectTextVoiceEmptyHost.Visibility = Visibility.Collapsed;
                return;
            }

            ProjectTextVoiceEmptyHost.Visibility = Visibility.Visible;
            ProjectTextVoiceEmptyHost.Children.Add(CreateProjectTextEmptyRow(text));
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
            /// 用于补齐其它语种已有、当前语种尚缺的台词。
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

        // 从其它页面跳转过来时的待定位行 Id，以及返回来源页所需的目标。
        private string? _pendingVoiceLocateTextRowId;
        private Border? _voiceLocatedRowHighlight;
        /// <summary>当前定位高亮所属的行 Id；行回收后重建时补回高亮。</summary>
        private string? _voiceLocatedTextRowId;
        private DispatcherQueueTimer? _voiceLocatedRowHighlightTimer;
        private bool _textToolOpenedFromStoryEditor;
        private ChapterInfo? _textToolStoryReturnChapter;
        private string? _textToolStoryReturnStableId;

        private readonly VoiceTrackSettingsStore _voiceTrackSettingsStore = new();

        private VoiceTrackSettings _voiceTrackSettings = new();

        private Dictionary<string, CharacterInfo> _speakerDirectory = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>角色目录的会话缓存；进语音页时清空，以读取最新角色名与颜色。</summary>
        private Dictionary<string, CharacterInfo>? _speakerDirectoryCache;

        private string? _speakerDirectoryCacheProjectPath;

        /// <summary>说话人颜色画刷缓存，key = 归一化说话人；重铺页面时清空。</summary>
        private readonly Dictionary<string, Brush> _speakerBrushCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>一次重铺周期内的语音路径存在性缓存；<see cref="RefreshProjectTextToolPage"/> 或切语种时清空。</summary>
        private readonly Dictionary<string, bool> _voiceFileExistenceCache =
            new(StringComparer.OrdinalIgnoreCase);


        /// <summary>语音页生成语音文件名序号用：按整章未筛选行数（与行号位数一致）。</summary>
        private int _voiceChapterRowCount;

        /// <summary>本轮语音表首帧计时：从赋 ItemsSource 到首次 LayoutUpdated。</summary>
        private readonly Stopwatch _voiceTableRenderWatch = new();

        private bool _voiceTableRenderLogPending;
        private int _voiceTableRenderTotalRows;
        private int _voiceTableRealizedRows;
        private double _voiceTableRealizedBuildMilliseconds;
        private double _voiceTableSourceSetMilliseconds;
        private double _voiceTablePrepareMilliseconds;
        private double _voiceTablePrefillMilliseconds;
        private double _voiceTableSpeakerMilliseconds;
        private int _voiceScrollRealizedRows;
        private double _voiceScrollRealizedBuildMilliseconds;
        private int _voiceScrollGcBaseline1;
        private int _voiceScrollGcBaseline2;
        private readonly Stopwatch _voiceScrollLayoutWatch = new();
        private bool _voiceScrollLayoutWatchRunning;
        private int _voiceRowPoolHits;
        private int _voiceRowPoolMisses;

        /// <summary>语音表元素工厂：按视口创建行视觉，滚出视口时释放。</summary>
        private sealed class VoiceRowElementFactory(MainWindow owner) : IElementFactory
        {
            public UIElement GetElement(ElementFactoryGetArgs args) =>
                owner.GetVoiceRowElement((ProjectTextRow)args.Data);

            public void RecycleElement(ElementFactoryRecycleArgs args) =>
                owner.ReleaseVoiceRowElement((FrameworkElement)args.Element);
        }


    }
}
