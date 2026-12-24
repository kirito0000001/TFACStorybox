using GalExcleTools.Controls;

namespace GalExcleTools;

/// <summary>
/// 「工具箱」的壳接线（2026-12-12）。
///
/// 现在只有一个工具：音频规整。页面自己管 UI 与流程，宿主只提供它拿不到的能力 ——
/// ffmpeg 定位（含"找不到就弹设置提示"）、底部全局进度、TipToast、Log。
/// 以后工具箱再加工具时，在这个分部里加对应的 Show 方法，不要把别的接口塞进同一个分部。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>打开工具箱（音频规整页）。</summary>
    private void ShowAudioToolPage()
    {
        // 依赖注入只在每次进入时做一遍：页面是常驻控件，回调指向当前窗口的方法。
        AudioNormalizePage.HostWindow = this;
        AudioNormalizePage.ResolveFfmpegPathAsync = ResolveFfmpegPathAsync;
        AudioNormalizePage.ShowProgress = (title, detail) => ShowGlobalProgress(title, detail);
        AudioNormalizePage.UpdateProgress = (stage, fraction, detail) =>
            UpdateGlobalProgress(stage, fraction, detail);
        AudioNormalizePage.CompleteProgress = (title, detail) => CompleteGlobalProgress(title, detail);
        // 这个方法带可选参数（延迟毫秒），直接当方法组赋给 Func<Task> 编译器不认（CS0123），
        // 用 lambda 包一层。
        AudioNormalizePage.HideProgressAsync = () => HideGlobalProgressAfterDelayAsync();
        AudioNormalizePage.ProgressToken = GetGlobalProgressCancellationToken;
        AudioNormalizePage.ShowTip = (severity, title, message) =>
            ShowFloatingTip(severity, title, message);
        AudioNormalizePage.Log = (kind, message, error) => AppendLog(kind, message, error);
        if (_currentProject is not null)
        {
            LoadVoiceFileLocks(_currentProject);
        }
        else
        {
            _lockedVoiceFiles.Clear();
        }
        AudioNormalizePage.IsFileLocked = path => _currentProject is not null && IsVoiceFileLocked(path);

        ShowShellPage(AudioNormalizePage, ToolboxNavItem);
        PlayPageEntrance(AudioNormalizePage);
    }
}
