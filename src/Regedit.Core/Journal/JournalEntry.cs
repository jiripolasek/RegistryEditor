// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json.Serialization;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Snapshots;

namespace JPSoftworks.Regedit.Core.Journal;

public sealed record JournalEntry(
    Guid Id,
    DateTimeOffset Time,
    string Operation,
    JournalState[] Before,
    JournalState[]? After,
    string? Error = null,
    Guid? Reverts = null,
    RegistryLocation? ActivityLocation = null,
    string? Activity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JournalOperation? Kind = null)
{
    public JournalOperation OperationKind => this.Kind
                                             ?? (this.Activity is not null ? JournalOperation.Activity :
                                                 this.Reverts.HasValue ? JournalOperation.Revert :
                                                 JournalOperations.FromLegacy(this.Operation));

    [JsonIgnore]
    public string DisplayOperation => this.OperationKind.DisplayLabel(this.Operation);

    [JsonIgnore]
    public bool IsCompleted => this.After is not null && this.Error is null && this.Activity is null;

    public string Summary => $"{this.Time.ToLocalTime():G} · {this.DisplayOperation}";

    public string Path => this.Before.FirstOrDefault()?.Scope.Location.Address ?? this.ActivityLocation?.Address ?? string.Empty;

    public string Status => this.After is null ? CoreStrings.JournalEntryIncompleteInspectRegistryBeforeContinuing :
        this.Error is not null ? string.Format(CoreStrings.JournalFailure, this.Error) :
        this.Activity is not null ? CoreStrings.JournalEntryRecordedActivityAutomaticRevertUnavailable : CoreStrings.Completed;

    [JsonIgnore]
    public bool HasChanges => this.After is { } after
                              && (this.OperationKind == JournalOperation.RenameKey
                                  || this.Before.Zip(after).Any(pair => !RegistryJournal.Same(pair.First, pair.Second)));

    [JsonIgnore]
    public IReadOnlyList<RegistryDifference> Differences => this.GetDifferences(CancellationToken.None).ToArray();

    internal IEnumerable<RegistryDifference> GetDifferences(CancellationToken token) => this.After is null
        ? []
        : this.Before.Zip(this.After)
            .SelectMany(pair => new RegistryComparison(pair.First.Snapshot, pair.Second.Snapshot, token).Differences);

    public string? RevertUnavailableReason(IReadOnlySet<Guid> reverted)
    {
        if (this.Activity is not null || this.OperationKind == JournalOperation.Activity)
        {
            return CoreStrings.ExternalOperationNotReversible;
        }

        if (this.After is null || this.Error is not null)
        {
            return CoreStrings.JournalEntryIncompletePartiallyFailedOperationsRequire;
        }

        if (this.OperationKind == JournalOperation.Unknown || !Enum.IsDefined(this.OperationKind))
        {
            return CoreStrings.JournalEntryJournalOperationUnknownInspectRecorded;
        }

        return reverted.Contains(this.Id) ? CoreStrings.ThisEditWasAlreadyReverted : null;
    }

    public static HashSet<Guid> GetRevertedIds(IReadOnlyList<JournalEntry> history)
    {
        var reverted = new HashSet<Guid>();
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var item = history[i];
            if (item.Reverts is { } original
                && item.OperationKind == JournalOperation.Revert
                && item.After is not null
                && item.Error is null
                && !reverted.Contains(item.Id))
            {
                reverted.Add(original);
            }
        }

        return reverted;
    }
}
