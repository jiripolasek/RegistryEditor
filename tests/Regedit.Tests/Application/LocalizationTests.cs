// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using JPSoftworks.Regedit.Core;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Files;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class LocalizationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var culture = CultureInfo.CurrentUICulture;
        var threadCulture = CultureInfo.DefaultThreadCurrentUICulture;
        var formatting = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            check(
                AppStrings.ThisComputer == "This computer" && CoreStrings.DefaultValueName == "(Default)",
                "Both catalogs fall back to the neutral English resources");
            CheckMarkup(check);
            AppLanguages.ApplyOverride(null);
            check(
                CultureInfo.CurrentUICulture.Name == "en-GB" && CultureInfo.DefaultThreadCurrentUICulture == threadCulture,
                "Use Windows language leaves the system UI language in control");
            AppLanguages.ApplyOverride("en-US");
            check(
                CultureInfo.CurrentUICulture.Name == "en-US"
                && CultureInfo.DefaultThreadCurrentUICulture?.Name == "en-US"
                && CultureInfo.CurrentCulture == formatting,
                "The override applies to the UI and worker threads without changing regional formatting");
            CheckTranslations(check);
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = threadCulture;
            CultureInfo.CurrentUICulture = culture;
        }

        var key = RegistryLocation.Parse(@"HKCU\Software");
        var row = new RegistryFilePreviewRow("Remove", key.Name, string.Empty, string.Empty, 1, new RegistryEntry(key, null))
        {
            IsDeletion = true
        };
        var value = row with { Entry = new RegistryEntry(null, null) };
        var update = row with { Operation = "Delete key", IsDeletion = false };
        check(
            row.Glyph == "\uE65B" && value.Glyph == "\uE74D" && !row.HasNavigationIcon && update.HasNavigationIcon,
            "File preview icons depend on the target and deletion flag even when the captions disagree");

        var search = new SavedSearch("Test", [key], new SearchOptions("test"));
        var result = new InvestigationRow("Workspace", search.Name, key.Address, string.Empty, null, string.Empty, search);
        check(result.Glyph == "\uE721", "Investigation icons follow the source type regardless of the displayed kind");

        var legacy = new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, "Create key", [], []);
        var typed = legacy with { Kind = JournalOperation.DeleteValue };
        check(
            legacy.OperationKind == JournalOperation.CreateKey
            && typed.Operation == legacy.Operation
            && typed.DisplayOperation == CoreStrings.DeleteValue
            && (typed with { Operation = "Custom edit" }).DisplayOperation == "Custom edit",
            "Journal display labels respect typed operations and preserve legacy operation names");
        var revert = legacy with { Operation = "Revert: Create key", Reverts = legacy.Id };
        var activity = legacy with { Operation = "Load hive", Activity = "Details" };
        check(
            revert.DisplayOperation == "Revert: Create key" && activity.DisplayOperation == CoreStrings.JournalLoadHive,
            "Revert and activity descriptions resolve without changing the saved journal");
        check(
            !InvestigationRow.Journal(legacy, "Done").HasSubtitle
            && InvestigationRow.Journal(typed with { Error = "Failure" }, "Completed").HasSubtitle
            && InvestigationRow.Journal(legacy, "Done", revertedOrArchived: true).HasSubtitle,
            "A journal row can show or hide its subtitle independently of the status text");
    }

    private static void CheckTranslations(Action<bool, string> check)
    {
        foreach (var culture in AppLanguages.Supported)
        {
            if (culture.Name == "en-US")
            {
                continue;
            }

            CheckCatalog(AppStrings.ResourceManager, culture, check);
            CheckCatalog(CoreStrings.ResourceManager, culture, check);
        }

        AppLanguages.ApplyOverride("es-ES");
        check(
            AppStrings.AppTheme == "Tema de la aplicación"
            && CoreStrings.InvalidRegistryFileHeader.StartsWith("Se esperaba", StringComparison.Ordinal),
            "The selected language applies to both the Settings page and registry file diagnostics");

        SettingsSearchItem[] settings =
        [
            new(SettingsTarget.AppLanguage, AppStrings.AppLanguage, AppStrings.SettingsGeneral, AppStrings.SettingsLanguageKeywords),
            new(SettingsTarget.ListSpacing, AppStrings.ListSpacing, AppStrings.SettingsGeneral, AppStrings.SettingsSpacingKeywords)
        ];
        check(
            SettingsSearchItem.Find(settings, "traducción").Items.SingleOrDefault()?.Target == SettingsTarget.AppLanguage
            && SettingsSearchItem.Find(settings, "densidad").Items.SingleOrDefault()?.Target == SettingsTarget.ListSpacing,
            "Spanish search keywords lead to the language and list spacing preferences");

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
        check(
            AppStrings.Settings == "Paramètres" && CoreStrings.DefaultValueName == "(par défaut)",
            "French regional cultures use the neutral French catalogs");
    }

    private static void CheckCatalog(ResourceManager manager, CultureInfo culture, Action<bool, string> check)
    {
        var neutral = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var translated = manager.GetResourceSet(culture, true, false);
        var name = $"{manager.BaseName} ({culture.Name})";
        check(translated is not null, $"{name} has its own resource set");
        if (translated is null)
        {
            return;
        }

        var invalid = new List<string>();
        foreach (DictionaryEntry entry in neutral)
        {
            var key = (string)entry.Key;
            var text = translated.GetString(key);
            if (string.IsNullOrWhiteSpace(text) || !Placeholders((string)entry.Value!).SequenceEqual(Placeholders(text)))
            {
                invalid.Add(key);
            }
        }

        check(
            invalid.Count == 0 && translated.Cast<DictionaryEntry>().Count() == neutral.Cast<DictionaryEntry>().Count(),
            $"{name} matches the English keys and placeholders. Invalid entries [{string.Join(", ", invalid)}]");
    }

    private static IEnumerable<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{[^{}]+\}").Select(match => match.Value).Order(StringComparer.Ordinal);

    private static void CheckMarkup(Action<bool, string> check)
    {
        // XAML resource keys are resolved at runtime, unlike the generated C# properties.
        var assembly = typeof(LocalizationTests).Assembly;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Markup.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            foreach (var attribute in XDocument.Load(stream).Descendants().Attributes())
            {
                const string marker = ":Localize Key=";
                var start = attribute.Value.IndexOf(marker, StringComparison.Ordinal);
                if (start >= 0)
                {
                    keys.Add(attribute.Value[(start + marker.Length)..^1]);
                }
            }
        }

        var missing = keys.Where(key => string.IsNullOrEmpty(AppStrings.ResourceManager.GetString(key))).ToArray();
        check(
            keys.Count > 0 && missing.Length == 0,
            $"All {keys.Count} distinct XAML string keys resolve to nonempty English text. Missing keys [{string.Join(", ", missing)}]");
    }
}
