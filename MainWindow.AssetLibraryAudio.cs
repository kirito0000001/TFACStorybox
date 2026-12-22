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

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>最近一次打开 BGM 详情的请求号；连续上一首/下一首时旧请求要作废。</summary>
        private int _bgmDetailRequest;

        // GetAudioGridView 已删：它返回的是 XAML 里那三张旧音频网格（已随整段 Expander 删除），
        // 留着会直接编译失败。新骨架的音频卡片在 AssetBrowser 的网格里，不需要这个查找。

        // IsAudioExpanderExpanded 已删：它读的是已删除的三个音频 Expander（旧网格的折叠状态），
        // 留着会编译失败。新骨架按分类卡分发，不需要判断旧 Expander 是否展开。

        /// <summary>
        /// 给"补充说明"类文本赋值：**空串就收起**，否则会留一行空白 ——
        /// 响度卡底部那块莫名的空隙就是这么来的（2026-11-09 用户截图）。
        /// </summary>
        private static void SetBgmText(TextBlock target, string? text)
        {
            target.Text = text ?? string.Empty;
            target.Visibility = string.IsNullOrWhiteSpace(text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        /// <summary>
        /// 进入剧情编辑器前，先把素材库这边的 BGM 停掉。
        ///
        /// 两套播放器互不知情：素材库详情页的 BgmPlayerElement 和编辑器里的 _storyBgmPlayback
        /// 各播各的，进编辑器就会听到双份 BGM（2026-11-09 用户报的）。
        /// 只在"进入编辑器"这一处收，不要在分区切换里收 —— 那样没法在编辑器里试音量。
        /// </summary>
        private void StopAssetLibraryBgmBeforeStoryEditor()
        {
            try
            {
                ReleaseBgmPlayerSource();
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("进入剧情编辑器前停素材库 BGM 失败", error);
            }
        }

        /// <summary>
        /// 打开 BGM 详情层：盖在卡片区上，和角色详情一样共用顶部路径栏、走层级栈回退。
        /// 不再有独立整页播放器（用户 2026-11-09：旧页面删掉，统一按立绘那套布局）。
        /// </summary>
        private async Task ShowBgmDetailPageAsync(string path, AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null || !File.Exists(path))
            {
                return;
            }

            var openWatch = Stopwatch.StartNew();
            var navigationVersion = _assetLibraryNavigationVersion;
            var detailRequest = ++_bgmDetailRequest;
            _playingMusicPath = path;
            _playingAudioKind = kind;

            // 打开详情期间可能又点了别的音频或切走页面：每个 await 回来都确认这次请求还新鲜。
            bool IsCurrentRequest() =>
                navigationVersion == _assetLibraryNavigationVersion &&
                detailRequest == _bgmDetailRequest &&
                AssetLibraryDetailPage.Visibility == Visibility.Visible;

            var prepareWatch = Stopwatch.StartNew();
            BgmDetailTitleText.Text = Path.GetFileNameWithoutExtension(path);
            BgmDetailPathText.Text = path;
            ResetBgmReferencesUi();
            RefreshAssetTagStrip(BgmTagStrip, path);
            var prepareMilliseconds = prepareWatch.ElapsedMilliseconds;

            var sourceWatch = Stopwatch.StartNew();
            bool sourceLoaded;
            try
            {
                sourceLoaded = await ReloadBgmPlayerSourceAsync(path, IsCurrentRequest);
            }
            catch (Exception error)
            {
                if (IsCurrentRequest())
                {
                    if (BgmDetailPage.Visibility != Visibility.Visible)
                    {
                        _playingMusicPath = null;
                    }

                    var displayName = AudioAssetService.GetDisplayName(kind);
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"无法打开{displayName}详情",
                        "播放器读取这个文件失败，详情页没有打开。",
                        error,
                        $"打开{displayName}详情失败：{Path.GetFileName(path)}");
                }

                return;
            }

            if (!IsCurrentRequest())
            {
                // 切走/切到别的曲目后才慢吞吞回来的旧请求：不要关卡片区、不要盖详情。
                return;
            }

            var sourceMilliseconds = sourceWatch.ElapsedMilliseconds;
            if (!sourceLoaded)
            {
                if (BgmDetailPage.Visibility != Visibility.Visible)
                {
                    _playingMusicPath = null;
                }

                ShowFloatingTip(InfoBarSeverity.Warning, "找不到音频文件", Path.GetFileName(path));
                return;
            }

            AttachBgmMediaHandlers();

            AssetBrowserHost?.SetCardsVisible(false);
            // 路径栏定位到文件；「在资源管理器打开」会在父目录里选中这一条。
            SetAssetLibraryPath(path);
            // 上一曲/下一曲只替换栈顶：连点之后「上一层」直接回列表，而不是一首首退。
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.AudioDetail,
                AudioPath: path,
                AudioKind: kind),
                replaceSameKind: true);

            BgmDetailPage.Visibility = Visibility.Visible;
            UpdateAssetLibraryImportAvailability();
            if (!_suppressAssetLayerPush)
            {
                PlayLayerSlide(BgmDetailPage, forward: true);
            }

            var adjacentWatch = Stopwatch.StartNew();
            UpdateBgmAdjacentButtons();
            var adjacentMilliseconds = adjacentWatch.ElapsedMilliseconds;
            UpdateBgmPlaybackUi();
            var loadWatch = Stopwatch.StartNew();
            await LoadBgmDetailAsync(path);
            var loadMilliseconds = loadWatch.ElapsedMilliseconds;
            if (!IsCurrentRequest())
            {
                return;
            }

            var detailDisplayName = AudioAssetService.GetDisplayName(kind);
            AppendLog(LogKind.User, $"打开{detailDisplayName}详情：{Path.GetFileName(path)}");
            AppendLog(
                LogKind.Info,
                $"[性能] 打开{detailDisplayName}详情：{Path.GetFileName(path)} {openWatch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 播放源 {sourceMilliseconds} / 导航 {adjacentMilliseconds} / 信息 {loadMilliseconds}）");
        }

        /// <summary>上一曲/下一曲到边界时置灰（列表里第一条/最后一条）。</summary>
        private void UpdateBgmAdjacentButtons()
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                BgmPreviousButton.IsEnabled = false;
                BgmNextButton.IsEnabled = false;
                return;
            }

            var paths = GetAudioNavigationPaths(_playingAudioKind);
            var index = FindPathIndex(paths, _playingMusicPath!);
            BgmPreviousButton.IsEnabled = index > 0;
            BgmNextButton.IsEnabled = index >= 0 && index < paths.Count - 1;
        }

        /// <summary>
        /// 音频详情的上一首/下一首范围：折叠时按卡片顺序展开组员（组内连续），
        /// 展开时按整个目录。和背景图查看器同一套语义。
        /// </summary>
        private IReadOnlyList<string> GetAudioNavigationPaths(AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null)
            {
                return [];
            }

            var paths = AudioAssetService.GetFilePaths(GetAudioFolderPath(_currentAssetLibrary, kind));
            var categoryKey = kind switch
            {
                AudioAssetKind.Music => "music",
                AudioAssetKind.Ambient => "ambient",
                _ => "soundeffects"
            };
            if (IsVariantsExpanded(categoryKey))
            {
                return paths;
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                paths,
                path => AudioAssetService.ParseFileName(kind, path).Remark);
            return groups.SelectMany(group => group.Paths).ToList();
        }

        /// <summary>播放状态变了（播放 / 暂停 / 自然结束）就同步按钮文案，不再只靠点击时改。</summary>
        private void AttachBgmMediaHandlers()
        {
            if (_bgmMediaHandlersAttached || BgmPlayerElement.MediaPlayer is not { } player)
            {
                return;
            }

            player.MediaEnded += (_, _) => UpdateBgmPlaybackUi();
            player.PlaybackSession.PlaybackStateChanged += (_, _) => UpdateBgmPlaybackUi();
            _bgmMediaHandlersAttached = true;
        }

        private void UpdateBgmPlaybackUi()
        {
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(UpdateBgmPlaybackUi);
                return;
            }

            var state = BgmPlayerElement.MediaPlayer?.PlaybackSession.PlaybackState;
            BgmPlayPauseButton.Content =
                state == Windows.Media.Playback.MediaPlaybackState.Playing ? "暂停" : "播放";
        }

        /// <summary>
        /// 离开 BGM 详情或整个素材库页时停播。挂 Visibility 回调而不是改每个切页方法 ——
        /// 详情被收起（上一层/回分类）或父页被收起（切到工作台/设置）都会触发。
        /// </summary>
        private void RegisterBgmPlaybackLeaveHandlers()
        {
            BgmDetailPage.RegisterPropertyChangedCallback(
                UIElement.VisibilityProperty,
                (_, _) =>
                {
                    if (BgmDetailPage.Visibility == Visibility.Collapsed)
                    {
                        StopAssetLibraryBgmPlayback();
                    }
                });
            AssetLibraryDetailPage.RegisterPropertyChangedCallback(
                UIElement.VisibilityProperty,
                (_, _) =>
                {
                    if (AssetLibraryDetailPage.Visibility == Visibility.Collapsed)
                    {
                        StopAssetLibraryBgmPlayback();
                    }
                });
        }

        private void StopAssetLibraryBgmPlayback()
        {
            if (_playingMusicPath is null && BgmPlayerElement?.Source is null)
            {
                return;
            }

            ReleaseBgmPlayerSource();
            _playingMusicPath = null;
        }

        private void BgmPlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (BgmPlayerElement.MediaPlayer.PlaybackSession.PlaybackState
                == Windows.Media.Playback.MediaPlaybackState.Playing)
            {
                BgmPlayerElement.MediaPlayer.Pause();
                BgmPlayPauseButton.Content = "播放";
            }
            else
            {
                BgmPlayerElement.MediaPlayer.Play();
                BgmPlayPauseButton.Content = "暂停";
            }

            PlaySelectionSound();
        }

        private void BgmPreviousButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentMusic(-1);

        private void BgmNextButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentMusic(1);

                private async void BgmDetailReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null)
            {
                return;
            }

            var path = _playingMusicPath;
            var kind = _playingAudioKind;
            if (!await ReplaceAudioAsync(kind, path) || !File.Exists(path))
            {
                return;
            }

            await ShowBgmDetailPageAsync(path, kind);
        }

        /// <summary>
        /// 重命名：走和特殊音效同一套「英文 / 中文」双字段弹窗，
        /// 改完会重命名文件 —— 所以和语音那边一样，重开一次详情但不再压栈。
        /// </summary>
        private async void BgmDetailRemarkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null)
            {
                return;
            }

            var kind = _playingAudioKind;
            ReleaseBgmPlayerSource();
            var updatedPath = await RenameAudioAsync(kind, _playingMusicPath);
            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                // 取消或没改名：把播放器还回去，页面保持原样。
                await ReloadBgmPlayerSourceAsync(_playingMusicPath);
                return;
            }

            _suppressAssetLayerPush = true;
            try
            {
                await ShowBgmDetailPageAsync(updatedPath, kind);
            }
            finally
            {
                _suppressAssetLayerPush = false;
            }
        }

        private async void BgmDetailDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null)
            {
                return;
            }

            var path = _playingMusicPath;
            var kind = _playingAudioKind;
            // 先不释放播放器：用户在确认框点取消时，音乐不该被打断。
            // DeleteAudioAsync 在真正删除前会自己释放。
            var deleted = await DeleteAudioAsync(kind, path);
            if (!deleted)
            {
                // 取消确认或删除失败：留在详情页，不要把用户退出去。
                return;
            }

            _playingMusicPath = null;
            // 删完回到上一层（卡片列表由回放那一步重铺）。
            await GoBackOneAssetLayerAsync();
        }

        /// <summary>松开详情页播放器对文件的占用（规整写回前必须做）。</summary>
        private void ReleaseBgmPlayerSource()
        {
            try
            {
                BgmPlayerElement.MediaPlayer.Pause();
                BgmPlayerElement.Source = null;
                BgmPlayPauseButton.Content = "播放";
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("释放 BGM 播放器失败", error);
            }
        }

        // ---------------------------------------------------------------------
        // BGM 详情：格式 / 采样率 / 位深 / 声道 / 时长 / 大小 + 响度三件套
        // 口径对齐解包实测（DoC: Docs/GAL音频规范-素材电平与混音.md）：
        //   BGM 素材 −12 LUFS，真峰 ≤ −1 dBTP；**不改声道数**（用户 2026-11-09 定）。
        // ---------------------------------------------------------------------

        /// <summary>
        /// 一条音频的判定口径。**BGM 按响度、音效/环境音按峰值** ——
        /// 短音效的 LUFS 会被门控吃掉（0.3 秒的钥匙声量出来 −30，听起来并不轻），
        /// 所以音效与长环境音统一用真峰值定标。
        ///
        /// 数值全部来自参考作品实测（见 Docs/GAL音频规范-素材电平与混音.md）：
        ///   BGM    综合响度中位 −12.00 LUFS｜LRA P75 7.4 / P95 14.0
        ///   音效   峰值中位 −4.5 dBTP（240 条）｜P90 0.0
        ///   环境音 峰值中位 −5.3 dBTP（>3 秒那一档）
        /// </summary>
        private sealed record AudioLevelProfile(
            bool ByLoudness,
            double TargetLufs,
            double LufsTolerance,
            double TargetPeakDbtp,
            double PeakBandDbtp,
            double PeakWarnDbtp,
            double PeakMaxDbtp,
            double LraWarnLu,
            double LraMaxLu,
            double MinimumLufs,
            double NormalizeLufs,
            string TargetText)
        {
            /// <summary>
            /// 缓存的口径签名：目标一变，旧测量整份作废。
            /// 按峰值的类型（音效/环境音）只认"按峰值"这一件事 ——
            /// 换个声音种类不改测量值，不该逼着重测。
            /// </summary>
            public double Signature => ByLoudness ? TargetLufs : 100d;
        }

        private const double SoundEffectAudibilityFloorLufs = -30d;

        /// <summary>
        /// 规整时把"低到听不见"的长音效补到的目标。比告警线再高 2 dB：
        /// 限幅器会吃掉一部分增益，补到 −30 时复测常常还差零点几 dB，仍然亮黄。
        /// 目标取 −28，复测通常能过 −30 的告警线（2026-11-25 缓慢脚步实测：
        /// −36.2 → 增益 +8.2 → −29.1 LUFS，峰值仍守在 −4.8 dBTP）。
        /// </summary>
        private const double SoundEffectNormalizeLufsTarget = -28d;

        /// <summary>
        /// 音效的"可听度底线"按种类区分：峰值目标不同，能接受的 LUFS 也不同。
        /// 这不是把音效统一到同一个响度，只是防止"峰值达标、整体却轻得听不见"。
        /// 返回：告警线、规整补足目标（通常比告警线高 2 dB，给限幅器留损耗）。
        /// </summary>
        private static (double WarnLufs, double NormalizeLufs) SoundEffectLoudnessFloor(
            SoundEffectCategory category) => category switch
        {
            SoundEffectCategory.Impact => (-20d, -18d),
            SoundEffectCategory.Crowd => (-26d, -24d),
            SoundEffectCategory.Movement => (-28d, -26d),
            _ => (-30d, -28d)
        };

        private static AudioLevelProfile ProfileFor(
            AudioAssetKind kind,
            SoundEffectCategory soundCategory = SoundEffectCategory.Normal)
        {
            if (kind == AudioAssetKind.SoundEffect)
            {
                var floors = SoundEffectLoudnessFloor(soundCategory);
                return BuildPeakProfile(
                    SoundEffectCategoryInfo.TargetPeakDbtp(soundCategory),
                    -0.2,
                    floors.WarnLufs,
                    floors.NormalizeLufs);
            }

            if (kind == AudioAssetKind.Ambient)
            {
                return BuildPeakProfile(-5.3, -0.7, SoundEffectAudibilityFloorLufs, SoundEffectNormalizeLufsTarget);
            }

            return new AudioLevelProfile(
                ByLoudness: true, TargetLufs: -12, LufsTolerance: 2,
                TargetPeakDbtp: -1, PeakBandDbtp: 0,
                PeakWarnDbtp: -1.3, PeakMaxDbtp: -0.7,
                LraWarnLu: 7.5, LraMaxLu: 14,
                MinimumLufs: double.NaN,
                NormalizeLufs: double.NaN,
                TargetText: "−12 LUFS");
        }

        /// <summary>
        /// 按峰值定标的口径：目标 ±3 dB 内绿，超过 max 红，其余黄。
        /// 额外带一条"可听度底线"：峰值达标但整体 LUFS 低到听不见时，检查会提示、
        /// 规整会补足到这条线；它不是目标响度，只是防"数字达标、耳朵听不见"。
        /// </summary>
        private static AudioLevelProfile BuildPeakProfile(
            double targetPeakDbtp,
            double maxPeakDbtp,
            double minimumLufs,
            double normalizeLufs) => new(
            ByLoudness: false, TargetLufs: 0, LufsTolerance: 0,
            TargetPeakDbtp: targetPeakDbtp, PeakBandDbtp: 3.0,
            PeakWarnDbtp: targetPeakDbtp + 1.5, PeakMaxDbtp: maxPeakDbtp,
            LraWarnLu: double.NaN, LraMaxLu: double.NaN,
            MinimumLufs: minimumLufs,
            NormalizeLufs: normalizeLufs,
            TargetText: $"峰值 {targetPeakDbtp:0.0} dBTP");

        /// <summary>当前这条音频的口径；换曲目时在 LoadBgmDetailAsync 里跟着 _playingAudioKind 更新。</summary>
        private AudioLevelProfile _audioLevelProfile = ProfileFor(AudioAssetKind.Music);

        /// <summary>当前音效的"声音种类"（BGM/环境音不用）。</summary>
        private SoundEffectCategory _soundEffectCategory = SoundEffectCategory.Normal;

        /// <summary>
        /// 本次会话里手动选过、但缓存里还没有条目的种类（文件还没"检查"过）。
        ///
        /// 缓存写种类需要先有条目，而"先选种类再检查"是正常顺序 ——
        /// 少了这一层，选完刷新一读缓存又变回普通（2026-11-09 用户报的）。
        /// </summary>
        private readonly Dictionary<string, SoundEffectCategory> _soundCategoryOverrides =
            new(StringComparer.OrdinalIgnoreCase);

        private CancellationTokenSource? _bgmDetailCancellation;

        /// <summary>播放器事件只挂一次（换曲不重复挂）。</summary>
        private bool _bgmMediaHandlersAttached;

        /// <summary>把这一条的格式与响度读出来填进右栏。切换曲目时取消上一次读取。</summary>
        private async Task LoadBgmDetailAsync(string path)
        {
            _bgmDetailCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _bgmDetailCancellation = cancellation;

            var detailWatch = Stopwatch.StartNew();
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var kindName = AudioAssetService.GetDisplayName(kind);
            var folderPath = library is null ? null : GetAudioFolderPath(library, kind);

            var cacheWatch = Stopwatch.StartNew();
            var cachedEntry = FindCachedBgmLoudness(path);
            if (cachedEntry is null && library is not null && folderPath is not null)
            {
                // 进入分类时的对账可能没跑（例如直接恢复到音频详情层）：打开这一条前补一次。
                var recovered = BgmLoudnessCacheService.ReconcileFolder(
                    library.Path,
                    kindName,
                    folderPath,
                    AudioAssetService.GetFilePaths(folderPath));
                if (recovered > 0)
                {
                    cachedEntry = FindCachedBgmLoudness(path);
                }
            }

            // 文件被改过（指纹对不上）但缓存里还留着同名的上次结果：显示出来并标清"上次"，
            // 不静默变成 "—"，也不冒充当前文件的判定。
            var staleEntry = cachedEntry is null ? FindPreviousBgmLoudness(path) : null;
            var displayedEntry = cachedEntry ?? staleEntry;
            var cacheMilliseconds = cacheWatch.ElapsedMilliseconds;
            _soundEffectCategory = ResolveSoundCategory(path, displayedEntry?.SoundCategory);
            _audioLevelProfile = ProfileFor(kind, _soundEffectCategory);
            UpdateBgmCategoryRow();
            ClearBgmDetail();
            SetBgmText(BgmStatusText, "读取文件信息…");
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmCheckButton.Label = BgmCheckRowLabel();
            BgmCheckButton.Value = "读取中…";
            BgmNormalizeButton.Label = "规整这一条";
            BgmNormalizeButton.Value = "待检查";
            BgmDeleteButton.Label = "删除";
            BgmDeleteButton.Value = "不可撤销";

            try
            {
                var probeMilliseconds = 0L;
                var skippedProbe = false;
                BgmAudioInfo info;
                if (cachedEntry is not null && TryBuildBgmAudioInfoFromCache(cachedEntry, out var cachedInfo))
                {
                    // 命中新鲜缓存：技术参数也在缓存里，不用再起一次 ffprobe（实测省 120–200 ms）。
                    info = cachedInfo;
                    skippedProbe = true;
                }
                else
                {
                    var probeWatch = Stopwatch.StartNew();
                    info = await ProbeAudioInfoAsync(path, cancellation.Token);
                    probeMilliseconds = probeWatch.ElapsedMilliseconds;
                }

                if (cancellation.IsCancellationRequested ||
                    _playingMusicPath is null ||
                    !PathsEqual(_playingMusicPath, path))
                {
                    return;
                }

                FillBgmTechnicalInfo(info);
                BgmCheckButton.IsReadOnly = false;
                BgmCheckButton.Label = BgmCheckRowLabel();
                BgmCheckButton.Value = "未检查";

                BgmRemarkButton.Label = "重命名";
                BgmRemarkButton.Value = AudioAssetService.BuildCardText(_playingAudioKind, path).Title;
                RefreshBgmRestoreRow(path);

                // 响度**不自动量**：一条 5.1 的 250 MB 文件要跑十几秒，
                // 不能让"打开页面"承担这个成本（用户 2026-11-09：点检查才量）。
                var cached = cachedEntry;
                if (cached is not null)
                {
                    FillBgmLoudness(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu, cached.DurationSeconds);
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = $"已检查 {cached.CheckedAt:MM-dd}";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = cached.NormalizedAt is { } normalizedAt
                        ? $"已规整 {normalizedAt:MM-dd}"
                        : $"目标 {_audioLevelProfile.TargetText}";
                    BgmNormalizeButton.IsReadOnly = false;
                    SetBgmText(BgmStatusText, string.Empty);
                }
                else if (staleEntry is not null)
                {
                    FillBgmLoudness(
                        staleEntry.IntegratedLufs,
                        staleEntry.TruePeakDb,
                        staleEntry.LoudnessRangeLu,
                        staleEntry.DurationSeconds,
                        isStale: true);
                    SetBgmText(
                        BgmVerdictText,
                        $"文件内容已变更；以下是上次检查（{staleEntry.CheckedAt:MM-dd}）的结果，仅供参考。");
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = "已变更，重新检查";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "先重新检查";
                    BgmNormalizeButton.IsReadOnly = true;
                    SetBgmText(BgmStatusText, "文件在检查之后被改过；重新检查会按当前内容更新记录。");
                }
                else
                {
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "先检查";
                    BgmNormalizeButton.IsReadOnly = true;
                    SetBgmText(BgmStatusText, string.Empty);
                }

                AppendLog(
                    LogKind.Info,
                    $"[性能] 读取{kindName}详情信息：{Path.GetFileName(path)} {detailWatch.ElapsedMilliseconds} ms（缓存 {cacheMilliseconds} / 探测 {probeMilliseconds}{(skippedProbe ? "，命中缓存跳过探测" : string.Empty)}）");
            }
            catch (OperationCanceledException)
            {
                // 切走了，什么都不用做。
            }
            catch (Exception error)
            {
                if (!cancellation.IsCancellationRequested &&
                    _playingMusicPath is not null &&
                    PathsEqual(_playingMusicPath, path))
                {
                    SetBgmText(BgmStatusText, $"读取失败：{error.Message}");
                    // 探测失败后按钮不能一直是只读的，否则这一条永远没法重试。
                    BgmCheckButton.IsReadOnly = false;
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = "读取失败，可重试";
                    BgmNormalizeButton.IsReadOnly = true;
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "读取失败";
                }

                AppendLog(LogKind.Warning, $"读取音频详情失败：{Path.GetFileName(path)}", error);
            }
        }

        private void FillBgmTechnicalInfo(BgmAudioInfo info)
        {
            BgmInfoFormat.Value = info.Codec ?? "—";
            BgmInfoSampleRate.Value = info.SampleRate > 0 ? $"{info.SampleRate} Hz" : "—";
            BgmInfoBitDepth.Value = info.BitDepth > 0 ? $"{info.BitDepth} bit" : "—";
            BgmInfoChannels.Value = DescribeChannels(info.Channels);
            BgmInfoDuration.Value = info.Duration > TimeSpan.Zero ? FormatDuration(info.Duration) : "—";
            BgmInfoSize.Value = info.FileSize > 0 ? FormatFileSize(info.FileSize) : "—";
            BgmInfoBitRate.Value = info.BitRate > 0 ? $"{info.BitRate / 1000d:0} kbps" : "—";
        }

        /// <summary>
        /// 填响度三件套并按语音 DB 列的规矩染色：
        /// · 综合响度：在容差内＝绿；比目标响＝红（会盖住别人）；比目标轻＝黄（听不见但好救）；
        /// · 真峰值：超过天花板＝红；余量只剩量化带＝黄；其余不染色；
        /// · 响度范围：> 10 LU＝红；> 8 LU＝黄。
        /// 只有响度这一列会整列变绿，另两列刻意不染绿（和语音那边一致的取舍）。
        /// </summary>
        private void FillBgmLoudness(
            double lufs,
            double peak,
            double lra,
            double durationSeconds,
            bool isStale = false)
        {
            // 短音效的积分响度与 LRA 会被门控吃掉（NaN）—— 显示 "—"，不当成错误。
            BgmInfoLufs.Value = double.IsNaN(lufs) ? "—" : $"{lufs:0.0} LUFS";
            BgmInfoPeak.Value = double.IsNaN(peak) ? "—" : $"{peak:0.0} dBTP";
            BgmInfoLra.Value = double.IsNaN(lra) ? "—" : $"{lra:0.0} LU";
            SetBgmText(BgmVerdictText, isStale ? string.Empty : BuildBgmVerdict(lufs, peak, durationSeconds));

            var success = Application.Current.Resources["SystemFillColorSuccessBrush"] as Brush;
            var critical = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush;
            var caution = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush;
            var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;

            var profile = _audioLevelProfile;
            var belowAudibilityFloor = !double.IsNaN(profile.MinimumLufs) &&
                                       durationSeconds >= 1d &&
                                       lufs < profile.MinimumLufs;

            // 响度：只有"按响度定标"的类型才判定。音效/环境音的 LUFS 只作参考 ——
            // 短音效被门控吃掉，染成红色只会误导。但长音效（>=1 秒）低到可听度底线以下时
            // 标黄：峰值达标不代表耳朵听得见（2026-11-25 缓慢脚步 −36.2 LUFS 就是这种）。
            var delta = lufs - profile.TargetLufs;
            BgmInfoLufs.ValueForeground = !profile.ByLoudness
                ? belowAudibilityFloor ? caution : normal
                : Math.Abs(delta) <= profile.LufsTolerance
                    ? success
                    : delta > 0
                        ? critical
                        : caution;

            // 峰值：BGM 守天花板（超一点红、贴边黄）；
            // 音效/环境音看"离目标多远"（±3 dB 内绿，超出一档黄，突破上限红）。
            BgmInfoPeak.ValueForeground = profile.ByLoudness
                ? peak > profile.PeakMaxDbtp
                    ? critical
                    : peak > profile.PeakWarnDbtp
                        ? caution
                        : normal
                : peak > profile.PeakMaxDbtp
                    ? critical
                    : Math.Abs(peak - profile.TargetPeakDbtp) > profile.PeakBandDbtp
                        ? caution
                        : success;

            // 响度范围：音效/环境音不判（NaN 表示这条口径没有 LRA 线）。
            BgmInfoLra.ValueForeground = double.IsNaN(profile.LraMaxLu)
                ? normal
                : lra > profile.LraMaxLu
                    ? critical
                    : lra > profile.LraWarnLu
                        ? caution
                        : normal;

            if (isStale)
            {
                // 旧结果不参与当前判定：不染绿/黄/红，免得看起来像刚检查过。
                BgmInfoLufs.ValueForeground = normal;
                BgmInfoPeak.ValueForeground = normal;
                BgmInfoLra.ValueForeground = normal;
            }
        }

        /// <summary>「检查DB规范」：点一次才量一次，结果直接落缓存。</summary>
        private async void BgmCheckButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            // 这次操作的口径与归属先固定下来：过程里可能切曲目 / 切分类，
            // 落缓存必须仍记到发起时的类别下，界面只更新还停在原处的那一页。
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var profile = _audioLevelProfile;
            var soundCategory = _soundEffectCategory;
            var detailRequest = _bgmDetailRequest;

            SetBgmBusy(true, "正在检查…");
            ShowGlobalProgress("检查 BGM 响度", Path.GetFileName(path));
            UpdateGlobalProgress("读取文件信息", 0, Path.GetFileName(path));
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            var completed = false;
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmCheckButton.Label = BgmCheckRowLabel(profile);
            BgmCheckButton.Value = "检查中…";

            try
            {
                var info = await ProbeAudioInfoAsync(path, progressToken);
                UpdateGlobalProgress("分析原始响度", 5, Path.GetFileName(path));
                var measurement = await MeasureBgmLoudnessAsync(
                    path,
                    progressToken,
                    info.Duration,
                    ratio => UpdateGlobalProgress(
                        $"分析响度 {ratio * 100:0}%",
                        5 + Math.Clamp(ratio * 90d, 0d, 90d),
                        Path.GetFileName(path)));
                if (!IsMeasurementUsable(measurement, profile) || measurement is null)
                {
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = "测不出";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = "无法规整";
                        BgmNormalizeButton.IsReadOnly = true;
                        BgmInfoLufs.Value = "—";
                        BgmInfoPeak.Value = "—";
                        BgmInfoLra.Value = "—";
                        SetBgmText(BgmVerdictText, string.Empty);
                        SetBgmText(BgmStatusText, "这条测不出电平（可能是纯静音或文件损坏）。");
                    }

                    CompleteGlobalProgress("测不出电平", Path.GetFileName(path));
                    completed = true;
                    await HideGlobalProgressAfterDelayAsync();
                    return;
                }

                UpdateGlobalProgress("更新记录", 97, Path.GetFileName(path));
                SaveBgmLoudnessCache(library, kind, profile, soundCategory, path, info, measurement);

                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    FillBgmLoudness(measurement.IntegratedLufs, measurement.TruePeakDb, measurement.LoudnessRangeLu, info.Duration.TotalSeconds);
                    BgmCheckButton.Label = BgmCheckRowLabel(profile);
                    BgmCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = FindCachedBgmLoudness(library, kind, path)?.NormalizedAt is { } lastNormalized
                        ? $"已规整 {lastNormalized:MM-dd}"
                        : $"目标 {profile.TargetText}";
                    BgmNormalizeButton.IsReadOnly = false;
                    SetBgmText(BgmStatusText, string.Empty);
                }

                CompleteGlobalProgress(
                    "检查完成",
                    $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP");
                completed = true;
                await HideGlobalProgressAfterDelayAsync();
                AppendLog(LogKind.Info,
                    $"检查音频响度：{Path.GetFileName(path)} = {measurement.IntegratedLufs:0.0} LUFS / "
                    + $"{measurement.TruePeakDb:0.0} dBTP");
            }
            catch (OperationCanceledException)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, "已取消检查（文件未改动）。");
                }
            }
            catch (Exception error)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, $"检查失败：{error.Message}");
                }

                AppendLog(LogKind.Warning, $"检查音频响度失败：{Path.GetFileName(path)}", error);
            }
            finally
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    BgmCheckButton.IsReadOnly = false;
                }

                SetBgmBusy(false);
                if (!completed)
                {
                    HideGlobalProgress();
                }
            }
        }

        /// <summary>
        /// 忙碌遮罩：**复用语音那一份**（根 Grid 上的 VoiceBusyOverlay），
        /// 不在详情页里再放一个 —— 页面内的遮罩只盖得住内容区，
        /// 顶部路径栏和底部状态栏还是亮的，看起来像"半截遮挡"（2026-11-09 用户报的）。
        /// </summary>
        private void SetBgmBusy(bool busy, string message = "正在处理…")
            => SetVoiceBusyOverlay(busy, message);

        /// <summary>
        /// 发起操作的详情还停在原处（同一素材库、同一分类、同一曲目、同一详情请求号）。
        /// 检查 / 规整要跑几秒到几十秒，完成时用户可能已经切到别的音频 —— 缓存照常按
        /// 发起时的分类写，界面只能改还在看的那一页。
        /// </summary>
        private bool IsSameBgmDetail(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string path,
            int detailRequest)
        {
            return detailRequest == _bgmDetailRequest &&
                _currentAssetLibrary is not null &&
                PathsEqual(_currentAssetLibrary.Path, library.Path) &&
                _playingAudioKind == kind &&
                _playingMusicPath is not null &&
                PathsEqual(_playingMusicPath, path);
        }

        private BgmLoudnessCacheEntry? FindCachedBgmLoudness(string path)
        {
            return _currentAssetLibrary is null
                ? null
                : FindCachedBgmLoudness(_currentAssetLibrary, _playingAudioKind, path);
        }

        private BgmLoudnessCacheEntry? FindCachedBgmLoudness(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string path)
        {
            var kindName = AudioAssetService.GetDisplayName(kind);
            var service = new BgmLoudnessCacheService();

            // ⚠️ 这里**不能**用 _audioLevelProfile.Signature：LoadBgmDetailAsync 是先查缓存、
            // 再根据缓存里的种类更新 profile。若沿用上一条（比如刚从 BGM 切到环境音）的签名，
            // 目标对不上就永远查不到，界面会退回“未检查”，下一次规整还会把缓存覆盖成默认。
            // 签名只由**当前音频大类**决定：音乐 -12，其余两类按峰值（100）。
            var signature = ProfileFor(kind).Signature;
            var entry = service.FindFresh(library.Path, kindName, signature, path);
            if (entry is not null)
            {
                return entry;
            }

            // 加固：目标口径以后若再调整，旧测量仍然有效（数字没变，只是判定目标变了）。
            // 只要文件指纹还对得上就沿用；展示时用当前口径重新算颜色/评语。
            entry = service.FindFreshIgnoringTarget(library.Path, kindName, path);
            if (entry is not null)
            {
                AppendLog(LogKind.Info,
                    $"响度缓存口径与当前目标不同，沿用已有测量：{Path.GetFileName(path)}");
            }

            return entry;
        }

        /// <summary>只按文件名取缓存里保留的上次测量，不校验文件指纹；仅用于标注"上次结果"。</summary>
        private BgmLoudnessCacheEntry? FindPreviousBgmLoudness(string path)
        {
            return _currentAssetLibrary is null
                ? null
                : new BgmLoudnessCacheService().FindPrevious(
                    _currentAssetLibrary.Path,
                    AudioAssetService.GetDisplayName(_playingAudioKind),
                    path);
        }

        /// <summary>新鲜缓存里已带完整技术参数时直接用它，省掉打开详情时的一次 ffprobe。</summary>
        private static bool TryBuildBgmAudioInfoFromCache(BgmLoudnessCacheEntry entry, out BgmAudioInfo info)
        {
            info = null!;
            if (string.IsNullOrWhiteSpace(entry.Codec) ||
                entry.SampleRate <= 0 ||
                entry.BitDepth <= 0 ||
                entry.Channels <= 0 ||
                entry.DurationSeconds <= 0 ||
                entry.BitRate <= 0)
            {
                return false;
            }

            info = new BgmAudioInfo(
                entry.Codec,
                entry.SampleRate,
                entry.BitDepth,
                entry.Channels,
                TimeSpan.FromSeconds(entry.DurationSeconds),
                entry.Length,
                entry.BitRate);
            return true;
        }

        private void SaveBgmLoudnessCache(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            AudioLevelProfile profile,
            SoundEffectCategory soundCategory,
            string path,
            BgmAudioInfo info,
            VoiceLoudnessMeasurement measurement,
            bool normalized = false)
        {
            if (!File.Exists(path))
            {
                return;
            }

            var file = new FileInfo(path);
            // 只做"检查"时不要把已有的规整时间抹掉：同一条文件再检查一次，
            // 它"已经规整过"这件事仍然成立；文件被换过则新鲜缓存返回 null。
            var previous = FindCachedBgmLoudness(library, kind, path);
            var kindName = AudioAssetService.GetDisplayName(kind);
            new BgmLoudnessCacheService().Upsert(
                library.Path,
                kindName,
                profile.Signature,
                new BgmLoudnessCacheEntry
                {
                    FileName = Path.GetFileName(path),
                    Length = file.Length,
                    LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks,
                    Codec = info.Codec,
                    SampleRate = info.SampleRate,
                    BitDepth = info.BitDepth,
                    Channels = info.Channels,
                    DurationSeconds = info.Duration.TotalSeconds,
                    BitRate = info.BitRate,
                    IntegratedLufs = measurement.IntegratedLufs,
                    TruePeakDb = measurement.TruePeakDb,
                    LoudnessRangeLu = measurement.LoudnessRangeLu,
                    // 音效种类跟着测量一起落盘，否则下次检查完会把这个选择冲掉。
                    SoundCategory = kind == AudioAssetKind.SoundEffect
                        ? SoundEffectCategoryInfo.DisplayName(soundCategory)
                        : null,
                    NormalizedAt = normalized ? DateTimeOffset.Now : previous?.NormalizedAt,
                    CheckedAt = DateTimeOffset.Now
                });
        }

        private void ClearBgmDetail()
        {
            BgmInfoFormat.Value = "—";
            BgmInfoSampleRate.Value = "—";
            BgmInfoBitDepth.Value = "—";
            BgmInfoChannels.Value = "—";
            BgmInfoDuration.Value = "—";
            BgmInfoSize.Value = "—";
            BgmInfoBitRate.Value = "—";
            BgmInfoLufs.Value = "—";
            BgmInfoPeak.Value = "—";
            BgmInfoLra.Value = "—";
            SetBgmText(BgmVerdictText, string.Empty);

            // 颜色跟着数值一起复位，否则下一条会沿用上一条的红/绿。
            var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
            BgmInfoLufs.ValueForeground = normal;
            BgmInfoPeak.ValueForeground = normal;
            BgmInfoLra.ValueForeground = normal;
        }

        private static string DescribeChannels(int channels) => channels switch
        {
            <= 0 => "—",
            1 => "1（单声道）",
            2 => "2（立体声）",
            6 => "6（5.1 环绕）",
            8 => "8（7.1 环绕）",
            _ => channels.ToString(),
        };

        private string BuildBgmVerdict(double lufs, double peak, double durationSeconds)
        {
            var profile = _audioLevelProfile;

            // 音效 / 环境音：只看峰值；但长音效额外看一条可听度底线。
            if (!profile.ByLoudness)
            {
                var peakDelta = peak - profile.TargetPeakDbtp;
                var peakVerdict = Math.Abs(peakDelta) <= profile.PeakBandDbtp
                    ? $"峰值达标（目标 {profile.TargetPeakDbtp:0.0} dBTP）"
                    : peakDelta > 0
                        ? $"偏响 {peakDelta:0.0} dB，建议规整"
                        : $"偏轻 {-peakDelta:0.0} dB，建议规整";
                if (!double.IsNaN(profile.MinimumLufs) &&
                    durationSeconds >= 1d &&
                    lufs < profile.MinimumLufs)
                {
                    peakVerdict += $"；整体响度偏低（{lufs:0.0} LUFS，低于 {profile.MinimumLufs:0}），建议补响度";
                }

                return peakVerdict;
            }

            var verdicts = new List<string>();
            var delta = lufs - profile.TargetLufs;
            verdicts.Add(Math.Abs(delta) <= 1d
                ? $"响度达标（目标 {profile.TargetLufs:0} LUFS）"
                : delta > 0
                    ? $"偏响 {delta:0.0} dB，建议规整"
                    : $"偏轻 {-delta:0.0} dB，建议规整");

            if (peak > profile.PeakMaxDbtp + VoicePeakTolerance.QuantizationDb)
            {
                verdicts.Add($"真峰 {peak:0.0} dBTP 超过 {profile.PeakMaxDbtp:0} dBTP");
            }

            return string.Join("；", verdicts);
        }

        private async Task<BgmAudioInfo> ProbeAudioInfoAsync(string path, CancellationToken cancellationToken)
        {
            var ffprobe = ResolveFfprobePath();
            if (ffprobe is null)
            {
                throw new InvalidOperationException("找不到 ffprobe.exe（应和 ffmpeg 放在一起）。");
            }

            var output = await RunProcessAsync(
                ffprobe,
                ["-v", "error",
                 "-select_streams", "a:0",
                 "-show_entries", "stream=codec_name,sample_rate,channels,bits_per_sample,bits_per_raw_sample,duration",
                 "-show_entries", "format=duration,size,bit_rate",
                 "-of", "default=noprint_wrappers=1",
                 path],
                cancellationToken).ConfigureAwait(true);

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = line.IndexOf('=');
                if (index > 0)
                {
                    map[line[..index].Trim()] = line[(index + 1)..].Trim();
                }
            }

            static int ParseInt(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0;
            }

            static long ParseLong(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0;
            }

            static double ParseDouble(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0d;
            }

            map.TryGetValue("codec_name", out var codec);
            var durationSeconds = ParseDouble(map, "duration");
            // 少数容器的 stream 段没有 duration，只有 format 段有。
            if (durationSeconds <= 0)
            {
                durationSeconds = ParseDouble(map, "DURATION");
            }

            return new BgmAudioInfo(
                codec,
                ParseInt(map, "sample_rate"),
                // bits_per_sample 对 float 容器常给 0，退回 bits_per_raw_sample。
                ParseInt(map, "bits_per_sample", "bits_per_raw_sample"),
                ParseInt(map, "channels"),
                TimeSpan.FromSeconds(Math.Max(0, durationSeconds)),
                ParseLong(map, "size"),
                ParseLong(map, "bit_rate"));
        }

        /// <summary>用 loudnorm 量一次（和语音那边同一把尺子：ITU-R BS.1770-3）。</summary>
        /// <summary>
        /// 量一条的响度。<paramref name="duration"/> 给了就走带进度的分支
        /// （回调 0~1 的比例），否则退回一次性跑完。
        /// </summary>
        private async Task<VoiceLoudnessMeasurement?> MeasureBgmLoudnessAsync(
            string path,
            CancellationToken cancellationToken,
            TimeSpan duration = default,
            Action<double>? onProgress = null)
        {
            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is null)
            {
                throw new InvalidOperationException("找不到 ffmpeg.exe。");
            }

            var arguments = new List<string>
            {
                "-hide_banner", "-nostats"
            };
            if (onProgress is not null && duration > TimeSpan.Zero)
            {
                arguments.Add("-progress");
                arguments.Add("pipe:1");
            }

            arguments.AddRange(["-i", path,
                "-af", "loudnorm=I=-12:TP=-1:print_format=json",
                "-f", "null", "-"]);

            var output = onProgress is not null && duration > TimeSpan.Zero
                ? await RunProcessWithProgressAsync(ffmpeg, arguments, duration, onProgress, cancellationToken)
                    .ConfigureAwait(true)
                : await RunProcessAsync(ffmpeg, arguments, cancellationToken).ConfigureAwait(true);

            var parsed = AudioLoudnormJson.Parse(output);
            if (parsed is not null && parsed.HasPeak)
            {
                return parsed;
            }

            // 短音效（0.2~0.5 秒的按键、解锁声）在这条路上量不出东西：
            // loudnorm 的积分响度被门控吃掉，真峰有时也读不到。
            // 退回 ebur128 单独量真峰 —— 音效本来就只看峰值。
            var peak = await MeasureTruePeakAsync(ffmpeg, path, cancellationToken).ConfigureAwait(true);
            if (double.IsNaN(peak))
            {
                return parsed;   // 连峰值都没有：真的静音或损坏，交给调用方判"测不出"
            }

            return new VoiceLoudnessMeasurement(double.NaN, peak, double.NaN)
            {
                Duration = parsed?.Duration
            };
        }

        /// <summary>只用 ebur128 量真峰（dBFS）。量不到返回 NaN。</summary>
        private static async Task<double> MeasureTruePeakAsync(
            string ffmpegPath,
            string path,
            CancellationToken cancellationToken)
        {
            var output = await RunProcessAsync(
                ffmpegPath,
                ["-hide_banner", "-nostats", "-i", path,
                 "-af", "ebur128=peak=true", "-f", "null", "-"],
                cancellationToken).ConfigureAwait(true);

            // ebur128 的摘要行是 "True peak:  -0.8 dBFS"；
            // 老版本没有真峰时退回采样峰 "Peak:"。
            var match = Regex.Match(output, @"True peak:\s*(-?[\d.]+)", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                match = Regex.Match(output, @"Peak:\s*(-?[\d.]+)", RegexOptions.IgnoreCase);
            }

            return match.Success
                && double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value)
                ? value
                : double.NaN;
        }

        private async void BgmNormalizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            // 和检查一样：口径 / 类别 / 归属在点下去这一刻固定，过程里切歌不串数据、不误改新页面。
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var profile = _audioLevelProfile;
            var soundCategory = _soundEffectCategory;
            var detailRequest = _bgmDetailRequest;

            SetBgmBusy(true, "正在规整…");
            ShowGlobalProgress("规整 BGM", Path.GetFileName(path));
            UpdateGlobalProgress("读取文件信息", 0, Path.GetFileName(path));
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            var completed = false;
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmNormalizeButton.Label = "规整这一条";
            BgmNormalizeButton.Value = "规整中…";
            SetBgmText(BgmStatusText, string.Empty);

            string? tempFolder = null;
            try
            {
                // 规整前必须有一条可信的测量：缓存里有就用缓存，没有就现量一次。
                var info = await ProbeAudioInfoAsync(path, progressToken);
                var measurement = FindCachedBgmLoudness(library, kind, path) is { } cached
                    ? new VoiceLoudnessMeasurement(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu)
                    : await MeasureBgmLoudnessAsync(
                        path,
                        progressToken,
                        info.Duration,
                        ratio => UpdateGlobalProgress(
                            $"分析原始响度 {ratio * 100:0}%",
                            5 + Math.Clamp(ratio * 50d, 0d, 50d),
                            Path.GetFileName(path)));

                if (!IsMeasurementUsable(measurement, profile) || measurement is null)
                {
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "测不出电平，已跳过（文件未改动）。");
                    }

                    return;
                }

                UpdateGlobalProgress("写入规整结果", 55, Path.GetFileName(path));
                // BGM 按响度对齐；音效/环境音按峰值对齐（LUFS 对短音效没有意义）。
                var gain = profile.ByLoudness
                    ? profile.TargetLufs - measurement.IntegratedLufs
                    : profile.TargetPeakDbtp - measurement.TruePeakDb;

                // 峰值达标但整体低到听不见时，只按峰值算增益会变成"再压一点"，越规整越轻。
                // 长音效（>=1 秒）低于可听度底线时，至少补到这条底线；峰值仍由限幅器守住。
                var audibilityFloorApplied = false;
                var normalizeLufsFloor = profile.NormalizeLufs;
                if (!profile.ByLoudness &&
                    info.Duration.TotalSeconds >= 1d &&
                    !double.IsNaN(normalizeLufsFloor) &&
                    measurement.IntegratedLufs < profile.MinimumLufs)
                {
                    var floorGain = normalizeLufsFloor - measurement.IntegratedLufs;
                    if (floorGain > gain)
                    {
                        gain = floorGain;
                        audibilityFloorApplied = true;
                    }
                }
                // 位深跟着源走：16 bit 源不往上补，24/32 位源不降成 16。
                var codec = info.BitDepth > 16 ? "pcm_s24le" : "pcm_s16le";

                // 临时文件放系统临时目录：放素材目录里时它本身匹配 *.wav，
                // 一旦中途失败/取消残留，下次打开分类会被当成一条音频素材。
                tempFolder = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AudioNormalize", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempFolder);
                var tempPath = Path.Combine(tempFolder, Path.GetFileName(path));
                var ffmpeg = ResolveFfmpegPathOrNull()
                    ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");

                // 限幅器的天花板要跟着口径走：
                //   按响度（BGM）固定 0.89（≈ −1 dBTP，守 Unreal 里的削波余量）；
                //   按峰值（音效/环境音）取"目标峰值 +0.1 dB" —— 否则打击类目标 −0.5
                //   会被 0.89 卡在 −1，怎么规整都到不了目标。
                var limiterLimit = profile.ByLoudness
                    ? 0.89
                    : Math.Clamp(
                        Math.Pow(10, (profile.TargetPeakDbtp + 0.1) / 20d), 0.2, 0.999);

                // 写这一遍也走 -progress：编码同样耗时，不能只给一个静止的 55%。
                await RunProcessWithProgressAsync(
                    ffmpeg,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                     "-i", path,
                     "-af", "volume=" + gain.ToString("0.00", CultureInfo.InvariantCulture)
                         + "dB,alimiter=limit=" + limiterLimit.ToString("0.000", CultureInfo.InvariantCulture)
                         + ":attack=12:release=50:level=false",
                     "-ar", "48000", "-c:a", codec, tempPath],
                    info.Duration,
                    ratio => UpdateGlobalProgress(
                        $"写入规整结果 {ratio * 100:0}%",
                        55 + Math.Clamp(ratio * 35d, 0d, 35d),
                        Path.GetFileName(path)),
                    progressToken).ConfigureAwait(true);

                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length <= 44)
                {
                    TryDeleteFile(tempPath);
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "规整失败：没有产出有效文件（原文件未改动）。");
                    }

                    return;
                }

                // 播放器可能正拿着这个文件（Windows 会拒绝覆盖），先松手再写。
                // 已经切到别的曲目时不要动现在这个播放器，它放的不是本次操作的文件。
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    ReleaseBgmPlayerSource();
                }

                if (!BackupBgmOriginal(kind, path))
                {
                    // 备份失败还继续覆盖，就等于第一次规整就没有退路。
                    TryDeleteFile(tempPath);
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "备份初始文件失败，已中止（原文件未改动）。");
                    }

                    return;
                }

                // 临时目录在系统盘、素材库可能在别的盘：Copy + Delete 比 File.Move 稳。
                File.Copy(tempPath, path, overwrite: true);
                TryDeleteFile(tempPath);
                AppendLog(LogKind.Info,
                    $"BGM 规整：{Path.GetFileName(path)} "
                    + $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP → "
                    + $"目标 {profile.TargetText}（增益 {gain:+0.0;-0.0} dB"
                    + (audibilityFloorApplied ? $"，补可听度至 {normalizeLufsFloor:0} LUFS" : string.Empty)
                    + "）");

                UpdateGlobalProgress("复测规整结果", 90, Path.GetFileName(path));
                // 写回后必须复量：旧数字对应的已经不是这个文件了，缓存也要跟着刷新。
                var afterInfo = await ProbeAudioInfoAsync(path, progressToken);
                var after = await MeasureBgmLoudnessAsync(
                    path,
                    progressToken,
                    afterInfo.Duration,
                    ratio => UpdateGlobalProgress(
                        $"复测规整结果 {ratio * 100:0}%",
                        90 + Math.Clamp(ratio * 9d, 0d, 9d),
                        Path.GetFileName(path)));
                if (IsMeasurementUsable(after, profile) && after is not null)
                {
                    UpdateGlobalProgress("更新记录", 99, Path.GetFileName(path));
                    SaveBgmLoudnessCache(library, kind, profile, soundCategory, path, afterInfo, after, normalized: true);
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        FillBgmLoudness(after.IntegratedLufs, after.TruePeakDb, after.LoudnessRangeLu, afterInfo.Duration.TotalSeconds);
                        FillBgmTechnicalInfo(afterInfo);
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = $"已规整 {DateTime.Now:MM-dd}";
                        BgmNormalizeButton.IsReadOnly = false;
                        RefreshBgmRestoreRow(path);
                    }
                }
                else
                {
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = "复量失败，需重查";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = "先检查";
                        BgmNormalizeButton.IsReadOnly = true;
                    }
                }

                CompleteGlobalProgress(
                    "规整完成",
                    after is { IsUsable: true } ? $"{after.IntegratedLufs:0.0} LUFS / {after.TruePeakDb:0.0} dBTP" : null);
                completed = true;
                await HideGlobalProgressAfterDelayAsync();
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    await ReloadBgmPlayerSourceAsync(path);
                }

                ShowFloatingTip(InfoBarSeverity.Success, "已规整这一条", Path.GetFileName(path));
            }
            catch (OperationCanceledException)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, "已取消规整（原文件未改动）。");
                }
            }
            catch (Exception error)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, $"规整失败：{error.Message}");
                }

                AppendLog(LogKind.Warning, $"BGM 规整失败：{Path.GetFileName(path)}", error);
            }
            finally
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    BgmCheckButton.IsReadOnly = false;
                    BgmNormalizeButton.IsReadOnly = false;
                }

                SetBgmBusy(false);
                if (!completed)
                {
                    HideGlobalProgress();
                }

                if (tempFolder is not null)
                {
                    try
                    {
                        if (Directory.Exists(tempFolder))
                        {
                            Directory.Delete(tempFolder, recursive: true);
                        }
                    }
                    catch (Exception cleanupError)
                    {
                        ToolboxLog.Warn($"清理音频规整临时目录失败：{tempFolder}", cleanupError);
                    }
                }
            }
        }

        /// <summary>
        /// 原始版备份：放在素材库上一级的 Tools/BgmOriginals/{类别}/，和语音的 Tools/VoiceOriginals 同一个思路 ——
        /// **不能**放进素材库目录里，那里会被素材枚举和同步当成一条素材。
        /// 已有备份不覆盖：第一次规整前的状态才是"最初版"。
        /// </summary>
        private bool BackupBgmOriginal(string path)
            => BackupBgmOriginal(_playingAudioKind, path);

        private bool BackupBgmOriginal(AudioAssetKind kind, string path)
        {
            var target = GetBgmOriginalPath(kind, path);
            if (target is null)
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target))
                {
                    File.Copy(path, target);
                }

                return File.Exists(target);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"备份 BGM 原始版失败：{path}", error);
                return false;
            }
        }

        /// <summary>原始版的落点；素材库没打开时返回 null。</summary>
        private string? GetBgmOriginalPath(string path)
            => GetBgmOriginalPath(_playingAudioKind, path);

        /// <summary>按**指定分类**回溯原始版路径（网格上的操作不一定发生在当前详情分类里）。</summary>
        private string? GetBgmOriginalPath(AudioAssetKind kind, string path)
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            var kindName = AudioAssetService.GetDisplayName(kind);
            // 原始版（= 替换前的初始文件）落在**源文件分区**里对应用途的目录：
            //   · 项目自包含 → 项目/Assets/源文件/{音乐|环境音|特殊音效}
            //   · 老的独立素材库 → 素材库/../Tools/BgmOriginals/{类别}（保持原样）
            //
            // 【2026-11-30 改】原来放 Derived/Originals —— 那是"删掉不损失"的可丢弃区，
            // 而初始文件丢了就再也回不到上一版，属于"再也做不出来"，所以搬进源文件分区。
            var root = _currentAssetLibrary.IsProjectScoped
                ? WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                    _currentAssetLibrary.ProjectPath!,
                    kindName)
                : Path.Combine(_currentAssetLibrary.DerivedDataRoot, "BgmOriginals", kindName);
            return Path.Combine(root, Path.GetFileName(path));
        }

        /// <summary>原始版跟着改名走：否则一次改备注，「还原初始文件」就找不到它了。</summary>
        private void RenameBgmOriginal(AudioAssetKind kind, string oldPath, string newPath)
        {
            var oldOriginal = GetBgmOriginalPath(kind, oldPath);
            var newOriginal = GetBgmOriginalPath(kind, newPath);
            if (oldOriginal is null || newOriginal is null || !File.Exists(oldOriginal))
            {
                return;
            }

            if (File.Exists(newOriginal))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(newOriginal)!);
                File.Move(oldOriginal, newOriginal);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"重命名 BGM 原始版失败：{oldOriginal}", error);
            }
        }

        /// <summary>
        /// 文件改名后，把跟着文件名走的三样东西一起搬到新名字：
        /// 原始版备份、响度缓存条目、本次会话里的声音种类选择。
        /// </summary>
        private void MigrateAudioMetadataForRename(AudioAssetKind kind, string oldPath, string newPath)
        {
            var oldFileName = Path.GetFileName(oldPath);
            var newFileName = Path.GetFileName(newPath);
            if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RenameBgmOriginal(kind, oldPath, newPath);
            if (_currentAssetLibrary is not null)
            {
                MigrateAssetTagPath(oldPath, newPath);
                new BgmLoudnessCacheService().RenameEntries(
                    _currentAssetLibrary.Path,
                    AudioAssetService.GetDisplayName(kind),
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        [oldFileName] = newFileName
                    });
            }

            if (_soundCategoryOverrides.Remove(oldPath, out var category))
            {
                _soundCategoryOverrides[newPath] = category;
            }

            if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, oldPath))
            {
                _playingMusicPath = newPath;
            }
        }

        /// <summary>
        /// 整批重排/重命名后迁移原始版、响度缓存、会话内声音种类和正在播放的路径。
        ///
        /// 【按内容走，不按位置】<paramref name="orderedPaths"/> 是重排前的旧路径按**新顺序**排好的列表：
        /// 改名后 <paramref name="afterPaths"/>[i] 装的就是 <paramref name="orderedPaths"/>[i] 的内容。
        /// 以前拿 <paramref name="beforePaths"/>[i] → afterPaths[i] 的位置映射，重排时名字全是不变的
        /// （BGM00→BGM00…），等于什么也没迁 —— 缓存和原始版全留在旧名下，
        /// 文件一换位条目的指纹就对不上，看起来就是"响度数据过一阵子就不显示了"。
        /// </summary>
        private void MigrateAudioMetadataForOrder(
            AudioAssetKind kind,
            IReadOnlyList<string> beforePaths,
            IReadOnlyList<string> afterPaths,
            IReadOnlyList<string> orderedPaths)
        {
            MigrateAssetTagPaths(beforePaths, afterPaths, orderedPaths);
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var backupPairs = new List<(string OldPath, string NewPath)>();
            var count = Math.Min(orderedPaths.Count, afterPaths.Count);
            for (var index = 0; index < count; index++)
            {
                var oldPath = orderedPaths[index];
                var newPath = afterPaths[index];
                var oldFileName = Path.GetFileName(oldPath);
                var newFileName = Path.GetFileName(afterPaths[index]);
                if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                renames[oldFileName] = newFileName;
                backupPairs.Add((oldPath, newPath));
                if (_soundCategoryOverrides.Remove(oldPath, out var category))
                {
                    _soundCategoryOverrides[newPath] = category;
                }

                if (_playingMusicPath is not null && PathsEqual(_playingMusicPath, oldPath))
                {
                    _playingMusicPath = newPath;
                }
            }

            // 备份要两段式搬（先全部挪到临时名，再落到目标名），否则 A→B、B→A 这种互换会互相覆盖。
            MigrateBgmOriginalsBatch(kind, backupPairs);

            if (renames.Count == 0 || _currentAssetLibrary is null)
            {
                return;
            }

            new BgmLoudnessCacheService().RenameEntries(
                _currentAssetLibrary.Path,
                AudioAssetService.GetDisplayName(kind),
                renames);
        }

        private void MigrateBgmOriginalsBatch(
            AudioAssetKind kind,
            IReadOnlyList<(string OldPath, string NewPath)> pairs)
        {
            if (pairs.Count == 0)
            {
                return;
            }

            var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleTools", "BgmOriginalMigrate", Guid.NewGuid().ToString("N"));
            var staged = new List<(string Temp, string Target)>();
            try
            {
                foreach (var pair in pairs)
                {
                    var oldOriginal = GetBgmOriginalPath(kind, pair.OldPath);
                    var newOriginal = GetBgmOriginalPath(kind, pair.NewPath);
                    if (oldOriginal is null || newOriginal is null || !File.Exists(oldOriginal))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(tempRoot);
                    var temp = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.wav");
                    File.Move(oldOriginal, temp);
                    staged.Add((temp, newOriginal));
                }

                foreach (var (temp, target) in staged)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (File.Exists(target))
                    {
                        File.Delete(temp);
                        continue;
                    }

                    File.Move(temp, target);
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("批量迁移 BGM 原始版失败", error);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot))
                    {
                        Directory.Delete(tempRoot, recursive: true);
                    }
                }
                catch (Exception cleanupError)
                {
                    ToolboxLog.Warn($"清理 BGM 原始版迁移临时目录失败：{tempRoot}", cleanupError);
                }
            }
        }

        /// <summary>删掉某条音频的原始版（替换 / 删除素材时调用，避免"还原"还原到上一版）。</summary>
        private void DeleteBgmOriginal(AudioAssetKind kind, string path)
        {
            var original = GetBgmOriginalPath(kind, path);
            if (original is null || !File.Exists(original))
            {
                return;
            }

            try
            {
                RecycleBinUtility.DeleteFile(original);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"删除 BGM 原始版失败：{original}", error);
            }
        }

        /// <summary>有没有原始版 —— 有就等于"这条被规整过"（规整前才写备份）。</summary>
        private bool HasBgmOriginal(string path)
            => GetBgmOriginalPath(path) is { } original && File.Exists(original);

        /// <summary>检查行的标签：BGM 说「DB 规范」是因为它按响度判；音效按峰值，说「检查峰值」。</summary>
        private string BgmCheckRowLabel()
            => BgmCheckRowLabel(_audioLevelProfile);

        private static string BgmCheckRowLabel(AudioLevelProfile profile)
            => profile.ByLoudness ? "检查DB规范" : "检查峰值";

        /// <summary>种类优先级：本次手动选过的 &gt; 缓存里存的 &gt; 普通。</summary>
        private SoundEffectCategory ResolveSoundCategory(string path, string? stored)
            => _soundCategoryOverrides.TryGetValue(path, out var picked)
                ? picked
                : SoundEffectCategoryInfo.Parse(stored);

        /// <summary>
        /// 换完种类只做**局部刷新**：改口径 → 重算颜色与判定 → 改文案。
        ///
        /// 以前这里直接调 LoadBgmDetailAsync 整页重读，会先 ClearBgmDetail 再填，
        /// 于是按钮组整块闪一下（2026-11-09 用户报的"UI 闪烁"）。
        /// </summary>
        private void ApplySoundCategoryToDetail()
        {
            _audioLevelProfile = ProfileFor(_playingAudioKind, _soundEffectCategory);
            UpdateBgmCategoryRow();

            if (_playingMusicPath is null)
            {
                return;
            }

            var cached = FindCachedBgmLoudness(_playingMusicPath);
            if (cached is not null)
            {
                FillBgmLoudness(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu, cached.DurationSeconds);
            }

            BgmNormalizeButton.Value = cached?.NormalizedAt is { } normalizedAt
                ? $"已规整 {normalizedAt:MM-dd}"
                : $"目标 {_audioLevelProfile.TargetText}";
        }

        /// <summary>
        /// 这次测量够不够用：按响度的类型要求 LUFS 有效，按峰值的类型只要求峰值有效。
        /// 短音效的积分响度天然量不出来（门控），不能因此判成"测不出"。
        /// </summary>
        private bool IsMeasurementUsable(VoiceLoudnessMeasurement? measurement)
            => IsMeasurementUsable(measurement, _audioLevelProfile);

        private static bool IsMeasurementUsable(
            VoiceLoudnessMeasurement? measurement,
            AudioLevelProfile profile)
            => measurement is not null
               && (profile.ByLoudness ? measurement.IsUsable : measurement.HasPeak);

        /// <summary>「声音种类」只在特殊音效里出现；BGM 与环境音没有这个维度。</summary>
        private void UpdateBgmCategoryRow()
        {
            var isSoundEffect = _playingAudioKind == AudioAssetKind.SoundEffect;
            BgmCategoryButton.Visibility = isSoundEffect ? Visibility.Visible : Visibility.Collapsed;
            if (!isSoundEffect)
            {
                return;
            }

            BgmCategoryButton.Label = "声音种类";
            BgmCategoryButton.Value = SoundEffectCategoryInfo.DisplayName(_soundEffectCategory);
        }

        private async void BgmCategoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingAudioKind != AudioAssetKind.SoundEffect || _playingMusicPath is null)
            {
                return;
            }

            var names = SoundEffectCategoryInfo.All
                .Select(SoundEffectCategoryInfo.DisplayName)
                .ToList();
            var summaries = SoundEffectCategoryInfo.All
                .Select(SoundEffectCategoryInfo.Examples)
                .ToList();
            var selectedIndex = await ShowAudioChoiceListAsync(
                "声音种类",
                names,
                summaries,
                Math.Max(0, names.IndexOf(SoundEffectCategoryInfo.DisplayName(_soundEffectCategory))));
            if (selectedIndex is not int index || index >= SoundEffectCategoryInfo.All.Length)
            {
                return;
            }

            var previous = _soundEffectCategory;
            var chosen = SoundEffectCategoryInfo.All[index];
            _soundEffectCategory = chosen;

            if (_currentAssetLibrary is not null)
            {
                var kindName = AudioAssetService.GetDisplayName(_playingAudioKind);
                new BgmLoudnessCacheService().SetCategory(
                    _currentAssetLibrary.Path,
                    kindName,
                    _playingMusicPath,
                    SoundEffectCategoryInfo.DisplayName(chosen));
            }

            // 缓存里可能还没有条目（还没检查过），先记在会话里，保证立刻生效；
            // 等"检查"落盘时会连同种类一起写进缓存（SaveBgmLoudnessCache）。
            _soundCategoryOverrides[_playingMusicPath] = chosen;

            // 只改口径与文案，不整页重载 —— 重载会闪。
            ApplySoundCategoryToDetail();
            AppendLog(LogKind.Info,
                $"音效种类：{Path.GetFileName(_playingMusicPath)} "
                + $"{SoundEffectCategoryInfo.DisplayName(previous)} → {SoundEffectCategoryInfo.DisplayName(chosen)}");
        }

        /// <summary>
        /// 后处理：声效模拟（空间回声 / 回忆模糊 / 场景 / 变声）。
        /// 写入前走和规整同一条备份链，所以「还原初始文件」仍然能撤销。
        /// 处理后文件内容变了，响度缓存必须删掉，否则旧的 LUFS/峰值会挂在新文件上。
        /// </summary>
        private sealed record AudioEffectPreset(
            string Group,
            string Label,
            string Summary,
            string FilterTemplate);

        /// <summary>
        /// 声效模拟预设。空间类用 aecho，回忆类用低通/高通 + 短尾，变声类用
        /// asetrate + atempo（这个 ffmpeg 没编 rubberband）。{rate125}/{rate085}
        /// 会在应用时按源采样率替换；限幅器统一在末尾追加。
        /// </summary>
        private static readonly IReadOnlyList<AudioEffectPreset> AudioEffectPresets =
        [
            new("空间", "近场反射", "24 ms，很紧的墙面反射，适合脚步、布料。", "aecho=0.85:0.9:24:0.22"),
            new("空间", "房间回声", "60 ms，普通小房间，最通用。", "aecho=0.8:0.88:60:0.35"),
            new("空间", "大厅回声", "160 / 320 ms 两次反射，适合大厅、空旷场景。", "aecho=0.8:0.88:160|320:0.38|0.2"),
            new("空间", "隧道回声", "90 / 180 / 360 ms 多次拖尾，适合隧道、走廊。", "aecho=0.8:0.9:90|180|360:0.4|0.25|0.12"),
            new("空间", "拍击延迟", "90 ms 单次短反射，人声更贴墙。", "aecho=0.9:0.9:90:0.18"),
            new("空间", "教堂长尾", "300 / 600 ms 长反射，适合回忆、空灵段落。", "aecho=0.8:0.9:300|600:0.3|0.15"),
            new("回忆", "回忆模糊", "低通 2.2 kHz + 180 Hz 以下切掉，再垫一层短尾。", "lowpass=f=2200,highpass=f=180,aecho=0.8:0.9:140|280:0.3|0.18"),
            new("回忆", "旧磁带", "高频压到 3.5 kHz，留一点 40 ms 反射。", "lowpass=f=3500,highpass=f=120,aecho=0.9:0.9:40:0.12"),
            new("场景", "水下", "低通 700 Hz + 轻微颤动 + 短尾，闷且晃。", "lowpass=f=700,highpass=f=80,vibrato=f=3.5:d=0.25,aecho=0.8:0.9:80:0.2"),
            new("场景", "电话 / 广播", "350–3200 Hz 带通，窄而薄。", "highpass=f=350,lowpass=f=3200,volume=0.9"),
            new("场景", "破喇叭", "500–4000 Hz 带通 + 软削波，粗糙失真。", "highpass=f=500,lowpass=f=4000,asoftclip=type=tanh"),
            new("变声", "夹子音", "升调约 25%，保持原时长；会连共振峰一起变。", "asetrate={rate125},atempo=0.8333,aresample=48000"),
            new("变声", "低音", "降调约 15%，保持原时长。", "asetrate={rate085},atempo=1.1765,aresample=48000"),
            new("变声", "幽灵双声", "双延迟合唱 + 短尾，声音发虚。", "chorus=0.6:0.9:50|60:0.4|0.32:0.25|0.3:0.5|0.5,aecho=0.8:0.9:120:0.2"),
            new("变声", "8-bit", "8 bit 量化 + lo-fi 混合。", "acrusher=bits=8:mix=0.6:mode=log")
        ];

        /// <summary>
        /// 图2那种单选列表弹窗：列表直接展开，点一行选中；底部只留一行当前项说明。
        /// 返回选中下标，取消返回 null。
        /// </summary>
        private async Task<int?> ShowAudioChoiceListAsync(
            string title,
            IReadOnlyList<string> options,
            IReadOnlyList<string> summaries,
            int selectedIndex)
        {
            var list = new ListView
            {
                ItemsSource = options,
                SelectionMode = ListViewSelectionMode.Single,
                SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, options.Count - 1)),
                MinWidth = 420,
                MaxHeight = 380,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var summary = new TextBlock
            {
                Text = summaries.Count == 0
                    ? string.Empty
                    : summaries[Math.Clamp(selectedIndex, 0, summaries.Count - 1)],
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(summary, summary.Text);
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex >= 0 && list.SelectedIndex < summaries.Count)
                {
                    summary.Text = summaries[list.SelectedIndex];
                    ToolTipService.SetToolTip(summary, summary.Text);
                }
            };

            var applied = await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                title,
                ToolboxDialog.BuildForm(list, summary),
                "确定",
                "取消");
            return applied && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
        }

        private async Task<AudioEffectPreset?> PickAudioEffectPresetAsync()
        {
            var names = AudioEffectPresets
                .Select(preset => $"{preset.Group} · {preset.Label}")
                .ToList();
            var summaries = AudioEffectPresets
                .Select(preset => preset.Summary)
                .ToList();
            var defaultIndex = Math.Max(0, AudioEffectPresets
                .Select((preset, index) => (preset, index))
                .FirstOrDefault(item => item.preset.Label == "房间回声").index);
            var selectedIndex = await ShowAudioChoiceListAsync(
                "声效模拟", names, summaries, defaultIndex);
            return selectedIndex is { } index && index < AudioEffectPresets.Count
                ? AudioEffectPresets[index]
                : null;
        }

        private async void BgmEchoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            var preset = await PickAudioEffectPresetAsync();
            if (preset is null)
            {
                return;
            }

            var path = _playingMusicPath;
            var tempFolder = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AudioPostProcess", Guid.NewGuid().ToString("N"));
            SetBgmBusy(true, $"正在应用{preset.Label}…");
            ShowGlobalProgress("音频后处理", Path.GetFileName(path));
            UpdateGlobalProgress("读取文件信息", 0, Path.GetFileName(path));
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            BgmEchoButton.IsReadOnly = true;
            try
            {
                var info = await ProbeAudioInfoAsync(path, progressToken);
                var ffmpeg = ResolveFfmpegPathOrNull()
                    ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");

                // 回声/变声都可能把峰值顶高：按当前口径的峰值目标压住，避免新增削波。
                var limiterLimit = _audioLevelProfile.ByLoudness
                    ? 0.89
                    : Math.Clamp(
                        Math.Pow(10, (_audioLevelProfile.TargetPeakDbtp + 0.1) / 20d), 0.2, 0.999);
                var filterSpec = preset.FilterTemplate
                    .Replace("{rate125}", Math.Round(info.SampleRate * 1.25)
                        .ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("{rate085}", Math.Round(info.SampleRate * 0.85)
                        .ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                var filter = filterSpec
                    + ",alimiter=limit="
                    + limiterLimit.ToString("0.000", CultureInfo.InvariantCulture)
                    + ":attack=5:release=50:level=false";

                Directory.CreateDirectory(tempFolder);
                var tempPath = Path.Combine(tempFolder, Path.GetFileName(path));
                UpdateGlobalProgress("写入后处理结果", 25, Path.GetFileName(path));
                await RunProcessWithProgressAsync(
                    ffmpeg,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                     "-i", path,
                     "-af", filter,
                     "-ar", "48000",
                     "-c:a", info.BitDepth > 16 ? "pcm_s24le" : "pcm_s16le",
                     tempPath],
                    info.Duration,
                    ratio => UpdateGlobalProgress(
                        $"写入后处理结果 {ratio * 100:0}%",
                        25 + Math.Clamp(ratio * 55d, 0d, 55d),
                        Path.GetFileName(path)),
                    progressToken).ConfigureAwait(true);

                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length <= 44)
                {
                    SetBgmText(BgmStatusText, "后处理失败：没有产出有效文件（原文件未改动）。");
                    CompleteGlobalProgress("后处理失败", Path.GetFileName(path));
                    return;
                }

                ReleaseBgmPlayerSource();
                if (!BackupBgmOriginal(path))
                {
                    SetBgmText(BgmStatusText, "备份初始文件失败，已中止（原文件未改动）。");
                    CompleteGlobalProgress("备份失败", Path.GetFileName(path));
                    return;
                }

                File.Copy(tempPath, path, overwrite: true);
                if (_currentAssetLibrary is not null)
                {
                    new BgmLoudnessCacheService().Remove(
                        _currentAssetLibrary.Path,
                        AudioAssetService.GetDisplayName(_playingAudioKind),
                        Path.GetFileName(path));
                }

                TouchAssetLibraryLastEditedAtIfAvailable();
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                AppendLog(LogKind.User, $"音频后处理（{preset.Label}）：{Path.GetFileName(path)}");
                CompleteGlobalProgress("后处理完成", Path.GetFileName(path));

                // 和 BGM 重命名成功后同一条：重开详情页，把底层卡片区重新藏回去。
                // 只调 LoadBgmDetailAsync 的话，RefreshCurrentAssetCategoryAsync 刚
                // SetCardsVisible(true) 的音频网格会盖到详情页上（2026-11-25 用户报的界面重叠）。
                var kind = _playingAudioKind;
                _suppressAssetLayerPush = true;
                try
                {
                    await ShowBgmDetailPageAsync(path, kind);
                }
                finally
                {
                    _suppressAssetLayerPush = false;
                }

                SetBgmText(BgmStatusText, $"已添加{preset.Label}；内容变了，建议重新检查响度。");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "音频后处理失败",
                    Path.GetFileName(path),
                    error,
                    $"音频后处理失败：{Path.GetFileName(path)}");
                CompleteGlobalProgress("后处理失败", Path.GetFileName(path));
            }
            finally
            {
                BgmEchoButton.IsReadOnly = false;
                SetBgmBusy(false);
                await HideGlobalProgressAfterDelayAsync();
                try
                {
                    if (Directory.Exists(tempFolder))
                    {
                        Directory.Delete(tempFolder, recursive: true);
                    }
                }
                catch (Exception cleanupError)
                {
                    ToolboxLog.Warn($"清理音频后处理临时目录失败：{tempFolder}", cleanupError);
                }
            }
        }

        /// <summary>用外部 SoundCraft 打开当前音频；启动/路径检查复用语音那边的同一套。</summary>
        private void BgmEditAudioButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            var editorTag = (sender as FrameworkElement)?.Tag as string;
            var editorPath = editorTag switch
            {
                "soundcraft" => SoundCraftAudioEditorPath,
                "audition" => AuditionAudioEditorPath,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(editorPath))
            {
                return;
            }

            OpenInExternalAudioEditor(_playingMusicPath, editorPath);
        }

        /// <summary>刷新「还原初始文件」这一行的可用状态与文案。</summary>
        private void RefreshBgmRestoreRow(string path)
        {
            var hasOriginal = HasBgmOriginal(path);
            BgmRestoreButton.Label = "还原初始文件";
            BgmRestoreButton.Value = hasOriginal ? "可还原" : "无初始文件";
            BgmRestoreButton.IsReadOnly = !hasOriginal;
        }

        /// <summary>
        /// 用原始版覆盖当前文件。覆盖成功后把备份删掉：
        /// 工作文件已经等于最初版，留着只会让「亮 = 规整过」这个信号失真。
        /// </summary>
        private async void BgmRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null)
            {
                return;
            }

            var path = _playingMusicPath;
            var original = GetBgmOriginalPath(path);
            if (original is null || !File.Exists(original))
            {
                return;
            }

            var confirmed = await ToolboxDialog.ConfirmAsync(
                RootGrid.XamlRoot,
                "还原初始文件",
                $"将用规整前的原始版覆盖「{Path.GetFileName(path)}」，当前规整结果会丢失。",
                "还原",
                "取消");
            if (!confirmed)
            {
                return;
            }

            try
            {
                ReleaseBgmPlayerSource();
                File.Copy(original, path, overwrite: true);
                File.Delete(original);
                AppendLog(LogKind.Info, $"已还原 BGM 初始文件：{Path.GetFileName(path)}");

                // 内容变了：响度结论作废（缓存按大小/时间自然失效），整页重新读一遍。
                await LoadBgmDetailAsync(path);
                await ReloadBgmPlayerSourceAsync(path);
                ShowFloatingTip(InfoBarSeverity.Success, "已还原初始文件", Path.GetFileName(path));
            }
            catch (Exception error)
            {
                SetBgmText(BgmStatusText, $"还原失败：{error.Message}");
                AppendLog(LogKind.Warning, $"还原 BGM 初始文件失败：{Path.GetFileName(path)}", error);
            }
        }

        private string? ResolveFfmpegPathOrNull()
        {
            var resolution = new FfmpegLocator(() => Settings.CurrentSettings.FFmpegPath).Resolve();
            return resolution.IsFound ? resolution.ExecutablePath : null;
        }

        /// <summary>ffprobe 不与 ffmpeg 同目录时退回随包路径；都没有就返回 null。</summary>
        private string? ResolveFfprobePath()
        {
            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is not null)
            {
                var candidate = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var bundled = Path.Combine(
                AppContext.BaseDirectory,
                FfmpegLocator.BundledFolderRelativePath.Replace('\\', Path.DirectorySeparatorChar),
                "ffprobe.exe");
            return File.Exists(bundled) ? bundled : null;
        }

        /// <summary>
        /// 跑 ffmpeg 并按处理时间回报进度（需要调用方加 <c>-progress pipe:1</c>）。
        ///
        /// ffmpeg 默认只在结束时给结果，长文件（5.1/250 MB）会让人盯着 0% 三十多秒。
        /// `-progress pipe:1` 会周期性往 stdout 打 key=value，其中 out_time 是已处理时长，
        /// 除以总时长就是真实百分比。注意 out_time_ms 这个字段名有历史坑：
        /// 它其实是**微秒**，所以统一优先用 out_time=HH:MM:SS.us 解析。
        /// </summary>
        private static async Task<string> RunProcessWithProgressAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan totalDuration,
            Action<double>? onProgress,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            // stderr 要整段留着：loudnorm 的 JSON 是在结束时打到 stderr 的。
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            var totalSeconds = totalDuration.TotalSeconds;
            try
            {
                while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(true) is { } line)
                {
                    if (onProgress is null || totalSeconds <= 0)
                    {
                        continue;
                    }

                    double seconds = -1;
                    if (line.StartsWith("out_time=", StringComparison.Ordinal) &&
                        TimeSpan.TryParse(line["out_time=".Length..], out var parsed))
                    {
                        seconds = parsed.TotalSeconds;
                    }
                    else if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                             double.TryParse(line["out_time_us=".Length..], NumberStyles.Float,
                                 CultureInfo.InvariantCulture, out var micro))
                    {
                        seconds = micro / 1_000_000d;
                    }

                    if (seconds >= 0)
                    {
                        onProgress(Math.Clamp(seconds / totalSeconds, 0d, 1d));
                    }
                }

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(true);
                return await stderrTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                throw;
            }
        }

        /// <summary>跑一次外部进程，返回 stdout + stderr（ffprobe/ffmpeg 的提示都在 stderr）。</summary>
        private static async Task<string> RunProcessAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(true);
                var stdout = await stdoutTask.ConfigureAwait(true);
                var stderr = await stderrTask.ConfigureAwait(true);
                // ffprobe 把结果给 stdout、warning 给 stderr；以前"有 stderr 就返回 stderr"
                // 会让一行 warning 把整段技术信息吞掉。stdout 有内容就以 stdout 为准。
                return string.IsNullOrEmpty(stdout) ? stderr : stdout;
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                throw;
            }
        }

        /// <summary>取消时把子进程杀掉：只取消读取的话 ffmpeg 会继续跑、继续占文件。</summary>
        private static void TryKillProcess(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("结束音频处理进程失败", error);
            }
        }

        private static string FormatDuration(TimeSpan duration) =>
            duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{duration.Minutes}:{duration.Seconds:00}";

        private static string FormatFileSize(long bytes) =>
            bytes >= 1024L * 1024 * 1024
                ? $"{bytes / (1024d * 1024 * 1024):0.00} GB"
                : bytes >= 1024L * 1024
                    ? $"{bytes / (1024d * 1024):0.0} MB"
                    : $"{bytes / 1024d:0} KB";

        /// <summary>ffprobe 读出来的一行信息。位深对 float 容器可能是 0，交给调用方显示「—」。</summary>
        private sealed record BgmAudioInfo(
            string? Codec,
            int SampleRate,
            int BitDepth,
            int Channels,
            TimeSpan Duration,
            long FileSize,
            long BitRate);

        private bool IsAudioNormalizing(AudioAssetKind kind)
        {
            return kind switch
            {
                AudioAssetKind.Music => _isNormalizingMusicFiles,
                AudioAssetKind.Ambient => _isNormalizingAmbientSoundFiles,
                AudioAssetKind.SoundEffect => _isNormalizingSoundEffectFiles,
                _ => false
            };
        }

        private void SetAudioNormalizing(AudioAssetKind kind, bool value)
        {
            switch (kind)
            {
                case AudioAssetKind.Music:
                    _isNormalizingMusicFiles = value;
                    break;
                case AudioAssetKind.Ambient:
                    _isNormalizingAmbientSoundFiles = value;
                    break;
                case AudioAssetKind.SoundEffect:
                    _isNormalizingSoundEffectFiles = value;
                    break;
            }
        }

        // GetDraggingAudioItem 已删：音频拖放区读"当前拖拽项"用的 getter。
        // 拖放区退休后它已无调用者，配套的三个字段也一并删除。

        // SetDraggingAudioItem 已删：音频旧网格拖拽项的写入方法（处理器删完后归零）。
        // GetDraggingAudioItem 仍保留 —— 拖放区（AudioDropZone_* 一族）还在读它，
        // 要等第 5 步随整段 Expander 一起退休。

        /// <summary>
        /// 素材号 → 列表下标；越界 / 负数 / 空列表都算"没有这个素材"。
        /// 实现收在 <see cref="StoryRowInspectorService.ResolveAssetIndex"/> —— 背景、BGM、
        /// 环境音、滤镜全走这一份，别再各写一遍（多算一格就是静默错位）。
        /// </summary>
        private static int? ResolveStoryAssetIndex(int rawIndex, int assetCount)
        {
            return StoryRowInspectorService.ResolveAssetIndex(rawIndex, assetCount);
        }

        /// <summary>
        /// 章节操作的状态提示。
        ///
        /// 【为什么只剩轻提示】原来还会写项目详情页上的 <c>ChapterInfoBar</c>，
        /// 但章节操作全部从「剧情 / 语音 / 本地化」的章节卡页触发，
        /// 那时详情页根本不在屏幕上，写它等于没写（2026-11-30 用户问「什么玩意要用」，
        /// 查下来 47 个调用点没有任何一个会让人真的看到那条 InfoBar）。
        /// 现在统一只走轻提示 —— 它是全窗口浮层，在哪一页都看得见。
        /// </summary>
        private void ShowChapterStatus(InfoBarSeverity severity, string title, string message)
        {
            ShowFloatingTip(severity, title, message);
        }

        /// <summary>
        /// 把曲目绑到素材库播放器。给了 <paramref name="shouldApply"/> 时，
        /// 等 <see cref="StorageFile.GetFileFromPathAsync"/> 回来先确认请求仍有效再落源 ——
        /// 否则连续切歌时旧请求晚到，会把播放器覆盖回上一首。
        /// </summary>
        private async Task<bool> ReloadBgmPlayerSourceAsync(string musicPath, Func<bool>? shouldApply = null)
        {
            if (!File.Exists(musicPath))
            {
                return false;
            }

            var file = await StorageFile.GetFileFromPathAsync(musicPath);
            if (shouldApply is not null && !shouldApply())
            {
                return false;
            }

            BgmPlayerElement.Source = MediaSource.CreateFromStorageFile(file);
            BgmPlayPauseButton.Content = "播放";
            return true;
        }

    }
}
