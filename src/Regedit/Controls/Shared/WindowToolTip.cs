// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace JPSoftworks.Regedit.Controls.Shared;

public sealed partial class WindowToolTip : DependencyObject
{
    // The x:Bind diagnostics generator would use the same field for an attached Text property and TextBlock.Text.
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached(
        "Hint", typeof(string), typeof(WindowToolTip), new PropertyMetadata(null, HintChanged));

    private readonly UISettings _settings = new();
    private readonly DispatcherTimer _timer = new();
    private readonly ToolTip _tip = new() { IsTabStop = false, IsHitTestVisible = false };
    private readonly Popup _popup = new()
    {
        ShouldConstrainToRootBounds = true,
        DesiredPlacement = PopupPlacementMode.Bottom,
        IsHitTestVisible = false
    };
    private FrameworkElement? _owner;

    internal WindowToolTip(Window window, Panel root)
    {
        // WinUI's automatic ToolTip allocates a new windowed popup on every open.
        this._popup.Child = this._tip;
        root.Children.Add(this._popup);
        this._timer.Tick += this.Tick;
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(this.PointerMoved), true);
        root.AddHandler(UIElement.HoldingEvent, new HoldingEventHandler((_, e) =>
        {
            if (e.HoldingState == HoldingState.Started)
            {
                this.Schedule(e.OriginalSource);
            }
        }), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => this.Dismiss()), true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => this.Dismiss()), true);
        root.PointerExited += (_, _) => this.Dismiss();
        root.GotFocus += (_, e) => this.Schedule(
            e.OriginalSource is UIElement { FocusState: FocusState.Keyboard } ? e.OriginalSource : null);
        root.LostFocus += (_, _) => this.Dismiss();
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                this.Dismiss();
            }
        };
        window.Closed += (_, _) => this.Dismiss();
    }

    public static string? GetHint(DependencyObject target) => (string?)target.GetValue(HintProperty);

    public static void SetHint(DependencyObject target, string? value) => target.SetValue(HintProperty, value);

    private static void HintChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is TabViewItem tab && args.OldValue is null)
        {
            tab.Loaded -= TabLoaded;
            tab.Loaded += TabLoaded;
        }
    }

    private static void TabLoaded(object sender, RoutedEventArgs args)
    {
        var tab = (TabViewItem)sender;
        // TabViewItem installs its own header and localized close-button tips when it applies its template.
        ToolTipService.SetToolTip(tab, null);
        UseButtonTip(tab, "CloseButton");
    }

    internal static void UseButtonTip(Control tab, string name)
    {
        if (VisualTreeHelper.GetChildrenCount(tab) == 0 || VisualTreeHelper.GetChild(tab, 0) is not FrameworkElement template
            || template.FindName(name) is not Button button)
        {
            return;
        }

        var content = ToolTipService.GetToolTip(button);
        if ((content is ToolTip tip ? tip.Content : content) is string text)
        {
            SetHint(button, text);
            AutomationProperties.SetHelpText(button, text);
            ToolTipService.SetToolTip(button, null);
        }
    }

    private void PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch && !args.Pointer.IsInContact)
        {
            this.Schedule(args.OriginalSource);
        }
    }

    private void Schedule(object? source)
    {
        FrameworkElement? owner = null;
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && !string.IsNullOrEmpty(GetHint(element)))
            {
                owner = element;
                break;
            }

            if (ToolTipService.GetToolTip(node) is not null)
            {
                break;
            }
        }

        if (owner == this._owner)
        {
            return;
        }

        this.Dismiss();
        if (owner is not null)
        {
            this._owner = owner;
            owner.Unloaded += this.OwnerUnloaded;
            this._timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1u, this._settings.MouseHoverTime));
            this._timer.Start();
        }
    }

    private void OwnerUnloaded(object sender, RoutedEventArgs args) => this.Dismiss();

    private void Tick(object? sender, object args)
    {
        this._timer.Stop();
        if (this._popup.IsOpen || this._owner is not { IsLoaded: true } owner || GetHint(owner) is not { Length: > 0 } text)
        {
            this.Dismiss();
            return;
        }

        this._tip.Content = text;
        AutomationProperties.SetName(this._tip, text);
        this._popup.PlacementTarget = owner;
        this._popup.IsOpen = true;
        this._tip.ApplyTemplate();
        VisualStateManager.GoToState(this._tip, "Opened", false);
        FrameworkElementAutomationPeer.CreatePeerForElement(this._tip)?.RaiseAutomationEvent(AutomationEvents.ToolTipOpened);
        this._timer.Interval = TimeSpan.FromSeconds(Math.Max(1u, this._settings.MessageDuration));
        this._timer.Start();
    }

    private void Dismiss()
    {
        this._timer.Stop();
        if (this._popup.IsOpen)
        {
            FrameworkElementAutomationPeer.FromElement(this._tip)?.RaiseAutomationEvent(AutomationEvents.ToolTipClosed);
            this._popup.IsOpen = false;
        }

        this._popup.PlacementTarget = null;
        this._tip.Content = null;
        if (this._owner is { } owner)
        {
            owner.Unloaded -= this.OwnerUnloaded;
            this._owner = null;
        }
    }
}
