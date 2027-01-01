// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class SearchResultNavigationTests
{
    internal static async Task RunAsync(Action<bool, string> check, bool registryTests)
    {
        var settings = new AppSettings();
        var store = new InvestigationStore(settings, () => { });
        var registry = new RegistryService();
        var root = RegistryLocation.Parse("HKCU");

        SearchResultsViewModel Create(string name)
        {
            return new(
                new SavedSearch(name, [root], new SearchOptions(name)), store,
                (_, _) => Task.FromResult(new RegistrySearchResults([], 0, false)), (_, _) => { });
        }

        var first = Create("First");
        var second = Create("Second");
        var rows = new[] { "Alpha", "Beta", "Gamma" }.Select(name => new InvestigationRow(
            new RegistrySearchMatch(root, name, new RegistryValue(name, RegistryValueType.String, []), "Value name", "match"))).ToArray();
        first.Rows.ReplaceAll(rows);
        var revealed = new List<InvestigationRow>();
        first.ResultSelected += revealed.Add;
        check(
            first.SelectNext()?.ValueName == "Alpha"
            && first.Selected is [var selected]
            && selected == rows[0]
            && revealed.SequenceEqual([rows[0]]), "F3 selects the first result and requests that its row be revealed");
        check(first.SelectNext()?.ValueName == "Beta", "F3 advances from the selected result");
        first.Selected = [rows[0], rows[1]];
        check(first.SelectNext()?.ValueName == "Gamma", "F3 advances after the last selected row");
        check(
            first.SelectNext() is null && first.Selected.Single() == rows[2] && revealed.Count == 3,
            "F3 stops at the end without wrapping or clearing the result selection");
        first.Rows.Add(
            new InvestigationRow(
                new RegistrySearchMatch(root, "Delta", new RegistryValue("Delta", RegistryValueType.String, []), "Value name", "match")));
        check(first.SelectNext()?.ValueName == "Delta", "F3 can advance into results appended by an ongoing scan");
        first.Filter = "Beta";
        check(
            first.SelectNext()?.ValueName == "Beta" && first.DisplayRows.Count == 1,
            "F3 follows the displayed result filter and starts again when selection is filtered out");
        first.Filter = "absent";
        check(first.SelectNext() is null, "F3 handles an empty filtered result set");
        first.Filter = string.Empty;
        first.Selected = [];
        first.Close();
        check(first.SelectNext() is null, "A closed result set cannot advance its selection");

        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), store, registry, target => new BrowserViewModel(registry, target),
            NullLogger<MainWindowViewModel>.Instance, NotesStoreTests.CreateStore(settings));
        try
        {
            var browser = shell.OpenBrowser(root);
            var focusRequests = 0;
            shell.SearchFocusRequested += () => focusRequests++;
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                focusRequests == 1 && !shell.IsBottomPaneOpen,
                "Without a result set F3 requests search focus and keeps the bottom panel hidden");
            var active = Create("Active");
            shell.SelectBottomTab(active);
            shell.SelectBottomTab(second);
            shell.IsBottomPaneOpen = false;
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                browser.Browser.Status.StartsWith("Find: Second") && !shell.IsBottomPaneOpen,
                "F3 follows the selected result set without revealing a hidden panel");
            shell.OpenToolCommand.Execute(ToolKind.Journal);
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                browser.Browser.Status.StartsWith("Find: Second") && shell.ActiveBottomTab is ToolTab,
                "Selecting Journal retains the last active search without switching the panel tab");
            shell.SelectBottomTab(active);
            shell.PromoteBottomTab();
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                shell.ActiveTab == browser && browser.Browser.Status.StartsWith("Find: Active"),
                "Selecting a promoted result set makes it active for F3 and reuses the current browser");
            shell.CloseTab(active);
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                browser.Browser.Status.StartsWith("Find: Second"), "Closing the active result set makes F3 follow a remaining result set");
            shell.CloseBottomTab(second);
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(focusRequests == 2, "Closing the final result set makes F3 request search focus");

            var malformed = RegistrySearchMatch.ForEmbeddedNulKey(
                root, new EmbeddedNulKey(@"Sibling\0Tail", root.Address + @"\Sibling\0Tail"));
            var opened = 0;
            var anomalies = new SearchResultsViewModel(
                new SavedSearch("Anomalies", [root], new SearchOptions(string.Empty) { FindAnomalies = true }), store,
                (_, _) => throw new InvalidOperationException("F3 must not restart the scan"), (_, _) => opened++);
            var findings = new[]
            {
                new InvestigationRow(malformed), new InvestigationRow(RegistrySearch.FindValueNameAnomaly(root, "Sibling\0Tail")!)
            };
            anomalies.Rows.ReplaceAll(findings);
            shell.SelectBottomTab(anomalies);
            var navigation = browser.Browser.NavigationVersion;
            foreach (var finding in findings)
            {
                await shell.FindNextResultCommand.ExecuteAsync(null);
                var cannotOpen = !anomalies.OpenCommand.CanExecute(null) && !anomalies.OpenNewTabCommand.CanExecute(null);
                await anomalies.OpenCommand.ExecuteAsync(null);
                anomalies.OpenNewTabCommand.Execute(null);
                anomalies.OpenInBackgroundCommand.Execute(finding);
                check(
                    anomalies.Selected is [var row]
                    && row == finding
                    && cannotOpen
                    && opened == 0
                    && browser.Browser.NavigationVersion == navigation
                    && browser.Browser.Status.Contains(finding.Subtitle),
                    "F3 reveals " + finding.Subtitle + " and Open commands cannot navigate through a truncated name");
            }
        }
        finally
        {
            shell.WindowClosed();
        }

        CheckReturnToBrowser(check, Create("Dock"));
        await CheckTransferAsync(check);
        await CheckStreamingTransferAsync(check);
        await CheckTransferFailuresAsync(check);
        if (registryTests)
        {
            await RunRegistryAsync(check);
        }
    }

    private static MainWindowViewModel CreateWindow()
    {
        var settings = new AppSettings();
        var registry = new RegistryService();
        return new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings));
    }

    private static void CheckReturnToBrowser(Action<bool, string> check, SearchResultsViewModel search)
    {
        var results = CreateWindow();
        var target = CreateWindow();
        try
        {
            results.SelectTab(search);
            var browser = target.OpenBrowser(new RegistryLocation());
            var other = target.OpenBrowser(RegistryLocation.Parse("HKCU"));
            search.LinkTo(browser);
            results.OpenBottomTool(ToolKind.Journal);
            results.CloseOtherTabs(search);
            results.IsBottomPaneOpen = false;
            check(results.GetDockTarget(search) is null, "A hidden bottom tab keeps docking local");
            results.CloseBottomTab(results.BottomTabs.Single());
            check(results.GetDockTarget(search) == browser, "A lone results tab can return to its linked browser");

            target.OpenBottomTool(ToolKind.Journal);
            var panel = target.ActiveBottomTab;
            var placement = new TabPlacement(target.BottomTabs.Count, Bottom: true);
            try
            {
                results.TryMoveToolTabTo(search, target, _ => throw new IOException("Cannot prepare the panel"), placement);
                check(false, "A failed return must report failure");
            }
            catch (IOException)
            {
                check(results.ActiveTab == search && results.GetDockTarget(search) == browser
                      && target.ActiveTab == other && target.ActiveBottomTab == panel && target.BottomTabs.Count == 1,
                    "A failed return keeps the results window intact and restores the previous browser and panel");
            }

            check(results.TryMoveToolTabTo(search, target, _ => { }, placement) && results.OpenTabCount == 0
                  && target.ActiveTab == browser && target.IsBottomPaneOpen && target.BottomTabs[0] == panel
                  && target.ActiveBottomTab is SearchResultsViewModel docked && docked.Destination == browser,
                "Returning results reveals the linked browser above the new panel and empties the source window");

            check(target.TryMoveToolTabTo(target.ActiveBottomTab!, results, _ => { })
                  && results.GetDockTarget(results.ActiveTab!) == browser,
                "Detaching the returned results keeps the same browser link");
            target.CloseTab(browser);
            check(results.GetDockTarget(results.ActiveTab!) is null, "Closing the linked browser restores local docking");
        }
        finally
        {
            results.WindowClosed();
            target.WindowClosed();
        }
    }

    private static async Task CheckStreamingTransferAsync(Action<bool, string> check)
    {
        var root = RegistryLocation.Parse("HKCU");
        var first = new RegistrySearchMatch(root.Child("First"), "Visible", null, "Value name", "One");
        var hidden = new RegistrySearchMatch(root.Child("Second"), "Hidden", null, "Value name", "Two");
        var last = new RegistrySearchMatch(root.Child("Third"), "Visible", null, "Value name", "Three");
        foreach (var fail in new[] { false, true })
        {
            var source = CreateWindow();
            var destination = CreateWindow();
            var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var scans = 0;
            var search = new SearchResultsViewModel(
                new SavedSearch("Streaming", [root], new SearchOptions("Test")), new InvestigationStore(new AppSettings(), () => { }),
                (_, _) => throw new InvalidOperationException(), (_, _) => { }, prepareScan: _ => async (publish, token) =>
                {
                    scans++;
                    publish([first]);
                    await resume.Task.WaitAsync(token);
                    publish([hidden, last]);
                    if (fail)
                    {
                        throw new IOException("Scan interrupted");
                    }

                    return new RegistrySearchResults([first, hidden, last], 0, false);
                });
            search.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(search.Description) && search.Rows.Count == 1)
                {
                    firstBatch.TrySetResult();
                }
            };
            try
            {
                source.SelectTab(search);
                var run = search.RunCommand.ExecuteAsync(null);
                await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
                search.Filter = "Visible";
                var selected = search.Rows.Single();
                search.Selected = [selected];
                check(source.TryMoveToolTabTo(search, destination, _ => { }) && source.OpenTabCount == 0,
                    "A streaming results tab can leave its window after the first batch");
                var moved = (SearchResultsViewModel)destination.ActiveTab!;
                string? error = null;
                moved.Notice += (_, message, _) => error = message;
                var oldStatus = search.Description;
                source.WindowClosed();
                resume.SetResult();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
                check(scans == 1 && search.Rows.Count == 1 && search.Description == oldStatus
                      && moved.Rows.Select(row => row.Source).SequenceEqual([first, hidden, last])
                      && moved.DisplayRows.SequenceEqual([selected, moved.Rows[2]]) && moved.Selected.SequenceEqual([selected]),
                    "Only the new window receives later batches, preserving selection, order and filtering after the source closes");
                check(!moved.IsBusy && (fail
                        ? error == "Scan interrupted" && moved.Description.StartsWith("Search failed")
                        : error is null && moved.Description.StartsWith("Matches: 3")),
                    "The moved tab receives the scan's " + (fail ? "failure" : "completion") + " and stops progress");
            }
            finally
            {
                resume.TrySetResult();
                source.WindowClosed();
                destination.WindowClosed();
            }
        }
    }

    private static async Task CheckTransferFailuresAsync(Action<bool, string> check)
    {
        var source = CreateWindow();
        var destination = CreateWindow();
        var pending = new TaskCompletionSource<RegistrySearchResults>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var search = new SearchResultsViewModel(
                new SavedSearch("Move", [new RegistryLocation()], new SearchOptions("Test")),
                new InvestigationStore(new AppSettings(), () => { }), (_, token) => pending.Task.WaitAsync(token), (_, _) => { });
            source.SelectTab(search);
            var run = search.RunCommand.ExecuteAsync(null);
            destination.OpenBottomTool(ToolKind.Journal);
            var browser = (BrowserTab)destination.ActiveTab!;
            var journal = destination.ActiveBottomTab;
            var settings = new SettingsTab();
            destination.SelectTab(settings);
            destination.CloseTab(browser);
            var bottom = new TabPlacement(0, Bottom: true);
            var failure = new IOException("Unable to prepare the page");
            try
            {
                source.TryMoveToolTabTo(search, destination, _ => throw failure, bottom);
                check(false, "A failed bottom-row move must report failure");
            }
            catch (IOException error) when (error == failure)
            {
                check(search.IsBusy && destination.Tabs.SequenceEqual([settings]) && destination.ActiveTab == settings
                      && destination.ActiveBottomTab == journal && destination.ContextBrowser is null,
                    "Rolling back a bottom-row move removes the temporary browser and preserves the scan");
            }

            destination.ReopenClosedTabCommand.Execute(null);
            check(destination.ActiveTab is BrowserTab reopened && reopened.Id == browser.Id,
                "The temporary browser does not enter closed-tab history");
            source.TabClosed += _ => throw new IOException("Unable to release the old page");
            check(source.TryMoveToolTabTo(search, destination, _ => { }, bottom) && source.OpenTabCount == 0,
                "An error releasing the old page cannot undo a completed transfer");
            var moved = (SearchResultsViewModel)destination.ActiveBottomTab!;
            pending.SetResult(new RegistrySearchResults([], 0, false));
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            check(moved.RunCommand.ExecutionTask == run && moved.Description.StartsWith("Matches: 0"),
                "The destination completes the original scan after a source cleanup error");
        }
        finally
        {
            source.WindowClosed();
            destination.WindowClosed();
        }
    }

    private static async Task CheckTransferAsync(Action<bool, string> check)
    {
        var source = CreateWindow();
        var results = CreateWindow();
        var target = CreateWindow();
        try
        {
            var computer = new RegistryLocation();
            var otherView = computer with { View = RegistryView.Registry32 };
            var browser = source.OpenBrowser(computer);
            var query = new SavedSearch("Shared", [computer], new SearchOptions("Shared"));
            var pending = new TaskCompletionSource<RegistrySearchResults>();
            var search = new SearchResultsViewModel(
                query, new InvestigationStore(new AppSettings(), () => { }), (_, token) => pending.Task.WaitAsync(token),
                (_, _) => throw new InvalidOperationException("The moved tab used its original window"));
            var first = new InvestigationRow(new RegistrySearchMatch(computer, "Shared", null, "Value name", "Shared"));
            var second = new InvestigationRow(new RegistrySearchMatch(otherView, "Shared", null, "Value name", "Shared"));
            search.Rows.ReplaceAll([first, new InvestigationRow(new RegistrySearchMatch(computer, "Other", null, "", "")), second]);
            search.Filter = "Shared";
            search.Selected = [first];
            search.LinkTo(browser);
            source.SelectBottomTab(search);
            var run = search.RunCommand.ExecuteAsync(null);
            try
            {
                source.TryMoveToolTabTo(search, results, _ => throw new IOException("Cannot prepare the destination"));
                check(false, "A failed results transfer must report failure");
            }
            catch (IOException)
            {
                check(source.ActiveBottomTab == search && search.Destination == browser && results.OpenTabCount == 0
                      && search.IsBusy && search.RunCancelCommand.CanExecute(null),
                    "A failed results transfer leaves the scan and its browser link intact");
            }

            check(source.TryMoveToolTabTo(search, results, _ => { }) && !source.IsBottomPaneOpen,
                "A running scan can move from the bottom panel to a new window");
            var moved = (SearchResultsViewModel)results.ActiveTab!;
            check(
                moved.IsBusy && moved.RunCommand.ExecutionTask == run && moved.RunCancelCommand.CanExecute(null)
                && moved.Search == query && moved.Description == search.Description && moved.Filter == "Shared"
                && moved.Rows.Count == 3 && moved.DisplayRows.SequenceEqual([first, second]) && moved.Selected.SequenceEqual([first]),
                "The move keeps the result snapshot, filter and exact selection among duplicate titles");
            var originalVersion = browser.Browser.NavigationVersion;
            await moved.OpenCommand.ExecuteAsync(null);
            check(browser.Browser.NavigationVersion == originalVersion + 1 && results.Tabs.Single() == moved,
                "Opening a moved result still navigates the original browser without creating a local tab");

            check(source.TryMoveBrowserTabTo(browser, target, _ => { }), "The linked browser can move to a third window");
            check(results.GetDockTarget(moved)?.Owner == target, "The return destination follows the moved browser");
            var unrelated = target.OpenBrowser(computer);
            target.TryBeginDialog();
            await results.FindNextResultCommand.ExecuteAsync(null);
            check(moved.Selected.Single() == first && target.ActiveTab == unrelated, "A remote dialog blocks F3 without skipping a result");
            target.EndDialog();
            await results.FindNextResultCommand.ExecuteAsync(null);
            check(
                target.ActiveTab == browser && browser.Browser.Location == otherView && moved.Selected.Single() == second
                && results.Tabs.Single() == moved && browser.Browser.Status.EndsWith("2/2"),
                "F3 follows the browser to its new window and leaves the detached result set visible");
            await results.FindNextResultCommand.ExecuteAsync(null);
            check(results.Tabs.Single() == moved && browser.Browser.Status.EndsWith("Searching for more matches…"),
                "F3 waits for more matches in the linked browser while the moved scan is still running");
            moved.OpenInBackgroundCommand.Execute(first);
            check(results.GetDockTarget(moved) is null, "A second main tab keeps docking local");
            check(results.Tabs.Count == 2 && results.ActiveTab == moved && moved.Destination == browser,
                "Explicit background opens belong to the results window and keep its existing link");

            check(results.TryMoveToolTabTo(moved, source, _ => { }, new TabPlacement(0, Bottom: true)),
                "A detached scan can move back into a bottom panel");
            var docked = (SearchResultsViewModel)source.ActiveBottomTab!;
            docked.RunCancelCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            check(!docked.IsBusy && docked.Description.StartsWith("Search canceled") && docked.Rows.Count == 3,
                "Canceling in the final window stops the original scan and keeps its rows");
            await source.FindNextResultCommand.ExecuteAsync(null);
            check(browser.Browser.Status.EndsWith("No more results."),
                "F3 reports the end of the filtered results in the linked browser after cancellation");
            docked.Selected = [first];
            await docked.OpenCommand.ExecuteAsync(null);
            check(browser.Browser.Location == computer && docked.Destination == browser,
                "Ordinary activation follows the moved browser after another results transfer");
            await browser.Browser.NavigateAsync(otherView);
            await browser.Browser.NavigateAsync(computer);
            await docked.OpenCommand.ExecuteAsync(null);
            check(source.ActiveTab is BrowserTab replacement && replacement == docked.Destination && replacement != browser
                  && source.Tabs.Count == 2, "Manual navigation away and back releases a cross-window destination");
            var closed = docked.Destination!;
            source.CloseTab(closed);
            source.ReopenClosedTabCommand.Execute(null);
            check(source.ActiveTab is BrowserTab reopened && reopened.Id == closed.Id && docked.Destination is null,
                "Reopening a closed browser does not revive a stale search link");
        }
        finally
        {
            source.WindowClosed();
            results.WindowClosed();
            target.WindowClosed();
        }
    }

    private static async Task RunRegistryAsync(Action<bool, string> check)
    {
        var registry = new RegistryService();
        var root = RegistryLocation.Parse(@"HKCU\Software\Regedit.F3Tests." + Guid.NewGuid().ToString("N"));
        registry.CreateKey(root.Parent!, root.Name);
        registry.Write(root, new RegistryValue(string.Empty, RegistryValueType.Binary, [1]), null);
        registry.Write(root, new RegistryValue("Named", RegistryValueType.Binary, [2]), null);
        var settings = new AppSettings();
        var store = new InvestigationStore(settings, () => { });
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), store, registry, target => new BrowserViewModel(registry, target),
            NullLogger<MainWindowViewModel>.Instance, NotesStoreTests.CreateStore(settings));
        try
        {
            var original = shell.OpenBrowser(root.Parent!);
            var source = new SearchResultsViewModel(
                new SavedSearch("Fixture", [root], new SearchOptions("match")), store,
                (_, _) => throw new InvalidOperationException("F3 must not restart the registry scan"), (_, _) => { });
            var unnamed = new RegistrySearchMatch(
                root, string.Empty, new RegistryValue(string.Empty, RegistryValueType.Binary, [1]), "Data", "one");
            var named = new RegistrySearchMatch(
                root with { View = RegistryView.Registry32 }, "Named", new RegistryValue("Named", RegistryValueType.Binary, [2]), "Data",
                "two");
            source.Rows.ReplaceAll([new InvestigationRow(unnamed), new InvestigationRow(named)]);
            shell.SelectBottomTab(source);
            shell.IsBottomPaneOpen = false;
            var notices = 0;
            original.Browser.Search.Notice += (_, _, _) => notices++;
            var originalValues = new List<string>();
            original.Browser.ValueSelectionRequested += originalValues.Add;
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                shell.ActiveTab == original
                && original.Browser.Location == root
                && originalValues is [""]
                && source.Selected.Single() == source.Rows[0]
                && !shell.IsBottomPaneOpen
                && notices == 0, "F3 navigates the current browser to the exact unnamed value and updates selection with the panel hidden");
            var other = shell.OpenBrowser(root.Parent!);
            var otherValues = new List<string>();
            other.Browser.ValueSelectionRequested += otherValues.Add;
            other.Browser.Search.Notice += (_, _, _) => notices++;
            var tabCount = shell.Tabs.Count;
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                shell.ActiveTab == other
                && shell.Tabs.Count == tabCount
                && other.Browser.Location == named.Location
                && otherValues is ["Named"]
                && source.Selected.Single() == source.Rows[1]
                && !shell.IsBottomPaneOpen
                && other.Browser.Status == "Find: match · 2/2"
                && notices == 0,
                "A new browser tab continues the active result set in its original registry view without opening another tab");
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                otherValues.Count == 1 && other.Browser.Status.EndsWith("No more results.") && !shell.IsBottomPaneOpen && notices == 0,
                "F3 at the end keeps the browser and selection stable and reports completion only in status");
            shell.SelectBottomTab(source);
            source.Selected = [];
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                shell.IsBottomPaneOpen && shell.ActiveBottomTab == source && otherValues[^1] == string.Empty,
                "F3 also keeps an already visible panel visible");
            shell.TryBeginDialog();
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(source.Selected.Single() == source.Rows[0], "F3 does not navigate behind an open dialog");
            shell.EndDialog();
            var missing = named with { Location = root.Child("Missing") };
            source.Rows.ReplaceAll([new InvestigationRow(missing)]);
            source.Selected = [];
            await shell.FindNextResultCommand.ExecuteAsync(null);
            check(
                notices == 1 && ReferenceEquals(source.Selected.Single().Source, missing),
                "A stale result retains its selected row and reports a navigation error without starting a scan");
        }
        finally
        {
            shell.WindowClosed();
            using var parent = registry.Open(root.Parent!, true);
            parent.DeleteSubKeyTree(root.Name, false);
        }
    }
}
