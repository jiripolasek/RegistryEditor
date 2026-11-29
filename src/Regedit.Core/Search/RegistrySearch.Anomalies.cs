// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security.Principal;
using System.Text;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Core.Search;

public static partial class RegistrySearch
{
    private static (int SkippedKeys, int SkippedKeyNameBranches, bool Truncated) ScanAnomalies(
        RegistryService registry, RegistryLocation[] roots, CancellationToken token, int limit, Action<RegistrySearchMatch> add)
    {
        var count = 0;
        var skippedKeys = 0;
        var skippedKeyNameBranches = 0;
        var pending = new Stack<RegistryLocation>(roots.Reverse());
        while (pending.TryPop(out var location))
        {
            token.ThrowIfCancellationRequested();
            if (!ScanKey(location))
            {
                return (skippedKeys, skippedKeyNameBranches, true);
            }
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
                    return (skippedKeys, skippedKeyNameBranches, true);
                }
            }

            if (result.Truncated)
            {
                return (skippedKeys, skippedKeyNameBranches, true);
            }
        }

        return (skippedKeys, skippedKeyNameBranches, false);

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
                if (FindNameAnomaly(location.Name) is { } finding
                    && !AddFinding(RegistrySearchMatch.ForAnomaly(location, null, finding)))
                {
                    return false;
                }

                var values = ReadScanNames(key, subKeys: false);
                if (VirtualStoreSource(location) is { } source && (source.SubKey.Length > "Software".Length || values.Length > 0)
                    && !AddFinding(RegistrySearchMatch.ForAnomaly(location, null, $"VirtualStore copy for {EscapeAnomalyName(source.Address)}.")))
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
                        valueFinding = FindValueAnomaly(registry, key, location, name, token);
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
            finding = finding is null ? "Embedded NUL in value name." : "Embedded NUL in value name. " + finding;
        }

        return finding is null ? null : RegistrySearchMatch.ForAnomaly(location, name, finding);
    }

    private static RegistrySearchMatch? FindValueAnomaly(
        RegistryService registry, RegistryKey key, RegistryLocation location, string name, CancellationToken token)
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
        if ((!isLink && !RegistryValue.RequiresStringTerminator(metadata.Type))
            || RegistryService.ReadValue(key, name, cancellationToken: token) is not { } value)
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

        using var destination = registry.OpenAnomalyKey(target, token, followLink: true);
        if (destination is not null)
        {
            return null;
        }

        var detail = $"Registry link points to a missing key ({EscapeAnomalyName(RegistryLink.DisplayPath(target))}).";
        if (name.Equals("SymbolicLinkValue", StringComparison.OrdinalIgnoreCase))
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
            (true, true) => "Name has leading or trailing whitespace and contains control characters.",
            (true, false) => "Name has leading or trailing whitespace.",
            (false, true) => "Name contains control characters.",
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
        else if (location.Hive == RegistryHive.Users && subKey.IndexOf('\\') is >= 0 and var separator
                 && subKey[..separator].EndsWith(classesSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var sid = subKey[..(separator - classesSuffix.Length)];
            subKey = subKey[(separator + 1)..];
            if (!subKey.StartsWith(software, StringComparison.OrdinalIgnoreCase) || !sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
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
