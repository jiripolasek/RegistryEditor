// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Snapshots;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Settings;

namespace JPSoftworks.Regedit.Models.Tools;

internal static class ToolPresentation
{
    internal const string FluentSystemIconsFontFamily = "/Assets/Fonts/FluentSystemIcons-Regular.ttf#FluentSystemIcons-Regular";

    internal static readonly ToolChoice[] Tools =
    [
        new(ToolKind.Favorites, AppStrings.Tool_Favorites, AppStrings.Tool_Favorites, "\uE728"),
        new(ToolKind.Watches, AppStrings.Tool_Watches, AppStrings.Tool_Watches, "\uE7B3"),
        new(ToolKind.Journal, AppStrings.Tool_Journal, AppStrings.Tool_ChangeJournal, "\uE81C"),
        new(ToolKind.Notes, AppStrings.Tool_Notes, AppStrings.Tool_Notes, "\uF56B"),
        new(ToolKind.Agent, AppStrings.Tool_AgentChat, AppStrings.Tool_AgentChat, "\uE8BD")
    ];

    internal static string AnomalyScanDescription => AppStrings.AnomalyScan_Description;

    internal static string RemoteKeyNameScanCoverage => AppStrings.AnomalyScan_RemoteKeyNameScanCoverage;

    internal static ToolChoice Choice(this ToolKind kind)
    {
        return Tools.First(tool => tool.Kind == kind);
    }

    internal static string ListCount(int count, int selected, bool notes = false)
    {
        var singular = AppLanguages.UseSingular(count);
        var format = notes ? singular ? AppStrings.NoteCount_Singular : AppStrings.NoteCount_Plural :
            singular ? AppStrings.Selection_ItemCountSingular : AppStrings.Selection_ItemCountPlural;
        return string.Format(format, count)
               + (selected > 0 ? string.Format(AppStrings.Selection_SelectedCountSuffix, selected) : string.Empty);
    }

    internal static string Address(RegistryLocation? location)
    {
        return location is null
            ? AppStrings.ToolPanel_SelectARegistryTab
            : location.Address
              + (location.View == Microsoft.Win32.RegistryView.Registry32
                  ? AppStrings.RegistryView_View32BitSuffix
                  : AppStrings.RegistryView_View64BitSuffix);
    }

    internal static string SearchOptionsText(SearchOptions options)
    {
        if (options.FindAnomalies)
        {
            return AnomalyScanDescription;
        }

        var fields = new[]
        {
            options.Keys ? AppStrings.SearchFilter_KeyNames : null, options.Values ? AppStrings.SearchFilter_ValueNames : null,
            options.Data ? AppStrings.SearchFilter_ValueData : null, options.Notes ? AppStrings.SearchFilter_Notes : null
        };
        var types = options.Types is { Length: > 0 }
            ? string.Join(", ", options.Types.Select(type => new RegistryValue(string.Empty, type, []).TypeName))
            : AppStrings.SearchFilter_AllTypes;
        var activity = options.Activity switch
        {
            SearchActivity.Edited => AppStrings.SearchActivity_Edited,
            SearchActivity.Inspected => AppStrings.SearchActivity_Inspected,
            SearchActivity.Either => AppStrings.SearchActivity_Either,
            _ => string.Empty
        };
        var window = options.ActivityWithin is { } within
            ? string.Format(AppStrings.SearchActivity_SearchTimeWindow, SearchQueryText.FormatWindow(within))
            : string.Empty;
        return string.Format(
            AppStrings.SearchResults_SearchOptionsSummary, string.Join(", ", fields.Where(field => field is not null)),
            options.MatchCase ? AppStrings.SearchFilter_CaseSensitive : AppStrings.SearchFilter_IgnoreCase,
            options.Whole ? AppStrings.SearchFilter_WholeText : AppStrings.SearchFilter_Substring, types,
            options.Activity == SearchActivity.None
                ? string.Empty
                : string.Format(AppStrings.SearchResults_SearchActivitySummary, activity, window),
            options.KeyModified is { } modified
                ? string.Format(AppStrings.SearchResults_SearchKeyModifiedSummary, SearchQueryText.FormatKeyModified(modified))
                : string.Empty);
    }

    internal static IEnumerable<ToolComparison> WorkspaceComparisons(RegistryWorkspace workspace)
    {
        if (workspace.Tabs.Length > 0)
        {
            yield return new ToolComparison(
                string.Empty, string.Join("\n", workspace.Tabs.Select(Address)), string.Empty, AppStrings.Workspace_Tabs);
        }

        if (workspace.Searches.Length > 0)
        {
            yield return new ToolComparison(
                string.Empty, string.Join("\n", workspace.Searches.Select(search => search.Name)), string.Empty,
                AppStrings.Tool_SavedSearches);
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
                            ? string.Format(
                                AppStrings.WatchScope_WatchValueSuffix,
                                (name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name))
                            : AppStrings.WatchScope_WatchBranchSuffix))), string.Empty, AppStrings.Tool_Watches);
        }
    }

    internal static (string Title, string Description) EmptyState(ToolKind tool, bool searching)
    {
        if (searching)
        {
            return (AppStrings.ToolList_NoMatches, AppStrings.ToolList_TryAnotherNameOrRegistryPath);
        }

        return tool switch
        {
            ToolKind.Watches => (AppStrings.WatchStatus_NoObservationsYet, AppStrings.Watch_EmptyHint),
            ToolKind.Notes => (AppStrings.Notes_NoNotesYet, AppStrings.Notes_FirstNoteHint),
            _ => (AppStrings.Journal_NoRecordedEdits, AppStrings.Journal_EmptyHint)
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
            .Select(name => name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name).ToArray();
        return entry.Path + (names.Length == 0 ? string.Empty : " · " + string.Join(", ", names));
    }

    public static string DayLabel(DateTimeOffset time, DateTime today)
    {
        var day = time.LocalDateTime.Date;
        return day == today.Date ? AppStrings.Date_Today : day == today.Date.AddDays(-1) ? AppStrings.Date_Yesterday : day.ToString("D");
    }

    public static string JournalStatus(JournalEntry entry, bool reverted)
    {
        return entry.Status
               + (reverted ? AppStrings.JournalStatus_RevertedSuffix :
                   entry.Reverts is not null ? AppStrings.JournalStatus_RevertEditSuffix : string.Empty);
    }

    public static ToolComparison Compare(RegistryDifference change)
    {
        return new ToolComparison(
            change.Location.Address + (change.Before is not null || change.After is not null ? "\n" + change.Name : string.Empty),
            ValuePreview(
                change.Before,
                change.Kind == RegistryChangeKind.KeyRemoved ? AppStrings.ToolComparison_KeyExists :
                change.Kind == RegistryChangeKind.KeyAdded ? AppStrings.ToolComparison_KeyAbsent : AppStrings.ToolComparison_ValueAbsent),
            ValuePreview(
                change.After,
                change.Kind == RegistryChangeKind.KeyAdded ? AppStrings.ToolComparison_KeyExists :
                change.Kind == RegistryChangeKind.KeyRemoved ? AppStrings.ToolComparison_KeyAbsent : AppStrings.ToolComparison_ValueAbsent),
            BeforeValue: change.Before, AfterValue: change.After);
    }

    public static string ValuePreview(RegistryValue? value, string? fallback = null)
    {
        return value is null
            ? fallback ?? AppStrings.ToolComparison_ValueAbsent
            : string.Format(
                AppStrings.ToolDetails_ValuePreview, value.DisplayName, value.TypeName, value.Data.Length, value.DisplayPreview);
    }
}
