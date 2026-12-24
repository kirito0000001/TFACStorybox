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
    /// <summary>文本语音页的共享状态与基础操作；页面、行视觉、响度、规整、批处理和文件操作分在相邻 partial 中。</summary>
    public sealed partial class MainWindow
    {
        private readonly VoiceBatchProcessor _voiceBatchProcessor = new();
        private readonly VoiceLoudnessCacheService _voiceLoudnessCacheService = new();
        private readonly VoiceOriginalArchiveService _voiceOriginalArchive = new();
        private readonly VoiceFileLockStore _voiceFileLockStore = new();
        private readonly VoiceDenoiseCacheService _voiceDenoiseCacheService = new();

        /// <summary>
        /// 当前项目的语音文件锁集合（规范化绝对路径、不区分大小写）。
        /// 每次读项目语音映射时一并重读；锁操作走 <see cref="SetProjectVoiceFileLocked"/> 同步落盘。
        /// </summary>
        private readonly HashSet<string> _lockedVoiceFiles = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前语音页正在编辑的语种（来自 <c>Tools/voice.settings.json</c>）。</summary>
        private string VoiceLanguage => _voiceTrackSettings.GetActiveLanguage();

        /// <summary>剧情编辑器播放用的语种，与语音页正在编辑的语种分开。</summary>
        private string StoryVoiceLanguage => _voiceTrackSettings.GetStoryPlaybackLanguage();

        /// <summary>当前章节每条语音的判定结果，key = 文件名；同一文件被多行引用时只测量一次。</summary>
        private readonly Dictionary<string, VoiceComplianceItem> _chapterVoiceLoudness =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前页面已登记的 DB 单元格，key = 行 Id。</summary>
        private readonly Dictionary<string, VoiceDbCell> _voiceDbCells =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前已实例化的语音行视觉，key = 行 Id；回收时移除。</summary>
        private readonly Dictionary<string, VoiceRowVisual> _voiceRowVisuals =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>按根元素索引已创建的视觉，用于视口回收时仍能找回被新一版表格顶替的旧视觉。</summary>
        private readonly Dictionary<FrameworkElement, VoiceRowVisual> _voiceRowVisualsByElement =
            new(ReferenceEqualityComparer.Instance);

        /// <summary>当前页面上的语音按钮，key = 行 Id；改名、换文件与锁定时就地刷新。</summary>
        private readonly Dictionary<string, Button> _voiceButtons =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>一条进度条的两层：白色轨道 + 绿色填充。</summary>
        private sealed record VoiceProgressBar(Border Track, Border Fill);

        /// <summary>每行的播放进度条，key = 行 Id；默认隐藏，播放或标记完成时才显示。</summary>
        private readonly Dictionary<string, VoiceProgressBar> _voiceProgressBars =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>每行的试听按钮，key = 行 Id。播放/暂停要换图标，得留个引用。</summary>
        private readonly Dictionary<string, Button> _voicePreviewButtons =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前正在/刚暂停的行 Id。</summary>
        private string? _voicePlayingRowId;

        /// <summary>拖动时鼠标当前悬停在哪一行 —— 用来收掉上一条"悬停白条"。</summary>
        private string? _voiceDropHoverRowId;

        /// <summary>上一条播完或已设置语音行的 Id，用于保留满格进度线。</summary>
        private string? _voiceCompletedRowId;

        /// <summary>当前是否处于"暂停但可继续"的状态（区别于换了一条重播）。</summary>
        private bool _voicePreviewPaused;

        /// <summary>播放进度刷新定时器，约 16ms 一次；只在播放期间运行。</summary>
        private DispatcherQueueTimer? _voiceProgressTimer;

        /// <summary>已请求播放但尚未进入 Playing，进度条暂不推进。</summary>
        private bool _voiceAwaitingPlayback;

        /// <summary>等待起播的兜底：万一状态回调没来，最多等这么久也开始推进。</summary>
        private DispatcherQueueTimer? _voiceStartWatchdog;

        /// <summary>响度检查 / 规整的互斥标记，防止同一批文件被并发写两遍。</summary>
        private bool _isVoiceLoudnessBusy;

        /// <summary>本次运行中已规整一轮仍未达标的文件全路径；规整按钮与目标筛选跳过它们。</summary>
        private readonly HashSet<string> _voiceNormalizeBlocked =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前语种目录是否存在非统一规格音频的扫描缓存，key 含目录、写入时间与扫描纪元。</summary>
        private readonly Dictionary<string, bool> _voiceFormatScanCache =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _voiceFormatScanInFlight =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>文件写操作后递增：旧的后台扫描即使晚回来，键也对不上当前目录状态。</summary>
        private int _voiceFormatScanEpoch;

        /// <summary>响度缓存预填结果的会话内缓存，key = 项目 / 章节 / 语种 / 缓存文件与语音目录时间戳。</summary>
        private readonly Dictionary<string, List<(string Name, VoiceComplianceItem Item)>> _voiceLoudnessPrefillCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>滚出视口的语音行视觉回收池；上限按当前章文本行数取 10%，限制在 32~160。</summary>
        private const double VoiceRowPoolRowRatio = 0.1d;
        private const int VoiceRowPoolMinCapacity = 32;
        private const int VoiceRowPoolMaxCapacity = 160;
        private int _voiceRowPoolCapacity = VoiceRowPoolMinCapacity;

        private readonly Stack<VoiceRowVisual> _voiceRowVisualPool = new();

        /// <summary>一行语音的时长与 DB 数值控件，保存 TextBlock 引用以便就地回填。</summary>
        private sealed record VoiceDbCell(
            string FileName,
            TextBlock DurationText,
            TextBlock LoudnessText,
            TextBlock PeakText,
            TextBlock RangeText);

        /// <summary>一条语音行的可复用视觉；控件事件按 Tag 中的行 Id 查找当前行。</summary>
        private sealed class VoiceRowVisual
        {
            public VoiceRowVisual(
                Grid root,
                TextBlock sourceText,
                TextBlock sourceLocation,
                Border speakerLine,
                Button voiceButton,
                Button previewButton,
                SymbolIcon previewGlyph,
                Border selectOverlay,
                Border progressTrack,
                Border progressFill,
                VoiceProgressBar progressBar,
                VoiceDbCell dbCell)
            {
                Root = root;
                SourceText = sourceText;
                SourceLocation = sourceLocation;
                SpeakerLine = speakerLine;
                VoiceButton = voiceButton;
                PreviewButton = previewButton;
                PreviewGlyph = previewGlyph;
                SelectOverlay = selectOverlay;
                ProgressTrack = progressTrack;
                ProgressFill = progressFill;
                ProgressBar = progressBar;
                DbCell = dbCell;
            }

            public ProjectTextRow Row { get; set; } = null!;

            public Grid Root { get; }

            public TextBlock SourceText { get; }

            public TextBlock SourceLocation { get; }

            public Border SpeakerLine { get; }

            public Button VoiceButton { get; }

            public Button PreviewButton { get; }

            public SymbolIcon PreviewGlyph { get; }

            public Border SelectOverlay { get; }

            public Border ProgressTrack { get; }

            public Border ProgressFill { get; }

            public VoiceProgressBar ProgressBar { get; }

            public VoiceDbCell DbCell { get; set; }

            public bool IsPooled { get; set; }
        }

        /// <summary>当前章节**当前语种**的语音文件夹（<c>{项目}/Voice/{章}/{语种}</c>）里的全部 wav。</summary>
        private IReadOnlyList<string> GetCurrentChapterVoiceFiles()
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return [];
            }

            var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                _currentProject,
                _selectedTextToolChapter.Code,
                VoiceLanguage);
            return GetVoiceFilesInFolder(folderPath);
        }

        /// <summary>
        /// 自己的写文件 / 改名 / 还原操作之后，目录时间戳不一定变（原地覆盖），显式清缓存：
        /// 格式扫描结果与响度预填结果都会重新算。
        /// </summary>
        private void InvalidateVoiceFormatScanCache()
        {
            _voiceFormatScanEpoch++;
            _voiceFormatScanCache.Clear();
            _voiceLoudnessPrefillCache.Clear();
        }

        /// <summary>只失效格式扫描（锁状态变化会改变"哪些文件算需要规整"），不动响度预填缓存。</summary>
        private void InvalidateVoiceFormatScanOnly()
        {
            _voiceFormatScanEpoch++;
            _voiceFormatScanCache.Clear();
        }

        private void LoadVoiceFileLocks(ProjectInfo project)
        {
            _lockedVoiceFiles.Clear();
            foreach (var path in _voiceFileLockStore.Read(project))
            {
                _lockedVoiceFiles.Add(path);
            }
        }

        private bool IsVoiceFileLocked(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return _lockedVoiceFiles.Contains(Path.GetFullPath(path));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        private bool IsVoiceRowLocked(ProjectTextRow row, string? language = null) =>
            IsVoiceFileLocked(_projectVoiceMapState.GetPath(row.Id, language ?? VoiceLanguage));

        private static bool IsLockedPath(HashSet<string> lockedPaths, string path)
        {
            if (lockedPaths.Count == 0)
            {
                return false;
            }

            try
            {
                return lockedPaths.Contains(Path.GetFullPath(path));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        private bool IsVoiceNormalizeBlocked(string filePath) =>
            _voiceNormalizeBlocked.Contains(Path.GetFullPath(filePath));

        private void SetVoiceNormalizeBlocked(string filePath, bool blocked)
        {
            var fullPath = Path.GetFullPath(filePath);
            if (blocked)
            {
                _voiceNormalizeBlocked.Add(fullPath);
            }
            else
            {
                _voiceNormalizeBlocked.Remove(fullPath);
            }
        }

        // ---------------------------------------------------------------------
        // DB 列
        // ---------------------------------------------------------------------

        private static TextBlock CreateVoiceDbValueText(double fontSize, TextAlignment alignment) => new()
        {
            FontSize = fontSize,
            TextAlignment = alignment,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Text = string.Empty
        };

        /// <summary>
        /// 时长的显示口径：60 秒以内报「3.2s」（语音几乎都在这一档），更长的退回「1:23」。
        /// 没读到就一条横线，不拿 0 秒冒充。
        /// </summary>
        private static string FormatVoiceDuration(TimeSpan? duration) =>
            // 显示口径与工具箱音频规整共用一份（见 VoiceLoudnessDisplay），别两边各写一套。
            VoiceLoudnessDisplay.FormatDuration(duration);

        private static Brush? BrushForDbLoudness(VoiceComplianceItem item) =>
            // 染色规则与工具箱音频规整共用（见 VoiceLoudnessDisplay）。
            VoiceLoudnessDisplay.LoudnessBrush(item, VoiceLoudnessPreset.GameDialogue);

        /// <summary>
        /// 真峰值：超标=红；贴着上限（还在容差带里）＝黄；其余不染色。
        /// 峰值最容易在混音里削波，所以超标用红不用黄。
        /// </summary>
        private static Brush? BrushForDbPeak(VoiceComplianceItem item) =>
            VoiceLoudnessDisplay.PeakBrush(item);

        private static Brush? BrushForDbRange(VoiceComplianceItem item) =>
            VoiceLoudnessDisplay.RangeBrush(item);

        private sealed record VoiceLoudnessPrefillResult(
            string Key,
            List<(string Name, VoiceComplianceItem Item)> Items);

        private static List<string> GetVoiceFilesInFolder(string folderPath)
        {
            if (!Directory.Exists(folderPath))
            {
                return [];
            }

            return Directory
                .EnumerateFiles(folderPath, "*.wav", SearchOption.AllDirectories)
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }


        /// <summary>规整总计时器，用于进度副标题显示已用与预计剩余时间。</summary>
        private readonly System.Diagnostics.Stopwatch _voiceProgressWatch = new();

        private double _voiceStepBasePercent;

        private double _voiceStepSpanPercent = 100;

        /// <summary>影视化（轻度）滤镜：高通、EQ、去齿音、压缩后限制到 -12 LUFS / -3 dBTP。</summary>
        private const string CinematicLightFilter =
            "highpass=f=90,"
            + "equalizer=f=250:width_type=q:w=1.2:g=-2.5,"
            + "equalizer=f=3000:width_type=q:w=1.2:g=2,"
            + "deesser=i=0.3,"
            + "acompressor=threshold=0.1:ratio=3:attack=10:release=150,"
            + "loudnorm=I=-12:TP=-3,"
            + "alimiter=limit=0.695:level=false";


        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"删除文件失败：{path}", error);
            }
        }

        /// <summary>把用户数据文件移入回收站；不用于临时文件或缓存。</summary>
        private static void TryDeleteFileToRecycleBin(string path)
        {
            try
            {
                RecycleBinUtility.DeleteFile(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"删除文件到回收站失败：{path}", error);
            }
        }

        private void ReportVoiceStep(string message, double localFraction, string? detail = null)
        {
            var percent = Math.Clamp(
                _voiceStepBasePercent + Math.Clamp(localFraction, 0d, 1d) * _voiceStepSpanPercent,
                0d,
                100d);

            // 进度回调可能来自线程池，更新界面必须切回 UI 线程。
            var text = WithTiming(percent / 100d, detail);
            if (DispatcherQueue.HasThreadAccess)
            {
                UpdateGlobalProgress(message, percent, text);
                return;
            }

            DispatcherQueue.TryEnqueue(() => UpdateGlobalProgress(message, percent, text));
        }

        /// <summary>在副标题后追加已用时间与按 elapsed×(1-f)/f 估算的剩余时间；进度不足 3% 不估算剩余。</summary>
        private string WithTiming(double fraction, string? detail)
        {
            var text = detail ?? string.Empty;
            if (!_voiceProgressWatch.IsRunning)
            {
                return text;
            }

            var elapsed = _voiceProgressWatch.Elapsed;
            var parts = new List<string>(2);
            if (text.Length > 0)
            {
                parts.Add(text);
            }

            parts.Add("已用 " + elapsed.ToString(@"mm\:ss"));

            if (fraction > 0.03 && fraction < 1)
            {
                var remaining = TimeSpan.FromTicks((long)(elapsed.Ticks * (1 - fraction) / fraction));
                parts.Add("剩余约 " + remaining.ToString(@"mm\:ss"));
            }

            return string.Join(" · ", parts);
        }

        /// <summary>定位 ffmpeg；找不到时提示随包目录与设置入口，并可在用户确认后打开设置页。</summary>
        private async Task<string?> ResolveFfmpegPathAsync()
        {
            var locator = new FfmpegLocator(() => _appSettings.FFmpegPath);
            var resolution = locator.Resolve();
            if (resolution.IsFound)
            {
                return resolution.ExecutablePath;
            }

            var result = await _dialogService.ShowAsync(new DialogRequest(
                "没有找到 ffmpeg",
                $"{resolution.Detail}\n\n"
                + "两条出路：\n"
                + $"· 把 ffmpeg 放到随包目录：{locator.BundledExecutablePath}\n"
                + "· 或者在「整体设置 → 音频工具（ffmpeg）」里指定 ffmpeg.exe 的位置。",
                "去设置",
                "关闭",
                PrimarySound: DialogSoundIntent.None,
                CloseSound: DialogSoundIntent.None));

            if (result == DialogResultKind.Primary)
            {
                ShowSettingsPage();
            }

            return null;
        }

        // ---------------------------------------------------------------------
        // 检查DB规范
        // ---------------------------------------------------------------------



        // ---------------------------------------------------------------------
        // 设置页：ffmpeg 路径
        // ---------------------------------------------------------------------

        private void UpdateFFmpegStatusText()
        {
            if (FFmpegStatusText is null)
            {
                return;
            }

            var locator = new FfmpegLocator(() => _appSettings.FFmpegPath);
            var resolution = locator.Resolve();
            FFmpegStatusText.Text = resolution.IsFound
                ? $"当前使用：{resolution.ExecutablePath}"
                : resolution.Detail;
            FFmpegStatusText.Foreground = Application.Current.Resources[
                resolution.IsFound ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush"] as Brush;
        }

        private async void ChooseFFmpegPathButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedPath = await PickReplacementFileAsync([".exe"], PickerLocationId.ComputerFolder);
            if (string.IsNullOrWhiteSpace(selectedPath))
            {
                return;
            }

            // 存之前验一次：一个改了名的假 exe 现在挡下来，比批量跑到一半炸便宜得多。
            var locator = new FfmpegLocator(() => null);
            var probe = await locator.ProbeAsync(selectedPath, default);
            if (!probe.IsUsable)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "这个文件不是可用的 ffmpeg",
                    probe.FailureReason ?? "探测失败。");
                return;
            }

            Settings.FFmpegPath = selectedPath;
            PlaySelectionSound();
            UpdateFFmpegStatusText();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已指定 ffmpeg",
                probe.VersionText,
                logMessage: $"ffmpeg 路径已更新：{selectedPath}");
        }

        private void ClearFFmpegPathButton_Click(object sender, RoutedEventArgs e)
        {
            Settings.FFmpegPath = string.Empty;
            PlaySelectionSound();
            UpdateFFmpegStatusText();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已改回随包 ffmpeg",
                "设置里的路径已清空，之后按 Tools\\Audio\\ffmpeg 里的副本查找。");
        }
    }
}
