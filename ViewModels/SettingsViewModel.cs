using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using AxTools.UpdateKit;

namespace GalExcleTools.ViewModels;

internal sealed class SettingsViewModel : ObservableObject, IUpdateSettings
{
    private readonly AppSettingsService _settingsService;
    private readonly ProjectRootMigrationService _migrationService;
    private AppSettings _settings = new();
    private string _projectRootPath = AppSettingsService.DefaultProjectRootPath;
    private string _projectRootStatusTitle = "目录已就绪";
    private string _projectRootStatusMessage = string.Empty;
    private InfoBarSeverity _projectRootStatusSeverity = InfoBarSeverity.Success;
    private bool _showWorkspacePath = true;
    private bool _nightModeEnabled;
    private bool _logEnabled = true;
    private bool _logUserOperations = true;
    private bool _logWarnings = true;
    private bool _logErrors = true;
    private bool _uiSoundEnabled;
    private double _assetLibraryScrollSpeedMultiplier = 1.5;
    private double _storyTextFontSize = 20;
    private bool _showFullStoryChapterLength;
    private UpdateChannel _updateChannel = UpdateChannel.Stable;
    private bool _updateAutoCheckEnabled = true;
    private double _updateConnectionTimeoutSeconds = 60;
    private string _ffmpegPath = string.Empty;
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

    public event EventHandler? LogSettingsChanged;

    public event EventHandler? UiSoundSettingChanged;

    public event EventHandler? StoryTextFontSizeChanged;

    public event EventHandler? ShowFullStoryChapterLengthChanged;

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

    public bool NightModeEnabled
    {
        get => _nightModeEnabled;
        set
        {
            if (SetProperty(ref _nightModeEnabled, value))
            {
                _settings.NightModeEnabled = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    ThemeSettingsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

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

    public bool UiSoundEnabled
    {
        get => _uiSoundEnabled;
        set
        {
            if (SetProperty(ref _uiSoundEnabled, value))
            {
                _settings.UiSoundEnabled = value;
                if (!_isLoadingSettings)
                {
                    Save();
                    UiSoundSettingChanged?.Invoke(this, EventArgs.Empty);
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
        SetProjectRootStatus(InfoBarSeverity.Success, "目录已就绪", $"已确认目录存在：{ProjectRootPath}");
    }

    public void SetProjectRootStatus(InfoBarSeverity severity, string title, string message)
    {
        ProjectRootStatusSeverity = severity;
        ProjectRootStatusTitle = title;
        ProjectRootStatusMessage = message;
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
            NightModeEnabled = settings.NightModeEnabled;
            LogEnabled = settings.LogEnabled;
            LogUserOperations = settings.LogUserOperations;
            LogWarnings = settings.LogWarnings;
            LogErrors = settings.LogErrors;
            UiSoundEnabled = settings.UiSoundEnabled;
            AssetLibraryScrollSpeedMultiplier = settings.AssetLibraryScrollSpeedMultiplier;
            StoryTextFontSize = Math.Clamp(settings.StoryTextFontSize, 16, 32);
            ShowFullStoryChapterLength = settings.ShowFullStoryChapterLength;
            UpdateChannel = Enum.IsDefined(settings.UpdateChannel) ? settings.UpdateChannel : UpdateChannel.Stable;
            UpdateAutoCheckEnabled = settings.UpdateAutoCheckEnabled;
            UpdateConnectionTimeoutSeconds = Math.Clamp(settings.UpdateConnectionTimeoutSeconds, 10, 180);
            FFmpegPath = settings.FFmpegPath ?? string.Empty;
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
