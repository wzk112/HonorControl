using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace HonorControl;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private int _noticeRevision;

    // In-app messages stay open for three seconds, then slide up and fade out.
    private void StartNoticeAutoDismiss()
    {
        _noticeRevision++;
        _noticeTimer.Stop();
        ResetNoticeVisual();
        _noticeTimer.Start();
    }

    private void ResetNoticeVisual()
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(NoticeHost, true);
            var visual = ElementCompositionPreview.GetElementVisual(NoticeHost);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
        catch { } // The message is still readable without the fade; never fail the caller.
    }

    private async void DismissNotice()
    {
        _noticeTimer.Stop();
        if (_closing || !Notice.IsOpen) return;
        int revision = _noticeRevision;
        try
        {
            if (!_animationSettings.AnimationsEnabled) { Notice.IsOpen = false; return; }
            ElementCompositionPreview.SetIsTranslationEnabled(NoticeHost, true);
            var visual = ElementCompositionPreview.GetElementVisual(NoticeHost);
            var compositor = visual.Compositor;
            using var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(.4f, 0), new Vector2(1, 1));
            using var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, 1);
            opacity.InsertKeyFrame(1, 0, easing);
            opacity.Duration = TimeSpan.FromMilliseconds(220);
            using var translation = compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0, Vector3.Zero);
            translation.InsertKeyFrame(1, new Vector3(0, -24, 0), easing);
            translation.Duration = TimeSpan.FromMilliseconds(220);
            visual.StartAnimation("Opacity", opacity);
            visual.StartAnimation("Translation", translation);
            await Task.Delay(220);
            if (_closing || revision != _noticeRevision) return;
            // Keep the faded visual until the next message resets it, so the
            // InfoBar's own close animation cannot flash the text back.
            Notice.IsOpen = false;
        }
        catch (Exception ex) { Notice.IsOpen = false; Log(Friendly(ex)); }
    }
}