using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

/// <summary>
/// 结果表的一行。公开类型 + 公开属性：XAML 用 <c>{Binding}</c> 反射取值，
/// 用 internal 会静默绑不上（行看起来是空的）。
/// </summary>
public sealed class AudioNormalizeRow
{
    public string FullPath { get; init; } = string.Empty;

    public string FileName { get; init; } = string.Empty;

    public string DurationText { get; init; } = "—";

    public string LufsText { get; init; } = "—";

    // DB 三列的染色与语音页同一个口径（VoiceLoudnessDisplay），两边显示必须一样。
    public Brush? LufsBrush { get; init; }

    public string PeakText { get; init; } = "—";

    public Brush? PeakBrush { get; init; }

    public string LraText { get; init; } = "—";

    public Brush? LraBrush { get; init; }
}

/// <summary>工具清单的一行（左栏）。</summary>
public sealed class ToolListItem
{
    public string Glyph { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Summary { get; init; } = string.Empty;
}

/// <summary>
/// 工具箱 →「音频规整」页（2026-12-12）。
///
/// 定位：**不依赖项目 / 章节 / 语音映射**，按项目音频规范测量并规整任意音频
/// （Docs/GAL音频规范-素材电平与混音.md）。口径分语音 / BGM（有/无滑块）/
/// 音效（剧情/系统）/ 自定义；音效按真峰值定标，不看 LUFS。
///
/// 页面只做 UI 与流程编排：测量 / 规整 / 统一格式 / 备份都在
/// <see cref="AudioNormalizeService"/>（复用语音那套 ffmpeg 处理器）。
/// </summary>
public sealed partial class AudioNormalizePage : UserControl
{
    private static readonly string[] AudioExtensions = VoiceAudioFormat.ImportableExtensions;

    private readonly AudioNormalizeService _service = new();
    private readonly List<string> _files = [];
    private List<AudioNormalizeItem> _lastItems = [];
    private RadioButton? _customRadio;
    private AudioNormalizeProfile _selectedProfile = AudioNormalizeProfiles.Voice;

    public AudioNormalizePage()
    {
        InitializeComponent();
        BuildProfilePanel();
        BuildToolList();
    }

    /// <summary>
    /// 左栏工具清单。现在只有一个工具，但结构先摆好（参考隔壁工具箱的「工具集」）——
    /// 以后加工具只往这里加一项、在 <see cref="ToolList_SelectionChanged"/> 里切换面板。
    /// </summary>
    private void BuildToolList()
    {
        // \uE8D6：Segoe MDL2 的音频/音乐图标。
        ToolList.ItemsSource = new List<ToolListItem>
        {
            new()
            {
                Glyph = "\uE8D6",
                Title = "音频规整",
                Summary = "按项目规范测量并规整任意音频"
            }
        };
        ToolList.SelectedIndex = 0;
    }

    private void ToolList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 单工具：选中项存在就显示右侧内容。加第二个工具时在这里按选中项切换。
        ToolContent.Visibility = ToolList.SelectedItem is null
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    /// <summary>宿主窗口（文件选择器要用它的 HWND）。</summary>
    public Window? HostWindow { get; set; }

    /// <summary>解析 ffmpeg 路径；宿主负责"找不到就弹设置提示"的流程，这里只在返回 null 时停手。</summary>
    public Func<Task<string?>>? ResolveFfmpegPathAsync { get; set; }

    /// <summary>当前项目里带「文件锁」的音频：任何规整 / 统一格式动作都跳过它们。null = 不检查。</summary>
    public Func<string, bool>? IsFileLocked { get; set; }

    public Action<string, string>? ShowProgress { get; set; }

    public Action<string, double, string?>? UpdateProgress { get; set; }

    public Action<string, string>? CompleteProgress { get; set; }

    public Func<Task>? HideProgressAsync { get; set; }

    public Func<CancellationToken>? ProgressToken { get; set; }

    public Action<InfoBarSeverity, string, string>? ShowTip { get; set; }

    // LogKind 是 internal 枚举；属性跟着收回 internal，否则公开属性会暴露
    // 可访问性更低的类型（CS0053）。XAML 模板不用这个属性，收回不影响绑定。
    internal Action<LogKind, string, Exception?>? Log { get; set; }

    // ------------------------------------------------------------------
    // 口径
    // ------------------------------------------------------------------

    private void BuildProfilePanel()
    {
        ProfileColumnLeft.Children.Clear();
        ProfileColumnRight.Children.Clear();

        // 两列排（3 + 3）：六个单选竖排要吃掉小半屏，结果表就没地方站了
        //（用户 2026-12-12：结果只能在底下一点点滚动着看）。
        var profiles = AudioNormalizeProfiles.All;
        for (var index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            var radio = new RadioButton
            {
                Content = $"{profile.Name} · {profile.Summary}",
                Tag = profile,
                GroupName = "AudioNormalizeProfile"
            };
            radio.Checked += ProfileRadio_Checked;
            (index < 3 ? ProfileColumnLeft : ProfileColumnRight).Children.Add(radio);
        }

        _customRadio = new RadioButton
        {
            Content = "自定义…",
            GroupName = "AudioNormalizeProfile"
        };
        _customRadio.Checked += ProfileRadio_Checked;
        ProfileColumnRight.Children.Add(_customRadio);

        if (ProfileColumnLeft.Children[0] is RadioButton first)
        {
            first.IsChecked = true;
        }
    }

    private void ProfileRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton radio)
        {
            return;
        }

        CustomPanel.Visibility = ReferenceEquals(radio, _customRadio)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (radio.Tag is AudioNormalizeProfile profile)
        {
            _selectedProfile = profile;
        }
    }

    private AudioNormalizeProfile GetSelectedProfile()
    {
        if (_customRadio?.IsChecked == true)
        {
            var lufs = double.IsNaN(CustomLufsBox.Value) ? -18d : CustomLufsBox.Value;
            var tolerance = double.IsNaN(CustomToleranceBox.Value) ? 2d : CustomToleranceBox.Value;
            var peak = double.IsNaN(CustomPeakBox.Value) ? -1d : CustomPeakBox.Value;
            return AudioNormalizeProfiles.Custom(lufs, tolerance, peak);
        }

        return _selectedProfile;
    }

    // ------------------------------------------------------------------
    // 来源
    // ------------------------------------------------------------------

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "添加到音频规整";
            e.DragUIOverride.IsCaptionVisible = true;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.None;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) =>
        DropZone.Opacity = 1d;

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone.Opacity = 1d;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items
            .Select(item => item.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToList();
        AddPaths(paths);
    }

    private async void PickFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.MusicLibrary
        };
        foreach (var extension in AudioExtensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        InitializePicker(picker);
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
        {
            AddPaths(files.Select(file => file.Path));
        }
    }

    private async void PickFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            AddPaths([folder.Path]);
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        _lastItems = [];
        ResultList.ItemsSource = null;
        UpdateSourceSummary();
    }

    private void InitializePicker(object picker)
    {
        if (HostWindow is null)
        {
            return;
        }

        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    foreach (var file in EnumerateAudioFiles(path))
                    {
                        if (AddFile(file))
                        {
                            added++;
                        }
                    }
                }
                else if (File.Exists(path) && AddFile(path))
                {
                    added++;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke(LogKind.Warning, $"收集音频失败：{path}", error);
            }
        }

        UpdateSourceSummary();
        if (added > 0)
        {
            ShowTip?.Invoke(
                InfoBarSeverity.Informational,
                "已加入",
                $"新增 {added} 个文件，共 {_files.Count} 个。");
        }
    }

    private bool AddFile(string path)
    {
        if (!AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_files.Any(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _files.Add(path);
        return true;
    }

    private static IEnumerable<string> EnumerateAudioFiles(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Windows.Storage 里也有一个 FileAttributes，这里显式点名 System.IO 的那个。
            AttributesToSkip = System.IO.FileAttributes.System
        };

        return Directory
            .EnumerateFiles(root, "*", options)
            .Where(path => AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            // 备份目录不参与（否则第二次进来会把自己的备份也当成素材）。
            .Where(path => !path.Contains("_AudioNormalizeBackups", StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateSourceSummary()
    {
        DropTitleText.Text = _files.Count == 0
            ? "把音频文件或文件夹拖到这里"
            : $"已加入 {_files.Count} 个文件";
        SourceSummaryText.Text = _files.Count == 0
            ? "支持 wav / mp3 / flac / ogg / opus / m4a / aac / wma / aiff；文件夹会递归收集。"
            : $"共 {_files.Count} 个待处理文件；文件夹会递归收集，重复路径自动去重。";
    }

    // ------------------------------------------------------------------
    // 检查 / 规整
    // ------------------------------------------------------------------

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_files.Count == 0)
        {
            ShowTip?.Invoke(InfoBarSeverity.Warning, "还没有文件", "先拖入音频文件或文件夹。");
            return;
        }

        var ffmpegPath = ResolveFfmpegPathAsync is null ? null : await ResolveFfmpegPathAsync();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return;
        }

        var profile = GetSelectedProfile();
        var files = _files.ToList();
        var token = ProgressToken?.Invoke() ?? CancellationToken.None;
        ShowProgress?.Invoke("音频规整", $"正在测量 {files.Count} 条…");

        try
        {
            if (UnifyFormatsCheckBox.IsChecked == true)
            {
                var lockedFiles = files.Where(path => IsFileLocked?.Invoke(path) == true).ToList();
                var unlockedFiles = files.Where(path => !lockedFiles.Contains(path)).ToList();
                if (lockedFiles.Count > 0)
                {
                    Log?.Invoke(
                        LogKind.Info,
                        $"文件锁跳过统一格式 {lockedFiles.Count} 条。",
                        null);
                }

                if (unlockedFiles.Count > 0)
                {
                    var prepared = await _service.PrepareInputsAsync(ffmpegPath, unlockedFiles, token);
                    if (prepared.Converted > 0 || prepared.Failed > 0)
                    {
                        Log?.Invoke(
                            LogKind.Info,
                            $"音频规整：统一格式 {prepared.Converted} 条，失败 {prepared.Failed} 条。",
                            null);
                    }

                    files = prepared.Files.Concat(lockedFiles).ToList();
                }

                _files.Clear();
                _files.AddRange(files);
                UpdateSourceSummary();
            }

            var progress = new Progress<VoiceBatchProgress>(item => UpdateProgress?.Invoke(
                $"测量 {item.CompletedCount} / {item.TotalCount}",
                item.OverallFraction * 100d,
                item.FileName));

            var items = await _service.MeasureAsync(ffmpegPath, files, profile, progress, token);
            RenderResults(items, profile);

            var summary = Summarize(items, profile);
            CompleteProgress?.Invoke("检查完成", summary);
            ShowTip?.Invoke(
                items.Any(item => item.NeedsFix) ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "检查完成",
                summary);
        }
        catch (OperationCanceledException)
        {
            CompleteProgress?.Invoke("已取消", "音频规整检查已停止。");
        }
        catch (Exception error)
        {
            CompleteProgress?.Invoke("检查失败", error.Message);
            Log?.Invoke(LogKind.Error, "音频规整检查失败。", error);
            ShowTip?.Invoke(InfoBarSeverity.Error, "检查失败", error.Message);
        }
        finally
        {
            if (HideProgressAsync is { } hide)
            {
                await hide();
            }
        }
    }

    private async void NormalizeButton_Click(object sender, RoutedEventArgs e) =>
        await RunNormalizeAsync(forceAll: false);

    private async void ForceNormalizeButton_Click(object sender, RoutedEventArgs e) =>
        await RunNormalizeAsync(forceAll: true);

    private async Task RunNormalizeAsync(bool forceAll)
    {
        if (_files.Count == 0)
        {
            ShowTip?.Invoke(InfoBarSeverity.Warning, "还没有文件", "先拖入音频文件或文件夹。");
            return;
        }

        if (_lastItems.Count == 0)
        {
            ShowTip?.Invoke(InfoBarSeverity.Warning, "先检查一遍", "规整前要先测量，否则不知道哪些超差。");
            return;
        }

        var targets = forceAll || OnlyNeedsFixCheckBox.IsChecked != true
            ? _lastItems.Where(item => item.Measurement is not null).ToList()
            : _lastItems.Where(item => item.NeedsFix).ToList();
        var lockedSkipped = targets.Count(item => IsFileLocked?.Invoke(item.Path) == true);
        if (lockedSkipped > 0)
        {
            targets = targets.Where(item => IsFileLocked?.Invoke(item.Path) != true).ToList();
        }
        if (targets.Count == 0)
        {
            ShowTip?.Invoke(
                lockedSkipped > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "没有要规整的条目",
                lockedSkipped > 0
                    ? $"{lockedSkipped} 条已锁定；先解锁再规整。"
                    : "当前口径下都达标（或测不出）。");
            return;
        }

        var ffmpegPath = ResolveFfmpegPathAsync is null ? null : await ResolveFfmpegPathAsync();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return;
        }

        var profile = GetSelectedProfile();
        var files = targets.Select(item => item.Path).ToList();
        var token = ProgressToken?.Invoke() ?? CancellationToken.None;
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        // 备份放到规整之前：没有回退点就不动手（和语音那条纪律一致）。
        if (BackupCheckBox.IsChecked == true)
        {
            var backups = AudioNormalizeService.BackupFiles(files, timestamp);
            if (backups.Count > 0)
            {
                Log?.Invoke(LogKind.Info, $"音频规整：已备份 {backups.Count} 个文件（{timestamp}）。", null);
            }
        }

        ShowProgress?.Invoke("音频规整", $"正在规整 {files.Count} 条…");
        try
        {
            var progress = new Progress<VoiceBatchProgress>(item => UpdateProgress?.Invoke(
                $"规整 {item.CompletedCount} / {item.TotalCount}",
                item.OverallFraction * 100d,
                item.FileName));

            var refreshed = await _service.NormalizeAsync(ffmpegPath, files, profile, progress, token);
            var merged = MergeItems(_lastItems, refreshed);
            RenderResults(merged, profile);

            var failed = refreshed.Count(item => item.FailureReason is not null);
            var summary = $"规整 {refreshed.Count} 条：成功 {refreshed.Count - failed} 条，失败 {failed} 条"
                + (lockedSkipped > 0 ? $"，跳过已锁定 {lockedSkipped} 条" : string.Empty);
            CompleteProgress?.Invoke("规整完成", summary);
            ShowTip?.Invoke(
                failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                failed > 0 ? "规整完成（有失败项）" : "规整完成",
                summary);
        }
        catch (OperationCanceledException)
        {
            CompleteProgress?.Invoke("已取消", "音频规整已停止；已处理完的条目已经写回磁盘。");
        }
        catch (Exception error)
        {
            CompleteProgress?.Invoke("规整失败", error.Message);
            Log?.Invoke(LogKind.Error, "音频规整失败。", error);
            ShowTip?.Invoke(InfoBarSeverity.Error, "规整失败", error.Message);
        }
        finally
        {
            if (HideProgressAsync is { } hide)
            {
                await hide();
            }
        }
    }

    private static List<AudioNormalizeItem> MergeItems(
        IReadOnlyList<AudioNormalizeItem> previous,
        IReadOnlyList<AudioNormalizeItem> refreshed)
    {
        var byPath = refreshed.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        return previous
            .Select(item => byPath.TryGetValue(item.Path, out var updated) ? updated : item)
            .ToList();
    }

    // ------------------------------------------------------------------
    // 结果
    // ------------------------------------------------------------------

    private void RenderResults(IReadOnlyList<AudioNormalizeItem> items, AudioNormalizeProfile profile)
    {
        _lastItems = items.ToList();
        ResultList.ItemsSource = items.Select(item => BuildRow(item, profile)).ToList();
    }

    private static AudioNormalizeRow BuildRow(AudioNormalizeItem item, AudioNormalizeProfile profile)
    {
        var measurement = item.Measurement;
        var compliance = item.Compliance;

        return new AudioNormalizeRow
        {
            FullPath = item.Path,
            FileName = item.FileName,
            DurationText = VoiceLoudnessDisplay.FormatDuration(measurement?.Duration),
            LufsText = measurement is null
                ? "—"
                : measurement.IntegratedLufs.ToString("0.0", CultureInfo.InvariantCulture),
            // 音效口径不看 LUFS，那一格不染色（规范：短音效按峰值）。
            LufsBrush = measurement is null || profile.PeakOnly
                ? null
                : VoiceLoudnessDisplay.LoudnessBrush(compliance, profile.Preset),
            PeakText = measurement is null
                ? "—"
                : measurement.TruePeakDb.ToString("0.0", CultureInfo.InvariantCulture),
            PeakBrush = measurement is null ? null : VoiceLoudnessDisplay.PeakBrush(compliance),
            LraText = measurement?.Duration is null
                ? "—"
                : measurement.LoudnessRangeLu.ToString("0.0", CultureInfo.InvariantCulture),
            LraBrush = measurement is null ? null : VoiceLoudnessDisplay.RangeBrush(compliance)
        };
    }

    private static string Summarize(IReadOnlyList<AudioNormalizeItem> items, AudioNormalizeProfile profile)
    {
        var pass = items.Count(item => item.Verdict == AudioNormalizeVerdict.Pass);
        var near = items.Count(item => item.Verdict == AudioNormalizeVerdict.Near);
        var off = items.Count(item => item.Verdict == AudioNormalizeVerdict.Off);
        var peak = items.Count(item => item.Verdict == AudioNormalizeVerdict.PeakOver);
        var unmeasurable = items.Count(item => item.Verdict == AudioNormalizeVerdict.Unmeasurable);

        return $"「{profile.Name}」共 {items.Count} 条：达标 {pass} · 贴边 {near} · 超差 {off} · 峰值超 {peak}"
            + (unmeasurable > 0 ? $" · 测不出 {unmeasurable}" : string.Empty);
    }
}
