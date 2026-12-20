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
        CheckGrouping(check);
        CheckShortcutRanking(check);
        CheckFuzzyFallback(check);
        SettingsSearchItem[] items =
        [
            new(SettingsTarget.CustomDataFont, "Use a custom font", "Registry browser › Data column font", "monospace"),
            new(SettingsTarget.DataFontSize, "Font size", "Registry browser › Data column font", ""),
            new(SettingsTarget.EditorFontSize, "Font size", "Registry file editor › Layout & font", ""),
            new(SettingsTarget.TerminalFontSize, "Font size", "Terminal › Appearance", "PowerShell"),
            new(SettingsTarget.TerminalAppearanceHeading, "Terminal appearance", "Terminal", ""),
            new(SettingsTarget.Terminal, "Terminal", "Settings", ""),
            new(SettingsTarget.FavoritesHeading, "Favorites", "Toolbar", ""),
            new(SettingsTarget.AddressText, "Always show address as text", "Toolbar", AppStrings.SettingsSearch_AddressKeywords),
            new(SettingsTarget.FavoritesBar, "Favorites bar", "Toolbar › Favorites", AppStrings.SettingsSearch_FavoritesKeywords),
            new(SettingsTarget.NotesButton, "Notes", "Toolbar › Tool buttons", ""),
            new(SettingsTarget.AppTheme, "App theme", "General › Appearance", AppStrings.SettingsSearch_ThemeKeywords),
            new(
                SettingsTarget.AppLanguage, AppStrings.Settings_AppLanguage, "General › Appearance",
                AppStrings.SettingsSearch_LanguageKeywords),
            new(
                SettingsTarget.ConfirmCloseMultipleTabs, "Ask before closing a window with multiple tabs", "General",
                AppStrings.SettingsSearch_CloseKeywords),
            new(SettingsTarget.WebSearchUrl, "URL vyhledávání", "Zobrazení registru", "")
        ];

        SettingsTarget[] Find(string query) => SettingsSearchItem.Find(items, query).Items.Select(item => item.Target).ToArray();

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

    private static void CheckShortcutRanking(Action<bool, string> check)
    {
        SettingsSearchItem[] items =
        [
            new(
                SettingsTarget.FavoritesBar, AppStrings.RegistryBrowser_FavoritesBar, "Toolbar › Favorites",
                AppStrings.SettingsSearch_FavoritesKeywords, AppStrings.Settings_FavoritesBarDescription),
            new(
                SettingsTarget.ListToolbar, AppStrings.RegistryBrowser_ListToolbar, "Registry browser › Registry list",
                AppStrings.RegistryFilter_Filter, AppStrings.Settings_ListToolbarDescription),
            new(
                SettingsTarget.AddressText, AppStrings.Settings_AlwaysShowAddressAsText, "Toolbar › Address & search",
                AppStrings.SettingsSearch_AddressKeywords, AppStrings.Settings_AddressAsTextDescription),
            new(
                SettingsTarget.SeparateSearchBox, AppStrings.Settings_SeparateSearchBox, "Toolbar › Address & search",
                AppStrings.SettingsSearch_SearchKeywords, AppStrings.Settings_SeparateSearchBoxDescription)
        ];

        SettingsTarget First(string query) => SettingsSearchItem.Find(items, query).Items.First().Target;

        check(
            First("Ctrl+F") == SettingsTarget.SeparateSearchBox && First("ctrl + l") == SettingsTarget.AddressText,
            "An exact shortcut outranks a modifier and an unrelated title prefix");
        check(
            First("Ctrl+Alt+F") == SettingsTarget.ListToolbar && First("Ctrl+Shift+B") == SettingsTarget.FavoritesBar,
            "Complete shortcuts match descriptions and aliases with multiple modifiers");
        var longer = new SettingsSearchItem(SettingsTarget.Help, "Ctrl+F1", "Help", "");
        check(
            SettingsSearchItem.Find([longer, .. items], "ctrl+f").Items.First().Target == SettingsTarget.SeparateSearchBox,
            "The last key in a shortcut must match the whole key name for an exact match");
    }

    private static void CheckFuzzyFallback(Action<bool, string> check)
    {
        var theme = new SettingsSearchItem(SettingsTarget.AppTheme, "App theme", "General", "", options: ["Light", "Dark"]);
        var terminal = new SettingsSearchItem(SettingsTarget.Terminal, "Terminal", "Settings", "");
        var font = new SettingsSearchItem(SettingsTarget.TerminalFontSize, "Font size", "Terminal", "PowerShell");
        var spacing = new SettingsSearchItem(SettingsTarget.ListSpacing, "List spacing", "General", "padding", "Adjust row height");
        var language = new SettingsSearchItem(
            SettingsTarget.AppLanguage, AppStrings.Settings_AppLanguage, "General", AppStrings.SettingsSearch_LanguageKeywords,
            AppStrings.Settings_AppLanguageDescription);
        SettingsSearchItem[] items = [font, theme, terminal, spacing, language];

        SettingsSearchItem[] Find(string query) => SettingsSearchItem.Find(items, query).Items;

        check(
            Find("erminal").First() == terminal && Find("trmnl").First() == terminal && Find("FNT").Single() == font,
            "A missing initial, an abbreviation and a skipped vowel find settings and put the matching page first");
        check(
            Find("theem").Single() == theme && Find("theeme").Single() == theme && Find("thxme").Single() == theme,
            "Adjacent swaps, extra letters and substitutions find the intended setting");
        check(
            Find("thme").SequenceEqual([theme]) && Find("app thme").SequenceEqual([theme]),
            "A typo in theme does not match the word the in unrelated descriptions");
        check(
            Find("fnt term").Single() == font && Find("pwshll size").Single() == font && Find("row hieght").Single() == spacing,
            "Fallback combines prefixes with fuzzy matches across sections, keywords and descriptions");
        check(
            Find("ft").Length == 0
            && Find("fnt qzx").Length == 0
            && Find("f1").Length == 0
            && Find("fsz").Length == 0
            && Find(new string('x', 5000)).Length == 0, "Fallback requires every term and avoids short, cross-word and unrelated matches");

        var exact = new SettingsSearchItem(SettingsTarget.DataFontSize, "Font", "General", "");
        var similar = new SettingsSearchItem(SettingsTarget.EditorFontSize, "Front", "Editor", "");
        var candidates = new[] { similar, font, exact };
        check(
            SettingsSearchItem.Find(candidates, "font").Items.SequenceEqual([exact, font]),
            "Existing matches retain their ranking and exclude approximate alternatives");
        check(
            SettingsSearchItem.Find(candidates, "fnt").Items.SequenceEqual([exact, font, similar]),
            "Fewer skipped letters rank first, with the original title ranking breaking ties");
        check(
            SettingsSearchItem.Find(candidates, "font", target => target == similar.Target).Items.SequenceEqual([similar])
            && SettingsSearchItem.Find(candidates, "fnt", _ => false).Items.Length == 0,
            "The modified filter scopes both the initial lookup and its fallback");

        var typo = SettingsSearchItem.Find(items, "app theem");
        var option = SettingsSearchItem.Find(items, "dakr");
        check(
            SettingsSearchItem.Highlights(theme.Title, typo.TermsFor(theme)).SequenceEqual([(0, 3), (4, 5)])
            && theme.MatchingOption(option.TermsFor(theme)) == "Dark",
            "Highlights and matching choices use the spelling of the matched words");
    }

    private static void CheckGrouping(Action<bool, string> check)
    {
        var chat = new SettingsSearchItem(
            SettingsTarget.AgentEnterKey, "Enter key", "Agents", "", "Ctrl+Enter sends. Shift+Enter inserts a new line.",
            ["Insert a line break", "Send message"]);
        var otherChat = new SettingsSearchItem(SettingsTarget.AgentInstructions, "Message prompt", "Agents", "", "Send messages");
        check(
            SettingsSearchItem.Find([chat], "shift enter").Items.Single() == chat
            && SettingsSearchItem.Find([chat], "line break").Items.Single() == chat
            && SettingsSearchItem.Find([chat], "agents send message").Items.Single() == chat,
            "Search combines localized descriptions, choices and section names");
        check(
            SettingsSearchItem.Find([chat, otherChat], "message").Items.SequenceEqual([otherChat, chat]),
            "A title match beats a choice or description");
        var layout = new SettingsSearchItem(
            SettingsTarget.EditorLayout, "Default view", "Editor", "", "Used when opening a preview.",
            ["Editor only", "Editor and preview", "Preview only"]);
        check(
            layout.MatchingOption(SettingsSearchItem.Terms("preview only")) == "Preview only"
            && layout.MatchingOption(SettingsSearchItem.Terms("preview")) is null,
            "The best matching option explains terms missing from the title and description");
        check(
            SettingsSearchItem.Highlights("A  Ctrl+Enter key", SettingsSearchItem.Terms("ctrl ent")).SequenceEqual([(3, 4), (8, 3)]),
            "Highlights retain spacing and shortcut punctuation");
        check(
            SettingsSearchItem.Highlights("Toolbar bar", SettingsSearchItem.Terms("bar")).SequenceEqual([(8, 3)]),
            "Highlights follow the word prefixes used for ranking");
        check(
            SettingsSearchItem.Find([chat, otherChat], "", t => t == chat.Target).Items.Single() == chat
            && SettingsSearchItem.Find([chat, otherChat], "prompt", t => t == chat.Target).Items.Length == 0,
            "The modified filter works independently and intersects with a typed query");

        var terminal = new SettingsSearchItem(SettingsTarget.Terminal, "Terminal", "Settings", "");
        var shell = new SettingsSearchItem(SettingsTarget.PowerShellHeading, "PowerShell", "Terminal", "") { IsHeading = true };
        var look = new SettingsSearchItem(SettingsTarget.TerminalAppearanceHeading, "Terminal appearance", "Terminal", "")
        {
            IsHeading = true
        };
        var enable = new SettingsSearchItem(SettingsTarget.EnableTerminal, "Enable terminal", shell.HeadingLabel, "") { Group = shell };
        var path = new SettingsSearchItem(SettingsTarget.PowerShellPath, "Executable", shell.HeadingLabel, "") { Group = shell };
        var size = new SettingsSearchItem(SettingsTarget.TerminalFontSize, "Font size", look.HeadingLabel, "") { Group = look };
        SettingsSearchItem[] items = [terminal, shell, enable, path, look, size];

        var ranked = SettingsSearchItem.Find(items, "terminal").Items;
        check(
            SettingsSearchItem.GroupMatches(ranked).SequenceEqual([terminal, shell, enable, path, look, size]),
            "An exact page link stays first and interleaved matches collect beneath their own heading");
        var specific = SettingsSearchItem.Find(items, "terminal font").Items;
        check(
            specific.Single() == size && SettingsSearchItem.GroupMatches(specific).SequenceEqual([look, size]),
            "A contextual heading does not replace the first matching setting for Enter");
        check(
            SettingsSearchItem.GroupMatches([look, size]).SequenceEqual([look, size])
            && SettingsSearchItem.GroupMatches([shell]).Single() == shell, "A matched heading appears once and can stand alone");
        var other = new SettingsSearchItem(SettingsTarget.AppearanceHeading, look.Title, look.Location, "") { IsHeading = true };
        var theme = new SettingsSearchItem(SettingsTarget.AppTheme, "App theme", other.HeadingLabel, "") { Group = other };
        check(
            SettingsSearchItem.GroupMatches([theme, size]).SequenceEqual([other, theme, look, size]),
            "Groups with identical localized labels remain distinct");
        var custom = new SettingsSearchItem(SettingsTarget.CustomDataFont, "Custom font", "Registry browser", "") { Group = other };
        var family = new SettingsSearchItem(SettingsTarget.DataFontFamily, "Font family", "Registry browser", "")
        {
            Group = other, Prerequisite = custom
        };
        var dataSize = new SettingsSearchItem(SettingsTarget.DataFontSize, "Font size", "Registry browser", "")
        {
            Group = other, Prerequisite = custom
        };
        check(
            SettingsSearchItem.GroupMatches([family, dataSize, custom], _ => true).SequenceEqual([other, custom, family, dataSize])
            && SettingsSearchItem.GroupMatches([family], _ => true).SequenceEqual([other, custom, family])
            && SettingsSearchItem.GroupMatches([family], _ => false).SequenceEqual([other, family]),
            "A disabled match gets its prerequisite first, once per group, until it is enabled");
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
        var duplicates = ids.Where(id => !id.StartsWith("{x:Bind ", StringComparison.Ordinal)).GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        check(duplicates.Length == 0, $"Settings automation IDs are unique. Duplicates [{string.Join(", ", duplicates)}]");

        var headings = elements.Where(element => element.Name.LocalName == "TextBlock"
                                                 && (string?)element.Attribute("AutomationProperties.HeadingLevel") == "Level3");
        check(
            headings.Any() && headings.All(element => Enum.TryParse<SettingsTarget>((string?)element.Attribute(xaml + "Name"), out _)),
            "Every settings group heading has a typed navigation target");
        var editors = elements.Where(element => (string?)element.Attribute(xaml + "DataType") == "local:SettingsEditor");
        check(
            editors.Any()
            && editors.All(template =>
                template.Descendants().Count(control =>
                    (string?)control.Attribute("AutomationProperties.AutomationId") == "{x:Bind AutomationId}")
                == 1), "Each shared template assigns the instance-specific automation ID to its editor");
        check(
            !elements.Any(element => element.Name.LocalName == "SettingsCard.ContentTemplate"
                                     || element.Name.LocalName == "SettingsCard" && element.Attribute("ContentTemplate") is not null),
            "Editor templates must stay inside the card so header icons and labels render independently");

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
