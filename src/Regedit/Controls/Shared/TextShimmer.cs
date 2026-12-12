// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace JPSoftworks.Regedit.Controls.Shared;

internal sealed class TextShimmer
{
    private readonly LinearGradientBrush _brush;
    private readonly Storyboard _animation;
    private readonly (LinearGradientBrush Brush, Storyboard Animation)? _reveal;
    private bool _isAnimating;

    internal Run Inline { get; } = new();

    internal TextShimmer(LinearGradientBrush brush, LinearGradientBrush? revealBrush = null)
    {
        this._brush = brush;
        this._animation = CreateSweep(brush, bandWidth: 0.68, travelMilliseconds: 1440, durationMilliseconds: 1760);
        this._animation.RepeatBehavior = RepeatBehavior.Forever;
        if (revealBrush is not null)
        {
            var reveal = CreateSweep(revealBrush, bandWidth: 0.46, travelMilliseconds: 440, durationMilliseconds: 440);
            reveal.Completed += this.Reveal_Completed;
            this._reveal = (revealBrush, reveal);
        }
    }

    internal void SetAnimating(bool animate, bool revealOnStart = false)
    {
        if (this._isAnimating == animate)
        {
            return;
        }

        this._isAnimating = animate;
        if (!animate)
        {
            this._reveal?.Animation.Stop();
            this._animation.Stop();
            this.Inline.ClearValue(TextElement.ForegroundProperty);
        }
        else if (revealOnStart && this._reveal is { } reveal)
        {
            this.Inline.Foreground = reveal.Brush;
            reveal.Animation.Begin();
        }
        else
        {
            this.BeginShimmer();
        }
    }

    private void Reveal_Completed(object? sender, object args)
    {
        if (this._isAnimating)
        {
            this.BeginShimmer();
        }
    }

    private void BeginShimmer()
    {
        this.Inline.Foreground = this._brush;
        this._animation.Begin();
    }

    private static Storyboard CreateSweep(LinearGradientBrush brush, double bandWidth, int travelMilliseconds, int durationMilliseconds)
    {
        var offset = new TranslateTransform { X = -bandWidth };
        brush.StartPoint = new Point(0, 0.5);
        brush.EndPoint = new Point(bandWidth, 0.5);
        brush.RelativeTransform = offset;

        var sweep = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
        Storyboard.SetTarget(sweep, offset);
        Storyboard.SetTargetProperty(sweep, nameof(TranslateTransform.X));
        sweep.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = -bandWidth });
        sweep.KeyFrames.Add(
            new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(travelMilliseconds)), Value = 1 });
        return new Storyboard { Duration = new Duration(TimeSpan.FromMilliseconds(durationMilliseconds)), Children = { sweep } };
    }
}
