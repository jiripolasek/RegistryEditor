// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace JPSoftworks.Regedit.Controls.Conversation;

internal sealed partial class ConversationWorkingIndicator : UserControl
{
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private readonly WorkingIndicatorMotion _motion;
    private readonly Storyboard _animation;
    private readonly TextShimmer _textShimmer;
    private XamlRoot? _root;
    private string _status = string.Empty;
    private double _scale;
    private bool _isAnimating, _isWorking, _revealPending;

    public ConversationWorkingIndicator()
        : this(WorkingIndicatorMotion.RowClear)
    {
    }

    internal ConversationWorkingIndicator(WorkingIndicatorMotion motion)
    {
        this._motion = motion;
        this.InitializeComponent();
        this._textShimmer = new TextShimmer(
            (LinearGradientBrush)this.Resources["WorkingTextShimmer"], (LinearGradientBrush)this.Resources["WorkingTextReveal"]);
        this.StatusLabel.Inlines.Add(this._textShimmer.Inline);
        this._animation = new Storyboard
        {
            Duration = new Duration(TimeSpan.FromMilliseconds(motion.DurationMilliseconds)), RepeatBehavior = RepeatBehavior.Forever,
        };
        this.UpdateScale(1);
    }

    internal void SetStatus(string? text, bool isWorking)
    {
        var status = text ?? string.Empty;
        var statusChanged = this._status != status;
        if (!statusChanged && this._isWorking == isWorking)
        {
            return;
        }

        if (this._isWorking != isWorking)
        {
            this._isWorking = isWorking;
            this._revealPending = isWorking;
        }

        var active = status.Length > 0;
        if (statusChanged)
        {
            this._status = status;
            this._textShimmer.Inline.Text = status;
            AutomationProperties.SetName(this.StatusLabel, status);
            this.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }

        this.UpdateAnimation();
        if (statusChanged && active && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            FrameworkElementAutomationPeer.CreatePeerForElement(this.StatusLabel)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void Indicator_Loaded(object sender, RoutedEventArgs args)
    {
        this._settings.AnimationsEnabledChanged += this.AnimationsEnabled_Changed;
        this._settings.ColorValuesChanged += this.ColorValues_Changed;
        this._root = this.XamlRoot;
        if (this._root is { } root)
        {
            root.Changed += this.Root_Changed;
            this.UpdateScale(root.RasterizationScale);
        }

        this.UpdateAnimation();
    }

    private void Indicator_Unloaded(object sender, RoutedEventArgs args)
    {
        this._settings.AnimationsEnabledChanged -= this.AnimationsEnabled_Changed;
        this._settings.ColorValuesChanged -= this.ColorValues_Changed;
        if (this._root is { } root)
        {
            root.Changed -= this.Root_Changed;
            this._root = null;
        }

        this.SetAnimating(false);
        this._textShimmer.SetAnimating(false);
    }

    private void AnimationsEnabled_Changed(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
        this.DispatcherQueue.TryEnqueue(this.UpdateAnimation);

    private void ColorValues_Changed(UISettings sender, object? args) =>
        this.DispatcherQueue.TryEnqueue(this.UpdateAnimation);

    private void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args) =>
        this.UpdateScale(sender.RasterizationScale);

    private void UpdateScale(double scale)
    {
        if (this._scale == scale)
        {
            return;
        }

        this.SetAnimating(false);
        this._scale = scale;
        var geometry = WorkingIndicatorGeometry.AtScale(scale);
        this.Mark.Width = this.Mark.Height = geometry.Size;
        this.Mark.Clip = new RectangleGeometry { Rect = new Rect(0, 0, geometry.Size, geometry.Size) };
        this._animation.Children.Clear();
        this.Mark.Children.Clear();
        foreach (var track in this._motion.Tracks)
        {
            this.AddBlock(track, geometry);
        }

        this.UpdateAnimation();
    }

    private void UpdateAnimation()
    {
        var animate = this.IsLoaded && this.Visibility == Visibility.Visible && this._settings.AnimationsEnabled;
        this.SetAnimating(animate);
        this._textShimmer.SetAnimating(animate && this._isWorking && !this._accessibility.HighContrast, this._revealPending);
        if (this.IsLoaded)
        {
            this._revealPending = false;
        }
    }

    private void SetAnimating(bool animate)
    {
        if (animate == this._isAnimating)
        {
            return;
        }

        this._isAnimating = animate;
        if (animate)
        {
            this._animation.Begin();
        }
        else
        {
            this._animation.Stop();
        }
    }

    private void AddBlock(WorkingBlockFrame[] frames, WorkingIndicatorGeometry geometry)
    {
        var initial = frames[0];
        var block = new Rectangle
        {
            Style = (Style)this.Resources["WorkingBlockStyle"],
            Width = geometry.BlockSize,
            Height = geometry.BlockSize,
            StrokeThickness = geometry.StrokeThickness,
            Opacity = initial.Opacity,
            RenderTransform = new CompositeTransform
            {
                CenterX = geometry.BlockSize / 2,
                CenterY = geometry.BlockSize / 2,
                TranslateX = geometry.Coordinate(initial.Column),
                TranslateY = geometry.Coordinate(initial.Row),
                Rotation = initial.Rotation,
            },
        };
        this.Mark.Children.Add(block);

        this.AddKeyFrames(
            block, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", frames, frame => geometry.Coordinate(frame.Column));
        this.AddKeyFrames(
            block, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)", frames, frame => geometry.Coordinate(frame.Row));
        this.AddKeyFrames(block, "(UIElement.RenderTransform).(CompositeTransform.Rotation)", frames, static frame => frame.Rotation);
        this.AddKeyFrames(block, nameof(Opacity), frames, static frame => frame.Opacity);
    }

    private void AddKeyFrames(Rectangle target, string property, WorkingBlockFrame[] frames, Func<WorkingBlockFrame, double> valueFor)
    {
        var initial = valueFor(frames[0]);
        if (frames.All(frame => valueFor(frame) == initial))
        {
            return;
        }

        var animation = new DoubleAnimationUsingKeyFrames();
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        foreach (var frame in frames)
        {
            animation.KeyFrames.Add(
                new LinearDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(frame.Milliseconds)), Value = valueFor(frame),
                });
        }

        this._animation.Children.Add(animation);
    }
}
