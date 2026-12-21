// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.CompilerServices;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class MainWindowViewModelTests
{
    private static Task<bool> UnexpectedTabPrompt(int tabCount) =>
        throw new InvalidOperationException($"Unexpected prompt for {tabCount} tabs.");

    internal static async Task RunAsync(Action<bool, string> check)
    {
        await CheckCloseConfirmationAsync(check);
        await CheckRestartAsync(check);
        var settings = new AppSettings { Tabs = [new SavedTab("HKCU"), new SavedTab("InvalidHive"), new SavedTab("HKLM", true)] };
        var registry = new RegistryService();
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings, _ => throw new IOException("Test note save failure")));
        shell.Initialize(null);
        var first = (BrowserTab)shell.Tabs[0];
        var second = (BrowserTab)shell.Tabs[1];
        check(
            shell.Tabs.Count == 2 && shell.ActiveTab == second && second.Browser.Location.View == RegistryView.Registry32,
            "Restore skips an invalid address, preserves registry views and selects the last restored tab");
        List<SettingsTarget> settingsRequests = [];
        shell.SettingsRequested += settingsRequests.Add;
        shell.OpenSettingsCommand.Execute(null);
        var settingsTab = shell.ActiveTab;
        shell.ShowSettings(SettingsTarget.General);
        shell.ShowSettings(SettingsTarget.Terminal);
        shell.ShowSettings(SettingsTarget.TerminalFontSize);
        shell.ShowSettings(SettingsTarget.TerminalFontSize);
        shell.OpenShortcutsCommand.Execute(null);
        check(
            settingsRequests.SequenceEqual(
            [
                SettingsTarget.Search, SettingsTarget.General, SettingsTarget.Terminal, SettingsTarget.TerminalFontSize,
                SettingsTarget.TerminalFontSize, SettingsTarget.KeyboardShortcuts
            ]), "Settings opens at search and accepts section, item and repeated navigation requests in the same tab");
        check(
            shell.ActiveTab == settingsTab
            && shell.Tabs.Count == 3
            && shell.VisibleBrowser is null
            && shell.ContextBrowser == second.Browser, "Settings and keyboard shortcuts reuse one tab and retain the last browser context");

        shell.OpenInBackground(RegistryLocation.Parse("HKCR"));
        var background = (BrowserTab)shell.Tabs[^1];
        check(
            shell.ActiveTab == settingsTab && shell.ContextBrowser == second.Browser,
            "Opening a background tab from a tool leaves its selection and registry context alone");
        shell.Tabs.Move(shell.Tabs.IndexOf(background), 0);
        check(
            shell.CaptureWorkspace("Reordered").Tabs.SequenceEqual(
                new[] { background.Browser.Location, first.Browser.Location, second.Browser.Location }),
            "Workspace capture follows the reordered tab strip");
        shell.NextTabCommand.Execute(null);
        check(shell.ActiveTab == background && shell.VisibleBrowser == background.Browser, "Next tab wraps in display order");
        shell.PreviousTabCommand.Execute(null);
        check(shell.ActiveTab == settingsTab, "Previous tab wraps back to Settings");
        List<WindowTab> closed = [];
        shell.TabClosed += closed.Add;
        shell.CloseTab(background);
        check(
            shell.ContextBrowser == second.Browser && shell.ActiveTab == settingsTab,
            "Closing a background context restores the most recently visited surviving browser");
        shell.CloseTab(second);
        shell.CloseTab(first);

        check(
            closed.SequenceEqual(new[] { background, second, first })
            && shell.Tabs.Count == 1
            && shell.ActiveTab == settingsTab
            && shell.ContextBrowser is null
            && shell.VisibleBrowser is null, "Only closed tabs are canceled and closing the final browser clears the tool context");
        var eligibilityChanges = 0;
        shell.DisconnectCommand.CanExecuteChanged += (_, _) => eligibilityChanges++;
        shell.OpenBrowser(RegistryLocation.Parse(@"\\server\HKLM"));
        check(
            eligibilityChanges > 0 && shell.DisconnectCommand.CanExecute(null),
            "Switching to a remote registry enables Disconnect before the menu is opened");
        shell.CloseCurrentTabCommand.Execute(null);
        check(
            eligibilityChanges > 1 && !shell.DisconnectCommand.CanExecute(null),
            "Closing the last remote tab invalidates Disconnect while Settings stays active");

        var closeRequests = 0;
        shell.CloseRequested += () => closeRequests++;
        shell.CloseCurrentTabCommand.Execute(null);
        check(
            closeRequests == 1 && shell.ActiveTab == settingsTab && closed.Count == 4,
            "Last-tab close requests window confirmation before removing or canceling the tab");
        shell.OpenToolCommand.Execute(ToolKind.Favorites);
        var favoriteTab = shell.ActiveTab;
        shell.OpenToolCommand.Execute(ToolKind.Favorites);
        check(
            shell.ActiveTab == favoriteTab && shell.Tabs.Count == 2 && shell.ContextBrowser is null,
            "Favorites can be opened and reused with zero browser tabs");
        var favorite = RegistryLocation.Parse("HKCU\\Software", RegistryView.Registry32);
        await shell.NavigateFromToolsAsync(favorite, false);
        check(
            shell.VisibleBrowser?.Location == favorite && shell.Tabs.Count == 3,
            "Navigating a favorite from a tool opens its exact target in a visible browser");

        var note = shell.GetNote(favorite);
        note.Text = "Keep my draft";
        var active = shell.ActiveTab;
        var reply = new TaskCompletionSource<NoteCloseChoice>();
        var pendingClose = shell.TryCloseAsync(UnexpectedTabPrompt, _ => reply.Task);
        shell.CloseCurrentTabCommand.Execute(null);
        var duplicate = await shell.TryCloseAsync(UnexpectedTabPrompt, _ => throw new InvalidOperationException("Duplicate close prompt"));
        reply.SetResult(NoteCloseChoice.Cancel);
        check(
            !duplicate
            && !await pendingClose
            && shell.ActiveTab == active
            && shell.Tabs.Count == 3
            && note.IsDirty
            && note.Text == "Keep my draft"
            && !shell.IsClosing, "Repeated close requests and Cancel preserve the active tab and dirty draft");
        var beginPrompt = new TaskCompletionSource();
        var promptShown = new TaskCompletionSource();
        var dismiss = new TaskCompletionSource();
        var coordinatedClose = shell.TryCloseAsync(
            UnexpectedTabPrompt, async _ =>
            {
                await beginPrompt.Task;
                check(shell.TryBeginDialog(true), "The closing window can present its own confirmation");
                promptShown.SetResult();
                try
                {
                    await dismiss.Task;
                    return NoteCloseChoice.Cancel;
                }
                finally
                {
                    shell.EndDialog();
                }
            });
        check(
            shell.IsClosing && !shell.IsDialogOpen && !shell.TryBeginDialog(),
            "An unrelated prompt is rejected while close is pending before any dialog opens");
        var otherSettings = new AppSettings();
        var otherWindow = new MainWindowViewModel(
            otherSettings, SettingsViewModelTests.CreateForWindow(otherSettings), new InvestigationStore(otherSettings, () => { }),
            registry, location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(otherSettings));
        check(
            otherWindow.TryBeginDialog() && otherWindow.IsDialogOpen && !shell.IsDialogOpen,
            "A second window owns an independent dialog gate while the first window closes");
        otherWindow.EndDialog();
        beginPrompt.SetResult();
        await promptShown.Task;
        check(
            shell.IsDialogOpen && !shell.TryBeginDialog() && !shell.TryBeginDialog(true),
            "An active close confirmation rejects every overlapping dialog");
        dismiss.SetResult();
        check(
            !await coordinatedClose && !shell.IsClosing && shell.TryBeginDialog(),
            "Cancel releases closing state and allows an ordinary dialog to retry");
        shell.EndDialog();
        var restarted = false;
        var answer = new TaskCompletionSource<NoteCloseChoice>();
        var restart = MainWindowViewModel.TryCloseWindowsAsync(
            [
                new(otherWindow, UnexpectedTabPrompt, _ => throw new InvalidOperationException("Unexpected dirty note")),
                new(shell, UnexpectedTabPrompt, _ => answer.Task)
            ], () => restarted = true);
        check(
            otherWindow.IsClosing && otherWindow.NoteStore.IsPaused && shell.IsClosing && !otherWindow.TryBeginDialog(),
            "Restart holds the first window open while the second checks its unsaved notes");
        answer.SetResult(NoteCloseChoice.Cancel);
        check(
            !await restart && !restarted && !otherWindow.CanCloseWindow && !shell.CanCloseWindow
            && !otherWindow.IsClosing && !shell.IsClosing && !otherWindow.NoteStore.IsPaused && !shell.NoteStore.IsPaused
            && note.IsDirty && shell.ActiveTab == active,
            "Canceling a restart in another window releases both windows and preserves the dirty draft");
        shell.OpenSettingsCommand.Execute(null);
        check(ReferenceEquals(shell.GetNote(favorite), note), "A draft survives switching away from its browser");

        var tabSettings = new AppSettings { ConfirmCloseMultipleTabs = true };
        var tabShell = new MainWindowViewModel(
            tabSettings, SettingsViewModelTests.CreateForWindow(tabSettings), new InvestigationStore(tabSettings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(tabSettings, _ => throw new IOException("Test note save failure")));
        var source = tabShell.OpenBrowser(RegistryLocation.Parse(@"\\server\HKLM\Software", RegistryView.Registry32));
        tabShell.OpenSettingsCommand.Execute(null);
        var tail = tabShell.OpenBrowser(RegistryLocation.Parse("HKCU"));
        tabShell.DuplicateTab(source);
        var copied = (BrowserTab)tabShell.Tabs[1];
        check(
            tabShell.Tabs.Count == 4
            && tabShell.ActiveTab == copied
            && copied != source
            && copied.Browser != source.Browser
            && copied.Browser.Location == source.Browser.Location,
            "Duplicating a background tab inserts an independent browser beside its source with the same machine and registry view");
        tabShell.OpenBottomTool(ToolKind.Journal);
        var panelTab = tabShell.ActiveBottomTab;
        var draft = tabShell.GetNote(source.Browser.Location);
        draft.Text = "Keep this draft after closing tabs";
        var tabCloses = new List<WindowTab>();
        tabShell.TabClosed += tabCloses.Add;
        var tabCloseRequests = 0;
        tabShell.CloseRequested += () => tabCloseRequests++;
        tabShell.Tabs.Move(tabShell.Tabs.IndexOf(tail), 0);
        var toRight = tabShell.Tabs.Skip(2).ToArray();
        tabShell.CloseTabsToRight(source);
        check(
            tabShell.Tabs.SequenceEqual(new[] { tail, source })
            && tabCloses.SequenceEqual(toRight)
            && tabShell.ActiveTab == source
            && tabShell.BottomTabs.SequenceEqual(new[] { panelTab! }),
            "Close tabs to the right follows the reordered strip, releases each closed tab and preserves the bottom panel");
        tabShell.CloseTabsToRight(source);
        tabShell.DuplicateTab(copied);
        tabShell.CloseOtherTabs(copied);
        tabShell.CloseTabsToRight(copied);
        check(
            tabShell.Tabs.SequenceEqual(new[] { tail, source }) && tabCloses.Count == toRight.Length,
            "Tab actions ignore a removed target and closing to the right of the last tab does nothing");

        var confirmTabs = new TaskCompletionSource<bool>();
        var promptCount = 0;
        var cancelClose = tabShell.TryCloseAsync(
            count =>
            {
                promptCount++;
                check(count == 3, "Window close counts both main tabs and the docked tool");
                return confirmTabs.Task;
            }, _ => throw new InvalidOperationException("Notes prompted before tabs were confirmed"));
        tabShell.NewTabCommand.Execute(null);
        check(
            !await tabShell.TryCloseAsync(UnexpectedTabPrompt, _ => throw new InvalidOperationException("Duplicate notes prompt")),
            "Another close cannot open a second prompt");
        confirmTabs.SetResult(false);
        check(
            !await cancelClose
            && promptCount == 1
            && !tabShell.IsClosing
            && !tabShell.NoteStore.IsPaused
            && tabShell.Tabs.Count == 2
            && tabShell.ActiveBottomTab == panelTab
            && draft.IsDirty, "New tab is ignored while closing and Cancel leaves all tabs and unsaved work available");

        var tabReply = new TaskCompletionSource<NoteCloseChoice>();
        var closingTabs = tabShell.TryCloseAsync(_ => Task.FromResult(true), _ => tabReply.Task);
        tabShell.DuplicateTab(source);
        tabShell.CloseOtherTabs(source);
        tabShell.CloseTabsToRight(tail);
        check(
            tabShell.IsClosing && tabShell.Tabs.SequenceEqual(new[] { tail, source }),
            "Context menu tab actions leave tabs intact while a window close confirmation is pending");
        tabReply.SetResult(NoteCloseChoice.Cancel);
        await closingTabs;
        tabShell.CloseOtherTabs(tail);
        tabShell.CloseOtherTabs(tail);
        check(
            tabShell.Tabs.SequenceEqual(new[] { tail })
            && tabShell.ActiveTab == tail
            && tabCloseRequests == 0
            && draft.IsDirty
            && draft.Text == "Keep this draft after closing tabs"
            && tabShell.ActiveBottomTab == panelTab,
            "Close other tabs retains its background target, dirty note drafts and panel tabs without requesting window close");
        tabShell.CloseBottomTab(panelTab!);
        check(
            !await tabShell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Cancel)),
            "A single tab skips tab confirmation and still checks the unsaved draft");
        tabShell.OpenSettingsCommand.Execute(null);
        confirmTabs = new TaskCompletionSource<bool>();
        var changedClose = tabShell.TryCloseAsync(_ => confirmTabs.Task, _ => Task.FromResult(NoteCloseChoice.Discard));
        tabShell.OpenBrowser(RegistryLocation.Parse("HKCU"));
        confirmTabs.SetResult(true);
        try
        {
            await changedClose;
            check(false, "Approving an earlier tab count must keep a newly opened tab");
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith("Another tab opened", StringComparison.Ordinal))
        {
            check(
                !tabShell.CanCloseWindow && !tabShell.IsClosing && tabShell.OpenTabCount == 3 && draft.IsDirty,
                "A tab opened from a preview invalidates the close decision and preserves the unsaved draft");
        }

        var (closedHeader, closedBrowser) = CloseClassesRootTab(tabShell);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        check(
            !closedBrowser.IsAlive && closedHeader.Title == "HKEY_CLASSES_ROOT" && closedHeader.Tooltip == "HKEY_CLASSES_ROOT",
            "A retained HKCR tab header keeps its labels and releases its closed browser");
        tabShell.WindowClosed();

        await CheckActiveReadCancellationAsync(check, closeTab: false);
        await CheckActiveReadCancellationAsync(check, closeTab: true);
        await TestTabTransferAsync(check);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (BrowserTab Header, WeakReference Browser) CloseClassesRootTab(MainWindowViewModel shell)
    {
        var tab = shell.OpenBrowser(RegistryLocation.Parse("HKCR"));
        var browser = new WeakReference(tab.Browser);
        shell.CloseTab(tab);
        return (tab, browser);
    }

    private static async Task CheckActiveReadCancellationAsync(Action<bool, string> check, bool closeTab)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancellation = false;
        Func<RegistryLocation, bool, CancellationToken, RegistrySnapshot> readSnapshot = (_, _, token) =>
        {
            started.SetResult();
            resume.Task.GetAwaiter().GetResult();
            observedCancellation = token.IsCancellationRequested;
            token.ThrowIfCancellationRequested();
            return new RegistrySnapshot([], []);
        };

        var settings = new AppSettings();
        var registry = new RegistryService();
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location, new RegistryEntryClipboard(), readSnapshot: readSnapshot),
            NullLogger<MainWindowViewModel>.Instance, NotesStoreTests.CreateStore(settings));
        var origin = new RegistryLocation(View: RegistryView.Registry64);
        var destination = origin with { View = RegistryView.Registry32 };
        shell.OpenBrowser(destination);
        var tab = shell.OpenBrowser(origin);
        var browser = tab.Browser;
        var pending = browser.NavigateAsync(RegistryLocation.Parse(@"HKCU\Software"));
        try
        {
            await started.Task.WaitAsync(timeout);
            if (closeTab)
            {
                shell.CloseTab(tab);
            }
            else
            {
                await browser.NavigateAsync(destination).WaitAsync(timeout);
            }

            resume.SetResult();
            await pending.WaitAsync(timeout);
            check(
                observedCancellation
                && browser.Error is null
                && (closeTab
                    ? !shell.Tabs.Contains(tab) && browser.Location == origin
                    : browser.Location == destination && !browser.IsLoading),
                closeTab
                    ? "Closing the tab cancels its active registry read without publishing the key"
                    : "Navigating away cancels the active registry read and keeps the new location");
        }
        finally
        {
            resume.TrySetResult();
            shell.WindowClosed();
        }
    }

    private static MainWindowViewModel CreateWindow(RegistryService registry)
    {
        var settings = new AppSettings();
        return new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings));
    }

    private static async Task CheckRestartAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditRestart.");
        var first = CreateWindow(new RegistryService());
        var second = CreateWindow(new RegistryService());
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var firstTab = first.OpenBrowser(RegistryLocation.Parse(@"HKCU\Software"));
            var secondTab = second.OpenBrowser(RegistryLocation.Parse("HKLM", RegistryView.Registry32));
            MainWindowViewModel.CloseRequest[] Requests() =>
            [
                new(first, UnexpectedTabPrompt, _ => throw new InvalidOperationException("Unexpected dirty note")),
                new(second, UnexpectedTabPrompt, _ => throw new InvalidOperationException("Unexpected dirty note"))
            ];

            var failure = new IOException("Cannot start the replacement process");
            try
            {
                await MainWindowViewModel.TryCloseWindowsAsync(Requests(), () => throw failure, path);
                check(false, "A failed relaunch must be reported");
            }
            catch (IOException error) when (error == failure)
            {
                check(
                    !first.CanCloseWindow && !second.CanCloseWindow && !first.IsClosing && !second.IsClosing
                    && !first.NoteStore.IsPaused && !second.NoteStore.IsPaused,
                    "A failed relaunch leaves both windows usable for a retry");
            }

            var launches = 0;
            var closed = await MainWindowViewModel.TryCloseWindowsAsync(
                Requests(), () =>
                {
                    launches++;
                    var tabs = AppSettings.Load(path).Tabs;
                    check(
                        !first.CanCloseWindow && !second.CanCloseWindow
                        && tabs.Count == 2 && tabs.Any(tab => tab.Id == firstTab.Id)
                        && tabs.Any(tab => tab.Id == secondTab.Id && tab.Is32Bit),
                        "Both registry sessions are saved before relaunch and neither window has closed");
                }, path);
            check(closed && launches == 1 && first.CanCloseWindow && second.CanCloseWindow, "Restart launches once for both windows");
        }
        finally
        {
            first.WindowClosed();
            second.WindowClosed();
            directory.Delete(true);
        }
    }

    private static async Task TestTabTransferAsync(Action<bool, string> check)
    {
        var sourceRegistry = new RegistryService();
        var source = CreateWindow(sourceRegistry);
        var registry = new RegistryService();
        var destination = CreateWindow(registry);
        var computer = new RegistryLocation();
        var computer32 = computer with { View = RegistryView.Registry32 };
        var tab = source.OpenBrowser(computer);
        var oldBrowser = tab.Browser;
        await oldBrowser.NavigateAsync(computer32);
        await oldBrowser.NavigateAsync(computer);
        await oldBrowser.BackCommand.ExecuteAsync(null);
        oldBrowser.Filter = "KEY";
        await oldBrowser.PendingFilter;
        oldBrowser.SetTreeLayout(340, true);
        oldBrowser.SetSelection(oldBrowser.Entries.Take(2));
        var selection = oldBrowser.SelectedEntries.Select(row => row.Name).ToArray();

        var failure = new InvalidOperationException("Destination preparation failed");
        try
        {
            source.TryMoveBrowserTabTo(tab, destination, _ => throw failure);
            check(false, "Preparing a destination must report failure");
        }
        catch (InvalidOperationException error) when (error == failure)
        {
            check(
                source.ActiveTab == tab && tab.Browser == oldBrowser && destination.Tabs.Count == 0 && oldBrowser.CanMoveTab,
                "A failed tab move leaves the original browser attached and usable");
        }

        var closedTabs = 0;
        source.TabClosed += _ => closedTabs++;
        check(
            source.TryMoveBrowserTabTo(tab, destination, _ => { })
            && destination.Tabs.SequenceEqual(new[] { tab })
            && destination.ActiveTab == tab
            && source.ActiveTab is null
            && source.Tabs.Count == 0
            && closedTabs == 0
            && !source.ReopenClosedTabCommand.CanExecute(null),
            "Moving the only tab transfers its identity and leaves the source ready to close with no close history");

        var moved = tab.Browser;
        check(
            moved != oldBrowser
            && moved.Registry == registry
            && moved.Location == computer32
            && moved.HasSnapshot
            && moved.Filter == "KEY"
            && moved.Layout.TreeHidden
            && moved.Layout.TreeWidth == 340
            && selection.Length == 2
            && moved.SelectedEntries.Select(row => row.Name).SequenceEqual(selection)
            && moved.CanGoBack
            && moved.CanGoForward,
            "The destination owns the moved browser and retains its registry view, visible state, and navigation history");
        var existingBrowser = source.OpenBrowser(computer);
        check(
            source.TryBeginDialog() && !destination.TryMoveBrowserTabTo(tab, source, _ => { }) && destination.ActiveTab == tab,
            "A window with an open dialog cannot receive a tab");
        source.EndDialog();
        check(
            destination.TryMoveBrowserTabTo(tab, source, _ => { }, destinationIndex: 0)
            && source.Tabs.SequenceEqual(new[] { tab, existingBrowser })
            && source.ActiveTab == tab
            && tab.Browser.Registry == sourceRegistry
            && tab.Browser.SelectedEntries.Select(row => row.Name).SequenceEqual(selection),
            "Returning to the original window activates the moved tab at the drop index and keeps the other tab");
        destination.WindowClosed();
        var browser = tab.Browser;
        await browser.ForwardCommand.ExecuteAsync(null);
        check(
            browser.Location == computer && browser.CanGoBack && !browser.CanGoForward,
            "A moved browser still navigates after its source window closes");
        source.WindowClosed();

        var left = CreateWindow(new RegistryService());
        var right = CreateWindow(new RegistryService());
        left.OpenWorkspacesCommand.Execute(null);
        right.OpenWorkspacesCommand.Execute(null);
        var outgoing = left.ActiveTab!;
        var existing = right.ActiveTab!;
        check(
            left.TryMoveToolTabTo(outgoing, right, _ => { })
            && right.Tabs.SequenceEqual(new[] { existing })
            && right.ActiveTab == existing
            && left.Tabs.Count == 0
            && left.ActiveTab is null, "Moving Workspaces into a window with Workspaces reuses the existing singleton tab");
        right.OpenSettingsCommand.Execute(null);
        var settings = right.ActiveTab!;
        check(
            right.TryMoveToolTabTo(settings, left, _ => { })
            && left.ActiveTab == settings
            && right.ActiveTab == existing,
            "Moving Settings to an empty window transfers the tab and selects the remaining source tab");
        right.OpenSettingsCommand.Execute(null);
        var destinationSettings = right.ActiveTab!;
        right.OpenWorkspacesCommand.Execute(null);
        check(
            !left.TryMoveToolTabTo(left.ActiveTab!, right, _ => { }, new TabPlacement(0, Bottom: true))
            && left.ActiveTab is SettingsTab && right.ActiveTab == existing,
            "Settings cannot be dropped into the bottom panel");
        var released = new List<WindowTab>();
        right.TabClosed += released.Add;
        try
        {
            left.TryMoveToolTabTo(settings, right, _ => throw failure, new TabPlacement(0));
            check(false, "Preparing a Settings replacement must report failure");
        }
        catch (InvalidOperationException error) when (error == failure)
        {
            check(
                left.ActiveTab == settings && right.ActiveTab == existing
                && right.Tabs.SequenceEqual(new[] { existing, destinationSettings }) && !released.Contains(destinationSettings),
                "A failed Settings drop preserves the original pages, selection and order");
        }

        released.Clear();
        check(
            left.TryMoveToolTabTo(settings, right, _ => { }, new TabPlacement(0))
            && right.ActiveTab == settings
            && right.Tabs.SequenceEqual(new[] { settings, existing })
            && released.Single() == destinationSettings
            && left.Tabs.Count == 0,
            "Dropping Settings replaces the destination page with the incoming tab and releases the old page");
        right.PlaceTab(settings, new TabPlacement(2));
        check(right.Tabs.SequenceEqual(new[] { existing, settings }), "Dragging a tool to the end accounts for its old position");
        left.OpenBottomTool(ToolKind.Journal);
        var journal = left.ActiveBottomTab!;
        right.OpenBrowser(computer);
        right.OpenBottomTool(ToolKind.Watches);
        var watches = right.ActiveBottomTab!;
        check(
            left.TryMoveToolTabTo(journal, right, _ => { }, new TabPlacement(0, Bottom: true))
            && right.BottomTabs.SequenceEqual(new[] { right.ActiveBottomTab!, watches })
            && right.ActiveBottomTab is ToolTab { Tool: ToolKind.Journal }
            && left.BottomTabs.Count == 0 && !left.IsBottomPaneOpen,
            "Dragging a docked tool between panels inserts it at the drop point and closes the empty panel");
        var docked = right.ActiveBottomTab!;
        left.OpenBottomTool(ToolKind.Journal);
        var incoming = left.ActiveBottomTab!;
        try
        {
            left.TryMoveToolTabTo(incoming, right, _ => throw new IOException("Cannot prepare the destination"), new TabPlacement(1));
            check(false, "Preparing a docked tool replacement must report failure");
        }
        catch (IOException)
        {
            check(
                left.ActiveBottomTab == incoming && right.ActiveBottomTab == docked
                && right.BottomTabs.SequenceEqual(new[] { docked, watches }) && !right.Tabs.Contains(docked),
                "A failed drop returns the existing tool to its original position in the panel");
        }

        check(
            left.TryMoveToolTabTo(incoming, right, _ => { }, new TabPlacement(1))
            && right.Tabs[1] == docked && right.ActiveTab == docked
            && right.BottomTabs.Single() == watches && right.ActiveBottomTab == watches,
            "Dropping a tool on the main row promotes the matching panel tab without duplicating it");
        left.WindowClosed();
        right.WindowClosed();
    }

    private static async Task CheckCloseConfirmationAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditClose.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var settings = new AppSettings();
            settings.Save(path);
            using var monitor = new SharedSettingsMonitor(AppSettings.Load(path), path);
            var model = new AppPreferences(monitor.Writer, known => AppSettings.ReadCloseConfirmation(path, known));
            using var preferences = new SettingsViewModel(model, settings);
            using var notes = NotesStoreTests.CreateStore(settings, _ => throw new IOException("Keep the draft unsaved"));
            var registry = new RegistryService();
            var shell = new MainWindowViewModel(
                settings, preferences, new InvestigationStore(settings, () => { }), registry,
                location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance, notes);
            shell.OpenSettingsCommand.Execute(null);
            shell.OpenSavedSearchesCommand.Execute(null);
            shell.GetNote(RegistryLocation.Parse("HKCU")).Text = "Draft";
            shell.FlushAgentChats = () => throw new InvalidOperationException("Unexpected session save");

            var other = AppSettings.Load(path);
            other.ConfirmCloseMultipleTabs = true;
            other.Save(path);
            var prompted = 0;
            await shell.TryCloseAsync(
                count =>
                {
                    prompted = count;
                    return Task.FromResult(false);
                }, _ => throw new InvalidOperationException("Expected tab confirmation first"));
            check(
                prompted == 2 && !preferences.ConfirmCloseMultipleTabs,
                "Closing checks the latest confirmation setting without a watcher or changing live preferences");

            await monitor.ReloadAsync();
            other.ConfirmCloseMultipleTabs = false;
            other.Save(path);
            check(
                preferences.ConfirmCloseMultipleTabs
                && !await shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Cancel)),
                "Closing skips a prompt disabled in another instance before the watcher runs");
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
