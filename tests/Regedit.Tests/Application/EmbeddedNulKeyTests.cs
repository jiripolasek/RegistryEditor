// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Runtime.InteropServices;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace JPSoftworks.Regedit.Tests.Application;

internal static partial class EmbeddedNulKeyTests
{
    private const uint AllKeyAccess = 0xF003F;
    private const string RawName = "Sibling\0Suffix\0End";

    internal static void Run(Action<bool, string> check, Action<Action, string> throwsCanceled)
    {
        var scope = RegistryLocation.Parse(@"HKCU\Software\Branch");
        var directory = Directory.CreateTempSubdirectory("Regedit.EmbeddedNul.");
        try
        {
            var error = RegLoadAppKey(Path.Combine(directory.FullName, "test.hiv"), out var hive, AllKeyAccess, 1, 0);
            using (hive)
            {
                if (error != 0)
                {
                    throw new Win32Exception(error);
                }

                using var branch = Create(hive, "Branch");
                using var ordinary = Create(branch, "Sibling");
                using var malformed = Create(branch, RawName);
                using var child = Create(malformed, "OrdinaryChild");
                using var nested = Create(child, "Nested\0Tail");
                using var trailing = Create(branch, "Trailing\0");
                using var trailingSibling = Create(branch, "Trailing");
                using var outside = Create(hive, "Outside\0Branch");

                var result = RegistryService.FindEmbeddedNulKeys(branch, scope.Address, RegistryView.Registry64, default, 3);
                check(
                    !result.Truncated
                    && result.SkippedBranches == 0
                    && result.Matches.Length == 3
                    && result.Matches.ToHashSet().SetEquals(
                    [
                        new EmbeddedNulKey(@"Sibling\0Suffix\0End", scope.Address + @"\Sibling\0Suffix\0End"),
                        new EmbeddedNulKey(@"Nested\0Tail", scope.Address + @"\Sibling\0Suffix\0End\OrdinaryChild\Nested\0Tail"),
                        new EmbeddedNulKey(@"Trailing\0", scope.Address + @"\Trailing\0")
                    ]), "The scan preserves every NUL, reaches malformed descendants and ignores the normal siblings and outside keys");

                var key = result.Matches.Single(match => match.DisplayName == @"Sibling\0Suffix\0End");
                var row = new InvestigationRow(RegistrySearchMatch.ForEmbeddedNulKey(scope, key));
                check(
                    row.Title == key.DisplayName
                    && row.Path == key.DisplayPath
                    && row.MatchEntry is null
                    && row.TableSummary == "Embedded NUL in key name."
                    && ResultText.Paths([row]) == key.DisplayPath,
                    "An anomaly result shows and copies the full escaped key path as display text");

                var limited = RegistryService.FindEmbeddedNulKeys(
                    branch, scope.Address, RegistryView.Registry32, default, 1, skipLinkKeys: true);
                check(
                    limited.Truncated && limited.Matches is [var first] && first == result.Matches[0],
                    "The scan reports when more matches exist than it can display");
                throwsCanceled(
                    () => RegistryService.FindEmbeddedNulKeys(
                        branch, scope.Address, RegistryView.Registry64, new CancellationToken(true), 3),
                    "The scan observes cancellation before reading a branch");
            }
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles())
            {
                file.Delete();
            }

            directory.Delete();
        }

        var clipboard = new RegistryEntryClipboard();
        var browser = new BrowserViewModel(new RegistryService(), scope, clipboard);
        var ordinaryRow = RegistryEntry.ForSubKey(scope, "Sibling");
        var malformedRow = RegistryEntry.ForSubKey(scope, RawName);
        string? copied = null;
        browser.CopyTextRequested += text => copied = text;
        browser.SelectedEntry = ordinaryRow;
        browser.CopyCommand.Execute(null);
        check(
            clipboard.Entry?.Key == scope.Child("Sibling") && browser.ActivateEntryCommand.CanExecute(null),
            "A valid same-prefix sibling retains ordinary navigation and copying");

        browser.SelectedEntry = malformedRow;
        check(
            malformedRow is { HasEmbeddedNul: true, IsKey: true, IsStored: false, Key: null, Value: null, Name: @"Sibling\0Suffix\0End" }
            && malformedRow.AccessibleName.Contains("embedded NULs", StringComparison.Ordinal)
            && !browser.ActivateEntryCommand.CanExecute(null)
            && !browser.WatchValueCommand.CanExecute(null)
            && !browser.EditValueCommand.CanExecute(null)
            && !browser.RenameCommand.CanExecute(null)
            && !browser.DeleteCommand.CanExecute(null),
            "The visible warning row cannot be opened, watched or edited as a key or default value");
        browser.CopyCommand.Execute(null);
        check(
            copied == scope.Address + @"\Sibling\0Suffix\0End" && clipboard.Entry is null && !browser.PasteCommand.CanExecute(null),
            "Copying a warning row shares only its displayed path and clears the prior pasteable registry item");
    }

    private static unsafe SafeRegistryHandle Create(SafeRegistryHandle parent, string name)
    {
        fixed (char* buffer = name)
        {
            var bytes = checked((ushort)(name.Length * sizeof(char)));
            var counted = new RegistryNative.UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = buffer };
            var attributes = new RegistryNative.ObjectAttributes
            {
                Length = (uint)sizeof(RegistryNative.ObjectAttributes),
                RootDirectory = parent.DangerousGetHandle(),
                ObjectName = &counted,
                Attributes = 0x40
            };
            var status = NtCreateKey(out var handle, AllKeyAccess, &attributes, 0, 0, 0, out _);
            if (status != 0)
            {
                handle.Dispose();
                throw new InvalidOperationException($"Could not create the private hive fixture. NTSTATUS {status:X8}.");
            }

            return handle;
        }
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegLoadAppKeyW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegLoadAppKey(string file, out SafeRegistryHandle handle, uint access, uint options, uint reserved);

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtCreateKey(
        out SafeRegistryHandle key,
        uint access,
        RegistryNative.ObjectAttributes* attributes,
        uint titleIndex,
        nint keyClass,
        uint options,
        out uint disposition);
}
