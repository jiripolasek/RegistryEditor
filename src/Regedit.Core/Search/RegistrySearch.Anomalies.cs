// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security.Principal;
using System.Text;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Core.Search;

public static partial class RegistrySearch
{
    private const int ScopedAnomalyValueByteLimit = 64 * 1024;

    public static RegistrySearchResults FindScopedAnomalies(
        RegistryLocation root,
        bool includeSubkeys,
        Func<RegistryLocation, bool> canCheckLinkTarget,
        CancellationToken token,
        int limit,
        Action<RegistrySearchMatch>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(canCheckLinkTarget);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var matches = new List<RegistrySearchMatch>();
        var registry = new RegistryService(followLinks: false);
        var result = ScanAnomalies(
            registry, [root], token, limit, match =>
            {
                matches.Add(match);
                progress?.Invoke(match);
            }, includeSubkeys, canCheckLinkTarget);

        return new RegistrySearchResults(matches.ToArray(), result.SkippedKeys, result.Truncated)
        {
            SkippedKeyNameBranches = result.SkippedKeyNameBranches, UncheckedLinkTargets = result.UncheckedLinkTargets
        };
    }

    private static (int SkippedKeys, int SkippedKeyNameBranches, int UncheckedLinkTargets, bool Truncated) ScanAnomalies(
        RegistryService registry,
        RegistryLocation[] roots,
        CancellationToken token,
        int limit,
        Action<RegistrySearchMatch> add,
        bool includeSubkeys = true,
        Func<RegistryLocation, bool>? canCheckLinkTarget = null)
    {
        var count = 0;
        var skippedKeys = 0;
        var skippedKeyNameBranches = 0;
        var uncheckedLinkTargets = 0;
        var pending = new Stack<RegistryLocation>(roots.Reverse());
        while (pending.TryPop(out var location))
        {
            token.ThrowIfCancellationRequested();
            if (!ScanKey(location))
            {
                return Finish(truncated: true);
            }
        }

        if (!includeSubkeys)
        {
            return Finish();
        }

        // Counted key names need their own traversal when Win32 paths cannot address their descendants.
        foreach (var root in roots.Where(root => root.Machine is null))
        {
            EmbeddedNulKeySearchResult result;
            try
            {
                result = registry.FindEmbeddedNulKeys(root, token, Math.Max(1, limit - count));
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                skippedKeyNameBranches++;
                continue;
            }

            skippedKeyNameBranches += result.SkippedBranches;
            foreach (var key in result.Matches)
            {
                if (!AddFinding(RegistrySearchMatch.ForEmbeddedNulKey(root, key)))
                {
                    return Finish(truncated: true);
                }
            }

            if (result.Truncated)
            {
                return Finish(truncated: true);
            }
        }

        return Finish();

        (int, int, int, bool) Finish(bool truncated = false) => (skippedKeys, skippedKeyNameBranches, uncheckedLinkTargets, truncated);

        bool AddFinding(RegistrySearchMatch finding)
        {
            token.ThrowIfCancellationRequested();
            if (count == limit)
            {
                return false;
            }

            add(finding);
            count++;
            return true;
        }

        bool ScanKey(RegistryLocation location)
        {
            RegistryKey? opened;
            try
            {
                opened = registry.OpenAnomalyKey(location, token);
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                opened = null;
            }

            using var key = opened;
            if (key is null)
            {
                skippedKeys++;
                return true;
            }

            var incomplete = false;
            try
            {
                if (FindNameAnomaly(location.Name) is { } finding && !AddFinding(RegistrySearchMatch.ForAnomaly(location, null, finding)))
                {
                    return false;
                }

                var values = ReadScanNames(key, subKeys: false);
                if (VirtualStoreSource(location) is { } source
                    && (source.SubKey.Length > "Software".Length || values.Length > 0)
                    && !AddFinding(
                        RegistrySearchMatch.ForAnomaly(
                            location, null,
                            string.Format(CoreStrings.RegistryAnomaly_VirtualStoreCopy, EscapeAnomalyName(source.Address)))))
                {
                    return false;
                }

                foreach (var name in values)
                {
                    token.ThrowIfCancellationRequested();
                    if (FindValueNameAnomaly(location, name) is { } nameFinding)
                    {
                        if (!AddFinding(nameFinding))
                        {
                            return false;
                        }

                        // A NUL-terminated lookup could report data from a different value.
                        if (!nameFinding.CanNavigate)
                        {
                            incomplete = true;
                            continue;
                        }
                    }

                    RegistrySearchMatch? valueFinding;
                    try
                    {
                        valueFinding = FindValueAnomaly(registry, key, location, name, token, canCheckLinkTarget, ref uncheckedLinkTargets);
                    }
                    catch (Exception ex) when (IsReadFailure(ex))
                    {
                        incomplete = true;
                        continue;
                    }

                    if (valueFinding is not null && !AddFinding(valueFinding))
                    {
                        return false;
                    }
                }

                if (!includeSubkeys)
                {
                    return true;
                }

                var children = ReadScanNames(key, subKeys: true);
                for (var index = children.Length - 1; index >= 0; index--)
                {
                    var name = children[index];
                    if (name.Contains('\0'))
                    {
                        skippedKeys++;
                    }
                    else
                    {
                        pending.Push(location.Child(name));
                    }
                }

                return true;
            }
            finally
            {
                if (incomplete)
                {
                    skippedKeys++;
                }
            }

            string[] ReadScanNames(RegistryKey registryKey, bool subKeys)
            {
                try
                {
                    if (subKeys && canCheckLinkTarget is not null && RegistryNative.IsSymbolicLink(registryKey.Handle))
                    {
                        return [];
                    }

                    return RegistryService.ReadNames(registryKey, location, subKeys, cancellationToken: token);
                }
                catch (Exception ex) when (IsReadFailure(ex))
                {
                    incomplete = true;
                    return [];
                }
            }
        }
    }

    internal static RegistrySearchMatch? FindValueNameAnomaly(RegistryLocation location, string name)
    {
        var finding = FindNameAnomaly(name);
        if (name.Contains('\0'))
        {
            finding = finding is null
                ? CoreStrings.RegistryAnomaly_NulInValueName
                : string.Format(CoreStrings.RegistryAnomaly_NulInValueNameWithFinding, finding);
        }

        return finding is null ? null : RegistrySearchMatch.ForAnomaly(location, name, finding);
    }

    private static RegistrySearchMatch? FindValueAnomaly(
        RegistryService registry,
        RegistryKey key,
        RegistryLocation location,
        string name,
        CancellationToken token,
        Func<RegistryLocation, bool>? canCheckLinkTarget,
        ref int uncheckedLinkTargets)
    {
        if (RegistryService.ReadValueMetadata(key, name) is not { } metadata)
        {
            return null;
        }

        if (RegistryValue.GetMetadataAnomaly(metadata.Type, metadata.Size) is { } finding)
        {
            return RegistrySearchMatch.ForAnomaly(location, name, finding, metadata.Type);
        }

        var isLink = metadata is { Type: RegistryValueType.Link, Size: > 0 and <= ushort.MaxValue };
        if (!isLink && !RegistryValue.RequiresStringTerminator(metadata.Type))
        {
            return null;
        }

        var scoped = canCheckLinkTarget is not null;
        var budget = scoped ? new JournalCaptureBudget(ScopedAnomalyValueByteLimit) : null;
        if (RegistryService.ReadValue(key, name, budget, cancellationToken: token) is not { } value)
        {
            return null;
        }

        if (value.GetAnomaly() is { } warning)
        {
            return RegistrySearchMatch.ForAnomaly(location, name, warning, value.Type);
        }

        if (RegistryLink.Resolve(value, location) is not { } target)
        {
            return null;
        }

        if (canCheckLinkTarget is not null && !canCheckLinkTarget(target))
        {
            uncheckedLinkTargets++;
            return null;
        }

        using var destination = registry.OpenAnomalyKey(target, token, followLink: !scoped);
        if (destination is not null)
        {
            if (scoped && RegistryNative.IsSymbolicLink(destination.Handle))
            {
                uncheckedLinkTargets++;
            }

            return null;
        }

        var isLinkValue = name.Equals("SymbolicLinkValue", StringComparison.OrdinalIgnoreCase);
        if (scoped)
        {
            var storedDetail = string.Format(
                CoreStrings.RegistryAnomaly_LinkTargetNotFound, EscapeAnomalyName(RegistryLink.DisplayPath(target)));
            return isLinkValue && RegistryNative.IsSymbolicLink(key.Handle)
                ? RegistrySearchMatch.ForAnomaly(location, null, storedDetail, displayOnly: true)
                : RegistrySearchMatch.ForAnomaly(location, name, storedDetail, RegistryValueType.Link);
        }

        var detail = string.Format(CoreStrings.RegistryAnomaly_LinkTargetMissing, EscapeAnomalyName(RegistryLink.DisplayPath(target)));
        if (isLinkValue)
        {
            using var followedSource = registry.OpenAnomalyKey(location, token, followLink: true);
            if (followedSource is null)
            {
                return RegistrySearchMatch.ForAnomaly(location, null, detail, displayOnly: true);
            }

            // A native link may resolve via the kernel even when the displayed target view cannot be opened.
            if (!value.SameData(RegistryService.ReadValue(followedSource, name, cancellationToken: token)))
            {
                return null;
            }
        }

        return RegistrySearchMatch.ForAnomaly(location, name, detail, RegistryValueType.Link);
    }

    internal static string? FindNameAnomaly(string name)
    {
        var edgeWhitespace = name.Length > 0 && (char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1]));
        var controlCharacters = name.Any(character => character != '\0' && char.IsControl(character));
        return (edgeWhitespace, controlCharacters) switch
        {
            (true, true) => CoreStrings.RegistryAnomaly_WhitespaceAndControlCharacters,
            (true, false) => CoreStrings.RegistryAnomaly_LeadingOrTrailingWhitespace,
            (false, true) => CoreStrings.RegistryAnomaly_ControlCharacters,
            _ => null
        };
    }

    internal static string EscapeAnomalyName(string name, bool escapeEdgeWhitespace = false)
    {
        var first = escapeEdgeWhitespace ? name.Length - name.AsSpan().TrimStart().Length : 0;
        var last = escapeEdgeWhitespace ? name.AsSpan().TrimEnd().Length : name.Length;
        if (first == 0 && last == name.Length && !name.Any(char.IsControl))
        {
            return name;
        }

        var result = new StringBuilder(name.Length);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (character == '\0')
            {
                result.Append(@"\0");
            }
            else if (char.IsControl(character) || index < first || index >= last)
            {
                result.Append(@"\u").Append(((int)character).ToString("X4"));
            }
            else
            {
                result.Append(character);
            }
        }

        return result.ToString();
    }

    internal static RegistryLocation? VirtualStoreSource(RegistryLocation location)
    {
        const string classes = @"Software\Classes\";
        const string store = @"VirtualStore\Machine\";
        const string software = store + "Software";
        const string classesSuffix = "_Classes";
        var subKey = location.SubKey.AsSpan();
        if (location.Hive == RegistryHive.CurrentUser && subKey.StartsWith(classes, StringComparison.OrdinalIgnoreCase))
        {
            subKey = subKey[classes.Length..];
        }
        else if (location.Hive == RegistryHive.Users
                 && subKey.IndexOf('\\') is >= 0 and var separator
                 && subKey[..separator].EndsWith(classesSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var sid = subKey[..(separator - classesSuffix.Length)];
            subKey = subKey[(separator + 1)..];
            if (!subKey.StartsWith(software, StringComparison.OrdinalIgnoreCase)
                || !sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                _ = new SecurityIdentifier(sid.ToString());
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        if (!subKey.StartsWith(software, StringComparison.OrdinalIgnoreCase)
            || subKey.Length > software.Length && subKey[software.Length] != '\\')
        {
            return null;
        }

        return location with { Hive = RegistryHive.LocalMachine, SubKey = subKey[store.Length..].ToString() };
    }
}
