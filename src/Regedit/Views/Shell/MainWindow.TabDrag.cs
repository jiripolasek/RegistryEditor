// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using JPSoftworks.Regedit.ViewModels.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow
{
    private TabDrag? _tabDrag;
    private DispatcherQueueTimer? _tabDragFeedbackTimer;

    private void RegisterTabDragInput()
    {
        this.Tabs.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(this.Tab_PointerMoved), true);
        this.Tabs.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(this.Tab_PointerReleased), true);
        this.Tabs.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(this.Tab_PointerCanceled), true);
        this.Tabs.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(this.Tab_PointerCaptureLost), true);
    }

    private void TabDragItem_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is TabViewItem item && VisualTreeHelper.GetChildrenCount(item) > 0
            && VisualTreeHelper.GetChild(item, 0) is UIElement surface)
        {
            // Handle the press inside the tab template before the tab item starts reordering.
            var pressed = new PointerEventHandler(this.Tab_PointerPressed);
            surface.RemoveHandler(UIElement.PointerPressedEvent, pressed);
            surface.AddHandler(UIElement.PointerPressedEvent, pressed, true);
        }
    }

    private void Tab_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is not null || sender is not UIElement surface || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse
            || args.GetCurrentPoint(this.Tabs).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || this.TabDragSource(args.OriginalSource) is not { DataContext: BrowserTab tab, XamlRoot: { } root } item
            || !this.ViewModel.CanMoveBrowserTab(tab) || !GetCursorPos(out var start) || !surface.CapturePointer(args.Pointer))
        {
            return;
        }

        const double dragThreshold = 6;
        this._tabDrag = new TabDrag(tab, item, surface, args.Pointer, start, dragThreshold * root.RasterizationScale);
        if (this._tabDragFeedbackTimer is null)
        {
            this._tabDragFeedbackTimer = this.DispatcherQueue.CreateTimer();
            this._tabDragFeedbackTimer.Interval = TimeSpan.FromMilliseconds(16);
            this._tabDragFeedbackTimer.Tick += this.TabDragFeedback_Tick;
        }

        this._tabDragFeedbackTimer.Start();
        args.Handled = true;
    }

    private TabViewItem? TabDragSource(object? originalSource)
    {
        for (var element = originalSource as DependencyObject; element is not null && element != this.Tabs;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase)
            {
                break;
            }

            if (element is TabViewItem item)
            {
                return item;
            }
        }

        return null;
    }

    private void Tab_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is { } drag && args.Pointer.PointerId == drag.Pointer.PointerId)
        {
            args.Handled = true;
        }
    }

    private void TabDragFeedback_Tick(DispatcherQueueTimer sender, object args)
    {
        // Routed mouse moves can stop when the pointer crosses a window boundary.
        if (this._tabDrag is not { } drag || this.Shell.XamlRoot is not { } root || !drag.UpdatePosition(out var point)
            || (drag.FeedbackPoint is { } previous && previous.X == point.X && previous.Y == point.Y))
        {
            return;
        }

        drag.FeedbackPoint = point;
        var local = root.CoordinateConverter.ConvertScreenToLocal(point);
        this.TabDragPreview.HorizontalOffset = local.X + 16;
        this.TabDragPreview.VerticalOffset = local.Y + 20;
        if (!this.TabDragPreview.IsOpen)
        {
            this.TabDragPreviewTitle.Text = drag.Tab.Title;
            this.TabDragPreviewIcon.Glyph = drag.Tab.Glyph;
            this.TabDragPreview.IsOpen = true;
            drag.Item.Opacity = 0.5 * drag.Opacity;
        }

        var target = this.FindTabDrop(point, drag.Tab)?.Window;
        if (target != drag.Target)
        {
            HideTabDropIndicator(drag.Target);
            drag.Target = target;
            if (target is not null)
            {
                target.TabDropIndicator.Visibility = Visibility.Visible;
            }
        }
    }

    private void Tab_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is not { } drag || args.Pointer.PointerId != drag.Pointer.PointerId
            || args.GetCurrentPoint(drag.Item).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        var itemPoint = args.GetCurrentPoint(drag.Item).Position;
        // A release can arrive after crossing a window boundary without a routed move.
        var hasDragged = drag.UpdatePosition(out var point);
        this.CancelTabDrag();
        var drop = hasDragged ? this.FindTabDrop(point, drag.Tab) : null;
        args.Handled = true;
        if (!drag.Started && new Rect(0, 0, drag.Item.ActualWidth, drag.Item.ActualHeight).Contains(itemPoint))
        {
            drag.Item.Focus(FocusState.Pointer);
            this.ViewModel.ActiveTab = drag.Tab;
        }
        else if (drop is { } target)
        {
            // Let the pointer release finish before removing its tab header from the tree.
            this.DispatcherQueue.TryEnqueue(() => this.DropRegistryTab(drag.Tab, target.Window, target.Index, point));
        }
    }

    private void DropRegistryTab(BrowserTab tab, MainWindow? destination, int index, PointInt32 point)
    {
        if (destination != this)
        {
            _ = this.MoveTabToWindowAsync(tab, destination, index, point);
        }
        else if (this.ViewModel.CanMoveBrowserTab(tab))
        {
            var from = this.ViewModel.Tabs.IndexOf(tab);
            var to = Math.Clamp(index > from ? index - 1 : index, 0, this.ViewModel.Tabs.Count - 1);
            if (to != from)
            {
                this.ViewModel.Tabs.Move(from, to);
            }
        }
    }

    private (MainWindow? Window, int Index)? FindTabDrop(PointInt32 point, BrowserTab tab)
    {
        const uint rootAncestor = 2;
        var handle = GetAncestor(WindowFromPoint(point), rootAncestor);
        foreach (var window in ((App)Application.Current).MainWindows)
        {
            if (window.Handle == handle && window.CanReceiveTab(tab))
            {
                return window.TabDropAt(point, window == this);
            }
        }

        // A desktop drop uses the same new-window destination as the tab menu.
        return handle != 0 && handle == GetShellWindow() ? (null, 0) : null;
    }

    private (MainWindow? Window, int Index)? TabDropAt(PointInt32 screenPoint, bool isSourceWindow)
    {
        if (this.Shell.XamlRoot is not { } root || this.TabStripEnd.XamlRoot is null)
        {
            return null;
        }

        var point = root.CoordinateConverter.ConvertScreenToLocal(screenPoint);
        var top = this.Tabs.TransformToVisual(this.Shell).TransformPoint(default).Y;
        var bottom = top + this.Tabs.ActualHeight;
        if (isSourceWindow && point.Y >= bottom && new Rect(0, 0, this.Shell.ActualWidth, this.Shell.ActualHeight).Contains(point))
        {
            return (null, 0);
        }

        var start = this.WindowIconArea.TransformToVisual(this.Shell).TransformPoint(default).X + this.WindowIconArea.ActualWidth;
        var end = this.Shell.ActualWidth - this.TitleBarDragRegion.Margin.Right;
        if (point.X < start || point.X >= end || point.Y < top || point.Y >= bottom)
        {
            return null;
        }

        if (point.X >= this.TabStripEnd.TransformToVisual(this.Shell).TransformPoint(default).X)
        {
            return (this, this.ViewModel.Tabs.Count);
        }

        for (var index = 0; index < this.ViewModel.Tabs.Count; index++)
        {
            if (this.Tabs.ContainerFromIndex(index) is FrameworkElement { ActualWidth: > 0 } item
                && point.X < item.TransformToVisual(this.Shell).TransformPoint(default).X + item.ActualWidth / 2)
            {
                return (this, index);
            }
        }

        return (this, this.ViewModel.Tabs.Count);
    }

    private void Tab_PointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is { } drag && args.Pointer.PointerId == drag.Pointer.PointerId)
        {
            this.CancelTabDrag();
        }
    }

    private void Tab_PointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is { } drag && args.Pointer.PointerId == drag.Pointer.PointerId)
        {
            // The tab item can release capture before PointerReleased reaches the tab strip.
            this.DispatcherQueue.TryEnqueue(() =>
            {
                if (this._tabDrag == drag)
                {
                    this.CancelTabDrag();
                }
            });
        }
    }

    private bool CancelTabDrag()
    {
        if (this._tabDrag is not { } drag)
        {
            return false;
        }

        this._tabDrag = null;
        this._tabDragFeedbackTimer?.Stop();
        this.TabDragPreview.IsOpen = false;
        HideTabDropIndicator(drag.Target);
        drag.Item.Opacity = drag.Opacity;
        drag.Surface.ReleasePointerCapture(drag.Pointer);
        return true;
    }

    private static void HideTabDropIndicator(MainWindow? window)
    {
        if (window is { IsClosed: false })
        {
            window.TabDropIndicator.Visibility = Visibility.Collapsed;
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out PointInt32 point);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(PointInt32 point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    private sealed class TabDrag(BrowserTab tab, TabViewItem item, UIElement surface, Pointer pointer, PointInt32 start, double threshold)
    {
        public BrowserTab Tab { get; } = tab;
        public TabViewItem Item { get; } = item;
        public UIElement Surface { get; } = surface;
        public double Opacity { get; } = item.Opacity;
        public Pointer Pointer { get; } = pointer;
        public bool Started { get; private set; }
        public PointInt32? FeedbackPoint { get; set; }
        public MainWindow? Target { get; set; }

        public bool UpdatePosition(out PointInt32 point)
        {
            if (!GetCursorPos(out point))
            {
                return false;
            }

            this.Started |= Math.Abs(point.X - start.X) >= threshold || Math.Abs(point.Y - start.Y) >= threshold;
            return this.Started;
        }
    }
}
