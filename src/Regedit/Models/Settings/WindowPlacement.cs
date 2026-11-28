// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Settings;

public sealed record WindowPlacement(WindowBounds Bounds, WindowBounds WorkArea, double Scale = 1, bool Maximized = false)
{
    internal bool IsValid => this.Bounds is { IsValid: true }
                             && this.WorkArea is { IsValid: true }
                             && double.IsFinite(this.Scale)
                             && this.Scale is >= 0.5 and <= 8;

    internal WindowBounds Restore(WindowBounds workArea, double scale, (int X, int Y)? position = null, bool enforceMinimumSize = true)
    {
        var ratio = scale / this.Scale;
        var minimumWidth = Math.Min(enforceMinimumSize ? 640 * scale : 1, workArea.Width);
        var minimumHeight = Math.Min(enforceMinimumSize ? 480 * scale : 1, workArea.Height);
        var width = (int)Math.Clamp(Math.Round(this.Bounds.Width * ratio), minimumWidth, workArea.Width);
        var height = (int)Math.Clamp(Math.Round(this.Bounds.Height * ratio), minimumHeight, workArea.Height);
        var x = (int)Math.Clamp(
            position?.X ?? Math.Round(workArea.X + (this.Bounds.X - this.WorkArea.X) * ratio),
            workArea.X, (double)workArea.X + workArea.Width - width);
        var y = (int)Math.Clamp(
            position?.Y ?? Math.Round(workArea.Y + (this.Bounds.Y - this.WorkArea.Y) * ratio),
            workArea.Y, (double)workArea.Y + workArea.Height - height);
        return new WindowBounds(x, y, width, height);
    }
}
