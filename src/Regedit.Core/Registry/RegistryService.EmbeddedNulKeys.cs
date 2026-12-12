// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Security;
using System.Security.AccessControl;
using JPSoftworks.Regedit.Core.Workspaces;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace JPSoftworks.Regedit.Core.Registry;

public sealed record EmbeddedNulKey(string DisplayName, string DisplayPath)
{
    public static string EscapeName(string name)
    {
        return name.Replace("\0", @"\0");
    }
}

public sealed record EmbeddedNulKeySearchResult(EmbeddedNulKey[] Matches, int SkippedBranches, bool Truncated);

public sealed partial class RegistryService
{
    private const uint OpenRegistryLink = 8;

    /// <summary>Finds key names with embedded NULs in a local branch, without following registry links.</summary>
    public EmbeddedNulKeySearchResult FindEmbeddedNulKeys(RegistryLocation scope, CancellationToken token = default, int limit = 100_000)
    {
        RegistryWorkspace.ValidateLocation(scope);
        if (scope.Machine is not null)
        {
            throw new ArgumentException("Select a branch on this computer to find keys with embedded NULs.", nameof(scope));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        token.ThrowIfCancellationRequested();
        if (!this._followLinks)
        {
            using var branch = this.OpenAnomalyKey(scope, token);
            return branch is null
                ? new EmbeddedNulKeySearchResult([], 1, false)
                : FindEmbeddedNulKeys(branch.Handle, scope.Address, scope.View, token, limit, skipLinkKeys: true);
        }

        if (scope.Hive != RegistryHive.ClassesRoot)
        {
            return ScanScope(scope, token, limit);
        }

        // A counted open on a merged HKCR handle cannot represent both backing stores.
        var subKey = scope.SubKey.Length == 0 ? @"Software\Classes" : @"Software\Classes\" + scope.SubKey;
        var user = ScanClasses(RegistryHive.CurrentUser, limit);
        if (user.Truncated)
        {
            return user;
        }

        var machine = ScanClasses(RegistryHive.LocalMachine, limit - user.Matches.Length);
        return new EmbeddedNulKeySearchResult(
            [.. user.Matches, .. machine.Matches], user.SkippedBranches + machine.SkippedBranches, machine.Truncated);

        EmbeddedNulKeySearchResult ScanClasses(RegistryHive hive, int remaining)
        {
            try
            {
                return ScanScope(scope with { Hive = hive, SubKey = subKey }, token, remaining);
            }
            catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
            {
                return new EmbeddedNulKeySearchResult([], 0, false);
            }
            catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
            {
                return new EmbeddedNulKeySearchResult([], 1, false);
            }
        }
    }

    private static EmbeddedNulKeySearchResult ScanScope(RegistryLocation scope, CancellationToken token, int limit)
    {
        token.ThrowIfCancellationRequested();
        var access = (uint)RegistryRights.EnumerateSubKeys | (uint)scope.View;
        using var hive = OpenRoot(scope);
        using var root = hive.OpenSubKey(string.Empty, RegistryRights.EnumerateSubKeys)
                         ?? throw new UnauthorizedAccessException("Could not read the registry hive.");
        using var branch = scope.SubKey.Length == 0 ? null : OpenBranch();
        return FindEmbeddedNulKeys(branch ?? root.Handle, scope.Address, scope.View, token, limit);

        SafeRegistryHandle OpenBranch()
        {
            var error = RegistryNative.OpenKey(root.Handle, scope.SubKey, OpenRegistryLink, access, out var handle);
            if (error != 0)
            {
                handle.Dispose();
                Check(error);
            }

            return handle;
        }
    }

    internal static EmbeddedNulKeySearchResult FindEmbeddedNulKeys(
        SafeRegistryHandle root,
        string address,
        RegistryView view,
        CancellationToken token,
        int limit,
        bool skipLinkKeys = false)
    {
        const int noMoreItems = 259;
        var names = new char[256];
        var access = (uint)RegistryRights.EnumerateSubKeys | (uint)view;
        if (skipLinkKeys)
        {
            access |= (uint)RegistryRights.QueryValues;
        }

        var matches = new List<EmbeddedNulKey>();
        var skipped = 0;
        var completed = Scan(root, address, 0);
        return new EmbeddedNulKeySearchResult(matches.ToArray(), skipped, !completed);

        bool Scan(SafeRegistryHandle parent, string path, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (skipLinkKeys && RegistryNative.IsSymbolicLink(parent))
            {
                return true;
            }

            for (uint index = 0;; index++)
            {
                token.ThrowIfCancellationRequested();
                var length = (uint)names.Length;
                var error = RegistryNative.EnumKey(parent, index, names, ref length, 0, 0, 0, 0);
                if (error == noMoreItems)
                {
                    return true;
                }

                if (error != 0 || depth >= 511)
                {
                    skipped++;
                    return true;
                }

                var name = new string(names, 0, (int)length);
                var containsNul = name.Contains('\0');
                var displayName = containsNul ? EmbeddedNulKey.EscapeName(name) : name;
                var displayPath = path + "\\" + displayName;
                if (containsNul)
                {
                    if (matches.Count == limit)
                    {
                        return false;
                    }

                    matches.Add(new EmbeddedNulKey(displayName, displayPath));
                }

                // The Win32 open would stop at the first NUL and could resolve to a different key.
                var openError = containsNul
                    ? RegistryNative.OpenCountedKey(parent, name, OpenRegistryLink, access, out var child)
                    : RegistryNative.OpenKey(parent, name, OpenRegistryLink, access, out child);
                using (child)
                {
                    if (openError != 0)
                    {
                        skipped++;
                    }
                    else if (!Scan(child, displayPath, depth + 1))
                    {
                        return false;
                    }
                }
            }
        }
    }
}
