// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.ViewModels.Browser;

public sealed partial class BrowserViewModel
{
    internal event Action<string, string, bool>? HistoryNotice;

    internal event Func<Guid, Task>? HistoryJournalRequested;

    private readonly List<EditAction> _undoEdits = [];
    private readonly List<EditAction> _redoEdits = [];
    private Guid _historyJournalEntry;
    private RegistryLocation? _historyTarget;
    private string? _historyValue;

    internal Func<string, string, Task<bool>>? ConfirmHistoryChange { get; set; }

    public string UndoLabel => HistoryLabel(this._undoEdits, AppStrings.EditHistory_Undo);

    public string RedoLabel => HistoryLabel(this._redoEdits, AppStrings.EditHistory_Redo);

    public string UndoHelp => HistoryHelp(this._undoEdits, AppStrings.EditHistory_Undo, "Ctrl+Z", AppStrings.EditHistory_NoEditsToUndo);

    public string RedoHelp => HistoryHelp(this._redoEdits, AppStrings.EditHistory_Redo, "Ctrl+Y", AppStrings.EditHistory_NoEditsToRedo);

    private bool CanUndo => this.CanPrompt && this._undoEdits.LastOrDefault() is { BlockedReason: null };

    private bool CanRedo => this.CanPrompt && this._redoEdits.LastOrDefault() is { BlockedReason: null };

    private static string HistoryLabel(List<EditAction> stack, string verb)
    {
        if (stack.LastOrDefault() is not { } edit)
        {
            return verb;
        }

        return edit.BlockedReason is null
            ? string.Format(AppStrings.EditHistory_Action, verb, edit.Label)
            : string.Format(AppStrings.EditHistory_ActionUnavailable, verb);
    }

    private static string HistoryTarget(EditAction edit)
    {
        return edit.Target.Address
               + $" · {edit.Target.Machine ?? AppStrings.RegistryLocation_ThisComputer}"
               + string.Format(
                   AppStrings.EditHistory_RegistryViewSuffix,
                   (edit.Target.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64))
               + (edit.ValueName is null
                   ? string.Empty
                   : "\n" + (edit.ValueName.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : edit.ValueName));
    }

    private static string HistoryHelp(List<EditAction> stack, string verb, string shortcut, string emptyMessage)
    {
        return stack.LastOrDefault() is { } edit
            ? $"{HistoryLabel(stack, verb)} ({shortcut})\n{HistoryTarget(edit)}"
              + (edit.BlockedReason is null ? string.Empty : "\n" + edit.BlockedReason)
            : string.Format(emptyMessage, shortcut);
    }

    private void HistoryChanged()
    {
        this.OnPropertyChanged(nameof(this.UndoLabel));
        this.OnPropertyChanged(nameof(this.RedoLabel));
        this.OnPropertyChanged(nameof(this.UndoHelp));
        this.OnPropertyChanged(nameof(this.RedoHelp));
        this.UndoCommand.NotifyCanExecuteChanged();
        this.RedoCommand.NotifyCanExecuteChanged();
    }

    private void RememberEdit(List<JournalEntry> recorded, bool succeeded)
    {
        var changed = recorded.Where(entry => entry.After is null || entry.HasChanges).ToArray();
        if (changed.Length == 0 || this._closed)
        {
            return;
        }

        if (!succeeded || changed.Any(entry => entry.After is null || entry.Error is not null))
        {
            this.BlockHistory(changed, AppStrings.EditHistory_FinalStateUnknown);
            return;
        }

        var entry = changed[0];
        var scope = entry.Before[0].Scope;
        var value = scope.ValueNames?.FirstOrDefault();
        var name = value is null ? scope.Location.Name : value.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : value;
        var label = changed.Length > 1
            ? string.Format(AppStrings.EditHistory_DeleteItems, changed.Length)
            : entry.OperationKind switch
            {
                JournalOperation.CreateKey => string.Format(AppStrings.EditHistory_CreateKey, name),
                JournalOperation.RenameKey => string.Format(AppStrings.EditHistory_RenameKey, name),
                JournalOperation.DeleteKey => string.Format(AppStrings.EditHistory_DeleteKey, name),
                JournalOperation.CopyKey => string.Format(AppStrings.EditHistory_PasteKey, name),
                JournalOperation.CreateValue => string.Format(AppStrings.EditHistory_CreateValue, name),
                JournalOperation.EditValue => string.Format(AppStrings.EditHistory_EditValue, name),
                JournalOperation.RenameValue => string.Format(AppStrings.EditHistory_RenameValue, name),
                JournalOperation.DeleteValue => string.Format(AppStrings.EditHistory_DeleteValue, name),
                _ => entry.DisplayOperation
            };
        this._undoEdits.Add(
            new EditAction(
                changed.Select(item => item.Id).ToArray(), label, scope.Location, value,
                changed.Any(item => item.Before.Any(state => state.Scope.ValueNames is null))));
        this._redoEdits.Clear();
        this.HistoryChanged();
    }

    private void BlockHistory(IReadOnlyList<JournalEntry> recorded, string reason)
    {
        var entry = recorded.Last();
        this._historyJournalEntry = entry.Id;
        // A blocked action displays its reason instead of an undo or redo label.
        this._undoEdits.Add(
            new EditAction(recorded.Select(item => item.Id).ToArray(), string.Empty, entry.Before[0].Scope.Location, null, false, reason));
        this._redoEdits.Clear();
        this.HistoryChanged();
        this.HistoryNotice?.Invoke(AppStrings.EditHistory_UndoHistoryNeedsReview, reason, true);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private Task UndoAsync()
    {
        return this.ApplyHistoryAsync(false);
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private Task RedoAsync()
    {
        return this.ApplyHistoryAsync(true);
    }

    private async Task ApplyHistoryAsync(bool redo)
    {
        var from = redo ? this._redoEdits : this._undoEdits;
        var to = redo ? this._undoEdits : this._redoEdits;
        if (!this.CanPrompt || from.LastOrDefault() is not { BlockedReason: null } edit || this.Registry.Journal is not { } journal)
        {
            return;
        }

        var verb = redo ? AppStrings.EditHistory_Redo : AppStrings.EditHistory_Undo;
        this.CanPrompt = false;
        var recorded = new List<JournalEntry>();
        try
        {
            if (edit.HasKeys
                && this.ConfirmHistoryChange is { } confirm
                && !await confirm(
                    string.Format(AppStrings.EditHistory_ConfirmHistoryAction, verb, edit.Label),
                    string.Format(AppStrings.EditHistory_ConfirmBranchHistoryChange, HistoryTarget(edit))))
            {
                return;
            }

            if (this._closed)
            {
                return;
            }

            using var connection = RemoteRegistryCredentials.Retain((string?[])[edit.Target.Machine]);
            this._historyJournalEntry = edit.Entries.Last();
            try
            {
                await Task.Run(() => journal.TrackEdits(() => journal.Revert(edit.Entries, this._editCancellation.Token), recorded));
            }
            catch (Exception ex)
            {
                this.EditFailed?.Invoke(ex);
                if (this._closed)
                {
                    return;
                }

                var changed = recorded.Where(entry => entry.After is null || entry.HasChanges).ToArray();
                if (recorded.Count > 0)
                {
                    this._historyJournalEntry = recorded.Last().Id;
                    this.RegistryChanged?.Invoke(this, EventArgs.Empty);
                }

                if (changed.Length > 0)
                {
                    this.BlockHistory(changed, string.Format(AppStrings.EditHistory_ChangeIncomplete, verb, ex.Message));
                    await this.RefreshHistoryViewsAsync(recorded);
                }
                else
                {
                    this.HistoryNotice?.Invoke(
                        redo ? AppStrings.EditHistory_CannotRedo : AppStrings.EditHistory_CannotUndo, ex.Message, true);
                }

                return;
            }

            from.RemoveAt(from.Count - 1);
            to.Add(edit with { Entries = recorded.Select(entry => entry.Id).ToArray() });
            this._historyJournalEntry = recorded.Last().Id;
            this.HistoryChanged();
            var final = recorded.Last();
            var after = final.After!;
            var restored = after.FirstOrDefault(state => state.Snapshot.Keys.Length > 0) ?? after[0];
            this._historyTarget = restored.Scope.ValueNames is null && restored.Snapshot.Keys.Length == 0
                ? restored.Scope.Location.Parent ?? restored.Scope.Location
                : restored.Scope.Location;
            this._historyValue = restored.Scope.ValueNames is null ? null : restored.Snapshot.Keys[0].Values.FirstOrDefault()?.Name;
            this.RegistryChanged?.Invoke(this, EventArgs.Empty);
            if (await this.RefreshHistoryViewsAsync(recorded) && !this._closed)
            {
                var title = redo ? AppStrings.EditHistory_ChangeRedone : AppStrings.EditHistory_ChangeUndone;
                this.Status = title + ": " + edit.Label;
                this.HistoryNotice?.Invoke(title, edit.Label + "\n" + HistoryTarget(edit), false);
            }
        }
        finally
        {
            this.CanPrompt = !this._closed;
        }
    }

    private async Task<bool> RefreshHistoryViewsAsync(IReadOnlyList<JournalEntry> recorded)
    {
        try
        {
            await Task.WhenAll(
                this.RefreshAfterHistoryAsync(recorded, true),
                this._historyBroadcaster?.PublishAsync(this, recorded) ?? Task.CompletedTask);

            return true;
        }
        catch (Exception ex)
        {
            this.EditFailed?.Invoke(ex);
            this.HistoryNotice?.Invoke(
                AppStrings.Browser_RefreshFailed, string.Format(AppStrings.EditHistory_RegistryChanged, ex.Message), true);
            return false;
        }
    }

    internal async Task RefreshAfterHistoryAsync(IReadOnlyList<JournalEntry> recorded, bool selectChangedValue = false)
    {
        if (this._closed)
        {
            return;
        }

        await this.WaitForNavigationAsync();
        if (this._closed)
        {
            return;
        }

        var destination = this.Location;
        foreach (var entry in recorded.Where(entry => entry.After is not null))
        {
            foreach (var pair in entry.Before.Zip(entry.After!))
            {
                var removed = pair.First.Scope.Location;
                if (pair.First.Scope.ValueNames is null
                    && pair.First.Snapshot.Keys.Length > 0
                    && pair.Second.Snapshot.Keys.Length == 0
                    && this.LocationAfterKeyChange(removed, null) is { } parent)
                {
                    var replacement = entry.After!.FirstOrDefault(state =>
                            state.Scope.ValueNames is null
                            && state.Snapshot.Keys.Length > 0
                            && state.Scope.Location.Parent == removed.Parent)
                        ?.Scope.Location;
                    destination = replacement is null ? parent : this.LocationAfterKeyChange(removed, replacement.Name) ?? parent;
                }
            }
        }

        this.TreeRefreshRequested?.Invoke();
        await this.NavigateAsync(destination, !destination.IsSameLocation(this.Location));
        if (selectChangedValue && this._historyTarget?.IsSameLocation(this.Location) == true && this._historyValue is { } name)
        {
            this.SelectedEntry = this.Entries.FirstOrDefault(entry =>
                entry.Value?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true);
        }
        else if (selectChangedValue && this._historyTarget?.Parent?.IsSameLocation(this.Location) == true)
        {
            this.SelectedEntry = this.Entries.FirstOrDefault(entry => entry.Key?.IsSameLocation(this._historyTarget) == true);
        }
    }

    [RelayCommand]
    private Task ShowHistoryJournalAsync()
    {
        return this.HistoryJournalRequested?.Invoke(this._historyJournalEntry) ?? Task.CompletedTask;
    }

    [RelayCommand]
    private async Task GoToHistoryChangeAsync()
    {
        if (this._historyTarget is not { } location || this._closed)
        {
            return;
        }

        await this.NavigateAsync(location);
        if (this._historyValue is { } name)
        {
            this.SelectedEntry = this.Entries.FirstOrDefault(entry =>
                entry.Value?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true);
        }
    }

    private sealed record EditAction(
        Guid[] Entries,
        string Label,
        RegistryLocation Target,
        string? ValueName,
        bool HasKeys,
        string? BlockedReason = null);
}
