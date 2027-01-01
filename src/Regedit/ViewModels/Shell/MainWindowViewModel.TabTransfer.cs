// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Tools;

namespace JPSoftworks.Regedit.ViewModels.Shell;

internal readonly record struct TabPlacement(int Index, bool Bottom = false);

internal sealed partial class MainWindowViewModel
{
    internal bool CanReceiveTab => !this.IsClosing && !this.CanCloseWindow && !this.IsDialogOpen;

    internal bool CanMoveBrowserTab(BrowserTab tab) => this.CanReceiveTab && this.Tabs.Contains(tab) && tab.Browser.CanMoveTab;

    internal bool TryMoveBrowserTabTo(
        BrowserTab tab,
        MainWindowViewModel destination,
        Action<BrowserViewModel> prepare,
        int? destinationIndex = null)
    {
        if (destination == this || !this.CanMoveBrowserTab(tab) || !destination.CanReceiveTab)
        {
            return false;
        }

        var index = this.Tabs.IndexOf(tab);
        var wasActive = this.ActiveTab == tab;
        var wasContext = this._contextTab == tab;
        var destinationActive = destination.ActiveTab;
        var destinationContext = destination._contextTab;
        var previous = tab.Browser;
        var browser = destination._createBrowser(previous.Location);
        try
        {
            browser.CopyTabStateFrom(previous);
            prepare(browser);
        }
        catch
        {
            browser.CancelPending();
            throw;
        }

        try
        {
            this.RemoveTopTab(tab, index);
            this.DetachBrowser(previous);
            tab.ReplaceBrowser(browser);
            destination.AttachBrowser(tab, true, destinationIndex is { } insert ? Math.Clamp(insert, 0, destination.Tabs.Count) : null);
            if (this.Tabs.Count == 0 && this.BottomTabs.Count > 0)
            {
                this.OpenBrowser(new RegistryLocation());
            }
        }
        catch
        {
            var added = destination.Tabs.IndexOf(tab);
            if (added >= 0)
            {
                destination.RemoveTopTab(tab, added);
            }

            destination.DetachBrowser(browser);
            browser.CancelPending();
            destination.ActiveTab = destinationActive;
            destination.SetContextTab(destinationContext);
            if (!this.Tabs.Contains(tab))
            {
                tab.ReplaceBrowser(previous);
                this.DetachBrowser(previous);
                this.AttachBrowser(tab, wasActive, index);
            }
            else if (wasActive)
            {
                this.ActiveTab = tab;
            }

            if (wasContext)
            {
                this.SetContextTab(tab);
            }

            throw;
        }

        previous.CancelPending();

        return true;
    }

    internal static bool IsMovableToolTab(WindowTab tab) =>
        tab is ToolTab { Tool: ToolKind.Notes or ToolKind.Journal or ToolKind.Watches } or SavedSearchesViewModel or WorkspacesViewModel
            or RegistryUsageTab or SettingsTab or SearchResultsViewModel;

    internal bool CanMoveToolTab(WindowTab tab) =>
        IsMovableToolTab(tab)
        && (tab is SearchResultsViewModel search ? search.CanMoveTab : !tab.IsBusy)
        && tab is not WorkspacesViewModel { OpenCommand.IsRunning: true }
        && (tab != this._activeSearch || !this.FindNextResultCommand.IsRunning)
        && this.CanReceiveTab
        && (this.Tabs.Contains(tab) || this.BottomTabs.Contains(tab));

    internal WindowTab? FindMatchingToolTab(WindowTab tab) => tab switch
    {
        ToolTab tool => this.Tabs.Concat(this.BottomTabs).OfType<ToolTab>().FirstOrDefault(candidate => candidate.Tool == tool.Tool),
        SavedSearchesViewModel => this.Tabs.OfType<SavedSearchesViewModel>().FirstOrDefault(),
        WorkspacesViewModel => this.Tabs.OfType<WorkspacesViewModel>().FirstOrDefault(),
        SettingsTab => this.Tabs.OfType<SettingsTab>().FirstOrDefault(),
        _ => null
    };

    internal static bool CanDockToolTab(WindowTab tab) =>
        tab is SearchResultsViewModel or ToolTab { Tool: ToolKind.Journal or ToolKind.Watches };

    internal BrowserTab? GetDockTarget(WindowTab tab) =>
        this.Tabs is [SearchResultsViewModel search] && search == tab && this.BottomTabs.Count == 0
            ? search.Destination : null;

    internal void PlaceTab(WindowTab tab, TabPlacement placement)
    {
        var tabs = placement.Bottom ? this.BottomTabs : this.Tabs;
        var from = tabs.IndexOf(tab);
        // The drop index is a gap in the row before removing the dragged header.
        var index = from >= 0 && placement.Index > from ? placement.Index - 1 : placement.Index;
        this.PlaceTabAtIndex(tab, index, placement.Bottom);
    }

    private void PlaceTabAtIndex(WindowTab tab, int index, bool bottom)
    {
        var tabs = bottom ? this.BottomTabs : this.Tabs;
        if (!tabs.Contains(tab))
        {
            if (!this.Tabs.Contains(tab) && !this.BottomTabs.Contains(tab))
            {
                tabs.Insert(Math.Clamp(index, 0, tabs.Count), tab);
                return;
            }

            if (bottom)
            {
                this.DockTab(tab);
            }
            else
            {
                this.ActiveBottomTab = tab;
                this.PromoteBottomTab();
            }
        }

        var to = Math.Clamp(index, 0, tabs.Count - 1);
        var from = tabs.IndexOf(tab);
        if (from != to)
        {
            tabs.Move(from, to);
        }
    }

    internal bool TryMoveToolTabTo(
        WindowTab tab,
        MainWindowViewModel destination,
        Action<WindowTab> prepare,
        TabPlacement? placement = null)
    {
        var existing = destination.FindMatchingToolTab(tab);
        if (destination == this
            || !this.CanMoveToolTab(tab)
            || !destination.CanReceiveTab
            || placement is { Bottom: true } && !CanDockToolTab(tab)
            || existing is not null && !destination.CanMoveToolTab(existing))
        {
            return false;
        }

        WindowTab replacement = tab as SettingsTab ?? existing
                                ?? (tab switch
                                {
                                    ToolTab tool => new ToolTab(tool.Tool),
                                    SearchResultsViewModel search => destination.CopySearch(search),
                                    SavedSearchesViewModel => destination.CreateSavedSearches(),
                                    WorkspacesViewModel => destination.CreateWorkspaces(),
                                    RegistryUsageTab usage => usage.CopyForWindow(destination._registry),
                                    _ => throw new InvalidOperationException(AppStrings.ToolPanel_MoveUnavailable)
                                });
        var destinationActive = destination.ActiveTab;
        var destinationContext = destination._contextTab;
        var destinationSearch = destination._activeSearch;
        var destinationBottomTab = destination.ActiveBottomTab;
        var destinationBottomOpen = destination.IsBottomPaneOpen;
        var wasDocked = destination.BottomTabs.Contains(replacement);
        var originalIndex = (wasDocked ? destination.BottomTabs : destination.Tabs).IndexOf(existing ?? replacement);
        var watches = tab is ToolTab { Tool: ToolKind.Watches } ? this.Watches.ToArray() : [];
        try
        {
            foreach (var watch in watches)
            {
                if (this._reportedWatchFailures.Contains(watch))
                {
                    destination._reportedWatchFailures.Add(watch);
                }

                destination.AttachWatch(watch);
            }

            // Replace the header in place, keeping the old page alive until the transfer succeeds.
            if (existing is SettingsTab)
            {
                destination.Tabs[originalIndex] = replacement;
            }

            if (placement is { } move)
            {
                destination.PlaceTab(replacement, move);
                if (move.Bottom && this.GetDockTarget(tab) is { } browser && browser.Owner == destination)
                {
                    // Once docked, F3 follows the visible browser.
                    destination.SelectTab(browser);
                }
            }

            destination.SelectTab(replacement);
            prepare(replacement);
            (replacement as SearchResultsViewModel)?.TakeSessionOwnership();
            this.RemoveMovedToolTab(tab);
        }
        catch
        {
            (tab as SearchResultsViewModel)?.TakeSessionOwnership();
            foreach (var watch in watches)
            {
                destination.DetachWatch(watch);
            }

            if (existing is SettingsTab)
            {
                var index = destination.Tabs.IndexOf(replacement);
                if (index >= 0)
                {
                    destination.Tabs[index] = existing;
                    destination.PlaceTabAtIndex(existing, originalIndex, false);
                }

                destination.CancelTab(replacement);
            }
            else if (existing is null && destination.BottomTabs.Contains(replacement))
            {
                destination.CloseBottomTab(replacement);
            }
            else if (existing is null)
            {
                var index = destination.Tabs.IndexOf(replacement);
                if (index >= 0)
                {
                    destination.RemoveTopTab(replacement, index);
                }

                destination.CancelTab(replacement);
            }
            else if (placement is not null)
            {
                destination.PlaceTabAtIndex(existing, originalIndex, wasDocked);
            }

            // Selecting a bottom tab can create a browser. Undo that without recording a closed tab.
            if (destinationContext is null && destination._contextTab is { } temporaryBrowser)
            {
                destination.RemoveTopTab(temporaryBrowser, destination.Tabs.IndexOf(temporaryBrowser));
                destination.CancelTab(temporaryBrowser);
            }

            destination.ActiveTab = destinationActive;
            destination.SetContextTab(destinationContext);
            destination.ActiveBottomTab = destinationBottomTab;
            destination.IsBottomPaneOpen = destinationBottomOpen;
            destination._activeSearch = destinationSearch;
            throw;
        }

        if (existing is SettingsTab)
        {
            destination.CancelTab(existing);
        }

        foreach (var watch in watches)
        {
            this.DetachWatch(watch);
        }

        return true;
    }

    private SearchResultsViewModel CopySearch(SearchResultsViewModel source)
    {
        var tab = this.CreateSearch(source.Search);
        tab.CopyResultsFrom(source);
        return tab;
    }

    internal void RemoveMovedToolTab(WindowTab tab)
    {
        if (this.Tabs.Count == 1 && this.Tabs[0] == tab && this.BottomTabs.Count == 0)
        {
            this.RemoveTopTab(tab, 0);
            this.CancelTab(tab);
        }
        else
        {
            this.CloseTab(tab);
        }
    }
}
