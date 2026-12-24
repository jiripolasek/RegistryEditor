// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using JPSoftworks.Regedit.Core;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Files;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.Win32;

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
                AppStrings.RegistryLocation_ThisComputer == "This computer" && CoreStrings.RegistryValue_DefaultName == "(Default)",
                "Both catalogs fall back to the neutral English resources");
            check(
                string.Format(AppStrings.Preferences_Conflict, AppStrings.Preferences_FileRemoved).StartsWith(
                    "Settings conflict (the settings file was removed).", StringComparison.Ordinal),
                "A complete settings conflict reason fits the English message without naming a setting");
            check(
                string.Format(AppStrings.ValueInspector_SizeInBytes, 1) == "1 B"
                && string.Format(CoreStrings.NoteRule_ByteCountSuffix, 1) == " · 1 B",
                "The inspector and note rule use the same byte unit for a single byte");
            check(
                ToolPresentation.ListCount(0, 0, notes: true) == "0 notes"
                && ToolPresentation.ListCount(1, 0, notes: true) == "1 note"
                && ToolPresentation.ListCount(2, 0) == "2 items", "English uses the plural for an empty list");
            check(
                ToolPresentation.ValuePreview(new RegistryValue("Byte", RegistryValueType.Binary, [1])).Contains(" · 1 B\n")
                && string.Format(AppStrings.Favorites_AndFolders, 1, 1) == "Favorites: 1 · Folders: 1"
                && string.Format(AppStrings.RegistryExport_SkippedExportBranches, 1)
                == " · Inaccessible branches skipped and listed in the file: 1.",
                "Preview, favorites and export summaries accept a count of one");
            CheckKeyNames(AppStrings.ResourceManager, check);
            CheckKeyNames(CoreStrings.ResourceManager, check);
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
            && typed.DisplayOperation == CoreStrings.JournalOperation_DeleteValue
            && (typed with { Operation = "Custom edit" }).DisplayOperation == "Custom edit",
            "Journal display labels respect typed operations and preserve legacy operation names");
        var revert = legacy with { Operation = "Revert: Create key", Reverts = legacy.Id };
        var activity = legacy with { Operation = "Load hive", Activity = "Details" };
        check(
            revert.DisplayOperation == "Revert: Create key" && activity.DisplayOperation == CoreStrings.JournalOperation_LoadHive,
            "Revert and activity descriptions resolve without changing the saved journal");
        check(
            !InvestigationRow.Journal(legacy, "Done").HasSubtitle
            && InvestigationRow.Journal(typed with { Error = "Failure" }, "Completed").HasSubtitle
            && InvestigationRow.Journal(legacy, "Done", revertedOrArchived: true).HasSubtitle,
            "A journal row can show or hide its subtitle independently of the status text");
    }

    private static void CheckKeyNames(ResourceManager manager, Action<bool, string> check)
    {
        var neutral = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var invalid = neutral.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)
            .Where(key => !Regex.IsMatch(key, @"^[A-Z][A-Za-z0-9]*_[A-Z][A-Za-z0-9]*$"));
        var names = string.Join(", ", invalid);
        check(names.Length == 0, $"{manager.BaseName} uses Scope_Meaning keys. Invalid names [{names}]");
    }

    private static void CheckTranslations(Action<bool, string> check)
    {
        foreach (var culture in AppLanguages.Supported)
        {
            AppLanguages.ApplyOverride(culture.Name);
            var missingKey = string.Format(CoreStrings.RegistryKey_NoLongerExists, @"HKEY_CURRENT_USER\Software\Test");
            var refresh = string.Format(AppStrings.AgentProposal_RefreshRequest, missingKey);
            check(
                refresh.StartsWith(missingKey + "\n", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(refresh[(missingKey.Length + 1)..]),
                $"{culture.Name} separates the proposal retry instruction from the missing registry path");
            check(
                AppStrings.AgentRead_PartialResults.EndsWith(' ')
                && AppStrings.SearchResults_SkippedMissingTimestampCount.EndsWith(" · ", StringComparison.Ordinal)
                && AppStrings.SearchResults_SkippedUnreadableJournalCount.EndsWith(" · ", StringComparison.Ordinal),
                $"{culture.Name} keeps separators between a coverage warning and the following detail");

            if (culture.Name is "cs-CZ" or "pl-PL")
            {
                var model = AppStrings.AgentSettings_DefaultModelHint;
                var success = string.Format(AppStrings.AgentTest_Success, model, AppStrings.AgentTest_ThroughTheConfiguredAPIEndpoint);
                check(
                    success.StartsWith(model + " ", StringComparison.Ordinal)
                    && success.EndsWith(AppStrings.AgentTest_ThroughTheConfiguredAPIEndpoint + ".", StringComparison.Ordinal),
                    $"{culture.Name} uses the model as the subject of the complete connection test result");
            }

            var reversal = AppStrings.JournalRevert_SuccessfulReversal;
            check(
                !reversal.Equals(AppStrings.JournalCommand_RevertEditEllipsis.TrimEnd('…', '.'), StringComparison.OrdinalIgnoreCase)
                && !reversal.Equals(AppStrings.JournalRevert_RevertAttempt, StringComparison.OrdinalIgnoreCase),
                $"{culture.Name} distinguishes the successful reversal link from the command and an unsuccessful attempt");

            var conflict = CoreStrings.RegistryFile_ChangedExternally;
            var saveAs = conflict.IndexOf(AppStrings.RegistryFileMenu_SaveAsEllipsis.TrimEnd('…', '.'), StringComparison.OrdinalIgnoreCase);
            var reload = conflict.IndexOf(AppStrings.RegistryFileEditor_Reload, StringComparison.OrdinalIgnoreCase);
            check(
                saveAs >= 0 && reload > saveAs,
                $"{culture.Name} names Save as before Reload so the user sees how to keep unsaved edits first");

            if (culture.Name == "en-US")
            {
                continue;
            }

            CheckCatalog(
                AppStrings.ResourceManager, culture, [
                    (nameof(AppStrings.AgentProposalStatus_Applied), nameof(AppStrings.AgentProposalStatus_NotApplied)),
                    (nameof(AppStrings.Preferences_Conflict), nameof(AppStrings.Preferences_SharedSettingConflict)),
                    (nameof(AppStrings.JournalCommand_ArchiveEdit), nameof(AppStrings.JournalCommand_UnarchiveEdit)),
                    (nameof(AppStrings.JournalStatus_EditArchived), nameof(AppStrings.JournalStatus_EditUnarchived)),
                    (nameof(AppStrings.JournalStatus_EditUnarchived), nameof(AppStrings.JournalStatus_EditReverted)),
                    (nameof(AppStrings.NotificationHistory_Active), nameof(AppStrings.NotificationHistory_Closed)),
                    (nameof(AppStrings.NoteDelete_ConfirmDeleteKeyNote), nameof(AppStrings.NoteDelete_ConfirmDeleteValueNote)),
                    (nameof(AppStrings.AgentChat_ConfirmDeleteChat), nameof(AppStrings.AgentChat_ConfirmDeleteChats)),
                    (nameof(AppStrings.AgentAccess_RevokeAllLocalReads), nameof(AppStrings.AgentAccess_AllowAllLocalRegistryReads)),
                    (nameof(AppStrings.AgentChat_KeyWithPartialResults), nameof(AppStrings.AgentChat_KeyUnavailable)),
                    (nameof(AppStrings.AgentChat_KeysWithPartialResults), nameof(AppStrings.AgentChat_KeysUnavailable)),
                    (nameof(AppStrings.Browser_HideNavigationPane), nameof(AppStrings.Browser_ShowNavigationPane)),
                    (nameof(AppStrings.Browser_KeyNameAlreadyExists), nameof(AppStrings.Browser_ValueNameAlreadyExists)),
                    (nameof(AppStrings.Navigation_OpenInNewTab), nameof(AppStrings.Navigation_OpenInNewWindow)),
                    (nameof(AppStrings.RegistryHive_LoadCanceled), nameof(AppStrings.RegistryHive_UnloadCanceled)),
                    (nameof(AppStrings.RegistryHive_Unload), nameof(AppStrings.Dialog_Close)),
                    (nameof(AppStrings.SearchFilter_NoStartDate), nameof(AppStrings.SearchFilter_NoEndDate)),
                    (nameof(AppStrings.SearchFilter_KeyLastModifiedFrom), nameof(AppStrings.SearchFilter_KeyLastModifiedThrough)),
                    (nameof(AppStrings.Shortcut_EnterKey), nameof(AppStrings.AgentSettings_EnterYourAnthropicAPIKey)),
                    (nameof(AppStrings.AgentSettings_EnterKeyInAgentChat), nameof(AppStrings.AgentSettings_EnterYourAnthropicAPIKey)),
                    (nameof(AppStrings.JournalFilter_DeleteKey), nameof(AppStrings.JournalFilter_DeleteValue)),
                    (nameof(AppStrings.TabDrop_MoveBeforeFormat), nameof(AppStrings.TabDrop_MoveAfterFormat)),
                    (nameof(AppStrings.RegistryUsage_CancelScan), nameof(AppStrings.SearchResults_CancelSearch)),
                    (nameof(AppStrings.WatchCommand_WatchValue), nameof(AppStrings.RegistryType_Value)),
                    (nameof(AppStrings.Dialog_Save), nameof(AppStrings.NoteSave_Failed))
                ], check);
            CheckCatalog(
                CoreStrings.ResourceManager, culture, [
                    (nameof(CoreStrings.SearchValidation_ActivityExcludesNotes),
                        nameof(CoreStrings.SearchValidation_ActivityRequiresValueFields)),
                    (nameof(CoreStrings.JournalOperation_DeleteKey), nameof(CoreStrings.JournalOperation_DeleteValue)),
                    (nameof(CoreStrings.JournalOperation_LoadHive), nameof(CoreStrings.JournalOperation_UnloadHive)),
                    (nameof(CoreStrings.RegistryKey_NameAlreadyExists), nameof(CoreStrings.RegistryValue_NameAlreadyExists)),
                    (nameof(CoreStrings.RegistryExport_InvalidKeyName), nameof(CoreStrings.RegistryExport_InvalidValueName))
                ], check);
        }

        AppLanguages.ApplyOverride("cs-CZ");
        check(
            string.Format(AppStrings.TabDrop_MoveBeforeFormat, AppStrings.Settings_Title) == "Přesunout před kartu „Nastavení“"
            && string.Format(AppStrings.TabDrop_MoveAfterFormat, AppStrings.Tool_Watches) == "Přesunout za kartu „Sledování“",
            "Czech tab insertion previews refer to tabs in both directions");
        CheckCzechReadSummary(check);
        CheckCzechOperationLabels(check);

        AppLanguages.ApplyOverride("de-DE");
        var remote = new RegistryLocation(Machine: "SERVER", View: RegistryView.Registry32);
        check(
            FindOptionsViewModel.FormatAllHivesLabel(new RegistryLocation()) == "Alle Strukturen auf diesem Computer · 64-Bit"
            && FindOptionsViewModel.FormatAllHivesLabel(remote) == "Alle Strukturen auf SERVER · 32-Bit",
            "German search scopes use the dative for the local computer and preserve remote computer names");

        AppLanguages.ApplyOverride("nl-NL");
        CheckPartialResults(check);

        AppLanguages.ApplyOverride("it-IT");
        check(
            AppStrings.Favorites_RegistryViewColumn == "Vista" && AppStrings.RegistryMenu_View == "Visualizza",
            "Italian distinguishes the registry view column from the View menu");

        AppLanguages.ApplyOverride("es-ES");
        check(
            AppStrings.Settings_AppTheme == "Tema de la aplicación"
            && CoreStrings.RegistryFile_InvalidHeader.StartsWith("Se esperaba", StringComparison.Ordinal),
            "The selected language applies to both the Settings page and registry file diagnostics");

        SettingsSearchItem[] settings =
        [
            new(
                SettingsTarget.AppLanguage, AppStrings.Settings_AppLanguage, AppStrings.Settings_General,
                AppStrings.SettingsSearch_LanguageKeywords),
            new(
                SettingsTarget.ListSpacing, AppStrings.Settings_ListSpacing, AppStrings.Settings_General,
                AppStrings.SettingsSearch_SpacingKeywords)
        ];
        check(
            SettingsSearchItem.Find(settings, "traducción").Items.SingleOrDefault()?.Target == SettingsTarget.AppLanguage
            && SettingsSearchItem.Find(settings, "densidad").Items.SingleOrDefault()?.Target == SettingsTarget.ListSpacing,
            "Spanish search keywords lead to the language and list spacing preferences");

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
        check(
            AppStrings.Settings_Title == "Paramètres" && CoreStrings.RegistryValue_DefaultName == "(par défaut)",
            "French regional cultures use the neutral French catalogs");
        check(
            ToolPresentation.ListCount(0, 0, notes: true) == "0\u00a0note"
            && ToolPresentation.ListCount(1, 0, notes: true) == "1\u00a0note"
            && ToolPresentation.ListCount(2, 0, notes: true) == "2\u00a0notes"
            && ToolPresentation.ListCount(0, 0) == "0\u00a0élément"
            && ToolPresentation.ListCount(1, 0) == "1\u00a0élément"
            && ToolPresentation.ListCount(2, 0) == "2\u00a0éléments",
            "French note and item counts use singular nouns for zero and one and plural nouns for two");
        check(
            WorkspacesViewModel.CountSummary(0, 0, 0) == "0\u00a0onglet · 0\u00a0recherche · 0\u00a0surveillance"
            && WorkspacesViewModel.CountSummary(1, 1, 1) == "1\u00a0onglet · 1\u00a0recherche · 1\u00a0surveillance"
            && WorkspacesViewModel.CountSummary(2, 2, 2) == "2\u00a0onglets · 2\u00a0recherches · 2\u00a0surveillances",
            "French workspace counts use singular nouns for zero and one and plural nouns for two");
    }

    private static void CheckPartialResults(Action<bool, string> check)
    {
        var root = RegistryLocation.Parse(@"HKCU\Software");
        var first = new RegistryReadEntry(root, RegistryReadOperation.Search, RegistryReadResult.Incomplete, string.Empty);
        var second = first with { Key = root.Child("Example") };
        var one = AgentChat.CreateReadSummary(new RegistryReadReport([first], false), [], DateTimeOffset.UnixEpoch);
        var two = AgentChat.CreateReadSummary(new RegistryReadReport([first, second], false), [], DateTimeOffset.UnixEpoch);
        check(
            one.Summary == "1 sleutel met gedeeltelijke resultaten · 1 zoekopdracht"
            && two.Summary == "2 sleutels met gedeeltelijke resultaten · 2 zoekopdrachten",
            "Dutch names the counted keys when partial results come first in the activity summary");
    }

    private static void CheckCzechOperationLabels(Action<bool, string> check)
    {
        var write = new RegistryFileValue("Example", new RegistryValue("Example", RegistryValueType.String, []), 1);
        var permissions = new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, "Change permissions", [], []) { Activity = "Details" };
        check(
            CoreStrings.Permission_SetValue == "Nastavit hodnotu"
            && write.Operation == "Nastavení hodnoty"
            && CoreStrings.Permission_ChangePermissions == "Změnit oprávnění"
            && permissions.DisplayOperation == "Změna oprávnění",
            "Czech permission names are independent of planned writes and recorded changes");
        check(
            CoreStrings.Permission_Delete == "Odstranit"
            && AppStrings.RegistryCommand_Delete == "Odstranit"
            && AppStrings.RegistryCommand_EditValue == "Upravit hodnotu"
            && AppStrings.JournalFilter_EditValue == "Úprava hodnoty"
            && AppStrings.JournalFilter_EditValue == CoreStrings.JournalOperation_EditValue
            && AppStrings.JournalFilter_RenameKey == CoreStrings.JournalOperation_RenameKey,
            "Czech registry commands use verbs and journal filters match the recorded operation names");
    }

    private static void CheckCzechReadSummary(Action<bool, string> check)
    {
        var root = RegistryLocation.Parse(@"HKCU\Software");
        foreach (var count in new[] { 1, 2, 5 })
        {
            var entries = new List<RegistryReadEntry>();
            for (var i = 0; i < count; i++)
            {
                entries.Add(new(root.Child($"Partial{i}"), RegistryReadOperation.Values, RegistryReadResult.Incomplete, string.Empty));
                entries.Add(new(root.Child($"Missing{i}"), RegistryReadOperation.Values, RegistryReadResult.Unavailable, string.Empty));
            }

            var summary = AgentChat.CreateReadSummary(new RegistryReadReport([.. entries], false), [], DateTimeOffset.UnixEpoch);
            check(
                summary.Summary == $"Přečtené klíče: {count} · Nedostupné klíče: {count} · Klíče s neúplnými výsledky: {count}",
                $"Czech agent activity labels include partial reads and distinguish unavailable keys for count {count}");
        }

        var report = new RegistryReadReport(
        [
            new(root.Child("First"), RegistryReadOperation.Values, RegistryReadResult.Succeeded, string.Empty),
            new(root.Child("Second"), RegistryReadOperation.Values, RegistryReadResult.Succeeded, string.Empty)
        ], false, [root]);
        var branch = AgentChat.CreateReadSummary(report, [root.Child("Mentioned")], DateTimeOffset.UnixEpoch);
        check(
            branch.Items.Single().Summary == "Podklíče zkontrolované agentem: 2 · Podklíče uvedené jen v odkazech: 1",
            "Czech branch summaries distinguish inspected subkeys from references");
    }

    private static void CheckCatalog(
        ResourceManager manager,
        CultureInfo culture,
        ReadOnlySpan<(string First, string Second)> distinctPairs,
        Action<bool, string> check)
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

        // Singular and plural forms can legitimately coincide. Check only specific actions, targets and states.
        foreach (var (first, second) in distinctPairs)
        {
            check(
                !string.Equals(
                    translated.GetString(first)?.Trim(), translated.GetString(second)?.Trim(), StringComparison.OrdinalIgnoreCase),
                $"{name} distinguishes {first} from {second}");
        }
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
