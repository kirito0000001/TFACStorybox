using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using Microsoft.UI.Xaml.Controls;
using AxTools.UpdateKit;

namespace GalExcleTools.ViewModels;

internal sealed class SettingsViewModel : ObservableObject, IUpdateSettings
{
    private readonly AppSettingsService _settingsService;
    private readonly ProjectRootMigrationService _migrationService;
    private AppSettings _settings = new();
    private string _projectRootPath = AppSettingsService.DefaultProjectRootPath;
    private string _projectRootStatusTitle = "工作区就绪";
    private string _projectRootStatusMessage = string.Empty;
    private InfoBarSeverity _projectRootStatusSeverity = InfoBarSeverity.Success;
    private bool _showWorkspacePath = true;
    private bool _logEnabled = true;
    private bool _logUserOperations = true;
    private bool _logWarnings = true;
    private bool _logErrors = true;
    private int _themeModeIndex = 1;
    private int _startupBehaviorIndex;
    private double _assetLibraryScrollSpeedMultiplier = 1.5;
    private double _storyTextFontSize = 20;
    private bool _showFullStoryChapterLength;
    private bool _showFullStoryCharacterArt;
    private bool _showStoryCharacterSlot4;
    private bool _showStoryCharacterSlot5;
    private UpdateChannel _updateChannel = UpdateChannel.Stable;
    private bool _updateAutoCheckEnabled = true;
    private double _updateConnectionTimeoutSeconds = 60;
    private string _ffmpegPath = string.Empty;
    private string _audioAuditionEditorPath = string.Empty;
    private string _audioSoundCraftEditorPath = string.Empty;
    private string _atlasPythonPath = string.Empty;
    private string _gitUserName = string.Empty;
    private string _gitUserEmail = string.Empty;
    private string _gitHubOAuthClientId = string.Empty;
    private bool _isLoadingSettings;

    public SettingsViewModel(
        AppSettingsService settingsService,
        ProjectRootMigrationService migrationService)
    {
        _settingsService = settingsService;
        _migrationService = migrationService;
    }

    public event EventHandler? AuxiliaryDisplayChanged;

    public event EventHandler? ThemeSettingsChanged;

    public event EventHandler? ProjectRootStatusChanged;

    public event EventHandler? LogSettingsChanged;

    public event EventHandler? StoryTextFontSizeChanged;

    public event EventHandler? ShowFullStoryChapterLengthChanged;

    public event EventHandler? StoryPreviewDisplayChanged;

    public AppSettings CurrentSettings => _settings;

    public string ProjectRootPath
    {
        get => _projectRootPath;
        private set
        {
            if (SetProperty(ref _projectRootPath, value))
            {
                OnPropertyChanged(nameof(WorkspaceStatusText));
                OnPropertyChanged(nameof(AssetLibraryStatusText));
            }
        }
    }

    public string WorkspaceStatusText => $"工作区路径：{ProjectRootPath}";

    public string AssetLibraryStatusText => $"素材库根目录：{ProjectRootPath}";

    public string ProjectRootStatusTitle
    {
        get => _projectRootStatusTitle;
        private set => SetProperty(ref _projectRootStatusTitle, value);
    }

    public string ProjectRootStatusMessage
    {
        get => _projectRootStatusMessage;
        private set => SetProperty(ref _projectRootStatusMessage, value);
    }

    public InfoBarSeverity ProjectRootStatusSeverity
    {
        get => _projectRootStatusSeverity;
        private set => SetProperty(ref _projectRootStatusSeverity, value);
    }

    public bool ShowWorkspacePath
    {
        get => _showWorkspacePath;
        set
        {
            if (SetProperty(ref _showWorkspacePath, value))
            {
                _settings.ShowWorkspacePath = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    AuxiliaryDisplayChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    /// <summary>0 = 跟随系统 / 1 = 浅色 / 2 = 深色。界面下拉框直接绑它。</summary>
    public int ThemeModeIndex
    {
        get => _themeModeIndex;
        set
        {
            var normalized = Math.Clamp(value, 0, 2);
            if (SetProperty(ref _themeModeIndex, normalized))
            {
                var mode = ThemeModeService.FromIndex(normalized);
                _settings.ThemeMode = mode;
                // 老字段同步写成"实际深色否"，别让尚未升级的同配置回退时又翻回浅色。
                _settings.NightModeEnabled = ThemeModeService.IsDark(mode, _settings.NightModeEnabled);
                if (!_isLoadingSettings)
                {
                    Save();
                    ThemeSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    /// <summary>按当前主题口径（含跟随系统的实时系统值）是否深色。</summary>
    public bool IsDarkTheme => ThemeModeService.IsDark(_settings.ThemeMode, _settings.NightModeEnabled);

    /// <summary>0 = 恢复上次项目与分区 / 1 = 恢复上次项目到详情页 / 2 = 默认项目页。</summary>
    public int StartupBehaviorIndex
    {
        get => _startupBehaviorIndex;
        set
        {
            var normalized = Math.Clamp(value, 0, 2);
            if (SetProperty(ref _startupBehaviorIndex, normalized))
            {
                _settings.StartupBehavior = (StartupBehavior)normalized;
                OnPropertyChanged(nameof(StartupBehaviorText));
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>单选列表与行内显示共用的启动页面名称，顺序与 <see cref="StartupBehavior"/> 对齐。</summary>
    public static IReadOnlyList<string> StartupBehaviorLabels { get; } =
    [
        "恢复上次项目与分区（默认）",
        "恢复上次项目到详情页",
        "默认项目页"
    ];

    public static IReadOnlyList<string> StartupBehaviorSummaries { get; } =
    [
        "启动后回到上次打开的项目和上次所在的分区（默认）。",
        "启动后恢复上次打开的项目，停在项目详情页。",
        "每次启动都先显示项目列表（默认项目页）。"
    ];

    public string StartupBehaviorText =>
        StartupBehaviorLabels[Math.Clamp(_startupBehaviorIndex, 0, StartupBehaviorLabels.Count - 1)];

    public bool LogEnabled
    {
        get => _logEnabled;
        set
        {
            if (SetProperty(ref _logEnabled, value))
            {
                _settings.LogEnabled = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    LogSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool LogUserOperations
    {
        get => _logUserOperations;
        set
        {
            if (SetProperty(ref _logUserOperations, value))
            {
                _settings.LogUserOperations = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    LogSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool LogWarnings
    {
        get => _logWarnings;
        set
        {
            if (SetProperty(ref _logWarnings, value))
            {
                _settings.LogWarnings = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    LogSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool LogErrors
    {
        get => _logErrors;
        set
        {
            if (SetProperty(ref _logErrors, value))
            {
                _settings.LogErrors = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    LogSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public double AssetLibraryScrollSpeedMultiplier
    {
        get => _assetLibraryScrollSpeedMultiplier;
        set
        {
            var roundedValue = Math.Round(value, 1);
            if (SetProperty(ref _assetLibraryScrollSpeedMultiplier, roundedValue))
            {
                _settings.AssetLibraryScrollSpeedMultiplier = roundedValue;
                OnPropertyChanged(nameof(AssetLibraryScrollSpeedText));
                if (!_isLoadingSettings)
                {
                    Save();
                }
            }
        }
    }

    public string AssetLibraryScrollSpeedText => $"{AssetLibraryScrollSpeedMultiplier:0.0}x";

    public double StoryTextFontSize
    {
        get => _storyTextFontSize;
        set
        {
            var roundedValue = Math.Round(value);
            if (SetProperty(ref _storyTextFontSize, roundedValue))
            {
                _settings.StoryTextFontSize = roundedValue;
                OnPropertyChanged(nameof(StoryTextFontSizeText));
                if (!_isLoadingSettings)
                {
                    Save();
                    StoryTextFontSizeChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public string StoryTextFontSizeText => $"{Math.Round(StoryTextFontSize)}";

    /// <summary>
    /// 语音规整用的 ffmpeg.exe。空串 = 用随包副本（<c>Tools\Audio\ffmpeg\ffmpeg.exe</c>）。
    /// 落到 <c>settings.json</c> 时把空串归一成 null，免得配置文件里留一个没意义的 ""。
    /// </summary>
    public string FFmpegPath
    {
        get => _ffmpegPath;
        set
        {
            if (SetProperty(ref _ffmpegPath, value ?? string.Empty))
            {
                _settings.FFmpegPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>Adobe Audition 的 exe 路径；空串 = 没配置。</summary>
    public string AudioAuditionEditorPath
    {
        get => _audioAuditionEditorPath;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _audioAuditionEditorPath, normalized))
            {
                _settings.AudioAuditionEditorPath = normalized.Length == 0 ? null : normalized;
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>SoundCraft 的 exe 路径；空串 = 没配置。</summary>
    public string AudioSoundCraftEditorPath
    {
        get => _audioSoundCraftEditorPath;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _audioSoundCraftEditorPath, normalized))
            {
                _settings.AudioSoundCraftEditorPath = normalized.Length == 0 ? null : normalized;
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>图集打包解释器；空串 = 自动（随包优先，其次 PATH）。</summary>
    public string AtlasPythonPath
    {
        get => _atlasPythonPath;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _atlasPythonPath, normalized))
            {
                _settings.AtlasPythonPath = normalized.Length == 0 ? null : normalized;
                AtlasPythonLocator.InvalidateCache();
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>协作 · 默认提交身份；仓库自己的 .git/config 仍优先，这里只是新仓库/兜底。</summary>
    public string GitUserName
    {
        get => _gitUserName;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _gitUserName, normalized))
            {
                _settings.GitUserName = normalized.Length == 0 ? null : normalized;
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>协作 · 默认提交邮箱。</summary>
    public string GitUserEmail
    {
        get => _gitUserEmail;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _gitUserEmail, normalized))
            {
                _settings.GitUserEmail = normalized.Length == 0 ? null : normalized;
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>GitHub Device Flow 用的 OAuth App client_id（公开值，不是 secret）。</summary>
    public string GitHubOAuthClientId
    {
        get => _gitHubOAuthClientId;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _gitHubOAuthClientId, normalized))
            {
                _settings.GitHubOAuthClientId = normalized.Length == 0 ? null : normalized;
                SaveUnlessLoading();
            }
        }
    }

    public bool ShowFullStoryChapterLength
    {
        get => _showFullStoryChapterLength;
        set
        {
            if (SetProperty(ref _showFullStoryChapterLength, value))
            {
                _settings.ShowFullStoryChapterLength = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    ShowFullStoryChapterLengthChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool ShowFullStoryCharacterArt
    {
        get => _showFullStoryCharacterArt;
        set
        {
            if (SetProperty(ref _showFullStoryCharacterArt, value))
            {
                _settings.ShowFullStoryCharacterArt = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    StoryPreviewDisplayChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool ShowStoryCharacterSlot4
    {
        get => _showStoryCharacterSlot4;
        set
        {
            if (SetProperty(ref _showStoryCharacterSlot4, value))
            {
                _settings.ShowStoryCharacterSlot4 = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    StoryPreviewDisplayChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public bool ShowStoryCharacterSlot5
    {
        get => _showStoryCharacterSlot5;
        set
        {
            if (SetProperty(ref _showStoryCharacterSlot5, value))
            {
                _settings.ShowStoryCharacterSlot5 = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    StoryPreviewDisplayChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    public UpdateChannel UpdateChannel
    {
        get => _updateChannel;
        set
        {
            if (SetProperty(ref _updateChannel, value))
            {
                _settings.UpdateChannel = value;
                OnPropertyChanged(nameof(UpdateChannelText));
                OnPropertyChanged(nameof(UpdateChannelIndex));
                SaveUnlessLoading();
            }
        }
    }

    /// <summary>通道下拉框的选中下标（0 = 正式版 / 1 = 测试版），热更新面板直接绑它。</summary>
    public int UpdateChannelIndex => UpdateChannel == UpdateChannel.Beta ? 1 : 0;

    /// <summary>
    /// 按界面下标切换通道（<see cref="IUpdateSettings"/> 要的）。ComboBox 只负责显示，
    /// 真正的值仍写进 <see cref="UpdateChannel"/> → 落盘，跟别的设置一条路。
    /// </summary>
    // ── UpdateKit.IUpdateSettings：更新源 ────────────────────────────────
    // 档案里没配 GitHub 坐标时 CanChooseSource 为 false，界面上那一行不显示。
    private UpdateSource _updateSource = UpdateSource.Gitee;

    UpdateSource IUpdateSettings.UpdateSource
    {
        get => _updateSource;
        set => _updateSource = value;
    }

    public int UpdateSourceIndex => _updateSource == UpdateSource.GitHub ? 1 : 0;

    public bool CanChooseSource => UpdateKitProfile.Current.SupportsGithubSource;

    public void SetUpdateSourceIndex(int index) =>
        _updateSource = index == 1 ? UpdateSource.GitHub : UpdateSource.Gitee;
    public void SetUpdateChannelIndex(int index) =>
        UpdateChannel = index == 1 ? UpdateChannel.Beta : UpdateChannel.Stable;

    public string UpdateChannelText => UpdateChannel == UpdateChannel.Beta
        ? "测试版 / Beta"
        : "正式版 / Stable";

    public bool UpdateAutoCheckEnabled
    {
        get => _updateAutoCheckEnabled;
        set
        {
            if (SetProperty(ref _updateAutoCheckEnabled, value))
            {
                _settings.UpdateAutoCheckEnabled = value;
                SaveUnlessLoading();
            }
        }
    }

    public double UpdateConnectionTimeoutSeconds
    {
        get => _updateConnectionTimeoutSeconds;
        set
        {
            var normalized = Math.Clamp(Math.Round(value), 10, 180);
            if (SetProperty(ref _updateConnectionTimeoutSeconds, normalized))
            {
                _settings.UpdateConnectionTimeoutSeconds = (int)normalized;
                OnPropertyChanged(nameof(UpdateConnectionTimeoutText));
                SaveUnlessLoading();
            }
        }
    }

    public int UpdateConnectionTimeoutSecondsValue => (int)UpdateConnectionTimeoutSeconds;

    public string UpdateConnectionTimeoutText => $"连接超时：{UpdateConnectionTimeoutSecondsValue} 秒";

    public string UpdateLastCheckText => _settings.UpdateLastCheckAt is null
        ? "最近检查：尚未检查"
        : $"最近检查：{_settings.UpdateLastCheckAt.Value.LocalDateTime:yyyy-MM-dd HH:mm}";

    /// <summary>
    /// 上次检查更新的时间（<c>settings.json</c> 里那一份）。热更新的「请求预算」靠它判断
    /// 「手一抖点两下」——10 秒内重复手点直接复用上次结果，不再发请求。
    /// </summary>
    public DateTimeOffset? UpdateLastCheckAt => _settings.UpdateLastCheckAt;

    public string UpdateLastStatus => string.IsNullOrWhiteSpace(_settings.UpdateLastStatus)
        ? "更新状态：尚未检查。"
        : _settings.UpdateLastStatus;

    public void SetUpdateStatus(string message)
    {
        _settings.UpdateLastCheckAt = DateTimeOffset.Now;
        _settings.UpdateLastStatus = message;
        Save();
        OnPropertyChanged(nameof(UpdateLastCheckText));
        OnPropertyChanged(nameof(UpdateLastStatus));
    }

    /// <summary>
    /// 记下这一次检查更新的时间。只写时间、不写结论：结论走
    /// <c>UpdateViewModel.StatusText</c>（那一句是设计里定死的文案，不该由设置页改写）。
    /// </summary>
    public void RecordUpdateCheckResult(DateTimeOffset checkedAt)
    {
        _settings.UpdateLastCheckAt = checkedAt;
        Save();
        OnPropertyChanged(nameof(UpdateLastCheckText));
    }

    public void Load()
    {
        _settings = _settingsService.Load();
        ProjectRootPath = _settingsService.ResolveProjectRootPath(_settings);
        SetBindableSettings(_settings);
    }

    /// <summary>
    /// 导入设置或恢复默认时，把偏好整份换成 <paramref name="imported"/>。
    /// 本机专用字段（工作区路径、最近项目/分区、更新检查时间）保留当前值，避免换掉设置却找不到项目。
    /// </summary>
    public void ApplyPreferences(AppSettings imported, IReadOnlyDictionary<string, string>? paintingApps)
    {
        ArgumentNullException.ThrowIfNull(imported);

        imported.ProjectRootPath = _settings.ProjectRootPath;
        imported.LastProjectPath = _settings.LastProjectPath;
        imported.LastModuleKey = _settings.LastModuleKey;
        imported.UpdateLastCheckAt = _settings.UpdateLastCheckAt;
        imported.UpdateLastStatus = _settings.UpdateLastStatus;
        imported.Mixer ??= new VoiceMixerSettings();
        NormalizeMixer(imported.Mixer);
        imported.AssetLibraryScrollSpeedMultiplier = Math.Clamp(
            Math.Round(imported.AssetLibraryScrollSpeedMultiplier, 1),
            0.5,
            3);
        imported.StoryTextFontSize = Math.Clamp(imported.StoryTextFontSize, 16, 32);
        imported.UpdateConnectionTimeoutSeconds = Math.Clamp(imported.UpdateConnectionTimeoutSeconds, 10, 180);

        _settings = imported;
        ProjectRootPath = _settingsService.ResolveProjectRootPath(_settings);
        SetBindableSettings(_settings);
        PaintingAppLauncher.ReplaceConfiguredPaths(paintingApps);
        Save();
    }

    private static void NormalizeMixer(VoiceMixerSettings mixer)
    {
        static double Percent(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 100;

        mixer.Master = Percent(mixer.Master);
        mixer.Voice = Percent(mixer.Voice);
        mixer.SystemVoice = Percent(mixer.SystemVoice);
        mixer.Bgm = Percent(mixer.Bgm);
        mixer.BgmDuringVoice = Percent(mixer.BgmDuringVoice);
        mixer.SceneSe = Percent(mixer.SceneSe);
        mixer.Movie = Percent(mixer.Movie);
        mixer.Performance = Percent(mixer.Performance);
        mixer.BgvNormal = Percent(mixer.BgvNormal);
        mixer.BgvScene = Percent(mixer.BgvScene);
    }

    public string BuildProjectRootPathFromParent(string parentPath)
    {
        return _settingsService.BuildProjectRootPathFromParent(parentPath);
    }

    public bool IsCurrentProjectRoot(string candidateProjectRootPath)
    {
        return PathsEqual(ProjectRootPath, candidateProjectRootPath);
    }

    public bool IsCandidateInsideCurrentRoot(string candidateProjectRootPath)
    {
        return IsPathInsideDirectory(candidateProjectRootPath, ProjectRootPath);
    }

    public void EnsureCurrentProjectRoot()
    {
        _settingsService.EnsureProjectRootDirectory(ProjectRootPath);
        SetProjectRootStatus(InfoBarSeverity.Success, "工作区就绪", $"已确认目录存在：{ProjectRootPath}");
    }

    public void SetProjectRootStatus(InfoBarSeverity severity, string title, string message)
    {
        ProjectRootStatusSeverity = severity;
        ProjectRootStatusTitle = title;
        ProjectRootStatusMessage = message;
        ProjectRootStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<MigrationResult> ChangeProjectRootAsync(
        string newProjectRootPath,
        IProgress<ProgressUpdate>? progress,
        CancellationToken cancellationToken)
    {
        var oldProjectRootPath = Path.GetFullPath(ProjectRootPath);
        var result = await Task.Run(
            () => _migrationService.Migrate(
                oldProjectRootPath,
                newProjectRootPath,
                progress,
                cancellationToken),
            cancellationToken);

        ProjectRootPath = newProjectRootPath;
        _settings.ProjectRootPath = ProjectRootPath;
        Save();
        EnsureCurrentProjectRoot();
        return result;
    }

    public bool ShouldWriteLog(LogKind kind)
    {
        if (!LogEnabled)
        {
            return false;
        }

        return kind switch
        {
            // ⚠️ 错误和警告**永远写**，不受开关影响。
            //
            // 原来它们各自有一个开关，而用户那边正好关着 ——
            // 于是同步报错时面板上一条都没有，只剩一句「第 4 步 · 失败」，
            // 看不出到底为什么失败。2026-10-12 实测就是这个后果：
            // 「报错没有接入 log 日志，我没办法把报错给你」。
            //
            // 把错误藏起来是**最糟的默认值**，那两个开关就不该存在。
            // （日志文件那边更彻底：连 LogEnabled 都不看，全量写 ——
            //   所以就算这里关着，%LOCALAPPDATA% 里的 runtime.log 也有。）
            LogKind.Error => true,
            LogKind.Warning => true,
            LogKind.User => LogUserOperations,
            _ => true
        };
    }

    public void Save()
    {
        _settingsService.Save(_settings);
    }

    private void SetBindableSettings(AppSettings settings)
    {
        _isLoadingSettings = true;
        try
        {
            ShowWorkspacePath = settings.ShowWorkspacePath;
            var normalizedThemeMode = ThemeModeService.Normalize(settings.ThemeMode, settings.NightModeEnabled);
            settings.ThemeMode = normalizedThemeMode;
            ThemeModeIndex = ThemeModeService.ToIndex(normalizedThemeMode, settings.NightModeEnabled);
            StartupBehaviorIndex = Enum.IsDefined(settings.StartupBehavior) ? (int)settings.StartupBehavior : 0;
            LogEnabled = settings.LogEnabled;
            LogUserOperations = settings.LogUserOperations;
            LogWarnings = settings.LogWarnings;
            LogErrors = settings.LogErrors;
            AssetLibraryScrollSpeedMultiplier = settings.AssetLibraryScrollSpeedMultiplier;
            StoryTextFontSize = Math.Clamp(settings.StoryTextFontSize, 16, 32);
            ShowFullStoryChapterLength = settings.ShowFullStoryChapterLength;
            ShowFullStoryCharacterArt = settings.ShowFullStoryCharacterArt;
            ShowStoryCharacterSlot4 = settings.ShowStoryCharacterSlot4;
            ShowStoryCharacterSlot5 = settings.ShowStoryCharacterSlot5;
            UpdateChannel = Enum.IsDefined(settings.UpdateChannel) ? settings.UpdateChannel : UpdateChannel.Stable;
            UpdateAutoCheckEnabled = settings.UpdateAutoCheckEnabled;
            UpdateConnectionTimeoutSeconds = Math.Clamp(settings.UpdateConnectionTimeoutSeconds, 10, 180);
            FFmpegPath = settings.FFmpegPath ?? string.Empty;
            AudioAuditionEditorPath = settings.AudioAuditionEditorPath ?? string.Empty;
            AudioSoundCraftEditorPath = settings.AudioSoundCraftEditorPath ?? string.Empty;
            AtlasPythonPath = settings.AtlasPythonPath ?? string.Empty;
            GitUserName = settings.GitUserName ?? string.Empty;
            GitUserEmail = settings.GitUserEmail ?? string.Empty;
            GitHubOAuthClientId = settings.GitHubOAuthClientId ?? string.Empty;
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void SaveUnlessLoading()
    {
        if (!_isLoadingSettings)
        {
            Save();
        }
    }

    private static bool PathsEqual(string firstPath, string secondPath)
    {
        var firstFullPath = Path.GetFullPath(firstPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var secondFullPath = Path.GetFullPath(secondPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(firstFullPath, secondFullPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathInsideDirectory(string candidatePath, string parentDirectoryPath)
    {
        var candidateFullPath = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentFullPath = Path.GetFullPath(parentDirectoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return candidateFullPath.StartsWith(
            parentFullPath + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }
}
