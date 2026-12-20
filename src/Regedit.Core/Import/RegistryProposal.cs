// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using JPSoftworks.Regedit.Core.Export;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Core.Import;

public sealed class RegistryProposal
{
    public enum ApplyStatus { Applied, OutOfDate, Incomplete, LinkedTarget }

    public event EventHandler? OutcomeChanged;

    public const int MaximumEdits = 16;
    private const int MaximumValuesPerPage = 32;
    private const int MaximumValueBytes = 2048;

    public static string DisplayTitle => CoreStrings.RegistryProposal_Title;

    public RegistryLocation Target { get; }

    public IReadOnlyList<ValueEdit> Edits { get; }

    public string Source { get; }

    public KeyRename? Rename { get; }

    public RegistryLocation? RenameDestination => this.Rename is { } rename ? this.Target.Parent!.Child(rename.NewName) : null;

    public int ChangeCount => this.Edits.Count + (this.Rename is null ? 0 : 1);

    public ApplyOutcome? Outcome { get; private set; }

    private RegistryProposal(RegistryLocation target, ValueEdit[] edits, string source, KeyRename? rename = null)
    {
        this.Target = target;
        this.Edits = Array.AsReadOnly(edits);
        this.Source = source;
        this.Rename = rename;
    }

    public static bool SupportsReadTarget(RegistryLocation? target) => target is
                                                                       {
                                                                           Hive: { } hive, SubKey: not null, Machine: null,
                                                                           View: RegistryView.Registry32 or RegistryView.Registry64
                                                                       }
                                                                       && RegistryLocation.Roots.Any(root => root.Hive == hive)
                                                                       && !target.SubKey.Any(IsNonPrinting);

    public static bool SupportsTarget(RegistryLocation? target) =>
        target is { Hive: RegistryHive.CurrentUser, SubKey.Length: > 0 } && SupportsReadTarget(target);

    public static bool SupportsValueTarget(RegistryLocation target, RegistryLocation key) =>
        SupportsTarget(key) && key.IsAtOrBelow(target);

    public static RegistryProposal ProposeRename(RegistryService registry, RegistryLocation target, string newName, CancellationToken token)
    {
        var destination = RenameTo(target, newName);
        using var key = registry.OpenProposalKey(target, additionalRights: 0, token);
        var lastWrite = RegistryService.ReadLastWriteTime(key) ?? throw new IOException(CoreStrings.RegistryProposal_VerifyLastWriteFailed);
        var sourceKeyPath = RegistryKeyIdentity.Path(key);
        if (DestinationExists(registry, target, destination, token))
        {
            throw new IOException(CoreStrings.RegistryProposal_KeyAlreadyExists);
        }

        var sourceHash = ReadSourceHash(key, target, token)
                         ?? throw new IOException(CoreStrings.RegistryProposal_SourceChangedDuringPreparation);
        return new(target, [], string.Empty, new KeyRename(newName, sourceKeyPath, lastWrite, sourceHash));
    }

    public static RegistryProposal RestoreRename(RegistryLocation target, KeyRename rename)
    {
        _ = RenameTo(target, rename.NewName);
        if (string.IsNullOrEmpty(rename.SourceKeyPath) || rename.SourceLastWrite == default)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_MissingRenameSource, nameof(rename));
        }

        return new(target, [], string.Empty, rename);
    }

    public RegistryProposal WithRename(RegistryProposal proposal)
    {
        if (this.Rename is not null
            || this.Outcome is not null
            || !this.Target.IsSameLocation(proposal.Target)
            || proposal is not { Rename: { } rename, Edits.Count: 0, Outcome: null })
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_MixedTargetMismatch, nameof(proposal));
        }

        return new(this.Target, this.Edits.ToArray(), this.Source, rename);
    }

    public static ValuePage ReadValuePage(RegistryService registry, RegistryLocation target, int offset, CancellationToken token)
    {
        if (!SupportsReadTarget(target))
        {
            throw new ArgumentException(CoreStrings.RegistrySelection_LocalKeyRequired, nameof(target));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        using var key = registry.Open(target);
        var names = RegistryService.ReadNames(key, target, subKeys: false, cancellationToken: token);
        var first = Math.Min(offset, names.Length);
        var count = Math.Min(names.Length - first, MaximumValuesPerPage);
        var values = new List<ValueSnapshot>(count);
        foreach (var name in names.AsSpan(first, count))
        {
            token.ThrowIfCancellationRequested();
            if (RegistryService.ReadValueMetadata(key, name) is not { } metadata)
            {
                continue;
            }

            RegistryValue? value = null;
            if (metadata.Size <= MaximumValueBytes)
            {
                try
                {
                    value = RegistryService.ReadValue(key, name, new JournalCaptureBudget(MaximumValueBytes), cancellationToken: token);
                }
                catch (IOException)
                {
                    // Keep the metadata if the data grows past the limit or changes repeatedly during the read.
                }
            }

            values.Add(
                value is null ? new(name, metadata.Type, metadata.Size, null) : new(name, value.Type, (uint)value.Data.Length, value));
        }

        var next = first + count;
        return new(names.Length, next < names.Length ? next : null, values.ToArray());
    }

    public static bool CanProposeValue(RegistryValue value) => SupportsName(value.Name)
                                                               && SupportsType(value.Type)
                                                               && value.Data.Length <= MaximumValueBytes
                                                               && value.GetAnomaly() is null;

    public static Task<RegistryProposal> CreateAsync(
        RegistryLocation target,
        IReadOnlyCollection<RegistryValue> observed,
        IReadOnlyDictionary<string, string> replacements,
        string reason,
        CancellationToken token) => CreateAsync(
        target,
        replacements.Select(replacement => new ValueReplacement(
            target,
            observed.FirstOrDefault(value => StringComparer.OrdinalIgnoreCase.Equals(value.Name, replacement.Key))
            ?? throw new ArgumentException(CoreStrings.RegistryProposal_UnsupportedTarget), replacement.Value)).ToArray(), reason, token);

    public static async Task<RegistryProposal> CreateAsync(
        RegistryLocation target,
        IReadOnlyList<ValueReplacement> replacements,
        string reason,
        CancellationToken token)
    {
        CheckTarget(target);
        if (replacements.Count is < 1 or > MaximumEdits)
        {
            throw new ArgumentException(string.Format(CoreStrings.RegistryProposal_EditLimit, MaximumEdits));
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 512)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_InvalidReason);
        }

        var edits = new List<ValueEdit>();
        var namesByKey = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, before, data) in replacements)
        {
            token.ThrowIfCancellationRequested();
            if (!SupportsValueTarget(target, key) || !CanProposeValue(before) || !AddValueName(namesByKey, key, before.Name))
            {
                throw new ArgumentException(CoreStrings.RegistryProposal_DuplicateTarget);
            }

            if (data.Length > MaximumValueBytes)
            {
                throw new ArgumentException(CoreStrings.RegistryProposal_ValueTooLarge);
            }

            var after = before with { Data = RegistryValue.ParseData(before.Type, data, hex: false) };
            if (after.Data.Length > MaximumValueBytes)
            {
                throw new ArgumentException(CoreStrings.RegistryProposal_ValueTooLarge);
            }

            if (!before.SameData(after))
            {
                edits.Add(new(key, before, after));
            }
        }

        if (edits.Count == 0)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_NoChanges);
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\r\n" };
        writer.WriteLine("Windows Registry Editor Version 5.00");
        writer.WriteLine();
        writer.WriteLine(";Title=" + SingleLine(DisplayTitle));
        writer.WriteLine(";Description=" + SingleLine(reason));
        writer.WriteLine(
            "; "
            + SingleLine(string.Format(CoreStrings.RegistryProposal_ViewComment, target.View == RegistryView.Registry32 ? "32" : "64")));
        RegistryLocation? previousKey = null;
        foreach (var edit in edits)
        {
            if (!edit.Key.IsSameLocation(previousKey))
            {
                writer.WriteLine();
                writer.WriteLine($"[{edit.Key.Path}]");
                previousKey = edit.Key;
            }

            await RegistryExport.WriteValueAsync(writer, edit.After, token).ConfigureAwait(false);
        }

        var source = writer.ToString();
        var restored = Restore(
            target, edits.Select(edit => edit.Before).ToArray(), source, editTargets: edits.Select(edit => edit.Key).ToArray());
        if (!restored.Edits.Zip(edits).All(pair => pair.First.After.SameData(pair.Second.After)))
        {
            throw new InvalidOperationException(CoreStrings.RegistryProposal_ExportUnavailable);
        }

        return restored;
    }

    public static RegistryProposal Restore(
        RegistryLocation target,
        IReadOnlyList<RegistryValue> observed,
        string source,
        KeyRename? rename = null,
        IReadOnlyList<RegistryLocation>? editTargets = null)
    {
        CheckTarget(target);
        var renameProposal = rename is null ? null : RestoreRename(target, rename);
        if (renameProposal is not null && observed.Count == 0 && source.Length == 0 && (editTargets is null || editTargets.Count == 0))
        {
            return renameProposal;
        }

        if (observed.Count is < 1 or > MaximumEdits || editTargets is not null && editTargets.Count != observed.Count)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_InvalidEditCount);
        }

        var parsed = RegistryFileDocument.Parse(source);
        if (!parsed.CanImport
            || parsed.IsLegacy
            || parsed.Sections.Any(section => section.IsDeletion || section.Values.Count == 0)
            || parsed.Sections.Sum(section => section.Values.Count) != observed.Count)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_SavedEditsMismatch);
        }

        var namesByKey = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var edits = new List<ValueEdit>();
        foreach (var section in parsed.Sections)
        {
            var key = RegistryLocation.Parse(section.Path, target.View);
            if (!SupportsValueTarget(target, key))
            {
                throw new ArgumentException(CoreStrings.RegistryProposal_KeyOutsideScope);
            }

            foreach (var instruction in section.Values)
            {
                var before = observed[edits.Count];
                var expectedKey = editTargets is null ? target : editTargets[edits.Count];
                if (!key.IsSameLocation(expectedKey)
                    || before is not { Name: not null, Data: not null }
                    || instruction.Value is not { } after
                    || before.Name != after.Name
                    || !AddValueName(namesByKey, key, before.Name)
                    || before.Type != after.Type
                    || !CanProposeValue(before)
                    || !CanProposeValue(after)
                    || before.SameData(after))
                {
                    throw new ArgumentException(CoreStrings.RegistryProposal_SavedKeysMismatch);
                }

                edits.Add(new(key, before, after));
            }
        }

        return new(target, edits.ToArray(), source, rename);
    }

    private static bool AddValueName(Dictionary<string, HashSet<string>> namesByKey, RegistryLocation key, string name)
    {
        if (!namesByKey.TryGetValue(key.Path, out var names))
        {
            namesByKey[key.Path] = names = new(StringComparer.OrdinalIgnoreCase);
        }

        return names.Add(name);
    }

    public Task SaveAsync(string path) => this.Rename is null
        ? RegistryFileBuffer.WriteFileAsync(
            Path.GetFullPath(path), [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(this.Source)])
        : Task.FromException(new InvalidOperationException(CoreStrings.RegistryProposal_RenameExportUnavailable));

    public void RecordOutcome(ApplyOutcome outcome)
    {
        if (this.Outcome == outcome)
        {
            return;
        }

        var valid = outcome.Status switch
        {
            ApplyStatus.Applied => outcome.AppliedCount == this.ChangeCount,
            ApplyStatus.OutOfDate or ApplyStatus.LinkedTarget => outcome.AppliedCount == 0 && outcome.JournalEntryId is null,
            ApplyStatus.Incomplete => outcome.AppliedCount >= 0
                                      && outcome.AppliedCount <= this.ChangeCount
                                      && (outcome.AppliedCount > 0 || outcome.JournalEntryId is not null),
            _ => false
        };
        if (this.Outcome is not null || !valid || outcome.JournalEntryId == Guid.Empty)
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_ApplyOutcomeMismatch, nameof(outcome));
        }

        this.Outcome = outcome;
        this.OutcomeChanged?.Invoke(this, EventArgs.Empty);
    }

    public ApplyOutcome Apply(RegistryService registry)
    {
        if (this.Outcome is { } recorded)
        {
            return recorded;
        }

        var targets = this.Edits.Select(edit => edit.Key);
        if (this.Rename is not null)
        {
            targets = targets.Prepend(this.Target);
        }

        var keys = new Dictionary<string, (RegistryKey Handle, string Path)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var target in targets.DistinctBy(location => location.Path, StringComparer.OrdinalIgnoreCase))
            {
                RegistryKey key;
                try
                {
                    var rights = this.Rename is not null && target.IsSameLocation(this.Target)
                        ? RegistryRights.WriteKey
                        : RegistryRights.SetValue;
                    key = registry.OpenProposalKey(target, rights);
                }
                catch (RegistryService.SymbolicLinkException)
                {
                    return new(
                        ApplyStatus.LinkedTarget, 0, Detail: string.Format(CoreStrings.RegistryProposal_ContainsLink, target.Address));
                }
                catch (FileNotFoundException ex)
                {
                    return new(ApplyStatus.OutOfDate, 0, Detail: ex.Message);
                }

                try
                {
                    keys.Add(target.Path, (key, RegistryKeyIdentity.Path(key)));
                }
                catch
                {
                    key.Dispose();
                    throw;
                }
            }

            return this.ApplyThroughOpenKeys(registry, keys);
        }
        finally
        {
            foreach (var key in keys.Values)
            {
                key.Handle.Dispose();
            }
        }
    }

    private ApplyOutcome ApplyThroughOpenKeys(RegistryService registry, Dictionary<string, (RegistryKey Handle, string Path)> keys)
    {
        var destination = this.RenameDestination;
        var renameKey = destination is null ? null : keys[this.Target.Path].Handle;
        var lastWrite = this.Rename?.SourceLastWrite;
        if (destination is not null && this.CheckRename(registry, renameKey!, destination, lastWrite) is { } changed)
        {
            return new(ApplyStatus.OutOfDate, 0, Detail: changed);
        }

        foreach (var (target, before, _) in this.Edits)
        {
            if (!ValueMatches(keys[target.Path].Handle, before))
            {
                return new(
                    ApplyStatus.OutOfDate, 0,
                    Detail: string.Format(CoreStrings.RegistryProposal_ChangedSinceRead, before.DisplayName, target.Address));
            }
        }

        var applied = 0;
        var entries = new List<JournalEntry>();
        string? applyConflict = null;
        try
        {
            if (registry.Journal is { } journal)
            {
                journal.TrackEdits(WriteEdits, entries);
            }
            else
            {
                WriteEdits();
            }

            return new(ApplyStatus.Applied, applied, entries.LastOrDefault()?.Id);
        }
        catch (Exception ex) when (applied > 0 || entries.Any(entry => entry.After is null))
        {
            return new(ApplyStatus.Incomplete, applied, entries.LastOrDefault(entry => entry.Error is null)?.Id, ex.Message);
        }
        catch (IOException) when (applyConflict is not null)
        {
            return new(ApplyStatus.OutOfDate, 0, Detail: applyConflict);
        }

        void WriteEdits()
        {
            foreach (var (target, before, after) in this.Edits)
            {
                var key = keys[target.Path].Handle;
                registry.WriteProposalValue(
                    target, key, after, before, () =>
                    {
                        CheckKeyPath(target);
                        if (destination is not null)
                        {
                            CheckRenameState();
                        }
                    }, () =>
                    {
                        applied++;
                        if (destination is not null && target.IsSameLocation(this.Target))
                        {
                            lastWrite = RegistryService.ReadLastWriteTime(key)
                                        ?? throw new IOException(CoreStrings.RegistryProposal_VerifyAfterEditFailed);
                        }
                    });
            }

            if (destination is not null)
            {
                registry.RenameKey(
                    this.Target, destination.Name, CancellationToken.None, () =>
                    {
                        CheckRenameState();
                        foreach (var (target, _, after) in this.Edits)
                        {
                            CheckKeyPath(target);
                            if (!ValueMatches(keys[target.Path].Handle, after))
                            {
                                throw new IOException(
                                    string.Format(CoreStrings.RegistryProposal_ChangedBeforeRename, after.DisplayName, target.Address));
                            }
                        }

                        RegistryService.RenameOpenKey(renameKey!, destination.Name);
                        applied++;
                    });
            }
        }

        void CheckKeyPath(RegistryLocation target)
        {
            var (key, path) = keys[target.Path];
            if (!string.Equals(RegistryKeyIdentity.Path(key), path, StringComparison.OrdinalIgnoreCase))
            {
                applyConflict = string.Format(CoreStrings.RegistryProposal_MovedAfterApply, target.Address);
                throw new IOException(applyConflict);
            }
        }

        void CheckRenameState()
        {
            applyConflict = this.CheckRename(registry, renameKey!, destination!, lastWrite, applied);
            if (applyConflict is not null)
            {
                throw new IOException(applyConflict);
            }
        }
    }

    private static bool ValueMatches(RegistryKey key, RegistryValue expected) =>
        RegistryService.ReadValueMetadata(key, expected.Name)?.Size == expected.Data.Length
        && expected.SameData(RegistryService.ReadValue(key, expected.Name, new JournalCaptureBudget(MaximumValueBytes)));

    private string? CheckRename(
        RegistryService registry,
        RegistryKey key,
        RegistryLocation destination,
        DateTimeOffset? lastWrite,
        int applied = 0)
    {
        var rename = this.Rename!;
        if (rename.SourceHash is null)
        {
            return CoreStrings.RegistryProposal_VerificationFailed;
        }

        if (!string.Equals(RegistryKeyIdentity.Path(key), rename.SourceKeyPath, StringComparison.OrdinalIgnoreCase)
            || RegistryService.ReadLastWriteTime(key) != lastWrite)
        {
            return CoreStrings.RegistryProposal_SourceChangedSinceProposal;
        }

        // A key can change within one timestamp tick. Check its contents before writes and again at the rename.
        if (applied == 0 || applied == this.Edits.Count)
        {
            var written = applied == 0
                ? null
                : this.Edits.Where(edit => edit.Key.IsSameLocation(this.Target)).ToDictionary(
                    edit => edit.Before.Name, StringComparer.OrdinalIgnoreCase);
            if (ReadSourceHash(key, this.Target, CancellationToken.None, written) != rename.SourceHash)
            {
                return CoreStrings.RegistryProposal_SourceChangedSinceProposal;
            }
        }

        return DestinationExists(registry, this.Target, destination, CancellationToken.None)
            ? CoreStrings.RegistryProposal_KeyAlreadyExists
            : null;
    }

    private static string? ReadSourceHash(
        RegistryKey key,
        RegistryLocation target,
        CancellationToken token,
        Dictionary<string, ValueEdit>? written = null)
    {
        var budget = new JournalCaptureBudget(JournalCaptureBudget.DefaultLimit);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var children = RegistryService.ReadNames(key, target, true, budget, token);
        hash.AppendData(BitConverter.GetBytes(children.Length));
        foreach (var child in children)
        {
            Append(MemoryMarshal.AsBytes(child.AsSpan()));
        }

        foreach (var name in RegistryService.ReadNames(key, target, false, budget, token))
        {
            var value = RegistryService.ReadValue(key, name, budget, cancellationToken: token);
            if (value is null)
            {
                return null;
            }

            // Compare with the staged state, accounting only for our own confirmed writes.
            if (written is not null && written.TryGetValue(name, out var edit))
            {
                if (!edit.After.SameData(value))
                {
                    return null;
                }

                value = edit.Before;
            }

            Append(MemoryMarshal.AsBytes(name.AsSpan()));
            hash.AppendData(BitConverter.GetBytes((uint)value.Type));
            Append(value.Data);
        }

        return Convert.ToHexString(hash.GetHashAndReset());

        void Append(ReadOnlySpan<byte> bytes)
        {
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
    }

    private static RegistryLocation RenameTo(RegistryLocation target, string name)
    {
        CheckTarget(target);
        RegistryLocation.ValidateKeyName(name);
        if (name.Any(IsNonPrinting) || name.Equals(target.Name, StringComparison.Ordinal))
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_InvalidRename, nameof(name));
        }

        return target.Parent!.Child(name);
    }

    private static bool DestinationExists(
        RegistryService registry,
        RegistryLocation source,
        RegistryLocation destination,
        CancellationToken token)
    {
        if (source.IsSameLocation(destination))
        {
            return false;
        }

        try
        {
            using var key = registry.OpenProposalKey(destination, additionalRights: 0, token);
            return true;
        }
        catch (RegistryService.SymbolicLinkException)
        {
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static bool SupportsName(string name) => name.Length <= 256 && !name.Any(IsNonPrinting);

    private static bool SupportsType(RegistryValueType type) =>
        type is RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.DWord or RegistryValueType.QWord;

    private static string SingleLine(string text) => string.Concat(text.Select(character => IsNonPrinting(character) ? ' ' : character));

    private static bool IsNonPrinting(char character) =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format;

    private static void CheckTarget(RegistryLocation target)
    {
        if (!SupportsTarget(target))
        {
            throw new ArgumentException(CoreStrings.RegistryProposal_LocalUserKeyRequired, nameof(target));
        }
    }

    public sealed record ValuePage(int TotalCount, int? NextOffset, IReadOnlyList<ValueSnapshot> Values);

    public readonly record struct ValueSnapshot(string Name, RegistryValueType Type, uint Size, RegistryValue? Value);

    public sealed record ValueReplacement(RegistryLocation Key, RegistryValue Before, string Data);

    public sealed record ValueEdit(RegistryLocation Key, RegistryValue Before, RegistryValue After);

    public sealed record KeyRename(string NewName, string SourceKeyPath, DateTimeOffset SourceLastWrite, string? SourceHash = null);

    public sealed record ApplyOutcome(ApplyStatus Status, int AppliedCount, Guid? JournalEntryId = null, string? Detail = null);
}
