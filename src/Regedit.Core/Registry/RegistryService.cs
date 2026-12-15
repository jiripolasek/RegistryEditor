// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.AccessControl;
using System.Text;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Workspaces;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace JPSoftworks.Regedit.Core.Registry;

public sealed partial class RegistryService
{
    private readonly bool _followLinks;

    public RegistryJournal? Journal { get; set; }

    public RegistryService()
        : this(followLinks: true)
    {
    }

    public RegistryService(bool followLinks) => this._followLinks = followLinks;

    private void Mutate(
        JournalOperation operation,
        JournalScope[] scopes,
        Action action,
        CancellationToken cancellationToken,
        long minimumAfterBytes = 0,
        RegistryKey? valueKey = null)
    {
        if (this.Journal is { } journal)
        {
            journal.Execute(operation, scopes, action, cancellationToken, minimumAfterBytes, valueKey);
        }
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
        }
    }

    public void Write(
        RegistryLocation location,
        RegistryValue value,
        RegistryValue? expected,
        CancellationToken cancellationToken = default) => this.WriteValue(location, value, expected, cancellationToken, null);

    internal void WriteProposalValue(
        RegistryLocation location,
        RegistryKey key,
        RegistryValue value,
        RegistryValue expected,
        Action? verify,
        Action written) => this.WriteValue(location, value, expected, CancellationToken.None, key, verify, written);

    private void WriteValue(
        RegistryLocation location,
        RegistryValue value,
        RegistryValue? expected,
        CancellationToken cancellationToken,
        RegistryKey? key,
        Action? verify = null,
        Action? written = null)
    {
        var minimumAfterBytes = this.Journal?.CheckIncomingValue(value) ?? 0;
        this.Mutate(
            expected is null ? JournalOperation.CreateValue : JournalOperation.EditValue, [new JournalScope(location, [value.Name])], () =>
            {
                ValidateValueName(value.Name);
                using var opened = key is null ? this.Open(location, true) : null;
                verify?.Invoke();
                WriteOpenValue(key ?? opened!, value, expected);
                written?.Invoke();
            }, cancellationToken, minimumAfterBytes, key);
    }

    public void CreateKey(RegistryLocation parent, string name, CancellationToken cancellationToken = default)
    {
        this.Mutate(
            JournalOperation.CreateKey, [new JournalScope(parent.Child(name))], () => this.CreateKeyCore(parent, name), cancellationToken);
    }

    public void RenameKey(RegistryLocation location, string name, CancellationToken cancellationToken = default) =>
        this.RenameKey(location, name, cancellationToken, () => this.RenameKeyCore(location, name));

    internal void RenameKey(RegistryLocation location, string name, CancellationToken cancellationToken, Action rename)
    {
        this.Mutate(
            JournalOperation.RenameKey, [
                new JournalScope(location),
                new JournalScope((location.Parent ?? throw new InvalidOperationException(CoreStrings.CannotRenameARootHive)).Child(name))
            ], rename, cancellationToken);
    }

    internal static void RenameOpenKey(RegistryKey key, string name) => Check(RegistryNative.RenameKey(key.Handle, null, name));

    public void RenameValue(RegistryLocation location, RegistryValue expected, string name, CancellationToken cancellationToken = default)
    {
        this.Mutate(
            JournalOperation.RenameValue, [new JournalScope(location, [expected.Name, name])],
            () => this.RenameValueCore(location, expected, name), cancellationToken);
    }

    public void DeleteKey(RegistryLocation location, CancellationToken cancellationToken = default)
    {
        if (location.Parent is null)
        {
            throw new InvalidOperationException(CoreStrings.RootHivesCannotBeDeleted);
        }

        this.Mutate(JournalOperation.DeleteKey, [new JournalScope(location)], () => this.DeleteKeyCore(location), cancellationToken);
    }

    public void DeleteValue(RegistryLocation location, RegistryValue expected, CancellationToken cancellationToken = default)
    {
        this.Mutate(
            JournalOperation.DeleteValue, [new JournalScope(location, [expected.Name])], () =>
            {
                using var key = this.Open(location, true);
                DeleteOpenValue(key, expected);
            }, cancellationToken);
    }

    public void CopyKey(RegistryLocation source, RegistryLocation destination, string name, CancellationToken cancellationToken = default)
    {
        this.Mutate(
            JournalOperation.CopyKey, [new JournalScope(destination.Child(name))], () => this.CopyKeyCore(source, destination, name),
            cancellationToken);
    }

    public RegistryKey Open(RegistryLocation location, bool writable = false)
    {
        return this.Open(location, writable, CancellationToken.None);
    }

    private RegistryKey Open(RegistryLocation location, bool writable, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!this._followLinks)
        {
            if (writable || location.Machine is not null)
            {
                throw new UnauthorizedAccessException(CoreStrings.RegistryServiceRegistryReaderAllowsOnlyLocal);
            }

            return OpenWithoutFollowingLinks(location, cancellationToken);
        }

        return RemoteRegistryCredentials.Run(
            location.Machine, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = OpenRoot(location);
                // Remote hive handles already identify the root; reopening an empty path can be denied by the server.
                if (location.Machine is not null && location.SubKey.Length == 0)
                {
                    return root;
                }

                using (root)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return root.OpenSubKey(location.SubKey, writable)
                           ?? throw new FileNotFoundException(string.Format(CoreStrings.KeyNoLongerExists, location.Address));
                }
            });
    }

    internal RegistryKey OpenProposalKey(
        RegistryLocation location,
        RegistryRights additionalRights = RegistryRights.SetValue,
        CancellationToken token = default)
    {
        if (location.Machine is not null || (additionalRights != 0 && !this._followLinks))
        {
            throw new UnauthorizedAccessException(CoreStrings.RegistryServiceRegistryReaderAllowsOnlyLocal);
        }

        return OpenWithoutFollowingLinks(location, token, additionalRights: additionalRights);
    }

    private static RegistryKey OpenWithoutFollowingLinks(
        RegistryLocation location,
        CancellationToken token,
        bool inspectLink = false,
        RegistryRights additionalRights = 0)
    {
        const RegistryRights rights = RegistryRights.QueryValues | RegistryRights.EnumerateSubKeys;
        using var hive = OpenRoot(location);
        RegistryKey? parent = hive.OpenSubKey(string.Empty, rights)
                              ?? throw new UnauthorizedAccessException(CoreStrings.CouldNotReadTheRegistryHive);
        try
        {
            // Opening one component at a time prevents an intermediate registry link from redirecting the read.
            var parts = location.SubKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var access = index == parts.Length - 1 ? rights | additionalRights : rights;
                var error = RegistryNative.OpenKey(
                    parent.Handle, parts[index], OpenRegistryLink, (uint)access | (uint)location.View, out var handle);
                if (error != 0)
                {
                    handle.Dispose();
                    if (error is 2 or 3)
                    {
                        throw new FileNotFoundException(string.Format(CoreStrings.KeyNoLongerExists, location.Address));
                    }

                    Check(error);
                }

                var child = RegistryKey.FromHandle(handle, location.View);
                parent.Dispose();
                parent = child;
                if ((!inspectLink || index < parts.Length - 1) && RegistryNative.IsSymbolicLink(parent.Handle))
                {
                    throw new SymbolicLinkException();
                }
            }

            var result = parent;
            parent = null;
            return result;
        }
        finally
        {
            parent?.Dispose();
        }
    }

    private static RegistryKey OpenRoot(RegistryLocation location)
    {
        var hive = location.Hive ?? throw new InvalidOperationException(CoreStrings.RegistryLocationSelectRegistryHiveKeyFirst);
        if (location.SubKey.Count(c => c == '\\') >= 512)
        {
            throw new IOException(CoreStrings.RegistryServiceMaximumRegistryDepthWasExceeded);
        }

        return location.Machine is null
            ? RegistryKey.OpenBaseKey(hive, location.View)
            : RemoteRegistryCredentials.OpenBaseKey(hive, location.Machine, location.View);
    }

    internal RegistryKey? OpenAnomalyKey(RegistryLocation location, CancellationToken token, bool followLink = false)
    {
        if (!this._followLinks)
        {
            if (location.Machine is not null || followLink)
            {
                throw new UnauthorizedAccessException(CoreStrings.RegistryServiceRegistryReaderAllowsOnlyLocalOpenAnomalyKey);
            }

            try
            {
                return OpenWithoutFollowingLinks(location, token, inspectLink: true);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        return RemoteRegistryCredentials.Run<RegistryKey?>(
            location.Machine, () =>
            {
                token.ThrowIfCancellationRequested();
                const RegistryRights read = RegistryRights.QueryValues | RegistryRights.EnumerateSubKeys;
                var hive = OpenRoot(location);
                if (location.Machine is not null && location.SubKey.Length == 0)
                {
                    return hive;
                }

                using (hive)
                {
                    // A predefined hive handle can reopen the hive for writing when Handle is requested.
                    using var localRoot = location.Machine is null
                        ? hive.OpenSubKey(string.Empty, read)
                          ?? throw new UnauthorizedAccessException(CoreStrings.CouldNotReadTheRegistryHive)
                        : null;
                    token.ThrowIfCancellationRequested();
                    var error = RegistryNative.OpenKey(
                        (localRoot ?? hive).Handle, location.SubKey, followLink ? 0 : OpenRegistryLink, (uint)read | (uint)location.View,
                        out var handle);
                    if (error != 0 || token.IsCancellationRequested)
                    {
                        handle.Dispose();
                        token.ThrowIfCancellationRequested();
                        if (error is 2 or 3)
                        {
                            return null;
                        }

                        Check(error);
                    }

                    return RegistryKey.FromHandle(handle, location.View);
                }
            });
    }

    /// <summary>Reads the key's modification time and immediate subkey and value counts.</summary>
    /// <remarks>For local symbolic links, the metadata describes the link itself. Its target is available on request.</remarks>
    public RegistryKeyDetails ReadKeyDetails(RegistryLocation location, bool includeLink)
    {
        if (location.Machine is not null)
        {
            using var remote = this.Open(location);
            Check(QueryKeyInfo(remote.Handle, out var modified, out var children, out var entries));
            return new RegistryKeyDetails(modified, checked((int)children), checked((int)entries), null);
        }

        const uint openLink = 8;
        using var hive = OpenRoot(location);
        // Handle on a predefined RegistryKey reopens the hive for writing, even for a read-only query.
        using var root = hive.OpenSubKey(string.Empty, RegistryRights.QueryValues)
                         ?? throw new IOException(CoreStrings.RegistryServiceCouldNotOpenRegistryHive);
        var localChild = location.Machine is null && location.SubKey.Length != 0;
        var access = (uint)RegistryRights.QueryValues | (uint)location.View;
        // Opening the local link itself keeps its counts and timestamp independent of the target.
        var error = RegistryNative.OpenKey(root.Handle, location.SubKey, localChild ? openLink : 0, access, out var key);
        using (key)
        {
            Check(error);
            Check(QueryKeyInfo(key, out var lastWrite, out var subKeys, out var values));
            return new RegistryKeyDetails(
                lastWrite, checked((int)subKeys), checked((int)values), localChild && includeLink ? ReadLinkTarget(key) : null);
        }
    }

    private static int QueryKeyInfo(SafeRegistryHandle key, out DateTimeOffset? lastWriteUtc, out uint subKeys, out uint values)
    {
        var error = RegistryNative.QueryInfoKey(key, 0, 0, 0, out subKeys, 0, 0, out values, 0, 0, 0, out var fileTime);
        lastWriteUtc = error == 0 && fileTime > 0 && fileTime <= DateTimeOffset.MaxValue.ToFileTime()
            ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime))
            : null;
        return error;
    }

    private static string? ReadLinkTarget(SafeRegistryHandle key)
    {
        const string name = "SymbolicLinkValue";
        const uint linkType = (uint)RegistryValueType.Link;
        uint size = 0;
        var error = RegistryNative.QueryValue(key, name, 0, out var type, null, ref size);
        if (error == 2)
        {
            return null;
        }

        Check(error);
        // NT object names have a 16-bit byte length. Ordinary keys may also have a value with this name.
        if (type != linkType || size == 0 || size > ushort.MaxValue || size % sizeof(char) != 0)
        {
            return null;
        }

        var data = new byte[size];
        error = RegistryNative.QueryValue(key, name, 0, out type, data, ref size);
        if (error == 2)
        {
            return null;
        }

        Check(error);
        return type == linkType && size != 0 && size <= data.Length && size % sizeof(char) == 0
            ? Encoding.Unicode.GetString(data, 0, checked((int)size)).TrimEnd('\0')
            : null;
    }

    public string[] SubKeys(RegistryLocation location)
    {
        using var key = this.Open(location);
        var names = key.GetSubKeyNames();
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        return names;
    }

    public RegistrySnapshot Read(RegistryLocation location)
    {
        return this.Read(location, false);
    }

    public RegistrySnapshot Read(RegistryLocation location, bool includeLastWriteTime)
    {
        return this.Read(location, includeLastWriteTime, CancellationToken.None);
    }

    public RegistrySnapshot Read(RegistryLocation location, bool includeLastWriteTime, CancellationToken cancellationToken)
    {
        using var key = this.Open(location, writable: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string[] names;
        string[] valueNames;
        if (cancellationToken.CanBeCanceled)
        {
            names = ReadNames(key, location, subKeys: true, cancellationToken: cancellationToken);
            valueNames = ReadNames(key, location, subKeys: false, cancellationToken: cancellationToken);
        }
        else
        {
            names = key.GetSubKeyNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            valueNames = key.GetValueNames();
            Array.Sort(valueNames, StringComparer.OrdinalIgnoreCase);
        }

        var values = new List<RegistryValue>(valueNames.Length);
        foreach (var name in valueNames)
        {
            if (ReadValue(key, name, cancellationToken: cancellationToken) is { } value)
            {
                values.Add(value);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var lastWriteTime = includeLastWriteTime ? ReadLastWriteTime(key) : null;
        cancellationToken.ThrowIfCancellationRequested();
        return new RegistrySnapshot(names, values.ToArray()) { LastWriteTimeUtc = lastWriteTime };
    }

    internal RegistrySnapshot Read(RegistryLocation location, JournalCaptureBudget budget)
    {
        using var key = this.Open(location);
        budget.Check((long)key.SubKeyCount * JournalCaptureBudget.KeyBytes + (long)key.ValueCount * JournalCaptureBudget.ValueBytes);
        var names = ReadNames(key, location, true, budget);
        var valueNames = ReadNames(key, location, false, budget);
        var values = new List<RegistryValue>();
        foreach (var name in valueNames)
        {
            if (ReadValue(key, name, budget) is { } value)
            {
                values.Add(value);
            }
        }

        return new RegistrySnapshot(names, values.ToArray());
    }

    internal static string[] ReadNames(
        RegistryKey key,
        RegistryLocation location,
        bool subKeys,
        JournalCaptureBudget? budget = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = key.Handle;
        var fixedBytes = subKeys
            ? JournalCaptureBudget.KeyBytes + JournalCaptureBudget.TextBytes(location.SubKey) + sizeof(char)
            : JournalCaptureBudget.ValueBytes;
        // A child name also occurs in its queued full path, before PushChildren constructs it.
        var characterBytes = subKeys ? 2 * sizeof(char) : sizeof(char);
        var maxCapacity = subKeys ? 256 : 16_384;
        var buffer = new char[budget is null ? 256 : (int)Math.Min(256, Math.Max(0, budget.Remaining - fixedBytes) / characterBytes + 1)];
        var names = new List<string>();
        for (uint index = 0;;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = (uint)buffer.Length;
            var error = subKeys
                ? RegistryNative.EnumKey(handle, index, buffer, ref length, 0, 0, 0, 0)
                : RegistryNative.EnumValue(handle, index, buffer, ref length, 0, 0, 0, 0);
            cancellationToken.ThrowIfCancellationRequested();
            if (error == 259)
            {
                break;
            }

            if (error == 234 || error == 0 && length >= buffer.Length)
            {
                if (buffer.Length == maxCapacity)
                {
                    throw new Win32Exception(234);
                }

                var capacity = Math.Min(buffer.Length * 2, maxCapacity);
                if (budget is not null)
                {
                    budget.Check(fixedBytes + (long)buffer.Length * characterBytes);
                    capacity = (int)Math.Min(capacity, (budget.Remaining - fixedBytes) / characterBytes + 1);
                }

                buffer = new char[capacity];
                continue;
            }

            Check(error);
            budget?.Charge(fixedBytes + (long)length * characterBytes);
            names.Add(new string(buffer, 0, checked((int)length)));
            index++;
        }

        var result = names.ToArray();
        Array.Sort(result, StringComparer.OrdinalIgnoreCase);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public RegistryValue? ReadValue(RegistryLocation location, string name)
    {
        using var key = this.Open(location);
        return ReadValue(key, name);
    }

    public RegistryValue? ReadValue(RegistryLocation location, string name, out DateTimeOffset? lastWriteTimeUtc)
    {
        using var key = this.Open(location);
        var value = ReadValue(key, name);
        lastWriteTimeUtc = location.Machine is null ? ReadLastWriteTime(key) : null;
        return value;
    }

    internal static DateTimeOffset? ReadLastWriteTime(RegistryKey key)
    {
        QueryKeyInfo(key.Handle, out var lastWrite, out _, out _);
        return lastWrite;
    }

    internal static (RegistryValueType Type, uint Size)? ReadValueMetadata(RegistryKey key, string name)
    {
        uint size = 0;
        var error = RegistryNative.QueryValue(key.Handle, name, 0, out var type, null, ref size);
        if (error == 2)
        {
            return null;
        }

        Check(error);
        return ((RegistryValueType)type, size);
    }

    internal static RegistryValue? ReadValue(
        RegistryKey key,
        string name,
        JournalCaptureBudget? budget = null,
        QueryRegistryValue? query = null,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint size = 0;
            uint type;
            var error = query is null
                ? RegistryNative.QueryValue(key.Handle, name, 0, out type, null, ref size)
                : query(null, out type, ref size);
            cancellationToken.ThrowIfCancellationRequested();
            if (error == 2)
            {
                return null;
            }

            Check(error);
            budget?.Check(size);
            var bytes = new byte[checked((int)size)];
            cancellationToken.ThrowIfCancellationRequested();
            error = query is null
                ? RegistryNative.QueryValue(key.Handle, name, 0, out type, bytes, ref size)
                : query(bytes, out type, ref size);
            cancellationToken.ThrowIfCancellationRequested();
            if (error == 234 || error == 0 && size > bytes.Length)
            {
                continue;
            }

            if (error == 2)
            {
                return null;
            }

            Check(error);
            budget?.Check(size);
            Array.Resize(ref bytes, checked((int)size));
            budget?.Charge(size);
            return new RegistryValue(name, (RegistryValueType)type, bytes);
        }

        throw new IOException(CoreStrings.RegistryServiceValueKeepsChangingRefreshTry);
    }

    internal static void WriteOpenValue(RegistryKey key, RegistryValue value, RegistryValue? expected)
    {
        var current = ReadValue(key, value.Name);
        if (expected is null ? current is not null : !expected.SameData(current))
        {
            throw new IOException(CoreStrings.RegistryServiceValueWasChangedByAnother);
        }

        Check(RegistryNative.SetValue(key.Handle, value.Name, 0, (uint)value.Type, value.Data, checked((uint)value.Data.Length)));
    }

    private void CreateKeyCore(RegistryLocation parent, string name)
    {
        RegistryLocation.ValidateKeyName(name);
        using var key = this.Open(parent, true);
        Check(RegistryNative.CreateKey(key.Handle, name, 0, 0, 0, 0x20019, 0, out var created, out var disposition));
        using (created)
        {
            if (disposition == 2)
            {
                throw new IOException(CoreStrings.RegistryServiceKeyNameAlreadyExists);
            }
        }
    }

    private void RenameKeyCore(RegistryLocation location, string name)
    {
        RegistryLocation.ValidateKeyName(name);
        var parent = location.Parent ?? throw new InvalidOperationException(CoreStrings.RootHivesCannotBeRenamed);
        using var key = this.Open(parent, true);
        var error = RegistryNative.RenameKey(key.Handle, location.Name, name);
        if (RenameCollides(error, location.Name, name, key.GetSubKeyNames))
        {
            throw new IOException(CoreStrings.RegistryServiceKeyNameAlreadyExists, new Win32Exception(error));
        }

        Check(error);
    }

    internal static bool RenameCollides(int error, string source, string destination, Func<string[]> siblings)
    {
        if (error == 183)
        {
            return true;
        }

        if (error != 5 || source.Equals(destination, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return siblings().Any(name => name.Equals(destination, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or Win32Exception)
        {
            return false;
        }
    }

    private void RenameValueCore(RegistryLocation location, RegistryValue expected, string name)
    {
        ValidateValueName(name);
        if (expected.Name.Length == 0 || name.Length == 0)
        {
            throw new InvalidOperationException(CoreStrings.TheDefaultValueCannotBeRenamed);
        }

        if (name.Equals(expected.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(CoreStrings.ChooseADifferentValueName);
        }

        using var key = this.Open(location, true);
        if (!expected.SameData(ReadValue(key, expected.Name)))
        {
            throw new IOException(CoreStrings.RegistryServiceValueChangedRefreshTryAgain);
        }

        if (ReadValue(key, name) is not null)
        {
            throw new IOException(CoreStrings.RegistryServiceValueNameAlreadyExists);
        }

        Check(RegistryNative.SetValue(key.Handle, name, 0, (uint)expected.Type, expected.Data, checked((uint)expected.Data.Length)));
        // Keep both copies if removing the original fails, so a failed rename never loses the data.
        key.DeleteValue(expected.Name, true);
    }

    private void DeleteKeyCore(RegistryLocation location)
    {
        var parent = location.Parent ?? throw new InvalidOperationException(CoreStrings.RootHivesCannotBeDeleted);
        using var key = this.Open(parent, true);
        key.DeleteSubKeyTree(location.Name, true);
    }

    internal static void DeleteOpenValue(RegistryKey key, RegistryValue expected)
    {
        if (!expected.SameData(ReadValue(key, expected.Name)))
        {
            throw new IOException(CoreStrings.RegistryServiceValueChangedRefreshBeforeDeleting);
        }

        key.DeleteValue(expected.Name, true);
    }

    private void CopyKeyCore(RegistryLocation source, RegistryLocation destination, string name)
    {
        var target = destination.Child(name);
        if (!string.Equals(source.Machine, target.Machine, StringComparison.OrdinalIgnoreCase) || source.View != target.View)
        {
            throw new InvalidOperationException(CoreStrings.RegistryServiceCopyKeysWithinSameComputer);
        }

        var sourcePaths = RegistryKeyIdentity.Paths(source);
        if (target.IsAtOrBelow(source)
            || RegistryKeyIdentity.Paths(target).Any(child => sourcePaths.Any(parent => RegistryKeyIdentity.AtOrBelow(child, parent))))
        {
            throw new InvalidOperationException(CoreStrings.RegistryServiceKeyCannotBeCopiedInto);
        }

        using var sourceKey = this.Open(source);
        this.CreateKeyCore(destination, name);
        using var targetParent = this.Open(destination, true);
        using var targetKey = targetParent.OpenSubKey(name, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)
                              ?? throw new IOException(CoreStrings.RegistryServiceDestinationKeyCouldNotBe);
        // A partial copy is kept on failure; removing it could also remove concurrent writes.
        Check(RegistryNative.CopyTree(sourceKey.Handle, null, targetKey.Handle));
    }

    public SearchResult FindNext(RegistryLocation root, SearchOptions options, SearchHit? after, CancellationToken token)
    {
        if (options.FindAnomalies)
        {
            throw new ArgumentException(CoreStrings.RegistryServiceFindAnomaliesRequiresFindAll, nameof(options));
        }

        if (options.Activity != SearchActivity.None
            || options.ActivityWithin is not null
            || options.KeyModified is not null
            || options.Notes)
        {
            throw new ArgumentException(CoreStrings.RegistryServiceActivityKeyLastModifiedKey, nameof(options));
        }

        if (string.IsNullOrEmpty(options.Text) || !(options.Keys || options.Values || options.Data))
        {
            throw new ArgumentException(CoreStrings.RegistryServiceEnterSearchTextChooseKeys);
        }

        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        bool Matches(string text)
        {
            return options.Whole ? text.Equals(options.Text, comparison) : text.Contains(options.Text, comparison);
        }

        token.ThrowIfCancellationRequested();
        if (after is not null && !after.Location.IsAtOrBelow(root))
        {
            return new SearchResult(null, 0);
        }

        // Only ancestors of the cursor need their earlier children skipped during the sorted depth-first walk.
        var cursorPath = after?.Location.SubKey[root.SubKey.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var stack = new Stack<(RegistryLocation Location, int CursorDepth)>();
        stack.Push((root, cursorPath is null ? -1 : 0));
        var skippedKeys = 0;
        while (stack.TryPop(out var frame))
        {
            token.ThrowIfCancellationRequested();
            var (location, depth) = frame;
            RegistrySnapshot snapshot;
            try
            {
                snapshot = this.Read(location);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or Win32Exception)
            {
                skippedKeys++;
                continue;
            }

            if (depth < 0 && options.Keys && Matches(location.Name))
            {
                return new SearchResult(new SearchHit(location, null), skippedKeys);
            }

            var atCursor = cursorPath is not null && depth == cursorPath.Length;
            if (depth < 0 || atCursor)
            {
                foreach (var value in snapshot.Values)
                {
                    token.ThrowIfCancellationRequested();
                    if ((atCursor && StringComparer.OrdinalIgnoreCase.Compare(value.Name, after?.ValueName) <= 0)
                        || (options.Types is { Length: > 0 } && !options.Types.Contains(value.Type)))
                    {
                        continue;
                    }

                    if ((options.Values && Matches(value.Name)) || (options.Data && Matches(RegistrySearch.ValueSearchText(value))))
                    {
                        return new SearchResult(new SearchHit(location, value.Name), skippedKeys);
                    }
                }
            }

            for (var i = snapshot.SubKeys.Length - 1; i >= 0; i--)
            {
                var child = snapshot.SubKeys[i];
                var order = depth < 0 || atCursor ? 1 : StringComparer.OrdinalIgnoreCase.Compare(child, cursorPath![depth]);
                if (order < 0)
                {
                    break;
                }

                stack.Push((location.Child(child), order == 0 ? depth + 1 : -1));
            }
        }

        return new SearchResult(null, skippedKeys);
    }

    public static async Task RunRegAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new IOException(CoreStrings.RegistryServiceCouldNotStartWindowsRegistry);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0)
        {
            throw new IOException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        }
    }

    public static async Task SaveHiveAsync(RegistryLocation location, string file)
    {
        RegistryWorkspace.ValidateLocation(location);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await RunRegAsync("save", location.Address, temporary, location.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64");
            File.Move(temporary, file, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public static void ValidateValueName(string name)
    {
        if (name.Length > 16383 || name.Contains('\0'))
        {
            throw new ArgumentException(CoreStrings.RegistryServiceValueNameTooLongContains);
        }
    }

    private static void Check(int error)
    {
        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    internal sealed class SymbolicLinkException() : UnauthorizedAccessException(CoreStrings.ThisRegistryReaderSkipsSymbolicLinks);

    internal delegate int QueryRegistryValue(byte[]? bytes, out uint type, ref uint size);
}
