// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Snapshots;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Registry;


namespace JPSoftworks.Regedit.Models.Tools;

public sealed class InvestigationRow
{
    private readonly RegistryEntry? _matchIcon;

    private string? _before;

    private string? _tableSummary;

    private static string MissingValueText => AppStrings.SearchResults_ValueMissing;

    public string Kind { get; }

    internal IReadOnlyList<int>? NoteTitleMatches { get; private init; }

    internal IReadOnlyList<int>? NotePathMatches { get; private init; }

    internal IReadOnlyList<int>? NoteTextMatches { get; private init; }

    public bool HasNoteSummary => this.Source is NoteDraft;

    public string Title { get; }

    public string Path { get; }

    public string Subtitle { get; }

    public string PrimaryText => this.Source switch
    {
        JournalEntry entry => JournalTarget(entry, true, this.Path),
        WatchObservation observation => WatchTarget(observation, true),
        _ => this.Title
    };

    public string SecondaryText => this.Source switch
    {
        JournalEntry entry => JournalSummary(entry),
        WatchObservation observation => WatchSummary(observation),
        _ => this.Path
    };

    public string PrimaryToolTip => this.Source switch
    {
        JournalEntry entry => JournalTarget(entry, false, this.Path),
        WatchObservation observation => WatchTarget(observation, false),
        _ => this.Title
    };

    public string SecondaryToolTip => this.Source switch
    {
        JournalEntry entry => JournalTarget(entry, false, this.Path) + " · " + JournalSummary(entry),
        WatchObservation observation => WatchTarget(observation, false) + " · " + WatchSummary(observation),
        RegistrySearchMatch { KeyLastModifiedUtc: { } modified } => string.Format(
            AppStrings.SearchResults_MatchLastModified, this.Path, modified.ToLocalTime()),
        _ => this.Path
    };

    public string TimeToolTip => this.Source switch
    {
        JournalEntry entry => entry.Time.ToLocalTime().ToString("O"),
        WatchObservation observation => observation.Time.ToLocalTime().ToString("O"),
        _ => this.Time
    };

    public string Before => this._before ??= this.Source switch
    {
        RegistrySearchMatch { Value: { } value } => Detail(value),
        RegistrySearchMatch { ValuePreview: { } preview } => Detail(this.Kind, preview.DataLength, preview.DisplayText, preview.RawBytes),
        RegistrySearchMatch { ValueName: null } match => string.Format(AppStrings.SearchResults_KeyNameFormat, match.Location.Name),
        RegistrySearchMatch => this.TableSummary,
        _ => string.Empty
    };

    public string After { get; }

    public object Source { get; }

    public string Time { get; }

    public string Status { get; }

    public string TableSubject => this.Source switch
    {
        JournalEntry entry when entry.Before.FirstOrDefault()?.Scope.ValueNames is [var name] => name.Length == 0
            ? AppStrings.RegistryValue_DefaultValueName
            : name,
        WatchObservation { Change.Before: null, Change.After: null } observation => observation.Change.Location.Name,
        WatchObservation observation => observation.Change.Name.Length == 0
            ? AppStrings.RegistryValue_DefaultValueName
            : observation.Change.Name,
        _ => this.Title
    };

    public string TableSummary => this._tableSummary ??= Shorten(
        (this.Source switch
        {
            RegistrySearchMatch { IsAnomaly: true } finding => finding.MatchedText,
            RegistrySearchMatch match => match.Value?.DisplayPreview
                                         ?? match.ValuePreview?.DisplayText
                                         ?? (match.ValueName switch
                                         {
                                             null => AppStrings.RegistryType_Key, "" => AppStrings.RegistryValue_ValueNotSet,
                                             _ => MissingValueText
                                         }),
            JournalEntry entry => JournalSummary(entry),
            WatchObservation observation => WatchSummary(observation),
            _ => this.Subtitle
        }).ReplaceLineEndings(" "), 512);

    public RegistryEntry? MatchEntry => this.Source is RegistrySearchMatch { Value: null, ValuePreview: not null } ? null : this._matchIcon;

    public bool HasToolIcon => this._matchIcon is null;

    public bool HasNavigationIcon => this._matchIcon?.HasNavigationIcon == true;

    public bool HasStringIcon => this._matchIcon?.HasStringIcon == true;

    public bool HasLinkIcon => this._matchIcon?.HasLinkIcon == true;

    public bool HasBinaryIcon => this._matchIcon?.HasBinaryIcon == true;

    public bool HasDataIcon => this._matchIcon?.HasDataIcon == true;

    public string Glyph => this._matchIcon?.Glyph
                           ?? (this.Source switch
                           {
                               RegistrySearchMatch { IsAnomaly: true } => "\uE7BA",
                               JournalEntry entry => ToolPresentation.JournalGlyph(entry.OperationKind),
                               NoteDraft => "\uF56B",
                               SavedSearch => "\uE721",
                               RegistryWorkspace => "\uE8F1",
                               _ => "\uE81C"
                           });

    public string IconFontFamily => this._matchIcon?.IconFontFamily
                                    ?? (this.HasNoteSummary
                                        ? ToolPresentation.FluentSystemIconsFontFamily
                                        : "Segoe Fluent Icons, Segoe MDL2 Assets");

    public string IconStyleKey => this.Source switch
    {
        RegistrySearchMatch { IsAnomaly: true } => "RegistryWarningIconStyle",
        JournalEntry entry => ToolPresentation.JournalIconStyleKey(entry),
        _ => "ToolIconStyle"
    };

    public bool HasSubtitle => !string.IsNullOrEmpty(this.Subtitle);

    public string AccessibleName => this.Source switch
    {
        JournalEntry entry => this.Title
                              + ", "
                              + JournalTarget(entry, false, this.Path)
                              + ", "
                              + JournalSummary(entry)
                              + ", "
                              + this.Status,
        WatchObservation observation => this.Title
                                        + ", "
                                        + WatchTarget(observation, false)
                                        + ", "
                                        + WatchSummary(observation)
                                        + ", "
                                        + this.Status,
        NoteDraft => $"{this.Title}, {this.Kind}, {this.Path}, {this.Status}",
        _ => $"{this.Title}, {this.Path}, {this.Status}"
    };

    public InvestigationRow(
        string kind,
        string title,
        string path,
        string subtitle,
        string? before,
        string after,
        object source,
        string time = "",
        string? status = null)
    {
        this.Kind = kind;
        this.Title = title;
        this.Path = path;
        this.Subtitle = source is RegistrySearchMatch ? Shorten(subtitle, 512) : subtitle;
        this._before = before;
        this.After = source is RegistrySearchMatch ? Shorten(after, 512) : after;
        this.Source = source;
        if (source is RegistrySearchMatch { IsAnomaly: false } match)
        {
            // The icon only needs the captured name and type.
            var iconValue = match.Value
                            ?? (match is { ValueName: { } name, ValuePreview: { } preview }
                                ? new RegistryValue(name, preview.Type, [])
                                : null);
            this._matchIcon = new RegistryEntry(match.ValueName is null ? match.Location : null, iconValue)
            {
                SourceLocation = match.Location, IsDefaultPlaceholder = match.ValueName == "" && iconValue is null
            };
        }

        this.Time = time;
        this.Status = status ?? subtitle;
    }

    internal InvestigationRow(RegistrySearchMatch match)
        : this(
            (match.AnomalousValueType ?? match.Value?.Type ?? match.ValuePreview?.Type) is { } type
                ? RegistryValue.FormatType(type)
                : match.ValueName switch
                {
                    null => AppStrings.RegistryType_Key, "" => AppStrings.RegistryType_Value,
                    _ when match.IsAnomaly => AppStrings.RegistryType_Value, _ => MissingValueText
                },
            match.ValueName == "" ? AppStrings.RegistryValue_DefaultValueName :
            match.IsAnomaly ? match.AnomalyDisplayName : match.ValueName ?? match.Location.Name,
            match.IsAnomaly ? match.AnomalyDisplayPath : match.Location.Address,
            match.IsAnomaly
                ? match.MatchedText
                : (match.KeyLastModifiedUtc is { } modified
                      ? string.Format(AppStrings.SearchResults_LastModifiedPrefix, modified.ToLocalTime())
                      : string.Empty)
                  + match.Fields
                  + " · "
                  + match.MatchedText, null, match.MatchedText, match)
    {
    }

    public override string ToString()
    {
        return this.AccessibleName;
    }

    public static InvestigationRow Change(RegistryDifference change, DateTimeOffset? time = null)
    {
        return new InvestigationRow(
            change.Change, change.Name, change.Location.Address,
            (time is null ? string.Empty : $"{time.Value.ToLocalTime():T} · ") + change.Types,
            change.Before is null ? change.BeforeText : Detail(change.Before),
            change.After is null ? change.AfterText : Detail(change.After), change);
    }

    internal static InvestigationRow Journal(JournalEntry entry, string status, bool revertedOrArchived = false)
    {
        var showStatus = !entry.IsCompleted || entry.Reverts is not null || revertedOrArchived;
        return new InvestigationRow(
            entry.DisplayOperation, entry.DisplayOperation, ToolPresentation.JournalTarget(entry), showStatus ? status : string.Empty,
            string.Empty, string.Empty, entry, entry.Time.ToLocalTime().ToString("t"), status);
    }

    internal static InvestigationRow Observation(WatchObservation observation)
    {
        var change = observation.Change;
        return new InvestigationRow(
            change.Change, change.Change + ": " + change.Name, change.Location.Address, change.Types, string.Empty, string.Empty,
            observation, observation.Time.ToLocalTime().ToString("t"));
    }

    internal static InvestigationRow Note(
        NoteDraft note,
        IReadOnlyList<int>? titleMatches = null,
        IReadOnlyList<int>? pathMatches = null,
        IReadOnlyList<int>? textMatches = null)
    {
        var text = note.Text.ReplaceLineEndings(" ");
        var start = textMatches is { Count: > 0 } ? Math.Max(0, textMatches[0] - 32) : 0;
        if (start > 0 && char.IsLowSurrogate(text[start]))
        {
            start--;
        }

        var prefix = start == 0 ? string.Empty : "…";
        return new InvestigationRow(
            note.Kind, note.Title, ToolPresentation.Address(note.Location), prefix + Shorten(text[start..], 256), string.Empty,
            string.Empty, note,
            note.SaveError is not null ? AppStrings.NoteSave_Failed : note.IsDirty ? AppStrings.NoteSave_Unsaved : string.Empty,
            note.SaveError is not null ? AppStrings.NoteSave_Failed :
            note.IsDirty ? AppStrings.NoteSave_UnsavedChanges : AppStrings.NoteSave_Saved)
        {
            NoteTitleMatches = titleMatches,
            NotePathMatches = pathMatches,
            NoteTextMatches = textMatches?.Select(position => position - start + prefix.Length).ToArray()
        };
    }

    public static string Detail(RegistryValue? value, string? fallback = null)
    {
        return value is null
            ? fallback ?? AppStrings.ValueComparison_Absent
            : Detail(value.TypeName, value.Data.Length, value.DisplayPreview, value.Data);
    }

    private static string Detail(string typeName, int dataLength, string displayText, ReadOnlySpan<byte> bytes)
    {
        var raw = bytes[..Math.Min(128, bytes.Length)];
        return string.Format(
            AppStrings.SearchResults_ValueDetail, typeName, dataLength, displayText, Convert.ToHexString(raw),
            (dataLength > raw.Length ? "…" : string.Empty));
    }

    private static string Shorten(string text, int limit)
    {
        return text.Length > limit ? text[..limit] + "…" : text;
    }

    private static string JournalTarget(JournalEntry entry, bool compact, string fallbackPath)
    {
        var state = entry.Before.FirstOrDefault() ?? entry.After?.FirstOrDefault();
        var location = state?.Scope.Location ?? entry.ActivityLocation;
        var names = state?.Scope.ValueNames ?? [];
        var path = location?.Address ?? (entry.Path.Length == 0 ? fallbackPath : entry.Path);
        var name = names.Length switch
        {
            0 => string.Empty,
            1 => names[0].Length == 0 ? AppStrings.RegistryValue_DefaultValueName : names[0],
            2 => string.Join(" → ", names.Select(value => value.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : value)),
            _ => string.Empty
        };
        if (compact)
        {
            var subject = name.Length > 0 ? name : location?.Name ?? PathLeaf(path);
            subject = ShortenTail(subject, 72);
            var compactAddress = location is null
                ? CompactAddress(path, 150 - subject.Length - 3)
                : CompactAddress(location, 150 - subject.Length - 3);
            return subject.Length == 0 ? compactAddress : subject + " · " + compactAddress;
        }

        var fullAddress = path;
        var fullSubject = names.Length == 0
            ? string.Empty
            : " · " + string.Join(", ", names.Select(value => value.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : value));
        var identity = location is null
            ? string.Empty
            : " · "
              + (location.Machine ?? Environment.MachineName)
              + " · "
              + (location.View == Microsoft.Win32.RegistryView.Registry32
                  ? AppStrings.RegistryView_Bits32
                  : AppStrings.RegistryView_Bits64);
        return fullAddress + fullSubject + identity;
    }

    private static string JournalSummary(JournalEntry entry)
    {
        if (entry.Error is not null
            || entry.After is null
            || entry.OperationKind is not (JournalOperation.CreateValue or JournalOperation.EditValue or JournalOperation.RenameValue
                or JournalOperation.DeleteValue))
        {
            return entry.Activity ?? entry.DisplayOperation;
        }

        var before = entry.Before.Length == 1 ? entry.Before[0] : null;
        var after = entry.After.Length == 1 ? entry.After[0] : null;
        if (before is null
            || after is null
            || before.Snapshot.Keys.Length != 1
            || after.Snapshot.Keys.Length != 1
            || before.Snapshot.Keys[0].Path.Length != 0
            || after.Snapshot.Keys[0].Path.Length != 0
            || !before.Scope.Location.IsSameLocation(after.Scope.Location)
            || before.Scope.ValueNames is not { Length: >= 1 and <= 2 } names
            || after.Scope.ValueNames is null
            || !names.SequenceEqual(after.Scope.ValueNames, StringComparer.OrdinalIgnoreCase))
        {
            return entry.DisplayOperation;
        }

        var beforeValues = before.Snapshot.Keys[0].Values;
        var afterValues = after.Snapshot.Keys[0].Values;
        if (beforeValues.Length > 1 || afterValues.Length > 1)
        {
            return entry.DisplayOperation;
        }

        var oldValue = beforeValues.FirstOrDefault();
        var newValue = afterValues.FirstOrDefault();
        if (oldValue is not null && !names.Contains(oldValue.Name, StringComparer.OrdinalIgnoreCase)
            || newValue is not null && !names.Contains(newValue.Name, StringComparer.OrdinalIgnoreCase))
        {
            return entry.DisplayOperation;
        }

        return entry.DisplayOperation
               + " · "
               + ValueSummary(oldValue, AppStrings.ValueComparison_Absent)
               + " → "
               + ValueSummary(newValue, AppStrings.ValueComparison_Absent);
    }

    private static string WatchTarget(WatchObservation observation, bool compact)
    {
        var change = observation.Change;
        var name = string.Empty;
        if (change.Before is not null || change.After is not null)
        {
            name = change.Name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : change.Name;
        }

        return compact
            ? CompactWatchTarget(change.Location, name)
            : change.Location.Address
              + (name.Length == 0 ? string.Empty : " · " + name)
              + " · "
              + (change.Location.Machine ?? Environment.MachineName)
              + " · "
              + (change.Location.View == Microsoft.Win32.RegistryView.Registry32
                  ? AppStrings.RegistryView_Bits32
                  : AppStrings.RegistryView_Bits64);
    }

    private static string CompactWatchTarget(RegistryLocation location, string name)
    {
        var subject = ShortenTail(name.Length == 0 ? location.Name : name, 72);
        var address = CompactAddress(location, 150 - subject.Length - 3);
        return subject + " · " + address;
    }

    private static string WatchSummary(WatchObservation observation)
    {
        var change = observation.Change;
        if (change.Before is null && change.After is null)
        {
            return change.Change;
        }

        var before = ValueSummary(change.Before, AppStrings.ValueComparison_Absent);
        var after = ValueSummary(change.After, AppStrings.ValueComparison_Absent);
        return Shorten(change.Change + " · " + before + " → " + after, 180);
    }

    private static string ValueSummary(RegistryValue? value, string fallback)
    {
        return value is null ? fallback : value.TypeName + " " + Shorten(value.DisplayPreview.Replace('\r', ' ').Replace('\n', ' '), 72);
    }

    private static string CompactAddress(RegistryLocation location, int limit)
    {
        var root = RegistryLocation.Roots.FirstOrDefault(item => item.Hive == location.Hive);
        var hive = root.Alias ?? location.RootName;
        var prefix = location.Machine is { Length: > 0 } machine ? "\\\\" + machine + "\\" : string.Empty;
        var target = prefix + hive;
        return CompactPath(target, location.SubKey, limit);
    }

    private static string CompactPath(string target, string subKey, int limit = 150)
    {
        if (subKey.Length == 0)
        {
            return ShortenTail(target, limit);
        }

        var available = limit - target.Length - 1;
        if (subKey.Length <= available)
        {
            return target + "\\" + subKey;
        }

        var tailLength = limit - target.Length - 2;
        if (tailLength > 0)
        {
            var start = Math.Max(0, subKey.Length - tailLength);
            var separator = subKey.IndexOf('\\', start);
            if (separator >= 0)
            {
                return target + "\\…\\" + subKey[(separator + 1)..];
            }

            return target + "\\…" + subKey[^tailLength..];
        }

        return ShortenTail(target, limit);
    }

    private static string CompactAddress(string address, int limit)
    {
        var prefix = string.Empty;
        if (address.StartsWith("\\\\", StringComparison.Ordinal))
        {
            var machineEnd = address.IndexOf('\\', 2);
            if (machineEnd >= 0)
            {
                prefix = address[..(machineEnd + 1)];
                address = address[(machineEnd + 1)..];
            }
        }

        foreach (var root in RegistryLocation.Roots)
        {
            if (address.Equals(root.Name, StringComparison.OrdinalIgnoreCase))
            {
                return ShortenTail(prefix + root.Alias, limit);
            }

            if (address.StartsWith(root.Name + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return CompactPath(prefix + root.Alias, address[(root.Name.Length + 1)..], limit);
            }
        }

        return ShortenTail(prefix + address, limit);
    }

    private static string ShortenTail(string text, int limit)
    {
        return text.Length <= limit ? text : "…" + text[^Math.Max(1, limit - 1)..];
    }

    private static string PathLeaf(string address)
    {
        var end = address.Length - 1;
        while (end >= 0 && address[end] == '\\')
        {
            end--;
        }

        if (end < 0)
        {
            return string.Empty;
        }

        var start = address.LastIndexOf('\\', end);
        return address[(start + 1)..(end + 1)];
    }
}
