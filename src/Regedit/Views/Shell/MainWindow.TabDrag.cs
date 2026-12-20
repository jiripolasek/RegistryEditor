// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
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
        foreach (var strip in new[] { this.Tabs, this.BottomTabs })
        {
            strip.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(this.Tab_PointerMoved), true);
            strip.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(this.Tab_PointerReleased), true);
            strip.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(this.Tab_PointerCanceled), true);
            strip.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(this.Tab_PointerCaptureLost), true);
        }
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
            || args.GetCurrentPoint(surface).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || TabDragSource(args.OriginalSource) is not { DataContext: WindowTab tab, XamlRoot: { } root } item
            || !this.CanMoveTab(tab) || !GetCursorPos(out var start))
        {
            return;
        }

        // The header can be recycled when scrolling a long row during the drag.
        var strip = this.ViewModel.BottomTabs.Contains(tab) ? this.BottomTabs : this.Tabs;
        if (!strip.CapturePointer(args.Pointer))
        {
            return;
        }

        const double dragThreshold = 6;
        this._tabDrag = new TabDrag(tab, item, strip, args.Pointer, start, dragThreshold * root.RasterizationScale);
        if (this._tabDragFeedbackTimer is null)
        {
            this._tabDragFeedbackTimer = this.DispatcherQueue.CreateTimer();
            this._tabDragFeedbackTimer.Interval = TimeSpan.FromMilliseconds(16);
            this._tabDragFeedbackTimer.Tick += this.TabDragFeedback_Tick;
        }

        this._tabDragFeedbackTimer.Start();
        args.Handled = true;
    }

    private static TabViewItem? TabDragSource(object? originalSource)
    {
        for (var element = originalSource as DependencyObject; element is not null && element is not TabView;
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
            || (drag.Drop?.Scroll is null && drag.FeedbackPoint is { } previous && previous.X == point.X && previous.Y == point.Y))
        {
            return;
        }

        drag.FeedbackPoint = point;
        var local = root.CoordinateConverter.ConvertScreenToLocal(point);
        this.TabDragPreview.HorizontalOffset = local.X + 16;
        this.TabDragPreview.VerticalOffset = local.Y + 20;
        var drop = this.FindTabDrop(point, drag.Tab);
        drag.ScrollTabRow(drop.Scroll);
        if (!this.TabDragPreview.IsOpen || drag.Drop != drop)
        {
            this.TabDragPreviewAction.Text = this.DescribeTabDrop(drag.Tab, drop);
            if (drop.Indicator != drag.Drop?.Indicator)
            {
                drag.HideIndicator();
            }

            if (drop.Indicator is { } indicator)
            {
                if (drop.InsertionPoint is { } center)
                {
                    Canvas.SetLeft(indicator, Math.Max(0, center.X - indicator.Width / 2));
                    Canvas.SetTop(indicator, center.Y - indicator.Height / 2);
                }

                indicator.Visibility = Visibility.Visible;
            }

            drag.Drop = drop;
        }

        if (!this.TabDragPreview.IsOpen)
        {
            this.TabDragPreviewTitle.Text = drag.Tab.Title;
            this.TabDragPreviewIcon.FontFamily = new FontFamily(drag.Tab.IconFontFamily);
            this.TabDragPreviewIcon.Glyph = drag.Tab.Glyph;
            this.TabDragPreview.IsOpen = true;
            drag.Item.Opacity = 0.5 * drag.Opacity;
        }
    }

    private string DescribeTabDrop(WindowTab tab, TabDrop target)
    {
        if (target.Window is not { } window)
        {
            return AppStrings.TabDrop_NewWindow;
        }

        if (window != this && tab is SettingsTab && window.ViewModel.FindMatchingToolTab(tab) is not null)
        {
            return AppStrings.TabDrop_ReplaceSettings;
        }

        var (index, bottom) = target.Placement;
        var row = bottom ? window.ViewModel.BottomTabs : window.ViewModel.Tabs;
        var from = row.IndexOf(tab);
        if (from >= 0 && (index == from || index == from + 1))
        {
            return AppStrings.TabDrop_KeepPosition;
        }

        if (bottom && from < 0)
        {
            return AppStrings.TabDrop_MoveToBottomPanel;
        }

        if (index < row.Count)
        {
            return FormatTabInsertion(AppStrings.TabDrop_MoveBeforeFormat, row[index].Title);
        }

        return bottom ? FormatTabInsertion(AppStrings.TabDrop_MoveAfterFormat, row[^1].Title) : AppStrings.TabDrop_Append;
    }

    private static string FormatTabInsertion(string format, string title)
    {
        // Some languages put the direction after the title. Shorten only the title so the action stays visible.
        const int maxTitleLength = 32;
        var name = new StringInfo(title.ReplaceLineEndings(" "));
        var label = name.LengthInTextElements > maxTitleLength
            ? name.SubstringByTextElements(0, maxTitleLength).TrimEnd() + "…"
            : name.String;
        return string.Format(format, label);
    }

    private void Tab_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (this._tabDrag is not { } drag || args.Pointer.PointerId != drag.Pointer.PointerId
            || args.GetCurrentPoint(drag.Surface).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        // A release can arrive after crossing a window boundary without a routed move.
        var hasDragged = drag.UpdatePosition(out var point);
        var clicked = !drag.Started && drag.Item.IsLoaded
            && new Rect(0, 0, drag.Item.ActualWidth, drag.Item.ActualHeight).Contains(args.GetCurrentPoint(drag.Item).Position);
        this.CancelTabDrag();
        args.Handled = true;
        if (clicked)
        {
            drag.Item.Focus(FocusState.Pointer);
            if (this.ViewModel.BottomTabs.Contains(drag.Tab))
            {
                this.ViewModel.ActiveBottomTab = drag.Tab;
            }
            else if (this.ViewModel.Tabs.Contains(drag.Tab))
            {
                this.ViewModel.ActiveTab = drag.Tab;
            }
        }
        else if (hasDragged)
        {
            var target = this.FindTabDrop(point, drag.Tab);
            // Let the pointer release finish before removing its tab header from the tree.
            this.DispatcherQueue.TryEnqueue(() => this.DropTab(drag.Tab, target.Window, target.Placement, point));
        }
    }

    private void DropTab(WindowTab tab, MainWindow? destination, TabPlacement placement, PointInt32 point)
    {
        if (destination != this)
        {
            _ = this.MoveTabToWindowAsync(tab, destination, placement, point);
        }
        else if (this.CanMoveTab(tab))
        {
            this.ViewModel.PlaceTab(tab, placement);
            this.RevealActiveTab(placement.Bottom);
        }
    }

    private void RevealActiveTab(bool bottom)
    {
        // A background reorder can push the active header outside the visible strip.
        this.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (this.IsClosed)
            {
                return;
            }

            var strip = bottom ? this.BottomTabs : this.Tabs;
            var active = bottom ? this.ViewModel.ActiveBottomTab : this.ViewModel.ActiveTab;
            var index = active is null ? -1 : (bottom ? this.ViewModel.BottomTabs : this.ViewModel.Tabs).IndexOf(active);
            if (index >= 0)
            {
                strip.UpdateLayout();
                if (strip.ContainerFromIndex(index) is UIElement header)
                {
                    header.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
            }
        });
    }

    private readonly record struct TabScroll(ScrollViewer Viewer, double Step);

    private readonly record struct TabDrop(
        MainWindow? Window, TabPlacement Placement, FrameworkElement? Indicator, Point? InsertionPoint = null, TabScroll? Scroll = null);

    private TabDrop FindTabDrop(PointInt32 point, WindowTab tab)
    {
        const uint rootAncestor = 2;
        var handle = GetAncestor(WindowFromPoint(point), rootAncestor);
        foreach (var window in ((App)Application.Current).MainWindows)
        {
            if (window.Handle == handle && window.CanReceiveTab(tab))
            {
                return window.TabDropAt(point, window == this, tab);
            }
        }

        // An unclaimed drop tears off, including over other applications.
        return default;
    }

    private TabDrop TabDropAt(PointInt32 screenPoint, bool isSourceWindow, WindowTab tab)
    {
        if (this.Shell.XamlRoot is not { } root)
        {
            return default;
        }

        var point = root.CoordinateConverter.ConvertScreenToLocal(screenPoint);
        if (!new Rect(0, 0, this.Shell.ActualWidth, this.Shell.ActualHeight).Contains(point))
        {
            return default;
        }

        // A tab row that accepts this tab gets first choice of placement.
        if (MainWindowViewModel.CanDockToolTab(tab) && this.BottomPane.Visibility == Visibility.Visible)
        {
            var origin = this.BottomTabs.TransformToVisual(this.Shell).TransformPoint(default);
            if (new Rect(origin.X, origin.Y, this.BottomTabs.ActualWidth, this.BottomTabs.ActualHeight).Contains(point))
            {
                return this.TabRowDrop(this.BottomTabs, point.X, origin.X, origin.X + this.BottomTabs.ActualWidth);
            }
        }

        var top = this.Tabs.TransformToVisual(this.Shell).TransformPoint(default).Y;
        var bottom = top + this.Tabs.ActualHeight;
        if (point.Y >= bottom)
        {
            // Unclaimed content drops tear out locally or append to the other window's main row.
            return isSourceWindow
                ? default
                : new TabDrop(this, new TabPlacement(this.ViewModel.Tabs.Count), this.ContentTabDropIndicator);
        }

        var start = this.WindowIconArea.TransformToVisual(this.Shell).TransformPoint(default).X + this.WindowIconArea.ActualWidth;
        var end = this.Shell.ActualWidth - this.TitleBarDragRegion.Margin.Right;
        if (this.TabStripEnd.XamlRoot is null || point.X < start || point.X >= end || point.Y < top)
        {
            return default;
        }

        var tabsEnd = this.TabStripEnd.TransformToVisual(this.Shell).TransformPoint(default).X;
        return this.TabRowDrop(this.Tabs, point.X, start, tabsEnd);
    }

    private TabDrop TabRowDrop(TabView strip, double x, double start, double end)
    {
        var bottom = strip == this.BottomTabs;
        var count = bottom ? this.ViewModel.BottomTabs.Count : this.ViewModel.Tabs.Count;
        var centerY = strip.TransformToVisual(this.Shell).TransformPoint(default).Y + strip.ActualHeight / 2;
        var edge = start;
        var measuredViewport = false;
        TabScroll? scroll = null;
        for (var index = 0; index < count; index++)
        {
            if (strip.ContainerFromIndex(index) is not FrameworkElement { ActualWidth: > 0 } item)
            {
                continue;
            }

            if (!measuredViewport)
            {
                var bounds = this.TabHeaderBounds(item, start, end);
                (start, end) = (bounds.Start, bounds.End);
                scroll = GetTabScroll(bounds.Viewer, x, start, end);
                measuredViewport = true;
            }

            // Use the visible part of the header for both the drop index and the marker.
            var position = item.TransformToVisual(this.Shell).TransformPoint(default);
            centerY = position.Y + item.ActualHeight / 2;
            var left = Math.Max(start, position.X);
            var right = Math.Min(end, position.X + item.ActualWidth);
            if (right <= start)
            {
                continue;
            }

            if ((x < end && x < (left + right) / 2) || (left >= end && scroll is { Step: > 0 }))
            {
                return AtGap(index, Math.Min(left, end));
            }

            edge = right;
        }

        return AtGap(count, edge);

        TabDrop AtGap(int index, double boundary) =>
            new(this, new TabPlacement(index, bottom), this.TabInsertionMarker, new Point(boundary, centerY), scroll);
    }

    private (double Start, double End, ScrollViewer? Viewer) TabHeaderBounds(FrameworkElement header, double start, double end)
    {
        // Exclude the scroll buttons when the tab headers overflow.
        for (var parent = VisualTreeHelper.GetParent(header); parent is not null and not TabView; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollContentPresenter { ActualWidth: > 0 } viewport)
            {
                var left = viewport.TransformToVisual(this.Shell).TransformPoint(default).X;
                start = Math.Max(start, left);
                end = Math.Min(end, left + viewport.ActualWidth);
            }
            else if (parent is ScrollViewer viewer)
            {
                return (start, end, viewer);
            }
        }

        return (start, end, null);
    }

    private static TabScroll? GetTabScroll(ScrollViewer? viewer, double x, double start, double end)
    {
        if (viewer is not { ScrollableWidth: > 0 } || end <= start)
        {
            return null;
        }

        // Include the scroll buttons but leave the rest of the title bar and panel toolbar alone.
        const double buttonWidth = 40;
        var zone = Math.Min(36, (end - start) / 4);
        var distance = Math.Min(x - start, end - x);
        if (distance < -buttonWidth || distance >= zone)
        {
            return null;
        }

        var left = x < start + zone;
        if (left ? viewer.HorizontalOffset <= 0 : viewer.HorizontalOffset >= viewer.ScrollableWidth)
        {
            return null;
        }

        var step = 2 + 8 * (1 - Math.Max(0, distance) / zone);
        return new TabScroll(viewer, left ? -step : step);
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
        drag.HideIndicator();
        drag.Item.Opacity = drag.Opacity;
        drag.Surface.ReleasePointerCapture(drag.Pointer);
        return true;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out PointInt32 point);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(PointInt32 point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    private sealed class TabDrag(WindowTab tab, TabViewItem item, UIElement surface, Pointer pointer, PointInt32 start, double threshold)
    {
        private long _scrollStart;

        public WindowTab Tab { get; } = tab;
        public TabViewItem Item { get; } = item;
        public UIElement Surface { get; } = surface;
        public double Opacity { get; } = item.Opacity;
        public Pointer Pointer { get; } = pointer;
        public bool Started { get; private set; }
        public PointInt32? FeedbackPoint { get; set; }
        public TabDrop? Drop { get; set; }

        public void ScrollTabRow(TabScroll? scroll)
        {
            if (scroll is not { } next)
            {
                return;
            }

            var now = Environment.TickCount64;
            if (this.Drop?.Scroll is not { } previous || previous.Viewer != next.Viewer || Math.Sign(previous.Step) != Math.Sign(next.Step))
            {
                this._scrollStart = now;
                return;
            }

            // Let a quick drop near an edge land without shifting the headers.
            if (now - this._scrollStart >= 200)
            {
                var viewer = next.Viewer;
                var offset = Math.Clamp(viewer.HorizontalOffset + next.Step, 0, viewer.ScrollableWidth);
                viewer.ChangeView(offset, null, null, disableAnimation: true);
            }
        }

        public void HideIndicator()
        {
            if (this.Drop?.Indicator is { IsLoaded: true } indicator)
            {
                indicator.Visibility = Visibility.Collapsed;
            }
        }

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
