// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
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
