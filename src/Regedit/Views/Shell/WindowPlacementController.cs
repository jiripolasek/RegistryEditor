// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using JPSoftworks.Regedit.Infrastructure.Interop;
using JPSoftworks.Regedit.Models.Settings;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace JPSoftworks.Regedit.Views.Shell;

internal sealed class WindowPlacementController
{
    private readonly AppWindow _window;
    private readonly nint _handle;
    private WindowPlacement _normal;

    private double Scale
    {
        get
        {
            var dpi = WindowPlacementNative.GetDpiForWindow(this._handle);
            return dpi > 0 ? dpi / 96d : 1;
        }
    }

    internal WindowPlacementController(AppWindow window, nint handle, WindowPlacement? saved, PointInt32? position)
    {
        this._window = window;
        this._handle = handle;
        var area = position is { } point
            ? DisplayArea.GetFromPoint(point, DisplayAreaFallback.Nearest)
            : saved is { IsValid: true }
                ? DisplayArea.GetFromRect(Rect(saved.Bounds), DisplayAreaFallback.Nearest)
                : DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Primary);
        var work = ScreenWorkArea(area);
        // Keep the hidden window wholly on the destination display when sampling its DPI.
        var size = window.Size;
        window.MoveAndResize(new RectInt32(work.X, work.Y, Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height)));
        var scale = this.Scale;
        saved = saved is { IsValid: true }
            ? saved
            : new WindowPlacement(new WindowBounds(work.X + 40, work.Y + 40, (int)(1380 * scale), (int)(900 * scale)), work, scale);
        var restored = saved.Restore(work, scale, position is { } origin ? (origin.X, origin.Y) : null);
        window.MoveAndResize(Rect(restored));
        var maximized = position is null && saved.Maximized;
        this._normal = new WindowPlacement(restored, work, scale, maximized);
        if (maximized)
        {
            var presenter = OverlappedPresenter.Create();
            window.SetPresenter(presenter);
            presenter.Maximize();
        }
    }

    internal void MoveToDropPoint(PointInt32 position)
    {
        var saved = this.Capture();
        var work = ScreenWorkArea(DisplayArea.GetFromPoint(position, DisplayAreaFallback.Nearest));
        if (this._window.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored } presenter)
        {
            presenter.Restore();
        }

        var origin = (position.X, position.Y);
        var scale = this.Scale;
        var bounds = saved.Restore(work, scale, origin, enforceMinimumSize: false);
        this._window.MoveAndResize(Rect(bounds));

        var targetScale = this.Scale;
        if (targetScale != scale)
        {
            bounds = saved.Restore(work, targetScale, origin, enforceMinimumSize: false);
            this._window.MoveAndResize(Rect(bounds));
        }

        this._normal = new WindowPlacement(bounds, work, targetScale);
    }

    internal WindowPlacement Capture()
    {
        var placement = new WindowPlacementNative.Placement { Length = (uint)Marshal.SizeOf<WindowPlacementNative.Placement>() };
        if (WindowPlacementNative.GetWindowPlacement(this._handle, ref placement) == 0)
        {
            return this._normal;
        }

        var area = DisplayArea.GetFromWindowId(this._window.Id, DisplayAreaFallback.Nearest);
        var work = ScreenWorkArea(area);
        var screen = area.OuterBounds;
        // A top-level window's restore rectangle uses workspace coordinates, including while maximized.
        var bounds = new WindowBounds(
            placement.Left + work.X - screen.X, placement.Top + work.Y - screen.Y, placement.Right - placement.Left,
            placement.Bottom - placement.Top);
        if (bounds.IsValid)
        {
            var maximized = placement.ShowCommand == WindowPlacementNative.ShowMaximized
                            || placement.ShowCommand == WindowPlacementNative.ShowMinimized
                            && (placement.Flags & WindowPlacementNative.RestoreToMaximized) != 0;
            this._normal = new WindowPlacement(bounds, work, this.Scale, maximized);
        }

        return this._normal;
    }

    private static WindowBounds ScreenWorkArea(DisplayArea area)
    {
        var display = area.OuterBounds;
        var work = area.WorkArea;
        return new WindowBounds(display.X + work.X, display.Y + work.Y, work.Width, work.Height);
    }

    private static RectInt32 Rect(WindowBounds bounds)
    {
        return new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}
