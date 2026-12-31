// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using JPSoftworks.Regedit.Controls.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace JPSoftworks.ColumnList.Sample;

internal static class CommandIconChecks
{
    internal static async Task RunAsync(Window window, string output)
    {
        var passed = new List<string>();
        string? failure = null;
        try
        {
            await RunAsync(
                window, (condition, name) =>
                {
                    if (!condition)
                    {
                        throw new InvalidOperationException(name);
                    }

                    passed.Add(name);
                });
        }
        catch (Exception ex)
        {
            failure = ex.ToString();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var stream = File.Create(output);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteStartArray("passed");
        foreach (var name in passed)
        {
            writer.WriteStringValue(name);
        }

        writer.WriteEndArray();
        writer.WriteString("failure", failure);
        writer.WriteEndObject();
        Environment.ExitCode = failure is null ? 0 : 1;
    }

    private static bool IsToolbarGray(Brush brush) =>
        brush is SolidColorBrush { Color: { A: 255, R: 0x55, G: 0x55, B: 0x55 } };

    internal static async Task RunAsync(Window window, Action<bool, string> check)
    {
        var original = window.Content;
        var panel = new StackPanel();
        var bar = new CommandBar { Width = 800, DefaultLabelPosition = CommandBarDefaultLabelPosition.Right };
        for (var index = 0; index < 5; index++)
        {
            bar.PrimaryCommands.Add(new AppBarButton { Label = $"Command {index}", Width = 100 });
        }

        var icon = new CommandIcon { Symbol = Symbol.Copy };
        var host = new AppBarButton { Label = "Owned icon", Width = 140, Icon = icon };
        icon.SetHost(host);
        bar.PrimaryCommands.Add(host);
        panel.Children.Add(bar);
        window.Content = panel;
        var accent = new AccessibilitySettings().HighContrast ? null : (Style)Application.Current.Resources["CommandIconAccentStyle"];
        try
        {
            await WaitAsync(() => icon.IsLoaded);
            await CheckArtworkAsync(panel, check);
            await CheckMenuAsync(panel, check);
            panel.RequestedTheme = ElementTheme.Light;
            await WaitAsync(() => icon.ActualTheme == ElementTheme.Light && IsToolbarGray(icon.Foreground) == (accent is not null));
            check(IsToolbarGray(icon.Foreground) == (accent is not null) && !IsToolbarGray(host.Foreground),
                "Light toolbar gray applies to the icon alone and respects high contrast");
            panel.RequestedTheme = ElementTheme.Dark;
            await WaitAsync(() => icon.ActualTheme == ElementTheme.Dark && !IsToolbarGray(icon.Foreground));
            check(!IsToolbarGray(icon.Foreground), "Dark mode restores the native toolbar foreground");
            icon.Glyph = "\uE74D";
            panel.RequestedTheme = ElementTheme.Light;
            await WaitAsync(() => icon.ActualTheme == ElementTheme.Light && IsToolbarGray(icon.Foreground) == (accent is not null));
            check(IsToolbarGray(icon.Foreground) == (accent is not null), "Single-color toolbar icons follow theme changes");
            host.IsEnabled = false;
            await WaitAsync(() => !IsToolbarGray(icon.Foreground));
            check(!IsToolbarGray(icon.Foreground), "Disabled toolbar icons use the native foreground");
            host.IsEnabled = true;
            icon.Glyph = "\uE8C8";
            check(ReferenceEquals(icon.AccentLayer?.Style, accent), "An explicitly owned command icon follows the enabled host");
            PreparedIcon.AccentStyleKey = null;
            check(icon.AccentLayer?.Style is null, "Monochrome clears the accent on a visible icon");
            icon.Glyph = "\uE62F";
            check(icon.AccentLayer is { Style: null, Visibility: Visibility.Visible },
                "Changing artwork in monochrome preserves the second path");
            PreparedIcon.AccentStyleKey = "CommandIconAccentStyle";
            check(ReferenceEquals(icon.AccentLayer?.Style, accent), "Switching back restores the system accent immediately");
            icon.Glyph = "\uE8C8";
            host.IsEnabled = false;
            await WaitAsync(() => icon.AccentLayer?.Style is null);
            check(icon.AccentLayer?.Style is null, "A disabled owner restores the native icon foreground");
            host.IsEnabled = true;
            icon.UseAccent = false;
            check(icon.AccentLayer?.Style is null, "Compact icons retain the native foreground");
            icon.UseAccent = true;
            check(ReferenceEquals(icon.AccentLayer?.Style, accent), "Leaving compact mode restores the expected accent policy");

            for (var cycle = 0; cycle < 12; cycle++)
            {
                panel.RequestedTheme = cycle % 2 == 0 ? ElementTheme.Light : ElementTheme.Dark;
                bar.Width = 160;
                await WaitAsync(() => host.IsInOverflow);
                bar.IsOpen = true;
                await WaitAsync(() => icon.IsLoaded);
                await CollectAsync();
                host.IsEnabled = false;
                await WaitAsync(() => icon.AccentLayer?.Style is null);
                check(icon.AccentLayer?.Style is null, $"Overflow icon follows its disabled owner after collection ({cycle})");
                host.IsEnabled = true;
                bar.IsOpen = false;
                bar.Width = 800;
                await WaitAsync(() => !host.IsInOverflow && icon.IsLoaded);
                panel.Children.Clear();
                await WaitAsync(() => !icon.IsLoaded);
                await CollectAsync();
                panel.Children.Add(bar);
                await WaitAsync(() => icon.IsLoaded);
                host.IsEnabled = false;
                await WaitAsync(() => icon.AccentLayer?.Style is null);
                check(icon.AccentLayer?.Style is null, $"Reloaded icon restores the owner subscription ({cycle})");
                host.IsEnabled = true;
                await WaitAsync(() => ReferenceEquals(icon.AccentLayer?.Style, accent));
                check(ReferenceEquals(icon.AccentLayer?.Style, accent), $"Reloaded icon keeps its enabled and theme policy ({cycle})");
            }

            var nextHost = new AppBarButton { Label = "New owner", Width = 140 };
            host.Icon = null;
            nextHost.Icon = icon;
            icon.SetHost(nextHost);
            bar.PrimaryCommands.Clear();
            bar.PrimaryCommands.Add(nextHost);
            await WaitAsync(() => icon.IsLoaded);
            host.IsEnabled = false;
            check(ReferenceEquals(icon.AccentLayer?.Style, accent), "The former owner's enabled state does not override the new owner");
            nextHost.IsEnabled = false;
            await WaitAsync(() => icon.AccentLayer?.Style is null);
            check(icon.AccentLayer?.Style is null, "Changing owners subscribes to the new owner");
        }
        finally
        {
            bar.IsOpen = false;
            window.Content = original;
        }
    }

    private static async Task CheckArtworkAsync(StackPanel panel, Action<bool, string> check)
    {
        var grid = new Canvas { Width = 800, Height = 400 };
        var icons = new List<(PreparedIcon Icon, string Name)>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "icons.txt")))
        {
            var fields = line.Split(" | ");
            var glyph = char.ConvertFromUtf32(Convert.ToInt32(fields[1].Split('+')[1], 16));
            foreach (var sizeText in fields[2].Split(','))
            {
                var size = int.Parse(sizeText, System.Globalization.CultureInfo.InvariantCulture);
                var icon = new PreparedIcon { Glyph = glyph, Size = size };
                Canvas.SetLeft(icon, icons.Count % 20 * 40);
                Canvas.SetTop(icon, icons.Count / 20 * 40);
                grid.Children.Add(icon);
                icons.Add((icon, $"{fields[0]} at {size} DIP"));
            }
        }

        panel.Children.Add(grid);
        await WaitAsync(() => icons.All(item => item.Icon.IsLoaded));
        grid.UpdateLayout();
        foreach (var (icon, name) in icons)
        {
            check(icon.Data is not null && Math.Abs(icon.ActualWidth - icon.Size) < 1
                  && Math.Abs(icon.ActualHeight - icon.Size) < 1, $"Loaded {name} ({icon.ActualWidth} x {icon.ActualHeight})");
        }

        // A row can allocate more space than the icon requests. Measure the actual artwork host
        // inside that slot, including at fractional display scales where layout rounds to pixels.
        foreach (var (icon, _) in icons)
        {
            icon.Width = icon.Height = 40;
        }

        grid.UpdateLayout();
        var tolerance = 1 / grid.XamlRoot.RasterizationScale + 0.01;
        foreach (var (icon, name) in icons)
        {
            var viewport = (FrameworkElement)VisualTreeHelper.GetChild(icon, 0);
            var offset = viewport.TransformToVisual(icon).TransformPoint(default);
            check(Math.Abs(viewport.ActualWidth - icon.Size) <= tolerance
                  && Math.Abs(viewport.ActualHeight - icon.Size) <= tolerance
                  && Math.Abs(offset.X + (viewport.ActualWidth - icon.ActualWidth) / 2) <= tolerance
                  && Math.Abs(offset.Y + (viewport.ActualHeight - icon.ActualHeight) / 2) <= tolerance,
                $"Centered {name} in a larger slot without scaling");
        }

        check(icons.Count(item => item.Icon.AccentLayer?.Data is not null) == 76, "All accented variants have an accent path");

        foreach (var name in new[] { "save", "world", "administrator" })
        {
            var icon = icons.Single(item => item.Name == $"{name} at 16 DIP").Icon;
            check(icon.AccentLayer?.Data is not null, $"{name} has a separately colored detail");
        }

        foreach (var name in new[] { "keyboard", "tab-desktop", "cancel" })
        {
            var icon = icons.Single(item => item.Name == $"{name} at 16 DIP").Icon;
            check(icon.AccentLayer is null, $"{name} follows the theme foreground only");
        }

        var palette = icons.Single(item => item.Name == "color at 20 DIP").Icon;
        check(palette.AccentLayer?.Data is not null, "The Settings palette has separately colored paint dots");

        var bullets = PreparedIconData.Find("\uE8FD", 20)!.Value;
        var bars = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "F1 " + bullets.Foreground);
        check(Math.Abs(bars.Bounds.Top - Math.Round(bars.Bounds.Top)) < 0.01
              && Math.Abs(bars.Bounds.Bottom - Math.Round(bars.Bounds.Bottom)) < 0.01,
            "The Settings list bars start and end on whole pixels at 100%");

        // Toolbar and menu symbols can map to different versions of the same glyph.
        foreach (var symbol in new[] { Symbol.Undo, Symbol.Redo })
        {
            var toolbar = new CommandIcon { Symbol = symbol };
            var menu = (PreparedIcon)PreparedIcon.ForSymbol(symbol);
            var owner = new AppBarButton { Icon = toolbar };
            toolbar.SetHost(owner);
            grid.Children.Add(owner);
            grid.Children.Add(menu);
            await WaitAsync(() => toolbar.IsLoaded && menu.IsLoaded);
            var artwork = PreparedIconData.Find(toolbar.Glyph!, 16);
            check(artwork is { Foreground: "", Accent.Length: > 0 }
                  && toolbar.AccentLayer?.Data is not null && menu.AccentLayer?.Data is not null,
                $"{symbol} uses the accent for the entire arrow in both the toolbar and menu");
            check(artwork == PreparedIconData.Find(menu.Glyph!, 16),
                $"{symbol} uses matching artwork in both places");

            owner.IsEnabled = false;
            await WaitAsync(() => toolbar.AccentLayer?.Style is null);
            check(toolbar.AccentLayer is { Data: not null, Style: null, Visibility: Visibility.Visible },
                $"Disabled {symbol} retains the complete arrow in the native foreground");
            owner.IsEnabled = true;
            PreparedIcon.AccentStyleKey = null;
            check(menu.AccentLayer is { Data: not null, Style: null, Visibility: Visibility.Visible },
                $"Monochrome {symbol} retains the complete arrow in the native foreground");
            PreparedIcon.AccentStyleKey = "CommandIconAccentStyle";
        }

        var newItem = icons.Single(item => item.Name == "add-circle at 16 DIP").Icon;
        check(newItem.AccentLayer?.Data is not null, "New has a separately colored plus inside the circle");
        foreach (var (scale, pixels) in new[] { (1.0, 1), (1.25, 1), (1.5, 2), (1.75, 2) })
        {
            var artwork = PreparedIcon.NewItemArtwork(scale);
            var ring = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "F1 " + artwork.Foreground);
            var plus = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "F1 " + artwork.Accent);
            var center = ring.Bounds.X + ring.Bounds.Width / 2;
            var edge = center * scale - pixels / 2.0;
            check(Math.Abs(ring.Bounds.Width - 15) < 0.01 && Math.Abs(plus.Bounds.Width - 7) < 0.01
                  && Math.Abs(plus.Bounds.X + plus.Bounds.Width / 2 - center) < 0.01
                  && Math.Abs(Math.Round(edge) - edge) < 0.01,
                $"New has a centered plus with a pixel-aligned stroke at {scale:P0}");
        }
        var copy = icons.First(item => item.Name == "copy at 16 DIP").Icon;
        copy.Glyph = "\uE710";
        check(copy.AccentLayer?.Visibility == Visibility.Collapsed, "Changing to a single color clears the old accent");
        copy.Glyph = "\uE8C8";
        check(copy.AccentLayer?.Visibility == Visibility.Visible, "Changing back restores the accent");
        panel.Children.Remove(grid);
    }

    private static async Task CheckMenuAsync(StackPanel panel, Action<bool, string> check)
    {
        var settings = (PreparedIcon)PreparedIcon.ForSymbol(Symbol.Setting);
        var help = (PreparedIcon)PreparedIcon.ForSymbol(Symbol.Help, fullAccent: true);
        var undo = (PreparedIcon)PreparedIcon.ForSymbol(Symbol.Undo);
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = "Settings", Icon = settings });
        menu.Items.Add(new MenuFlyoutItem { Text = "Help", Icon = help });
        menu.Items.Add(new MenuFlyoutItem { Text = "Reopen", Icon = undo, IsEnabled = false });
        var anchor = new Button { Content = "Menu", Flyout = menu };
        panel.Children.Add(anchor);
        try
        {
            await WaitAsync(() => anchor.IsLoaded);
            menu.XamlRoot = anchor.XamlRoot;
            menu.ShowAt(anchor);
            await WaitAsync(() => settings.IsLoaded && help.IsLoaded && undo.IsLoaded
                && settings.AccentLayer is not null && help.AccentLayer is not null && undo.AccentLayer is not null);
            var expected = new AccessibilitySettings().HighContrast ? null : (Style)Application.Current.Resources["CommandIconAccentStyle"];
            check(ReferenceEquals(settings.AccentLayer?.Style, expected), "An open menu shows the accent on a two-tone icon");
            check(ReferenceEquals(help.AccentLayer?.Style, expected), "An open menu shows the accent on a full-color icon");
            check(undo.AccentLayer is { Style: null, Visibility: Visibility.Visible }, "A disabled menu item keeps its native foreground");
        }
        finally
        {
            menu.Hide();
            panel.Children.Remove(anchor);
        }
    }

    private static async Task CollectAsync()
    {
        await Task.Run(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });
        await Task.Delay(40);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("The command icon did not reach the expected lifecycle state.");
            }

            await Task.Delay(20);
        }
    }
}
