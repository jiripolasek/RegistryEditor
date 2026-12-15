// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Snapshots;
using JPSoftworks.Regedit.Core.Workspaces;


namespace JPSoftworks.Regedit.Models.Tools;

internal static class ToolPresentation
{
    internal const string FluentSystemIconsFontFamily = "/Assets/Fonts/FluentSystemIcons-Regular.ttf#FluentSystemIcons-Regular";

    internal static readonly ToolChoice[] Tools =
    [
        new(ToolKind.Favorites, AppStrings.Favorites, AppStrings.Favorites, "\uE728"),
        new(ToolKind.Watches, AppStrings.Watches, AppStrings.Watches, "\uE7B3"),
        new(ToolKind.Journal, AppStrings.Journal, AppStrings.ChangeJournal, "\uE81C"),
        new(ToolKind.Notes, AppStrings.Notes, AppStrings.Notes, "\uF56B"),
        new(ToolKind.Agent, AppStrings.AgentChat, AppStrings.AgentChat, "\uE8BD")
    ];

    internal static string AnomalyScanDescription => AppStrings.AnomalyScanDescription;

    internal static string RemoteKeyNameScanCoverage => AppStrings.RemoteKeyNameScanCoverage;

    internal static ToolChoice Choice(this ToolKind kind)
    {
        return Tools.First(tool => tool.Kind == kind);
    }

    internal static string Address(RegistryLocation? location)
    {
        return location is null
            ? AppStrings.SelectARegistryTab
            : location.Address
              + (location.View == Microsoft.Win32.RegistryView.Registry32 ? AppStrings.View32BitSuffix : AppStrings.View64BitSuffix);
    }

    internal static string SearchOptionsText(SearchOptions options)
    {
        if (options.FindAnomalies)
        {
            return AnomalyScanDescription;
        }

        var fields = new[]
        {
            options.Keys ? AppStrings.KeyNames : null, options.Values ? AppStrings.ValueNames : null,
            options.Data ? AppStrings.ValueData : null, options.Notes ? AppStrings.Notes : null
        };
        var types = options.Types is { Length: > 0 }
            ? string.Join(", ", options.Types.Select(type => new RegistryValue(string.Empty, type, []).TypeName))
            : AppStrings.All;
        var activity = options.Activity switch
        {
            SearchActivity.Edited => AppStrings.Edited,
            SearchActivity.Inspected => AppStrings.Inspected,
            SearchActivity.Either => AppStrings.Either,
            _ => string.Empty
        };
        var window = options.ActivityWithin is { } within
            ? string.Format(AppStrings.SearchTimeWindow, SearchQueryText.FormatWindow(within))
            : string.Empty;
        return string.Format(
            AppStrings.SearchOptionsSummary, string.Join(", ", fields.Where(field => field is not null)),
            options.MatchCase ? AppStrings.CaseSensitive : AppStrings.IgnoreCase,
            options.Whole ? AppStrings.WholeText : AppStrings.Substring, types,
            options.Activity == SearchActivity.None ? string.Empty : string.Format(AppStrings.SearchActivitySummary, activity, window),
            options.KeyModified is { } modified
                ? string.Format(AppStrings.SearchKeyModifiedSummary, SearchQueryText.FormatKeyModified(modified))
                : string.Empty);
    }

    internal static IEnumerable<ToolComparison> WorkspaceComparisons(RegistryWorkspace workspace)
    {
        if (workspace.Tabs.Length > 0)
        {
            yield return new ToolComparison(string.Empty, string.Join("\n", workspace.Tabs.Select(Address)), string.Empty, AppStrings.Tabs);
        }

        if (workspace.Searches.Length > 0)
        {
            yield return new ToolComparison(
                string.Empty, string.Join("\n", workspace.Searches.Select(search => search.Name)), string.Empty, AppStrings.SavedSearches);
        }

        if (workspace.Watches.Length > 0)
        {
            yield return new ToolComparison(
                string.Empty,
                string.Join(
                    "\n",
                    workspace.Watches.Select(watch =>
                        Address(watch.Location)
                        + (watch.ValueName is { } name
                            ? string.Format(AppStrings.WatchValueSuffix, (name.Length == 0 ? AppStrings.DefaultValueName : name))
                            : AppStrings.WatchBranchSuffix))), string.Empty, AppStrings.Watches);
        }
    }

    internal static (string Title, string Description) EmptyState(ToolKind tool, bool searching)
    {
        if (searching)
        {
            return (AppStrings.NoMatches, AppStrings.TryAnotherNameOrRegistryPath);
        }

        return tool switch
        {
            ToolKind.Watches => (AppStrings.NoObservationsYet, AppStrings.ToolPresentationStartWatchSeeChangesBranch),
            ToolKind.Notes => (AppStrings.NoNotesYet, AppStrings.ToolPresentationSelectRegistryKeyWriteFirst),
            _ => (AppStrings.NoRecordedEdits, AppStrings.ToolPresentationEditsMadeByAppAppear)
        };
    }

    internal static string JournalGlyph(JournalOperation operation)
    {
        return operation switch
        {
            JournalOperation.CreateKey or JournalOperation.CopyKey => "\uE8B7",
            JournalOperation.RenameKey or JournalOperation.RenameValue => "\uE8AC",
            JournalOperation.DeleteKey or JournalOperation.DeleteValue => "\uE74D",
            JournalOperation.CreateValue => "\uE710",
            JournalOperation.EditValue => "\uE70F",
            JournalOperation.Revert => "\uE7A7",
            JournalOperation.Activity => "\uE946",
            _ => "\uE81C"
        };
    }

    internal static string JournalIconStyleKey(JournalEntry entry)
    {
        return entry switch
        {
            { Error: not null } => "JournalFailedIconStyle",
            { After: null } => "JournalEditedIconStyle",
            { OperationKind: JournalOperation.CreateKey or JournalOperation.CopyKey or JournalOperation.CreateValue } =>
                "JournalCreatedIconStyle",
            { OperationKind: JournalOperation.EditValue } => "JournalEditedIconStyle",
            { OperationKind: JournalOperation.RenameKey or JournalOperation.RenameValue } => "JournalRenamedIconStyle",
            { OperationKind: JournalOperation.DeleteKey or JournalOperation.DeleteValue } => "JournalFailedIconStyle",
            { OperationKind: JournalOperation.Revert } => "JournalRevertedIconStyle",
            _ => "ToolIconStyle"
        };
    }

    internal static string JournalTarget(JournalEntry entry)
    {
        var names = entry.Before.SelectMany(state => state.Scope.ValueNames ?? [])
            .Select(name => name.Length == 0 ? AppStrings.DefaultValueName : name).ToArray();
        return entry.Path + (names.Length == 0 ? string.Empty : " · " + string.Join(", ", names));
    }

    public static string DayLabel(DateTimeOffset time, DateTime today)
    {
        var day = time.LocalDateTime.Date;
        return day == today.Date ? AppStrings.Today : day == today.Date.AddDays(-1) ? AppStrings.Yesterday : day.ToString("D");
    }

    public static string JournalStatus(JournalEntry entry, bool reverted)
    {
        return entry.Status
               + (reverted ? AppStrings.RevertedSuffix : entry.Reverts is not null ? AppStrings.RevertEditSuffix : string.Empty);
    }

    public static ToolComparison Compare(RegistryDifference change)
    {
        return new ToolComparison(
            change.Location.Address + (change.Before is not null || change.After is not null ? "\n" + change.Name : string.Empty),
            ValuePreview(
                change.Before,
                change.Kind == RegistryChangeKind.KeyRemoved ? AppStrings.KeyExists :
                change.Kind == RegistryChangeKind.KeyAdded ? AppStrings.KeyAbsent : AppStrings.ValueAbsent),
            ValuePreview(
                change.After,
                change.Kind == RegistryChangeKind.KeyAdded ? AppStrings.KeyExists :
                change.Kind == RegistryChangeKind.KeyRemoved ? AppStrings.KeyAbsent : AppStrings.ValueAbsent), BeforeValue: change.Before,
            AfterValue: change.After);
    }

    public static string ValuePreview(RegistryValue? value, string? fallback = null)
    {
        return value is null
            ? fallback ?? AppStrings.ValueAbsent
            : string.Format(AppStrings.ValuePreview, value.DisplayName, value.TypeName, value.Data.Length, value.DisplayPreview);
    }
}
