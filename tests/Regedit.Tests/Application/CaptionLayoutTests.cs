// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Xml.Linq;
using JPSoftworks.Regedit.Views.Shell;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class CaptionLayoutTests
{
    internal static void Run(Action<bool, string> check)
    {
        var assembly = typeof(CaptionLayoutTests).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith("MainWindow.xaml", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        var window = XDocument.Load(stream);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var shield = window.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == "AdministratorShield");
        check(
            shield.Name == presentation + "FontIcon"
            && (string?)shield.Attribute("Glyph") == "\uEA18"
            && (string?)shield.Attribute("FontSize") == "16",
            "The title-bar administrator indicator uses the previous plain native shield");
        var menu = window.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == "ApplicationMenu");
        var elevate = menu.Descendants(presentation + "MenuFlyoutItem")
            .Single(element => (string?)element.Attribute("Command") == "{x:Bind RegistryMenu.ElevateCommand}");
        check(
            (string?)elevate.Attribute("Icon") == "{shared:MenuIcon Glyph=\uEA18}",
            "The elevation menu retains the prepared UAC shield with its cross");

        foreach (var scale in new[] { 1d, 1.25, 1.5, 2, 3 })
        {
            check(CaptionLayout.InsetWidth(150, scale) == 150 / scale, $"Caption insets respect DPI scale {scale}");
            check(CaptionLayout.InsetWidth(0, scale) == 0, $"An empty caption inset stays empty at DPI scale {scale}");
            check(CaptionLayout.InsetWidth(-150, scale) == 0, $"Negative caption insets are clamped at DPI scale {scale}");
        }

        foreach (var scale in new[] { 0d, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.Epsilon })
        {
            foreach (var pixels in new[] { int.MinValue, 0, 150, int.MaxValue })
            {
                check(CaptionLayout.InsetWidth(pixels, scale) == 0, $"Invalid caption conversion stays empty: {pixels} / {scale}");
            }
        }
    }
}
