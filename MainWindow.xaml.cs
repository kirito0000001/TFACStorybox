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
using AxTools.UpdateKit;

namespace GalExcleTools
{
    public sealed partial class MainWindow : Window
    {
        private const string ToolsFolderName = "Tools";
        private const string NoStoryCharacterChoice = "__NO_STORY_CHARACTER__";
        private const string ChapterBackupsFolderName = "ChapterBackups";
        private const string AssetLibraryBackupsFolderName = "AssetLibraryBackups";
        private const double PageEntranceOffsetX = -96;
        private static readonly TimeSpan PageEntranceDuration = TimeSpan.FromMilliseconds(280);
        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true
        };
        private readonly AppSettingsService _appSettingsService = new();
        private readonly ProjectWorkspaceService _projectWorkspaceService = new();

        /// <summary>
        /// 项目级浏览位置（各分区上次停在哪）。落 <c>&lt;项目&gt;/Tools/last-view.json</c>。
        /// 状态分层的「项目设置」那一层，见 <see cref="ProjectViewState"/>。
        /// </summary>
        private readonly ProjectViewStateService _projectViewStateService = new();
        private readonly ProjectRootMigrationService _projectRootMigrationService = new();
        private readonly AudioAssetService _audioAssetService = new();
        private readonly ImageSetService _imageSetService = new();
        private readonly CharacterLayerAssetService _characterLayerAssetService = new();
        private readonly CharacterFilterService _characterFilterService = new();
        private readonly CharacterWorkspaceService _characterWorkspaceService;
        private readonly FolderBackupService _folderBackupService;
        private readonly UnrealSyncService _unrealSyncService = new();
        private readonly StoryCsvService _storyCsvService = new();
        private readonly StoryDocumentRepository _storyDocumentRepository;
        private readonly AiStoryFillService _aiStoryFillService;
        private readonly StoryChoiceManagerService _storyChoiceManagerService;
        private readonly StorySaveCoordinator _storySaveCoordinator;
        private readonly StoryCsvExporter _storyCsvExporter;
        private readonly StoryCsvImporter _storyCsvImporter;
        private readonly StoryEditorService _storyEditorService;
        private readonly ProjectTextDataService _projectTextDataService;
        private readonly ProjectVoiceAssetService _projectVoiceAssetService = new();
        private readonly ChapterRepairService _chapterRepairService;
        private readonly ProjectCompletionService _projectCompletionService;
        private readonly ProjectIdentityMigrationService _projectIdentityMigrationService;
        private readonly StoryAssetIndexSyncService _storyAssetIndexSyncService;
        private readonly IDialogService _dialogService;
        private readonly IUiSoundService _uiSoundService;
        private readonly StoryDialogService _storyDialogService;
        private readonly FunctionDialogService _functionDialogService;
        private readonly StoryAudioPlaybackService _storyBgmPlayback = new(looping: true);
        private readonly StoryAudioPlaybackService _storyScenePlayback = new(looping: true);
        private readonly StoryAudioPlaybackService _storyVoicePlayback = new(looping: false);
        private readonly StoryAudioPlaybackService _storySoundEffectPlayback = new(looping: false);
        private readonly MediaPlayer _projectVoicePreviewPlayer = new();

        /// <summary>试听素材时编辑器 BGM 压到的比例（用户 2026-11-24 的口径：0.4）。</summary>
        private const double StoryPreviewBgmDuckingFactor = 0.4;

        /// <summary>是否有选择弹窗正在试听音频 —— 在就压低 BGM，试听结束恢复。</summary>
        private bool _isStoryPreviewAudioDucking;
        private readonly ApplicationViewModel _applicationViewModel;
        private SettingsViewModel Settings => _applicationViewModel.Settings;
        private AppSettings _appSettings => Settings.CurrentSettings;
        private string _projectRootPath => Settings.ProjectRootPath;
        private ProjectWorkbenchViewModel Workbench => _applicationViewModel.Workbench;
        private AssetLibraryViewModel AssetLibraryState => _applicationViewModel.AssetLibrary;
        private UnrealSyncViewModel UnrealSyncState => _applicationViewModel.UnrealSync;

        private string? _selectedAssetLibraryThumbnailPath
        {
            get => AssetLibraryState.SelectedAssetLibraryThumbnailPath;
            set => AssetLibraryState.SelectedAssetLibraryThumbnailPath = value;
        }

        private AssetLibraryInfo? _currentAssetLibrary
        {
            get => AssetLibraryState.CurrentAssetLibrary;
            set => AssetLibraryState.CurrentAssetLibrary = value;
        }

        private StoryEditorViewModel _storyEditorViewModel => _applicationViewModel.StoryEditor;
        private ChapterInfo? _currentStoryChapter
        {
            get => _storyEditorViewModel.Chapter;
            set => _storyEditorViewModel.Chapter = value;
        }

        private AssetLibraryInfo? _currentStoryAssetLibrary
        {
            get => _storyEditorViewModel.AssetLibrary;
            set => _storyEditorViewModel.AssetLibrary = value;
        }

        private List<StoryRow> _storyRows => _storyEditorViewModel.Rows;
        private Dictionary<string, int> _storyRowSections => _storyEditorViewModel.RowSections;
        private List<ProjectTextRow> _projectTextRows => Workbench.ProjectTextRows;

        private ProjectVoiceMapState _projectVoiceMapState
        {
            get => Workbench.ProjectVoiceMapState;
            set => Workbench.ProjectVoiceMapState = value;
        }

        private ProjectLocalizationState _projectLocalizationState
        {
            get => Workbench.ProjectLocalizationState;
            set => Workbench.ProjectLocalizationState = value;
        }

        private ChapterInfo? _selectedVoiceChapter
        {
            get => Workbench.SelectedVoiceChapter;
            set => Workbench.SelectedVoiceChapter = value;
        }

        private ChapterInfo? _selectedTextToolChapter
        {
            get => Workbench.SelectedTextToolChapter;
            set => Workbench.SelectedTextToolChapter = value;
        }

        private string _selectedLocalizationLanguage
        {
            get => Workbench.SelectedLocalizationLanguage;
            set => Workbench.SelectedLocalizationLanguage = value;
        }

        private ProjectTextToolMode _projectTextToolMode
        {
            get => Workbench.ProjectTextToolMode;
            set => Workbench.ProjectTextToolMode = value;
        }

        private Dictionary<string, BitmapImage> _storyPreviewImageCache => _storyEditorViewModel.PreviewImageCache;
        private Dictionary<int, string> _storyCharacterPreviewKeys => _storyEditorViewModel.CharacterPreviewKeys;
        private int _currentStoryRowIndex
        {
            get => _storyEditorViewModel.CurrentRowIndex;
            set => _storyEditorViewModel.CurrentRowIndex = value;
        }

        private StoryCharacterSlotClipboard? _storyCharacterSlotClipboard
        {
            get => _storyEditorViewModel.CharacterSlotClipboard;
            set => _storyEditorViewModel.CharacterSlotClipboard = value;
        }

        private StoryAssetClipboard? _storyAssetClipboard
        {
            get => _storyEditorViewModel.AssetClipboard;
            set => _storyEditorViewModel.AssetClipboard = value;
        }
        private bool _isLoadingStoryRow
        {
            get => _storyEditorViewModel.IsLoadingRow;
            set => _storyEditorViewModel.IsLoadingRow = value;
        }

        private bool _isStoryRowDirty
        {
            get => _storyEditorViewModel.IsRowDirty;
            set => _storyEditorViewModel.IsRowDirty = value;
        }

        private bool _isUpdatingStoryRowIndexText
        {
            get => _storyEditorViewModel.IsUpdatingRowIndexText;
            set => _storyEditorViewModel.IsUpdatingRowIndexText = value;
        }

        private bool _isUpdatingStorySectionOptions
        {
            get => _storyEditorViewModel.IsUpdatingSectionOptions;
            set => _storyEditorViewModel.IsUpdatingSectionOptions = value;
        }

        private string? _currentStoryDocumentPath
        {
            get => _storyEditorViewModel.DocumentPath;
            set => _storyEditorViewModel.DocumentPath = value;
        }
        private string? _storyBackgroundPreviewKey
        {
            get => _storyEditorViewModel.BackgroundPreviewKey;
            set => _storyEditorViewModel.BackgroundPreviewKey = value;
        }

        private int _storyBackgroundTransitionMode
        {
            get => _storyEditorViewModel.BackgroundTransitionMode;
            set => _storyEditorViewModel.BackgroundTransitionMode = value;
        }

        /// <summary>道具图预览"这一格已经画成哪张图"（切句去重用，口径同背景那条）。</summary>
        private string? _storyItemPreviewKey
        {
            get => _storyEditorViewModel.ItemPreviewKey;
            set => _storyEditorViewModel.ItemPreviewKey = value;
        }

        private bool _storyBgmPlaybackSuppressed
        {
            get => _storyEditorViewModel.BgmPlaybackSuppressed;
            set => _storyEditorViewModel.BgmPlaybackSuppressed = value;
        }

        private bool _isNormalizingBackgroundImages
        {
            get => AssetLibraryState.IsNormalizingBackgroundImages;
            set => AssetLibraryState.IsNormalizingBackgroundImages = value;
        }

        private bool _isNormalizingMusicFiles
        {
            get => AssetLibraryState.IsNormalizingMusicFiles;
            set => AssetLibraryState.IsNormalizingMusicFiles = value;
        }

        private bool _isNormalizingAmbientSoundFiles
        {
            get => AssetLibraryState.IsNormalizingAmbientSoundFiles;
            set => AssetLibraryState.IsNormalizingAmbientSoundFiles = value;
        }

        private bool _isNormalizingSoundEffectFiles
        {
            get => AssetLibraryState.IsNormalizingSoundEffectFiles;
            set => AssetLibraryState.IsNormalizingSoundEffectFiles = value;
        }

        private bool _isNormalizingCharacterClothes
        {
            get => AssetLibraryState.IsNormalizingCharacterClothes;
            set => AssetLibraryState.IsNormalizingCharacterClothes = value;
        }

        private bool _isNormalizingCharacterFaces
        {
            get => AssetLibraryState.IsNormalizingCharacterFaces;
            set => AssetLibraryState.IsNormalizingCharacterFaces = value;
        }

        private bool _isNormalizingCharacterAdorns
        {
            get => AssetLibraryState.IsNormalizingCharacterAdorns;
            set => AssetLibraryState.IsNormalizingCharacterAdorns = value;
        }

        private bool _isReorderingCharacterFilters
        {
            get => AssetLibraryState.IsReorderingCharacterFilters;
            set => AssetLibraryState.IsReorderingCharacterFilters = value;
        }

        private bool _isRepairingCharacterFilters
        {
            get => AssetLibraryState.IsRepairingCharacterFilters;
            set => AssetLibraryState.IsRepairingCharacterFilters = value;
        }

        private bool _isApplyingAssetLibraryMetadata
        {
            get => AssetLibraryState.IsApplyingAssetLibraryMetadata;
            set => AssetLibraryState.IsApplyingAssetLibraryMetadata = value;
        }

        private bool _runFullUnrealSyncRequested
        {
            get => UnrealSyncState.RunFullSyncRequested;
            set => UnrealSyncState.RunFullSyncRequested = value;
        }

        private bool _isLoadingUnrealSyncProjects
        {
            get => UnrealSyncState.IsLoadingProjects;
            set => UnrealSyncState.IsLoadingProjects = value;
        }
        // 旧拖拽状态字段已删（素材页旧网格与拖放区退休后全部归零）：
        // _draggingBackgroundImageItem 与音频三个（_draggingMusicItem / _draggingAmbientSoundItem /
        // _draggingSoundEffectItem）。素材页排序现在走「移动素材」，不再需要"当前拖拽项"。
        // ⚠️ 角色详情页的三个图层字段（_draggingCharacterClothItem / Face / Adorn）仍在用，保留。
        // _draggingCharacterFilterItem 已删：滤镜旧网格的拖拽项字段（处理器删完后归零）。
        private FrameworkElement? _draggingCharacterClothItem;
        private FrameworkElement? _draggingCharacterFaceItem;
        private FrameworkElement? _draggingCharacterAdornItem;
        private string? _viewingBackgroundImagePath
        {
            get => AssetLibraryState.ViewingBackgroundImagePath;
            set => AssetLibraryState.ViewingBackgroundImagePath = value;
        }

        private CharacterLayerViewerState? _viewingCharacterLayer
        {
            get => AssetLibraryState.ViewingCharacterLayer;
            set => AssetLibraryState.ViewingCharacterLayer = value;
        }

        private bool _isViewingCharacterComposite
        {
            get => AssetLibraryState.IsViewingCharacterComposite;
            set => AssetLibraryState.IsViewingCharacterComposite = value;
        }

        private string? _playingMusicPath
        {
            get => AssetLibraryState.PlayingMusicPath;
            set => AssetLibraryState.PlayingMusicPath = value;
        }

        private AudioAssetKind _playingAudioKind
        {
            get => AssetLibraryState.PlayingAudioKind;
            set => AssetLibraryState.PlayingAudioKind = value;
        }

        private ProjectInfo? _currentProject
        {
            get => Workbench.CurrentProject;
            set => Workbench.CurrentProject = value;
        }

        private CharacterInfo? _currentCharacter
        {
            get => AssetLibraryState.CurrentCharacter;
            set => AssetLibraryState.CurrentCharacter = value;
        }

        private bool _isCreatingChapter
        {
            get => Workbench.IsCreatingChapter;
            set => Workbench.IsCreatingChapter = value;
        }

        private int? _hoveredStoryCharacterSlotIndex
        {
            get => _storyEditorViewModel.HoveredCharacterSlotIndex;
            set => _storyEditorViewModel.HoveredCharacterSlotIndex = value;
        }

        private string? _hoveredStoryAssetFieldName
        {
            get => _storyEditorViewModel.HoveredAssetFieldName;
            set => _storyEditorViewModel.HoveredAssetFieldName = value;
        }

        private string? _selectedCharacterClothPath
        {
            get => AssetLibraryState.SelectedCharacterClothPath;
            set => AssetLibraryState.SelectedCharacterClothPath = value;
        }

        private string? _selectedCharacterFacePath
        {
            get => AssetLibraryState.SelectedCharacterFacePath;
            set => AssetLibraryState.SelectedCharacterFacePath = value;
        }

        private string? _selectedCharacterAdornPath
        {
            get => AssetLibraryState.SelectedCharacterAdornPath;
            set => AssetLibraryState.SelectedCharacterAdornPath = value;
        }

        private string? _selectedCharacterVfxPath
        {
            get => AssetLibraryState.SelectedCharacterVfxPath;
            set => AssetLibraryState.SelectedCharacterVfxPath = value;
        }
        private bool _isPanningBackgroundImage;
        private Windows.Foundation.Point _lastBackgroundImagePointerPosition;
        private double _backgroundImageViewerScale = 1;
        private readonly DispatcherQueueTimer _refreshDelayTimer;
        private readonly DispatcherQueueTimer? _storyEditSaveTimer;
        private readonly DispatcherQueueTimer _globalProgressElapsedTimer;
        private string _globalProgressOperationTitle = string.Empty;
        private bool _isGlobalProgressVisible;
        private double _globalProgressLastPercent;
        private CancellationTokenSource? _globalProgressCancellation;
        private CancellationTokenSource? _assetLibraryLoadCancellation;
        private CancellationTokenSource? _characterDetailLoadCancellation;
        private CancellationTokenSource? _storyPreviewRefreshCancellation;
        private CancellationTokenSource? _storyPreviewPreloadCancellation;
        private readonly Queue<string> _storyPreviewImageCacheOrder = new();
        private const int MaxStoryPreviewImageCacheCount = 48;

        /// <summary>
        /// 剧情编辑器里背景图的**解码宽度**：1080 够用。
        ///
        /// 画布在 1920 宽的窗口里差不多 1150 宽，1080 解码后再放大一点点看不出来，
        /// 但比 1280 少约 28% 的像素 —— 每次切句都要解一张，省下来的是实打实的。
        /// </summary>
        private const int StoryBackgroundPreviewDecodeWidth = 1080;

        /// <summary>
        /// 立绘图层的解码宽度：**保持 1280**。
        /// 立绘在画布上会被 RenderTransform 放大 1.7–3.1 倍显示，分辨率再降就糊了。
        /// </summary>
        private const int StoryCharacterPreviewDecodeWidth = 1280;

        /// <summary>
        /// 道具图的解码宽度：**640 就够**（2026-12-05）。
        ///
        /// 它在画布上被压到 1/3 显示（见 UpdateStoryItemImageBounds），
        /// 实际占屏也就三四百像素宽；按 1280 解一张 2560×1440 的原图纯属浪费。
        /// </summary>
        private const int StoryItemPreviewDecodeWidth = 640;        /// <summary>立绘预加载的"停一下再开始"延时：连续翻页时每一页都会取消上一次（见 ScheduleStoryPreviewPreload）。</summary>
        private static readonly TimeSpan StoryPreviewPreloadDelay = TimeSpan.FromMilliseconds(250);
        private bool _isWindowActive = true;
        private bool _refreshBackgroundImagesAfterDelay;
        private bool _storyTextEditUndoCaptured;
        private StoryChoiceNoteState? _pendingStoryChoiceNotes;
        private string? _lastStoryVoiceRowId;
        private bool _isStoryDebugModeEnabled
        {
            get => _storyEditorViewModel.IsDebugModeEnabled;
            set => _storyEditorViewModel.IsDebugModeEnabled = value;
        }
        private bool _isChangingShellSelectionInternally;

        public MainWindow()
        {
            InitializeComponent();

            // 源文件区独立窗口是"同一个进程的第二个 Window" ——
            // 主窗口一关就得把它也关掉，否则进程留着不退。
            Closed += (_, _) => CloseSourceBrowserWindow();

            // 顶部居中轻提示的宿主：挂在根 Grid 上，跨所有行（见 Controls/TipToast.cs）。
            // 必须在任何 ShowFloatingTip 之前 —— 后面的 CheckUpdateOnStartupAsync 之类的
            // 异步流程随时可能弹第一条。
            TipToast.Attach(RootGrid);

            // 素材库 ⚙ 已经收进路径栏控件（Controls/PathBar）：齿轮在控件里，
            // "弹出来时把面板刷成当前位置该显示的内容"由这里接。
            if (AssetLibraryPathBar is not null)
            {
                AssetLibraryPathBar.SettingsOpened += OnAssetLibrarySettingsOpened;
            }

            // 内嵌的源文件视图要知道自己在哪个窗口：文件选择器（"用 PS 打开"第一次要选 exe）
            // 靠窗口句柄才能模态到主窗口上。
            if (EmbeddedSourceBrowser is not null)
            {
                EmbeddedSourceBrowser.HostWindow = this;
                EmbeddedSourceBrowser.LogAction = (kind, message) => AppendLog(kind, message);
            }

            // 状态条垫片：把旧代码里的 .Text 赋值转成轻提示（TextBlock 没有 TextChanged 事件）。
            HookAssetLibraryStatusShim();

            // 离开 BGM 详情/素材库页时停播：挂 Visibility 的变化比在每个切页方法里各写一次可靠。
            RegisterBgmPlaybackLeaveHandlers();
            RegisterVideoPlaybackLeaveHandlers();

            // 项目卡按可用宽度排 3 列（用户 2026-11-30），窗口宽度变了要重排。
            // 在代码里挂而不是写进 XAML：XAML 那边是高危文件，能不动就不动。
            if (ProjectsScrollViewer is not null)
            {
                ProjectsScrollViewer.SizeChanged += ProjectsScrollViewer_SizeChanged;
            }

            // 背景图卡宽按网格实际宽度算，但首帧可能还没量出来；布局一稳定就补一次尺寸修正。
            if (AssetBrowserHost?.CardsHost is { } assetBrowserCardsHost)
            {
                assetBrowserCardsHost.SizeChanged += AssetBrowserCardsHost_SizeChanged;
            }

            // 角色详情面板**不重挂**：UIElement 换父节点在 WinUI 里会抛 0x800F1000，
            // 而构造期抛异常 = 启动即退出。改成"给它让出路径栏的高度"，见
            // ShowCharacterDetailPage 里的 ApplyCharacterDetailInset。

            var displayVersion = AppVersionService.GetDisplayVersion();
            AppTitleVersionText.Text = displayVersion;
            SettingsAppVersionText.Text = $"版本 {displayVersion}";
            SettingsVersionNamingText.Text = $"采用 主版本.功能版本.修订版本。{displayVersion} 表示当前功能版本；当天同一批修补合并进同一个版本号。";
            _applicationViewModel = new ApplicationViewModel(
                new SettingsViewModel(_appSettingsService, _projectRootMigrationService));
            RootGrid.DataContext = _applicationViewModel;
            StoryEditorPage.DataContext = _storyEditorViewModel;
            _characterWorkspaceService = new CharacterWorkspaceService(_jsonOptions);
            _folderBackupService = new FolderBackupService(_jsonOptions);
            _uiSoundService = new UiSoundService();
            _dialogService = new WinUiDialogService(
                () => Content.XamlRoot,
                _uiSoundService,
                // 选择弹窗试听素材时压低编辑器 BGM（试听结束恢复）。
                SetStoryPreviewAudioDucking,
                // 弹窗生命周期日志（排查"点了没反应"用）。
                message => AppendLog(LogKind.Info, message));
            _storyDialogService = new StoryDialogService(_dialogService);
            _functionDialogService = new FunctionDialogService(_dialogService);
            // 函数目录的读/写/归一化耗时直接进运行时日志，卡顿排查不用猜。
            StoryFunctionService.DiagnosticLog = message => AppendLog(LogKind.Info, message);
            _applicationViewModel.Settings.AuxiliaryDisplayChanged += (_, _) => UpdateAuxiliaryDisplayVisibility();
            _applicationViewModel.Settings.ThemeSettingsChanged += (_, _) => ApplyThemeSettings();
            // 项目列表的搜索/排序事件等 _applicationViewModel 就绪后再挂：
            // SelectionChanged 会在 InitializeComponent 解析 SelectedIndex 时同步触发，过早挂会读到空的 Settings。
            ProjectSearchBox.TextChanged += ProjectSearchBox_TextChanged;
            ProjectSortBox.SelectionChanged += ProjectSortBox_SelectionChanged;
            // 同步台的界面归 Controls/UnrealSyncPanel，做事留在窗口 ——
            // 面板只发"用户点了什么"，这儿把几件事接上。
            //
            // async void 形式的 lambda 是刻意的：它们等价于事件处理器，
            // 各自内部有 try/catch 收异常，不该变成"未观察的任务"。
            // ProjectSelectionChanged 那条是同步的：它只存设置再刷一遍状态。
            SyncPanel.ProjectSelectionChanged += (_, _) => OnUnrealSyncProjectSelectionChanged();
            // 立绘形态：切了先写设置再刷检测。形态在哈希里，
            // 所以刷新之后差异表会立刻显示"全量重来"—— 后果先摆给用户看。
            SyncPanel.LustrationModeChanged += (_, _) => OnUnrealSyncLustrationModeChanged();
            SyncPanel.CheckRequested += async (_, _) => await RunUnrealSyncDetectionAsync();
            SyncPanel.FullSyncRequested += async (_, _) => await RunUnrealSyncWithFullResyncAsync();
            SyncPanel.SyncRequested += async (_, _) => await RunUnrealSyncFlowAsync();

            // 引擎与工程住在检测层里（它们是检测项），所以"换一个"也从那儿发出来 ——
            // 走的是和以前同一对方法，只是触发点在检测层那一项上。
            SyncPanel.ReplaceCheckRequested += async (_, target) =>
            {
                if (target == UnrealSyncCheckReplaceTarget.Engine)
                {
                    await ChooseUnrealEngineAsync();
                }
                else if (target == UnrealSyncCheckReplaceTarget.Project)
                {
                    await ChooseUnrealProjectAsync();
                }
            };
            // 检测层点了某一项：弹窗说清"该建在哪"，再给"建文件夹 / 复制名称"两个动作。
            // （不是直接复制 —— 那张表最容易看错的是层级，见 ShowUnrealSyncCheckItemDialogAsync。）
            SyncPanel.CheckItemActivated += async (_, row) => await ShowUnrealSyncCheckItemDialogAsync(row);

            _applicationViewModel.Settings.LogSettingsChanged += (_, _) =>
            {
                UpdateLogOptionEnabledState();
                UpdateAuxiliaryDisplayVisibility();
                if (_applicationViewModel.Settings.LogEnabled)
                {
                    AppendLog(LogKind.User, "已更新日志输出设置。");
                }
            };
            _applicationViewModel.Settings.UiSoundSettingChanged += (_, _) =>
            {
                _uiSoundService.IsEnabled = _applicationViewModel.Settings.UiSoundEnabled;
            };
            _applicationViewModel.Settings.StoryTextFontSizeChanged += (_, _) => ApplyStoryTextFontSizeToUi();
            _applicationViewModel.Settings.ShowFullStoryChapterLengthChanged += (_, _) => UpdateStoryRowIndexInput();
            _storyEditorViewModel.ConfigureCommands(
                UndoStoryEditorOperation,
                RedoStoryEditorOperation,
                NavigatePreviousStoryRow,
                NavigateNextStoryRow,
                InsertStoryRowBefore,
                InsertStoryRowAfter,
                DeleteCurrentStoryRow,
                () => NavigateStorySection(-1),
                () => NavigateStorySection(1),
                AddStorySection,
                MergePreviousStorySection,
                MergeNextStorySection,
                () => ChooseStoryAssetIndexAsync("更换背景图", "BGindex", GetStoryBackgroundChoices()),
                () => ChooseStoryAssetIndexAsync("更换BGM", "BGM", GetStoryBgmChoices(), BuildBgmActionRow()),
                () => ChooseStoryAssetIndexAsync("更换环境音", "Scene", GetStorySceneChoices()),
                () => ChooseStorySoundEffectFunctionAsync(),
                ChooseStoryFunctionAsync,
                ShowCurrentStoryChoicesAsync,
                RemoveStoryFunctionAsync,
                ClearStoryFunction,
                ClearCurrentStoryRow);
            _storyEditorViewModel.CommandExecutionFailed += (_, exception) =>
            {
                _storyEditorViewModel.UndoService.CancelPending();
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "剧情编辑操作失败",
                    exception.Message,
                    exception,
                    $"剧情编辑异步命令失败：{exception}");
            };
            _storyEditorService = new StoryEditorService(_storyCsvService);
            _storyDocumentRepository = new StoryDocumentRepository(_jsonOptions);
            _aiStoryFillService = new AiStoryFillService(_storyDocumentRepository, _jsonOptions);
            _storyChoiceManagerService = new StoryChoiceManagerService(_storyDocumentRepository);
            _storySaveCoordinator = new StorySaveCoordinator(_storyDocumentRepository);
            _storyCsvExporter = new StoryCsvExporter(_storyCsvService, _storyDocumentRepository);
            _storyCsvImporter = new StoryCsvImporter(_storyCsvService, _storyDocumentRepository);
            _storySaveCoordinator.SaveFailed += (_, exception) => DispatcherQueue.TryEnqueue(() =>
            {
                _storyEditorViewModel.SaveStatusText = "保存失败";
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "剧情自动保存失败",
                    exception.Message,
                    exception,
                    $"StoryDocument 后台保存失败：{exception}");
            });
            _storySaveCoordinator.SaveCompleted += (chapter, savedAt) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_currentStoryChapter is not null &&
                    string.Equals(_currentStoryChapter.Path, chapter.Path, StringComparison.OrdinalIgnoreCase))
                {
                    _storyEditorViewModel.SaveStatusText = $"已保存 {savedAt.LocalDateTime:HH:mm:ss}";
                }
            });
            _projectTextDataService = new ProjectTextDataService(_storyDocumentRepository, _jsonOptions);
            _chapterRepairService = new ChapterRepairService(_storyDocumentRepository);
            _projectCompletionService = new ProjectCompletionService(
                _projectWorkspaceService,
                _storyDocumentRepository,
                _projectTextDataService,
                _jsonOptions);
            _projectIdentityMigrationService = new ProjectIdentityMigrationService(
                _projectWorkspaceService,
                _storyDocumentRepository,
                _projectTextDataService,
                _projectViewStateService);
            _storyAssetIndexSyncService = new StoryAssetIndexSyncService(
                GetProjects,
                ResolveProjectAssetLibrary,
                GetChaptersFolderPath,
                _projectWorkspaceService.ReadChapterInfo,
                _storyDocumentRepository);
            DisableListItemEntranceTransitions();
            // 左栏门禁：登记各项 + 初始状态（启动时还没有选中项目，
            // 所以素材/剧情/语音/本地化/同步一律先禁用）。
            RegisterNavigationItems();
            UpdateNavigationAvailability();
            Activated += MainWindow_Activated;
            ApplyCustomTitleBar();
            ApplyWindowIcon();
            AppWindow.Closing += (_, _) =>
            {
                _storySaveCoordinator.FlushAsync().GetAwaiter().GetResult();
                _storyBgmPlayback.Dispose();
                _storyScenePlayback.Dispose();
                _storyVoicePlayback.Dispose();
                _storySoundEffectPlayback.Dispose();
                _storyVideoPlayer?.Dispose();
                _videoAudioPlayer.Dispose();
                _videoPlayer.Dispose();
                _storySaveCoordinator.Dispose();
            };
            AppWindow.Resize(new SizeInt32(1500, 920));
            ApplyInitialWindowPlacement();
            _refreshDelayTimer = DispatcherQueue.CreateTimer();
            _refreshDelayTimer.Interval = TimeSpan.FromSeconds(1);
            _refreshDelayTimer.Tick += RefreshDelayTimer_Tick;
            _storyEditSaveTimer = DispatcherQueue.CreateTimer();
            _storyEditSaveTimer.Interval = TimeSpan.FromMilliseconds(350);
            _storyEditSaveTimer.Tick += StoryEditSaveTimer_Tick;
            _globalProgressElapsedTimer = DispatcherQueue.CreateTimer();
            _globalProgressElapsedTimer.Interval = TimeSpan.FromSeconds(1);
            _globalProgressElapsedTimer.Tick += GlobalProgressElapsedTimer_Tick;
            // 点环形百分比 = 取消当前操作。控件只负责抛事件，确认框和令牌在主窗口这边。
            GlobalProgressPanel.CancelRequested += GlobalProgressPanel_CancelRequested;

            // 语音试听的进度与收尾。
            // PositionChanged 是从**后台线程**发出来的，直接动 UI 会 0x8001010E，
            // 所以一律排队回 UI 线程再处理。
            _projectVoicePreviewPlayer.MediaEnded += (_, _) =>
                DispatcherQueue.TryEnqueue(CompleteVoicePreview);
            // 进度不挂 PositionChanged：它触发稀疏，绿条会一段一段跳。
            // 改由 _voiceProgressTimer 驱动；「真正出声了没有」靠状态变化判断。
            _projectVoicePreviewPlayer.PlaybackSession.PlaybackStateChanged += (_, _) =>
                DispatcherQueue.TryEnqueue(HandleVoicePlaybackStateChanged);
            RegisterAssetLibraryExpanderLazyLoading();
            RegisterCharacterDetailExpanderLazyLoading();
            // 参考层（F1/F2）：加速器挂在 RootGrid 上，所以任何页面都按得动。
            RegisterReferenceOverlayShortcuts();

            Settings.Load();
            ApplyThemeSettings();
            AttachUpdateHost();
            _uiSoundService.IsEnabled = Settings.UiSoundEnabled;
            InitializeMixerControls();
            UpdateLogOptionEnabledState();
            UpdateAuxiliaryDisplayVisibility();
            ApplyUnrealSyncSettingsToUi();
            ApplyStoryTextFontSizeToUi();
            var projectRootAvailable = EnsureProjectRootDirectory(Settings.ProjectRootPath);
            if (projectRootAvailable)
            {
                AppendLog(LogKind.Info, "程序启动，已检查整体项目目录。");
            }

            // 启动落点：恢复上次的项目与分区；没有就回项目列表。
            // （原来固定 ShowWorkbenchPage()，于是每次开机都得重新点一次项目。）
            RestoreStartupLocation();

            // 目录不可用：直接把人送到能改路径的那一页。
            // 停在空工作台上只会让人以为「项目都没了」，还得自己找设置入口。
            if (!projectRootAvailable)
            {
                ShowSettingsPage();
            }

            _ = CheckUpdateOnStartupAsync();
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            _isWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        }

        private void PlayPositiveSound()
        {
            _uiSoundService.Play(UiSoundKind.Positive);
        }

        private void PlayNegativeSound()
        {
            _uiSoundService.Play(UiSoundKind.Negative);
        }

        private void PlaySelectionSound()
        {
            _uiSoundService.Play(UiSoundKind.Selection);
        }

        private void DisableListItemEntranceTransitions()
        {
            // 只列**还活着**的网格：素材页旧网格（背景图 / 立绘 / 音频三类 / 函数 / 滤镜）
            // 已随整段 Expander 删除；项目详情页的章节网格也随详情占位一起删了
            // （章节卡归「剧情」分区的章节卡页）。列在这里会编译失败。
            //
            // ⚠️ 卡片浏览器（AssetBrowserHost.CardsHost）**不在这里**：
            // GridView 默认的新项入场动画现在关在 Controls/AssetBrowser 的构造里 ——
            // 那样源文件视图、独立窗口、以后新开的浏览器都不会再漏（2026-12-02）。
            GridView[] gridViews =
            [
                ProjectsGridView,
                AssetLibrariesGridView,
                CharacterClothGridView,
                CharacterFaceGridView,
                CharacterAdornGridView,
                CharacterVfxGridView
            ];

            foreach (var gridView in gridViews)
            {
                gridView.ItemContainerTransitions = null;
            }
        }

        private void ApplyWindowIcon()
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }

        private void ApplyCustomTitleBar()
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }

        private void ApplyInitialWindowPlacement()
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }

        private void UpdateLogOptionEnabledState()
        {
            var enabled = Settings.LogEnabled;
            LogUserOperationsCheckBox.IsEnabled = enabled;
            LogWarningCheckBox.IsEnabled = enabled;
            LogErrorCheckBox.IsEnabled = enabled;
        }

        private void UpdateAuxiliaryDisplayVisibility()
        {
            var showWorkspacePath = Settings.ShowWorkspacePath ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceStatusBorder.Visibility = showWorkspacePath;
            AssetLibraryStatusBorder.Visibility = showWorkspacePath;
            LogPanelBorder.Visibility = Settings.LogEnabled || _autoLogPanelVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void LogSettingControl_Changed(object sender, RoutedEventArgs e)
        {
            // 用户自己动了开关，就以他的选择为准 —— 别让"报错自动打开"那个标记
            // 继续把面板顶着（他把勾去掉就是想收起来）。
            _autoLogPanelVisible = false;

            Settings.ShowWorkspacePath = WorkspacePathVisibleCheckBox.IsChecked == true;
            Settings.LogEnabled = LogEnabledCheckBox.IsChecked == true;
            Settings.LogUserOperations = LogUserOperationsCheckBox.IsChecked == true;
            Settings.LogWarnings = LogWarningCheckBox.IsChecked == true;
            Settings.LogErrors = LogErrorCheckBox.IsChecked == true;
            Settings.UiSoundEnabled = UiSoundEnabledCheckBox.IsChecked == true;
            UpdateLogOptionEnabledState();
            UpdateAuxiliaryDisplayVisibility();

            if (Settings.LogEnabled)
            {
                AppendLog(LogKind.User, "已更新日志输出设置。");
            }
        }

        private void AssetLibraryScrollSpeedSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (AssetLibraryScrollSpeedValueText is null)
            {
                return;
            }

            Settings.AssetLibraryScrollSpeedMultiplier = AssetLibraryScrollSpeedSlider.Value;
        }

        private void UpdateAssetLibraryScrollSpeedText()
        {
            AssetLibraryScrollSpeedValueText.Text = Settings.AssetLibraryScrollSpeedText;
        }

        private void StoryTextFontSizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (StoryTextFontSizeValueText is null)
            {
                return;
            }

            Settings.StoryTextFontSize = StoryTextFontSizeSlider.Value;
        }

        private void StoryChapterLengthDisplayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            Settings.ShowFullStoryChapterLength = ShowFullChapterLengthCheckBox?.IsChecked == true;
        }

        private void UpdateStoryTextFontSizeText()
        {
            StoryTextFontSizeValueText.Text = Settings.StoryTextFontSizeText;
        }

        private void ApplyStoryTextFontSizeToUi()
        {
            if (StoryTextTextBox is not null)
            {
                StoryTextTextBox.FontSize = Math.Clamp(Settings.StoryTextFontSize, 16, 32);
                // 字体也在这里给：和字号同一个入口，切主题/改设置都走一遍。
                ApplyStoryTextFontFamily(StoryTextTextBox);
            }
        }

        /// <summary>
        /// 确认整体项目目录可用，并载入项目卡片。
        ///
        /// ⚠️ **这个方法绝不能抛**：它跑在构造函数里，抛出去就是「程序启动即退出」。
        /// 2026-11-04 实测：项目根目录在 G 盘，盘没挂载 → `Directory.CreateDirectory`
        /// 抛 DirectoryNotFoundException → 用户连「去设置里改路径」的机会都没有，
        /// 只能看着程序闪退（而那时候他还不知道是盘没插）。
        ///
        /// 目录不可用是**可预期的环境问题**（移动硬盘没插、盘符变了、目录被删、没写权限），
        /// 处理办法是提示 + 停在能改设置的地方，不是把程序打死。
        /// </summary>
        /// <returns>目录可用且载入成功返回 true；否则 false（调用方据此决定要不要跳设置页）。</returns>
        private bool EnsureProjectRootDirectory(string projectRootPath)
        {
            try
            {
                Settings.EnsureCurrentProjectRoot();
                LoadAllCards();
                AppendLog(LogKind.Info, $"已确认整体项目目录：{Settings.ProjectRootPath}");
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
            {
                var path = string.IsNullOrWhiteSpace(projectRootPath) ? Settings.ProjectRootPath : projectRootPath;

                AppendLog(
                    LogKind.Error,
                    $"整体项目目录不可用：{path}\n"
                    + "程序会以「未载入项目」的状态继续运行，请到「整体设置」里重新指定根目录。\n"
                    + "常见原因：移动硬盘没插、盘符变了、目录被删、没有写权限。",
                    error);

                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "整体项目目录不可用",
                    $"{path} 不存在或无法创建。已跳过项目载入，请到「整体设置」里重新指定。");

                // 设置页那条状态也一起置红：用户被送过去之后，得一眼看见是哪里不对。
                Settings.SetProjectRootStatus(
                    InfoBarSeverity.Error,
                    "目录不可用",
                    $"{path} 不存在或无法创建（磁盘没连？路径变了？）。请在下面重新指定整体项目目录。");

                return false;
            }
        }

        private void RequestDelayedRefresh(bool includeBackgroundImages = false)
        {
            _refreshBackgroundImagesAfterDelay |= includeBackgroundImages;
            _refreshDelayTimer.Stop();
            _refreshDelayTimer.Start();
        }

        private void RefreshDelayTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            sender.Stop();
            LoadAllCards();

            if (_refreshBackgroundImagesAfterDelay && _currentAssetLibrary is not null)
            {
                RefreshAssetLibraryDetailSections(_currentAssetLibrary);
            }

            _refreshBackgroundImagesAfterDelay = false;
            AppendLog(LogKind.Info, "延迟刷新完成。");
        }

        private CancellationToken ResetAssetLibraryLoadCancellation()
        {
            _assetLibraryLoadCancellation?.Cancel();
            _assetLibraryLoadCancellation?.Dispose();
            _assetLibraryLoadCancellation = new CancellationTokenSource();
            return _assetLibraryLoadCancellation.Token;
        }

        private CancellationToken GetAssetLibraryLoadToken()
        {
            return _assetLibraryLoadCancellation?.Token ?? ResetAssetLibraryLoadCancellation();
        }

        private CancellationToken ResetCharacterDetailLoadCancellation()
        {
            _characterDetailLoadCancellation?.Cancel();
            _characterDetailLoadCancellation?.Dispose();
            _characterDetailLoadCancellation = new CancellationTokenSource();
            return _characterDetailLoadCancellation.Token;
        }

        private CancellationToken GetCharacterDetailLoadToken()
        {
            return _characterDetailLoadCancellation?.Token ?? ResetCharacterDetailLoadCancellation();
        }

        private async Task AddGridViewItemsInBatchesAsync<T>(
            GridView gridView,
            IReadOnlyList<T> items,
            // 卡片容器不再限定 GridViewItem：新卡片外壳是 Button（照零境口径），
            // 放宽到 UIElement 后两种都能传（GridViewItem 本身也是 UIElement），旧调用点不受影响。
            Func<T, UIElement> createItem,
            CancellationToken cancellationToken,
            int batchSize = 12)
        {
            for (var index = 0; index < items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                gridView.Items.Add(createItem(items[index]));

                if ((index + 1) % batchSize == 0)
                {
                    await Task.Yield();
                }
            }
        }

        private void RunAssetLibraryLoad(Task task)
        {
            _ = ObserveAssetLibraryLoadAsync(task);
        }

        private async Task ObserveAssetLibraryLoadAsync(Task task)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
                // A newer asset-library load replaced this one.
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Error, "素材库内容加载失败。", ex);
                if (AssetLibraryDetailStatusText is not null)
                {
                    AssetLibraryDetailStatusText.Text = $"素材库内容加载失败：{ex.Message}";
                }
            }
        }

        private void RunCharacterDetailLoad(Task task)
        {
            _ = ObserveCharacterDetailLoadAsync(task);
        }

        private async Task ObserveCharacterDetailLoadAsync(Task task)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
                // A newer character-detail load replaced this one.
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "角色分层加载失败",
                    ex.Message,
                    ex,
                    "角色分层内容加载失败。");
            }
        }

        private sealed record UnrealSyncValidation(
            InfoBarSeverity Severity,
            string Title,
            string Message,
            string Summary,
            bool CanSync,
            UnrealSyncContext? Context,
            IReadOnlyList<string> PlanItems);

        private static readonly string[] StoryCsvColumns = StoryCsvService.Columns;

        private static readonly HashSet<string> StoryNumericColumns = StoryCsvService.NumericColumns;


    }
}
