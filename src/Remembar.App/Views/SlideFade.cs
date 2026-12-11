using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;

namespace Remembar.App.Views;

/// <summary>
/// The main window's page change: the new page slides a short way in and fades up while the old one fades out, both
/// the same direction. Forward (opening a task, a tab to the right) moves left; back moves right, so going back
/// looks like going back. Short and small on purpose: enough to see that you moved, not a slideshow.
/// </summary>
/// <remarks>Built like Avalonia's <c>PageSlide</c>: the two presenters are animated, and the old one is hidden when it's
/// done. A navigation mid-transition cancels this one; the next starts from wherever the pages are.</remarks>
internal sealed class SlideFade : IPageTransition
{
    private static readonly TimeSpan InDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan OutDuration = TimeSpan.FromMilliseconds(140);
    private const double Offset = 36;

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        double direction = forward ? 1 : -1;
        var running = new List<Task>();

        // The old page drifts half the distance the new one travels, and is gone sooner.
        if (from is not null)
            running.Add(Animation(OutDuration, new CubicEaseIn(), 0, -direction * Offset / 2, 1, 0).RunAsync(from, cancellationToken));
        if (to is not null)
        {
            to.IsVisible = true;
            running.Add(Animation(InDuration, new CubicEaseOut(), direction * Offset, 0, 0, 1).RunAsync(to, cancellationToken));
        }

        await Task.WhenAll(running);
        if (from is not null && !cancellationToken.IsCancellationRequested) from.IsVisible = false;
    }

    private static Animation Animation(TimeSpan duration, Easing easing, double x0, double x1, double o0, double o1)
    {
        return new Animation
        {
            Duration = duration,
            Easing = easing,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters = { new Setter(TranslateTransform.XProperty, x0), new Setter(Visual.OpacityProperty, o0) },
                },
                new KeyFrame
                {
                    Cue = new Cue(1),
                    Setters = { new Setter(TranslateTransform.XProperty, x1), new Setter(Visual.OpacityProperty, o1) },
                },
            },
        };
    }
}
