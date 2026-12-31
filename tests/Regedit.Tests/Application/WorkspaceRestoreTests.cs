// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Watching;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class WorkspaceRestoreTests
{
    internal static async Task RunAsync(Action<bool, string> check, bool registryTests)
    {
        check(
            WorkspacesViewModel.CountSummary(1, 0, 2) == "1 tab · 0 searches · 2 watches"
            && WorkspacesViewModel.CountSummary(2, 1, 1) == "2 tabs · 1 search · 1 watch",
            "Workspace summaries use singular labels for individual targets");
        var root = RegistryLocation.Parse(@"HKCU\Software\WorkspaceRestoreTests");
        var workspace = new RegistryWorkspace(
            "Preview", [root], [new SavedSearch("Search", [root], new SearchOptions("needle"))], [new WatchDefinition(root, string.Empty)]);
        var settings = new AppSettings();
        var store = new InvestigationStore(settings, () => { });
        store.SaveWorkspace(workspace);
        var restored = 0;
        WorkspaceRestoreOptions? captured = null;
        var view = new WorkspacesViewModel(
            store, _ => workspace, (target, options, _) =>
            {
                restored++;
                captured = options;
                return Task.FromResult(new WorkspaceRestoreResult(2, 0, 0, false, []));
            });
        view.Selected = [view.Rows.Single()];
        var preview = new TaskCompletionSource<WorkspaceRestoreOptions?>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.PreviewRequested += target =>
        {
            check(ReferenceEquals(target, workspace), "Workspace preview contains the captured saved targets");
            return preview.Task;
        };
        var canceled = view.OpenCommand.ExecuteAsync(null);
        check(restored == 0, "Displaying workspace contents cannot begin restoration");
        preview.SetResult(null);
        await canceled;
        check(restored == 0, "Canceling workspace preview leaves the current session untouched");
        preview = new TaskCompletionSource<WorkspaceRestoreOptions?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var added = view.OpenCommand.ExecuteAsync(null);
        preview.SetResult(new WorkspaceRestoreOptions());
        await added;
        check(
            restored == 1 && captured is { ReplaceTabs: false, StartInvestigations: false },
            "Workspace preview defaults to Add and does not start investigations");

        var openedInNewWindow = 0;
        view.OpenInNewWindowRequested += (target, options, _) =>
        {
            check(
                ReferenceEquals(target, workspace) && options is { OpenInNewWindow: true, ReplaceTabs: false, StartInvestigations: true },
                "Opening a new window preserves the saved targets and Start option");
            openedInNewWindow++;
            return Task.CompletedTask;
        };
        preview = new TaskCompletionSource<WorkspaceRestoreOptions?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = view.OpenCommand.ExecuteAsync(null);
        preview.SetResult(new WorkspaceRestoreOptions(StartInvestigations: true, OpenInNewWindow: true));
        await opened;
        check(restored == 1 && openedInNewWindow == 1, "Opening in a new window does not restore into the source window");

        preview = new TaskCompletionSource<WorkspaceRestoreOptions?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = view.OpenCommand.ExecuteAsync(null);
        view.Close();
        preview.SetResult(new WorkspaceRestoreOptions(OpenInNewWindow: true));
        await closed;
        check(restored == 1 && openedInNewWindow == 1, "Closing a workspace tab while preview is pending cannot install a late restore");
        await CheckStartupAsync(check, workspace with { Tabs = [new RegistryLocation(View: RegistryView.Registry32)] });
        if (registryTests)
        {
            await RunRegistryAsync(check);
        }
    }

    private static async Task CheckStartupAsync(Action<bool, string> check, RegistryWorkspace workspace)
    {
        static Task<bool> UnexpectedPrompt(string[] machines) => throw new InvalidOperationException("Unexpected remote workspace prompt");

        static MainWindowViewModel Start(
            RegistryWorkspace? saved,
            IReadOnlyList<RegistryLaunchTarget>? initial = null,
            Func<RegistryLocation, bool, CancellationToken, RegistrySnapshot>? readSnapshot = null)
        {
            var settings = new AppSettings
            {
                StartupMode = StartupMode.OpenWorkspace,
                StartupWorkspace = "preview",
                Workspaces = saved is null ? [] : [saved],
                Tabs = [new SavedTab("HKU")]
            };
            var registry = new RegistryService();
            var shell = new MainWindowViewModel(
                settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
                location => location.Machine is null
                    ? new BrowserViewModel(registry, location, new RegistryEntryClipboard(), readSnapshot: readSnapshot)
                    : throw new InvalidOperationException("A declined remote tab must not be opened"),
                NullLogger<MainWindowViewModel>.Instance, NotesStoreTests.CreateStore(settings));
            shell.Initialize(initial);
            return shell;
        }

        var shell = Start(workspace);
        var result = await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
        check(
            result is { Tabs: 2, Searches: 0, Watches: 0, Errors.Length: 0 }
            && shell.Tabs is [BrowserTab { Browser.HasSnapshot: true }] && shell.ContextLocation == workspace.Tabs[0]
            && shell.BottomTabs is [SearchResultsViewModel { RunCommand.ExecutionTask: null }] && shell.Watches.Count == 0,
            "Startup finds the workspace regardless of case, opens only its browser and leaves searches and watches idle");
        check(
            await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt) is null && shell.Tabs.Count == 1 && shell.BottomTabs.Count == 1,
            "The startup workspace opens only once");
        shell.WindowClosed();

        var requested = RegistryLaunch.ParseArguments(["--workspace", "MY work"]);
        shell = Start(workspace with { Name = "My Work" }, requested);
        result = await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
        check(
            result is { Tabs: 2, Searches: 0, Watches: 0, Errors.Length: 0 }
            && shell.Tabs is [BrowserTab { Browser.HasSnapshot: true }] && shell.ContextLocation == workspace.Tabs[0]
            && shell.BottomTabs is [SearchResultsViewModel { RunCommand.ExecutionTask: null }] && shell.Watches.Count == 0
            && await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt) is null,
            "An explicit workspace overrides startup once, preserves its view and leaves searches and watches idle");
        shell.WindowClosed();

        shell = Start(workspace, requested);
        result = await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
        check(
            result is { Errors: [var error] } && error == AppStrings.Workspace_StartupUnavailable
            && shell.ContextLocation == new RegistryLocation() && shell.BottomTabs.Count == 0 && shell.Watches.Count == 0,
            "A missing explicit workspace leaves Computer open without falling back to the configured workspace");
        shell.WindowClosed();

        var target = RegistryLocation.Parse("HKLM");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(10);
        var reads = 0;
        shell = Start(workspace with { Tabs = [target, target] }, readSnapshot: (_, _, token) =>
        {
            Interlocked.Increment(ref reads);
            started.TrySetResult();
            if (token.WaitHandle.WaitOne(timeout))
            {
                cancelled.TrySetResult();
            }

            return new RegistrySnapshot([], []);
        });
        var pending = shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
        await started.Task.WaitAsync(timeout);
        shell.CancelStartupWorkspace();
        shell.ContextBrowser!.Search.Query = "draft";
        await cancelled.Task.WaitAsync(timeout);
        check(
            await pending.WaitAsync(timeout) is null && reads == 1 && shell.ContextBrowser.Search.Query == "draft"
            && shell.Tabs.Count == 1 && shell.BottomTabs.Count == 0,
            "Editing during startup cancels the active read and preserves the draft without opening more workspace tabs");
        shell.WindowClosed();

        shell = Start(workspace, [new(target)]);
        check(
            await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt) is null && shell.ContextLocation == target && shell.Tabs.Count == 1,
            "Explicit launch paths take precedence over a startup workspace");
        var original = shell.ActiveTab;
        shell.OpenLaunchTabs(RegistryLaunch.ParseArguments(["--new-tab"]));
        check(
            shell.Tabs.Count == 2 && shell.Tabs[0] == original && shell.ActiveTab != original && shell.ContextLocation == target,
            "A bare new-tab request follows the current-location preference without replacing the original tab");
        shell.OpenLaunchTabs(RegistryLaunch.ParseArguments(
            ["--new-tab", @"HKLM\Software", "--32", "--inspect", "Theme", "--tab", "regedit2://HKCU/Environment?value=TEMP"]));
        check(
            shell.Tabs is [_, _, BrowserTab { Browser.PendingInspection: "Theme", Browser.Location.View: RegistryView.Registry32 },
                BrowserTab { InitialValue: "TEMP" }]
            && shell.Tabs[0] == original && shell.ActiveTab == shell.Tabs[3]
            && shell.ContextLocation == RegistryLocation.Parse(@"HKCU\Environment"),
            "A forwarded batch appends all tabs in order, preserves the background inspection and selects the last tab");
        shell.WindowClosed();

        shell = Start(workspace, RegistryLaunch.ParseArguments(["--find-dialog", "--tab", "HKCU"]),
            (_, _, _) => new RegistrySnapshot([], []));
        var findBrowser = ((BrowserTab)shell.Tabs[0]).Browser;
        var findRequests = 0;
        findBrowser.Search.FindRequested += options =>
        {
            findRequests++;
            check(options.Query == "" && !options.CanChooseScope && options.ScopeIndex == 1,
                "A standalone Find dialog starts with an empty query across the computer");
            return Task.FromResult<SavedSearch?>(null);
        };
        check(findBrowser.PendingFindDialog && shell.ActiveTab is BrowserTab { Browser.PendingFindDialog: false }
              && shell.BottomTabs.Count == 0, "A background Find request waits for its own tab");
        await findBrowser.NavigateAsync(findBrowser.Location, false);
        await findBrowser.ShowInitialDialogAsync();
        await findBrowser.ShowInitialDialogAsync();
        check(findRequests == 1 && !findBrowser.PendingFindDialog && shell.BottomTabs.Count == 0,
            "Cancelling a launch Find dialog leaves no results and does not reopen it");

        shell.OpenLaunchTabs(RegistryLaunch.ParseArguments(["--new-tab", @"HKCU\Environment", "--32", "--find-dialog"]));
        var scopedBrowser = ((BrowserTab)shell.ActiveTab!).Browser;
        scopedBrowser.Search.FindRequested += options =>
        {
            findRequests++;
            options.Query = "TEMP";
            check(options.CanChooseScope && options.ScopeIndex == 0 && options.CreateSearch().Roots is
                [{ SubKey: "Environment", View: RegistryView.Registry32 }], "Find uses the forwarded key and registry view");
            return Task.FromResult<SavedSearch?>(null);
        };
        await scopedBrowser.NavigateAsync(scopedBrowser.Location, false);
        await scopedBrowser.ShowInitialDialogAsync();
        scopedBrowser.PendingFindDialog = true;
        await scopedBrowser.NavigateAsync(scopedBrowser.Location.Child("Other"));
        await scopedBrowser.ShowInitialDialogAsync();
        check(findRequests == 2 && !scopedBrowser.PendingFindDialog, "Later navigation cancels a stale Find request");
        shell.WindowClosed();

        var tabs = RegistryLaunch.ParseArguments(
            [@"HKLM\Software", "--32", "--inspect", "Theme", "--tab", "--64", @"HKLM\Software", "--default"]);
        shell = Start(workspace, tabs);
        check(
            await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt) is null
            && shell.Tabs.Cast<BrowserTab>().Select(tab => tab.Browser.Location).SequenceEqual(tabs.Select(tab => tab.Location))
            && shell.ContextLocation == tabs[1].Location && shell.BottomTabs.Count == 0,
            "Explicit tabs open in order with the last tab active and skip the startup workspace");
        check(
            shell.Tabs is [BrowserTab { InitialValue: "Theme" }, BrowserTab { InitialValue: "" }],
            "Each browser tab receives its own named or default value selection");
        check(
            shell.Tabs is [BrowserTab { Browser.PendingInspection: "Theme" }, BrowserTab { Browser.PendingInspection: null }],
            "A background inspection stays with its tab and does not open a dialog for a selection-only tab");
        var link = RegistryLaunch.ParseUri("regedit2://HKCU/Environment?view=32&value=User%20Path");
        await shell.NavigateFromToolsAsync(link.Location, link.ValueName, newTab: true);
        check(
            shell.Tabs.Count == 3 && shell.ContextLocation == link.Location
            && shell.ActiveTab is BrowserTab { InitialValue: "User Path", Browser.PendingInspection: null },
            "Following a registry link from a tool opens a new tab with the requested value selected for navigation");
        shell.WindowClosed();

        var tools = RegistryLaunch.ParseArguments(
            [
                @"HKCU\Environment", "--32", "--search", "TEMP match:names", "--tab", @"HKCU\Environment", "--anomalies",
                "--tab", @"HKCU\Environment", "--usage"
            ]);
        shell = Start(workspace, tools);
        check(
            shell.Tabs is [BrowserTab { Browser.Search.Query: "TEMP match:names" }, BrowserTab, RegistryUsageTab usage]
            && shell.ActiveTab == usage && usage.Scope == tools[2].Location && usage.ScanCommand.ExecutionTask is not null,
            "An explicit usage tab starts its scan in order after the requested browser tabs");
        check(
            shell.BottomTabs is [SearchResultsViewModel first, SearchResultsViewModel second]
            && first.Search.Roots.Single() == tools[0].Location && second.Search.Options.FindAnomalies
            && first.RunCommand.ExecutionTask is not null && second.RunCommand.ExecutionTask is not null
            && shell.ActiveBottomTab == second && await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt) is null,
            "Each requested investigation starts immediately and supersedes the configured workspace");
        shell.WindowClosed();

        foreach (var initial in new[] { null, RegistryLaunch.ParseArguments(["--workspace=Preview"]) })
        {
            shell = Start(workspace with { Tabs = [new RegistryLocation(Machine: "SERVER")] }, initial);
            string[] prompted = [];
            result = await shell.OpenStartupWorkspaceAsync(machines =>
            {
                prompted = machines;
                return Task.FromResult(false);
            });
            check(
                result is null && prompted is ["SERVER"] && shell.ContextLocation == new RegistryLocation() && shell.BottomTabs.Count == 0,
                "Declining remote connections for either startup path keeps Computer open without opening searches");
            shell.WindowClosed();
        }

        foreach (var unavailable in new RegistryWorkspace?[] { null, workspace with { Tabs = [], Searches = [] } })
        {
            shell = Start(unavailable);
            result = await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
            check(
                result is { Errors.Length: > 0 } && shell.ContextLocation == new RegistryLocation() && shell.Watches.Count == 0,
                "A missing or watches-only startup workspace reports the problem and leaves Computer open");
            shell.WindowClosed();
        }

        shell = Start(workspace with { Tabs = [], Watches = [] });
        result = await shell.OpenStartupWorkspaceAsync(UnexpectedPrompt);
        check(
            result is { Tabs: 1, Searches: 0, Errors.Length: 0 } && shell.ContextLocation == new RegistryLocation()
            && shell.BottomTabs is [SearchResultsViewModel { RunCommand.ExecutionTask: null }],
            "A search-only workspace keeps Computer open alongside the idle search");
        shell.WindowClosed();
    }

    private static async Task RunRegistryAsync(Action<bool, string> check)
    {
        var registry = new RegistryService();
        var root = RegistryLocation.Parse(@"HKCU\Software\Regedit.WorkspaceRestoreTests." + Guid.NewGuid().ToString("N"));
        registry.CreateKey(root.Parent!, root.Name);
        foreach (var name in new[] { "Original", "First", "Second", "Canceled" })
        {
            registry.CreateKey(root, name);
        }

        registry.Write(root.Child("First"), new RegistryValue("Matched", RegistryValueType.Binary, [1]), null);
        var settings = new AppSettings();
        var store = new InvestigationStore(settings, () => { });
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), store, registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings));
        try
        {
            var original = shell.OpenBrowser(root.Child("Original"));
            var note = shell.GetNote(original.Browser.Location);
            note.Text = "Unsaved evidence";
            shell.StartSearch(new SavedSearch("Existing", [root.Child("Original")], new SearchOptions("not present")));
            var oldSearch = (SearchResultsViewModel)shell.ActiveBottomTab!;
            await oldSearch.RunCommand.ExecutionTask!;
            shell.OpenToolCommand.Execute(ToolKind.Notes);
            var tool = shell.ActiveTab!;
            var oldWatch = shell.StartWatch(root.Child("Original"), "Tracked", shell.DispatchWatchUpdate);
            check(await oldWatch.BaselineReady.WaitAsync(TimeSpan.FromSeconds(10)), "Existing workspace watch baseline is ready");
            var workspace = new RegistryWorkspace(
                "Add", [root.Child("First")], [new SavedSearch("Ready", [root], new SearchOptions("Matched"))],
                [new WatchDefinition(root.Child("Original"), "tracked")]);
            var added = await shell.RestoreWorkspaceAsync(workspace, new WorkspaceRestoreOptions(), CancellationToken.None);
            var ready = shell.BottomTabs.OfType<SearchResultsViewModel>().Single(tab => tab.Search.Name == "Ready");
            check(
                added is { Tabs: 2, Searches: 0, Watches: 0, Replaced: false }
                && added.Errors.Length == 0
                && shell.Tabs.Contains(original)
                && shell.BottomTabs.Contains(oldSearch)
                && shell.Tabs.Contains(tool)
                && ready.RunCommand.ExecutionTask is null
                && ready.EmptyTitle == "Ready to search"
                && shell.Tabs.OfType<BrowserTab>().Any(tab => tab.Browser.Location == root.Child("First") && tab.Browser.HasSnapshot)
                && oldWatch.IsRunning
                && shell.Watches.Count == 1
                && note.IsDirty,
                "Add installs browsable prepared tabs and idle search tabs while preserving originals, drafts and running watches");

            var beforeCancel = shell.Tabs.ToArray();
            var queued = System.Threading.Channels.Channel.CreateUnbounded<(Action Action, TaskCompletionSource Done)>();
            var directDispatch = shell.DispatchWatchUpdate;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            shell.DispatchWatchUpdate = action =>
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                queued.Writer.TryWrite((action, done));
                return done.Task.WaitAsync(cancel.Token);
            };
            var preparing = shell.RestoreWorkspaceAsync(
                new RegistryWorkspace("Canceled", [root.Child("Second")], [], [new WatchDefinition(root.Child("Canceled"))]),
                new WorkspaceRestoreOptions(true, true), cancel.Token);
            var pendingBaseline = await queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            var wasCanceled = false;
            try
            {
                await preparing;
            }
            catch (OperationCanceledException)
            {
                wasCanceled = true;
            }

            try
            {
                pendingBaseline.Action();
                pendingBaseline.Done.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                pendingBaseline.Done.TrySetCanceled();
            }

            shell.DispatchWatchUpdate = directDispatch;
            check(
                wasCanceled
                && shell.Tabs.SequenceEqual(beforeCancel)
                && shell.Watches.SequenceEqual([oldWatch])
                && oldWatch.IsRunning
                && note.IsDirty
                && note.Text == "Unsaved evidence",
                "Cancel during staged watch startup disposes only the new watch and preserves every original tab and draft");

            var staged = new TaskCompletionSource<(Action Action, TaskCompletionSource Done)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var firstStagedDispatch = 0;
            shell.DispatchWatchUpdate = action =>
            {
                if (Interlocked.Exchange(ref firstStagedDispatch, 1) != 0)
                {
                    return directDispatch(action);
                }

                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                staged.TrySetResult((action, done));
                return done.Task;
            };
            shell.ActiveTab = original;
            var beforeDialog = shell.Tabs.ToArray();
            var dialogRestore = shell.RestoreWorkspaceAsync(
                new RegistryWorkspace("Dialog race", [root.Child("Second")], [], [new WatchDefinition(root.Child("Canceled"))]),
                new WorkspaceRestoreOptions(true, true), CancellationToken.None);
            var pendingStage = await staged.Task.WaitAsync(TimeSpan.FromSeconds(10));
            check(shell.TryBeginDialog(), "An edit dialog can open while workspace staging is pending");
            pendingStage.Action();
            pendingStage.Done.SetResult();
            InvalidOperationException? dialogError = null;
            try
            {
                await dialogRestore;
            }
            catch (InvalidOperationException ex)
            {
                dialogError = ex;
            }

            check(
                dialogError?.Message == AppStrings.Workspace_DialogOpened
                && shell.Tabs.SequenceEqual(beforeDialog)
                && ReferenceEquals(shell.ActiveTab, original)
                && note.IsDirty, "A dialog opened during staging blocks workspace commit and keeps the original tab and edit state");
            shell.EndDialog();
            shell.DispatchWatchUpdate = directDispatch;

            shell.ActiveTab = tool;
            var missing = root.Child("Missing");
            var mixed = new RegistryWorkspace(
                "Partial", [root.Child("Second"), missing], [new SavedSearch("Missing search", [missing], new SearchOptions("needle"))],
                [new WatchDefinition(root.Child("Second"), string.Empty), new WatchDefinition(missing)]);
            var partial = await shell.RestoreWorkspaceAsync(mixed, new WorkspaceRestoreOptions(true, true), CancellationToken.None);
            check(
                !partial.Replaced
                && partial.Tabs == 1
                && partial.Watches == 1
                && partial.Errors.Length == 3
                && partial.Errors.All(error => error.Contains(missing.Address) && error.Contains("64-bit"))
                && partial.Errors.Any(error => error.StartsWith("Search: Missing search"))
                && partial.Errors.Any(error => error.StartsWith("Watch:"))
                && shell.Tabs.Contains(original)
                && shell.BottomTabs.Contains(oldSearch)
                && shell.Tabs.Contains(tool)
                && shell.Tabs.OfType<BrowserTab>().Any(tab => tab.Browser.Location == root.Child("Second") && tab.Browser.HasSnapshot)
                && oldWatch.IsRunning
                && note.IsDirty
                && ReferenceEquals(shell.ActiveTab, tool),
                "Failed exact targets retain original tabs while successful staged browsers and watches are added safely");
            var proposals = 0;
            shell.WatchProposed += _ => proposals++;
            var started = await shell.RestoreWorkspaceAsync(workspace, new WorkspaceRestoreOptions(false, true), CancellationToken.None);
            var running = shell.BottomTabs.OfType<SearchResultsViewModel>().Last(tab => tab.Search.Name == "Ready");
            await running.RunCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(10));
            check(
                started.Searches == 1
                && started.Watches == 1
                && running.Rows.Count == 1
                && shell.Watches.Count == 2
                && proposals == 0
                && ReferenceEquals(shell.Watches[0], oldWatch),
                "Approved workspace Start runs its search and deduplicates its exact watch without proposal prompts");
            var oldTabs = shell.Tabs.Concat(shell.BottomTabs).Where(tab => tab is BrowserTab or SearchResultsViewModel).ToArray();
            var replaced = await shell.RestoreWorkspaceAsync(
                new RegistryWorkspace("Replace", [root.Child("First")], [], []), new WorkspaceRestoreOptions(true, false),
                CancellationToken.None);
            check(
                replaced.Replaced
                && oldTabs.All(tab => !shell.Tabs.Contains(tab) && !shell.BottomTabs.Contains(tab))
                && shell.Tabs.Contains(tool)
                && shell.Tabs.OfType<BrowserTab>().Single().Browser.HasSnapshot
                && shell.Watches.Count == 2
                && shell.Watches.All(watch => watch.IsRunning)
                && ReferenceEquals(shell.Notes.Single(), note)
                && note.IsDirty
                && note.Text == "Unsaved evidence",
                "Explicit successful Replace closes only browser/search tabs and retains tools, note drafts and running watch sessions");
        }
        finally
        {
            shell.WindowClosed();
            await Task.WhenAll(shell.Watches.Select(watch => watch.Completion));
            await Task.WhenAll(
                shell.Tabs.Concat(shell.BottomTabs).OfType<SearchResultsViewModel>()
                    .Select(tab => tab.RunCommand.ExecutionTask ?? Task.CompletedTask));
            using var parent = registry.Open(root.Parent!, true);
            parent.DeleteSubKeyTree(root.Name, false);
        }
    }
}
