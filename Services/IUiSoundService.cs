namespace GalExcleTools.Services;

public enum UiSoundKind
{
    Positive,
    Negative,
    Selection
}

public interface IUiSoundService
{
    bool IsEnabled { get; set; }

    /// <summary>0~1 的全局音量（音频合成器：主音量 × 系统音效）。</summary>
    double Volume { get; set; }

    void Play(UiSoundKind kind);
}
