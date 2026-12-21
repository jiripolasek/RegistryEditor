// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.ViewModels.Browser;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class RegistryTreeTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var root = RegistryLocation.Parse(@"HKCU\Software\Tree");
        var names = Enumerable.Range(0, 10000).Select(i => $"Key{i:D5}").ToArray();
        var browser = new BrowserViewModel(
            new RegistryService(), root, new RegistryEntryClipboard(),
            readSnapshot: (key, _, _) => new RegistrySnapshot(key == root ? names : [], []));
        check(browser.KnownHasSubKeys(root) is null, "Before navigation an empty list is not evidence of a leaf");
        browser.ShowKeysInList = true;
        await browser.NavigateAsync(root);
        var first = browser.Entries[0];
        var last = browser.Entries[names.Length - 1];
        first.SetDetails(new RegistryKeyDetails(null, 0, 0, null), false);
        last.SetDetails(new RegistryKeyDetails(null, 1, 0, null), false);
        browser.ShowKeysInList = false;
        check(
            browser.KnownHasSubKeys(root) == true
            && browser.KnownHasSubKeys(first.Key!) == false
            && browser.KnownHasSubKeys(root.Child("key09999")) == true
            && browser.KnownHasSubKeys(root.Child(names[1])) is null,
            "The tree reuses available metadata at either end of a large snapshot even with key rows hidden");
        check(
            browser.KnownHasSubKeys(first.Key! with { View = RegistryView.Registry32 }) is null
            && browser.KnownHasSubKeys(first.Key! with { Machine = "remote" }) is null,
            "Tree hints stay within the snapshot's registry view and machine");
        first.SetDetails(new RegistryKeyDetails(null, 0, 1, null), false);
        check(browser.KnownHasSubKeys(first.Key!) is null, "An unchecked link target can still have children");
        first.SetDetails(new RegistryKeyDetails(null, 0, 1, @"\Registry\Machine\Software"), true);
        check(browser.KnownHasSubKeys(first.Key!) is null, "A link's own zero count never hides the target branch");
        first.SetDetails(new RegistryKeyDetails(null, 0, 1, null), true);
        check(browser.KnownHasSubKeys(first.Key!) == false, "A confirmed ordinary key with values only is a leaf");
        await browser.NavigateAsync(first.Key!);
        check(
            browser.KnownHasSubKeys(first.Key!) == false && browser.KnownHasSubKeys(last.Key!) is null,
            "The latest snapshot resolves its own key and drops the previous snapshot's metadata");
        browser.CancelPending();

        var reads = new List<RegistryLocation>();
        var results = new List<bool?>();
        var probe = new RegistryTreeProbe((key, _) =>
        {
            reads.Add(key);
            return key.Name == "Denied" ? throw new UnauthorizedAccessException() : key.Name == "Branch";
        });
        RegistryLocation[] visible = [root.Child("Leaf"), root.Child("Denied"), root.Child("Branch")];
        await probe.ReadAsync(visible, (_, children) => results.Add(children), default);
        check(
            reads.SequenceEqual(visible) && results is [false, null, true],
            "Probes read only the requested rows and preserve unknown state for inaccessible keys");

        var remote = RegistryLocation.Parse(@"\\server\HKLM");
        probe.CheckRemoteSubKeys = false;
        reads.Clear();
        results.Clear();
        await probe.ReadAsync([remote, remote.Child("Branch")], (_, children) => results.Add(children), default);
        check(reads.Count == 0 && results.Count == 0, "Opting out skips remote reads without marking unknown branches as empty");
        await probe.ReadAsync(visible, (_, children) => results.Add(children), default);
        check(reads.SequenceEqual(visible) && results is [false, null, true], "Local subkey checks still run with remote checks disabled");
        probe.CheckRemoteSubKeys = true;
        await probe.ReadAsync([remote.Child("Branch")], (_, children) => results.Add(children), default);
        check(
            reads.Count == 4 && reads[^1].Machine == remote.Machine && results[^1] == true,
            "Re-enabling remote checks resumes reads on the same tree");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var calls = 0;
        var published = new List<RegistryLocation>();
        var slow = new RegistryTreeProbe((_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException();
                }
            }

            return false;
        });
        var stale = slow.ReadAsync([remote.Child("Old"), remote.Child("Skipped")], (key, _) => published.Add(key), cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        var current = slow.ReadAsync([remote], (key, _) => published.Add(key), default);
        release.Set();
        try
        {
            await stale;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }

        await current;
        check(
            stale.IsCanceled && calls == 2 && published.SequenceEqual([remote]),
            "A cancelled viewport drops the in-flight response and skips the rest of the remote queue");
    }
}
