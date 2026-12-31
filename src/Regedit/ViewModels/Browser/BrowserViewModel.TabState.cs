// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Models.Registry;

namespace JPSoftworks.Regedit.ViewModels.Browser;

public sealed partial class BrowserViewModel
{
    internal bool PendingFindDialog { get; set; }

    internal Task ShowInitialDialogAsync()
    {
        if (!this.PendingFindDialog)
        {
            return this.InspectInitialValueAsync();
        }

        if (this.IsLoading || this._closed)
        {
            return Task.CompletedTask;
        }

        this.PendingFindDialog = false;
        return this.NavigationVersion == 0 && this.HasSnapshot
            ? this.Search.FindCommand.ExecuteAsync(null)
            : Task.CompletedTask;
    }

    internal bool CanMoveTab => this.CanPrompt && !this.IsLoading && !this.IsUpdatingValue && !this.Snapshots.IsBusy
                               && !this.Branches.HasRunningCommands && !this.Search.FindCommand.IsRunning;

    internal void CopyTabStateFrom(BrowserViewModel source)
    {
        this._history = source._history.Copy();
        this._navigationVersion = source._navigationVersion;
        this._undoEdits.AddRange(source._undoEdits);
        this._redoEdits.AddRange(source._redoEdits);
        this._historyJournalEntry = source._historyJournalEntry;
        this._historyTarget = source._historyTarget;
        this._historyValue = source._historyValue;
        this.Search.CopyTabStateFrom(source.Search);
        this.IsInspectorOpen = source.IsInspectorOpen;
        this.PendingInspection = source.PendingInspection;
        this.PendingFindDialog = source.PendingFindDialog;
        this.ShowKeysInList = source.ShowKeysInList;
        this.ShowParentKeyInList = source.ShowParentKeyInList;
        this.Filter = source.Filter;

        var rows = new Dictionary<RegistryEntry, RegistryEntry>(source._allEntries.Count + 1, ReferenceEqualityComparer.Instance);
        this._allEntries = source._allEntries.Select(CopyEntry).ToList();
        this.LastSnapshotSize = this._allEntries.Count;
        if (source._parentEntry is { } parent)
        {
            this._parentEntry = CopyEntry(parent);
        }

        this.HasSnapshot = source.HasSnapshot;
        this.ApplyNotes();
        this.RestoreLayoutOptions(source.CaptureLayout());
        if (this.HasSnapshot && source.PendingFilter.IsCompletedSuccessfully && this.SortColumn == source.SortColumn
            && this.SortDescending == source.SortDescending && this.SortColumn != RegistrySortColumn.Notes
            && source.Entries.All(rows.ContainsKey))
        {
            this._filterCancellation?.Cancel();
            this.PublishRows(source.Entries.Select(entry => rows[entry]).ToList(), false);
        }
        else
        {
            this.ApplyFilter();
        }

        if (source.HasSelection)
        {
            var selection = source.SelectedEntries.Where(rows.ContainsKey).Select(entry => rows[entry]).ToArray();
            var visible = new HashSet<RegistryEntry>(selection, ReferenceEqualityComparer.Instance);
            visible.IntersectWith(this.Entries);
            this.SetSelection(selection.Where(visible.Remove));
        }

        this.Error = source.Error;

        RegistryEntry CopyEntry(RegistryEntry entry)
        {
            var copy = entry.CopyForTransfer();
            rows.Add(entry, copy);
            return copy;
        }
    }
}
