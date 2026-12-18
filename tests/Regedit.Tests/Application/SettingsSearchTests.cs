// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Xml.Linq;
using JPSoftworks.Regedit.Models.Settings;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class SettingsSearchTests
{
    internal static void Run(Action<bool, string> check)
    {
        CheckIdentifiers(check);
        SettingsSearchItem[] items =
        [
            new(SettingsTarget.CustomDataFont, "Use a custom font", "Registry browser › Data column font", "monospace"),
            new(SettingsTarget.DataFontSize, "Font size", "Registry browser › Data column font", ""),
            new(SettingsTarget.EditorFontSize, "Font size", "Registry file editor › Layout & font", ""),
            new(SettingsTarget.TerminalFontSize, "Font size", "Terminal › Appearance", "PowerShell"),
            new(SettingsTarget.TerminalAppearanceHeading, "Terminal appearance", "Terminal", ""),
            new(SettingsTarget.Terminal, "Terminal", "Settings", ""),
            new(SettingsTarget.FavoritesHeading, "Favorites", "Toolbar", ""),
            new(SettingsTarget.AddressText, "Always show address as text", "Toolbar", AppStrings.SettingsAddressKeywords),
            new(SettingsTarget.FavoritesBar, "Favorites bar", "Toolbar › Favorites", AppStrings.SettingsFavoritesKeywords),
            new(SettingsTarget.NotesButton, "Notes", "Toolbar › Tool buttons", ""),
            new(SettingsTarget.AppTheme, "App theme", "General › Appearance", AppStrings.SettingsThemeKeywords),
            new(SettingsTarget.AppLanguage, AppStrings.AppLanguage, "General › Appearance", AppStrings.SettingsLanguageKeywords),
            new(
                SettingsTarget.ConfirmCloseMultipleTabs, "Ask before closing a window with multiple tabs", "General",
                AppStrings.SettingsCloseKeywords),
            new(SettingsTarget.WebSearchUrl, "URL vyhledávání", "Zobrazení registru", "")
        ];

        SettingsTarget[] Find(string query) => SettingsSearchItem.Find(items, query).Select(item => item.Target).ToArray();

        check(
            Find("font size").SequenceEqual([SettingsTarget.DataFontSize, SettingsTarget.EditorFontSize, SettingsTarget.TerminalFontSize]),
            "Duplicate titles retain the section order and remain distinct destinations");
        check(
            Find(" SIZE    term ").SequenceEqual([SettingsTarget.TerminalFontSize])
            && Find("powershell font").SequenceEqual([SettingsTarget.TerminalFontSize]),
            "Queries can combine word prefixes from the label, section and aliases in any order");
        check(
            Find("favorites bar").SequenceEqual([SettingsTarget.FavoritesBar])
            && Find("Ctrl+Shift+B").Single() == SettingsTarget.FavoritesBar,
            "Searching for Favorites bar avoids partial matches inside toolbar and handles shortcut punctuation");
        check(
            Find("breadcrumbs").Single() == SettingsTarget.AddressText
            && Find("dark").Single() == SettingsTarget.AppTheme
            && Find("close tabs").Single() == SettingsTarget.ConfirmCloseMultipleTabs,
            "Familiar terms lead to the corresponding preferences");
        check(Find("ZOBRAZENÍ vyhled").Single() == SettingsTarget.WebSearchUrl, "Search preserves localized words and ignores case");
        check(
            Find(" -- ").Length == 0 && Find("unknown").Length == 0 && Find("font unknown").Length == 0,
            "Empty, unmatched and partially matched queries return no results");
        check(
            Find("favorites").SequenceEqual([SettingsTarget.FavoritesHeading, SettingsTarget.FavoritesBar]),
            "The exact group name precedes its settings and excludes unrelated groups");
        check(
            Find("terminal").First() == SettingsTarget.Terminal
            && Find("terminal appearance").First() == SettingsTarget.TerminalAppearanceHeading
            && Find("terminal font size").Single() == SettingsTarget.TerminalFontSize,
            "Page, heading and individual setting queries jump to the most specific match");
        check(
            Find("app lang").Single() == SettingsTarget.AppLanguage && Find("locale").Single() == SettingsTarget.AppLanguage,
            "The language selector is searchable by its label and locale keyword");
        check(
            Find("browser size").SequenceEqual([SettingsTarget.DataFontSize])
            && Find("file editor size").SequenceEqual([SettingsTarget.EditorFontSize]),
            "Registry browser and file editor queries lead to their own font settings");
        check(
            items.Select(item => item.AutomationId).Distinct(StringComparer.Ordinal).Count() == items.Length,
            "Search cards have unique IDs even when settings share a title");
    }

    private static void CheckIdentifiers(Action<bool, string> check)
    {
        var assembly = typeof(SettingsSearchTests).Assembly;
        var name = assembly.GetManifestResourceNames().Single(key => key.EndsWith("SettingsPage.xaml", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        var elements = XDocument.Load(stream).Descendants().ToArray();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var targets = elements.Where(element => element.Name.LocalName is "SettingsCard" or "SettingsResultCard" or "SettingsExpander"
                                                || IsHeading(element)).ToArray();
        check(
            targets.Length > 0 && targets.All(element => !string.IsNullOrWhiteSpace((string?)element.Attribute(xaml + "Name"))),
            "Every settings card, expander and heading has a stable XAML name");

        var ids = elements.Select(element => (string?)element.Attribute("AutomationProperties.AutomationId")
                                             ?? (string?)element.Attribute(xaml + "Name")).OfType<string>();
        var duplicates = ids.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)
            .ToArray();
        check(duplicates.Length == 0, $"Settings automation IDs are unique. Duplicates [{string.Join(", ", duplicates)}]");

        var headings = elements.Where(element => (string?)element.Attribute("AutomationProperties.HeadingLevel") == "Level3");
        check(
            headings.All(element => Enum.TryParse<SettingsTarget>((string?)element.Attribute(xaml + "Name"), out _)),
            "Every settings group heading has a typed navigation target");

        var groups = elements.Where(element => element.Name.LocalName == "SettingsCard")
            .GroupBy(card => (card.Parent, Heading: card.ElementsBeforeSelf().LastOrDefault(IsHeading)));
        foreach (var group in groups.Where(group => group.Count() > 1))
        {
            var groupName = (group.Key.Heading ?? group.Key.Parent)?.AncestorsAndSelf().Attributes(xaml + "Name").FirstOrDefault()?.Value;
            check(group.All(HasIcon) || !group.Any(HasIcon), $"Settings cards in {groupName} use header icons consistently");
        }

        static bool IsHeading(XElement element) => element.Attribute("AutomationProperties.HeadingLevel") is not null;

        static bool HasIcon(XElement card) => card.Attribute("HeaderIcon") is not null
                                              || card.Elements().Any(child => child.Name.LocalName == "SettingsCard.HeaderIcon");
    }
}
