// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Tools;

namespace JPSoftworks.Regedit.ViewModels.Shell;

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
        this.RemoveSearchDestinations(tab);

        return true;
    }

    internal static bool IsMovableToolTab(WindowTab tab) =>
        tab is ToolTab { Tool: ToolKind.Notes or ToolKind.Journal or ToolKind.Watches } or SavedSearchesViewModel or WorkspacesViewModel
            or RegistryUsageTab;

    internal bool CanMoveToolTab(WindowTab tab) =>
        IsMovableToolTab(tab)
        && !tab.IsBusy
        && tab is not WorkspacesViewModel { OpenCommand.IsRunning: true }
        && this.CanReceiveTab
        && (this.Tabs.Contains(tab) || this.BottomTabs.Contains(tab));

    internal WindowTab? FindMatchingToolTab(WindowTab tab) => tab switch
    {
        ToolTab tool => this.Tabs.Concat(this.BottomTabs).OfType<ToolTab>().FirstOrDefault(candidate => candidate.Tool == tool.Tool),
        SavedSearchesViewModel => this.Tabs.OfType<SavedSearchesViewModel>().FirstOrDefault(),
        WorkspacesViewModel => this.Tabs.OfType<WorkspacesViewModel>().FirstOrDefault(),
        _ => null
    };

    internal bool TryMoveToolTabTo(WindowTab tab, MainWindowViewModel destination, Action<WindowTab> prepare)
    {
        var existing = destination.FindMatchingToolTab(tab);
        if (destination == this
            || !this.CanMoveToolTab(tab)
            || !destination.CanReceiveTab
            || existing is not null && !destination.CanMoveToolTab(existing))
        {
            return false;
        }

        WindowTab replacement = existing
                                ?? (tab switch
                                {
                                    ToolTab tool => new ToolTab(tool.Tool),
                                    SavedSearchesViewModel => destination.CreateSavedSearches(),
                                    WorkspacesViewModel => destination.CreateWorkspaces(),
                                    RegistryUsageTab usage => usage.CopyForWindow(destination._registry),
                                    _ => throw new InvalidOperationException(AppStrings.ToolPanel_MoveUnavailable)
                                });
        var destinationActive = destination.ActiveTab;
        var destinationContext = destination._contextTab;
        var destinationBottomTab = destination.ActiveBottomTab;
        var destinationBottomOpen = destination.IsBottomPaneOpen;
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

            destination.SelectTab(replacement);
            prepare(replacement);
            this.RemoveMovedToolTab(tab);
        }
        catch
        {
            foreach (var watch in watches)
            {
                destination.DetachWatch(watch);
            }

            if (existing is null)
            {
                var index = destination.Tabs.IndexOf(replacement);
                if (index >= 0)
                {
                    destination.RemoveTopTab(replacement, index);
                }

                destination.CancelTab(replacement);
            }

            destination.ActiveTab = destinationActive;
            destination.SetContextTab(destinationContext);
            destination.ActiveBottomTab = destinationBottomTab;
            destination.IsBottomPaneOpen = destinationBottomOpen;
            throw;
        }

        foreach (var watch in watches)
        {
            this.DetachWatch(watch);
        }

        return true;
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
