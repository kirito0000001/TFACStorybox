using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace GalExcleTools.Views;

/// <summary>
/// 内容层的切换动画：前进从右侧、后退从左侧滑入并淡入（28px / 220ms / EaseOut）。
/// 只改合成变换，不切换可见性，也不读取业务状态。
/// </summary>
internal static class LayerSlideAnimation
{
    private const float SlideOffset = 28f;
    private const double DurationMilliseconds = 220;
    private const float StartOpacity = 0.82f;

    public static void Play(FrameworkElement? element, bool forward)
    {
        if (element is null || element.Visibility != Visibility.Visible)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.1f, 0.9f),
            new Vector2(0.2f, 1f));
        var duration = TimeSpan.FromMilliseconds(DurationMilliseconds);

        visual.Offset = new Vector3(forward ? SlideOffset : -SlideOffset, 0f, 0f);
        visual.Opacity = StartOpacity;

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1f, Vector3.Zero, easing);
        slide.Duration = duration;
        visual.StartAnimation("Offset", slide);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 1f, easing);
        fade.Duration = duration;
        visual.StartAnimation("Opacity", fade);
    }
}
