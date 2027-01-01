// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Specialized;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using JPSoftworks.Regedit.Views.Pages;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow
{
    private void TabRowChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action != NotifyCollectionChangedAction.Move)
        {
            return;
        }

        // TabView can clear its selection while processing a move without changing the active page.
        var bottom = sender == this.ViewModel.BottomTabs;
        this.DispatcherQueue.TryEnqueue(() =>
        {
            if (this.IsClosed)
            {
                return;
            }

            var strip = bottom ? this.BottomTabs : this.Tabs;
            var active = bottom ? this.ViewModel.ActiveBottomTab : this.ViewModel.ActiveTab;
            if (active is not null)
            {
                strip.SelectedItem = active;
            }
        });
    }

    private void ReopenTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!this.Dialogs.IsOpen && this.ViewModel.ReopenClosedTabCommand.CanExecute(null))
        {
            this.ViewModel.ReopenClosedTabCommand.Execute(null);
        }

        args.Handled = true;
    }

    private void Tab_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not TabViewItem { DataContext: WindowTab tab } item)
        {
            return;
        }

        var inMainTabs = this.ViewModel.Tabs.Contains(tab);
        if (!inMainTabs && (!this.ViewModel.BottomTabs.Contains(tab) || !MainWindowViewModel.IsMovableToolTab(tab)))
        {
            return;
        }

        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        if (tab is BrowserTab or ToolTab { Tool: ToolKind.Favorites } || MainWindowViewModel.IsMovableToolTab(tab))
        {
            menu.Items.Add(this.CreateMoveTabMenu(menu, tab));
        }

        if (tab is BrowserTab browser)
        {
            ListContextMenu.Add(
                menu, AppStrings.TabCommand_DuplicateTab, () => this.ViewModel.DuplicateTab(browser),
                iconSource: new FontIconSource
                {
                    FontFamily = new("/Assets/Fonts/FluentSystemIcons-Regular.ttf#FluentSystemIcons-Regular"), Glyph = "\uEBE9"
                });
        }
        else if (inMainTabs && MainWindowViewModel.CanDockToolTab(tab))
        {
            var target = this.GetDockWindow(tab);
            ListContextMenu.Add(
                menu, target is null ? AppStrings.TabCommand_MoveToBottomPanel : AppStrings.TabCommand_ReturnToBrowserWindow,
                () => this.RunAfterMenuCloses(menu, () => this.DockTab(tab)),
                target is null || this.CanMoveTab(tab) && target.CanReceiveTab(tab), icon: Symbol.DockBottom);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (inMainTabs)
        {
            ListContextMenu.Add(
                menu, AppStrings.TabCommand_ReopenClosedTab, () => this.ViewModel.ReopenClosedTabCommand.Execute(null),
                this.ViewModel.ReopenClosedTabCommand.CanExecute(null), icon: Symbol.Undo);
        }

        ListContextMenu.Add(menu, AppStrings.TabCommand_CloseTab, () => this.ViewModel.CloseTab(tab), icon: Symbol.Cancel);
        if (inMainTabs)
        {
            ListContextMenu.Add(
                menu, AppStrings.TabCommand_CloseOtherTabs, () => this.ViewModel.CloseOtherTabs(tab), this.ViewModel.Tabs.Count > 1);
            ListContextMenu.Add(
                menu, AppStrings.TabCommand_CloseTabsToTheRight, () => this.ViewModel.CloseTabsToRight(tab),
                this.ViewModel.Tabs[^1] != tab);
        }

        if (args.TryGetPosition(item, out var point))
        {
            menu.ShowAt(item, new FlyoutShowOptions { Position = point });
        }
        else
        {
            menu.ShowAt(item);
        }

        args.Handled = true;
    }

    private MainWindow? GetDockWindow(WindowTab tab) =>
        this.ViewModel.GetDockTarget(tab)?.Owner is { } owner
            ? ((App)Application.Current).MainWindows.FirstOrDefault(window => !window.IsClosed && window.ViewModel == owner)
            : null;

    private void DockTab(WindowTab tab)
    {
        if (!this.ViewModel.Tabs.Contains(tab))
        {
            return;
        }

        if (this.GetDockWindow(tab) is not { } target)
        {
            this.ViewModel.DockTab(tab);
            return;
        }

        if (!this.CanMoveTab(tab) || !target.CanReceiveTab(tab))
        {
            this.ShowApplicationNotice(AppStrings.TabCommand_MoveFailed, AppStrings.ToolPanel_MoveUnavailable, NoticeKind.Warning);
            return;
        }

        _ = this.MoveTabToWindowAsync(tab, target, new TabPlacement(target.ViewModel.BottomTabs.Count, Bottom: true));
    }

    private MenuFlyoutSubItem CreateMoveTabMenu(MenuFlyout menu, WindowTab tab)
    {
        var move = new MenuFlyoutSubItem { Text = AppStrings.TabCommand_MoveTabTo, IsEnabled = this.CanMoveTab(tab) };
        var windows = ((App)Application.Current).MainWindows.ToArray();
        for (var index = 0; index < windows.Length; index++)
        {
            var window = windows[index];
            if (window != this && !window.IsClosed && window.AppWindow.IsVisible)
            {
                var title = window.ViewModel.ActiveTab?.Title ?? AppStrings.AppTitle_RegistryEditor;
                AddDestination(string.Format(AppStrings.Window_Number, title, index + 1), window);
            }
        }

        if (move.Items.Count > 0)
        {
            move.Items.Add(new MenuFlyoutSeparator());
        }

        AddDestination(AppStrings.Window_NewWindow, null);
        return move;

        void AddDestination(string label, MainWindow? destination)
        {
            var item = new MenuFlyoutItem { Text = label, IsEnabled = destination?.CanReceiveTab(tab) ?? true };
            item.Click += (_, _) => this.RunAfterMenuCloses(menu, () => _ = this.MoveTabToWindowAsync(tab, destination));
            move.Items.Add(item);
        }
    }

    private bool CanMoveTab(WindowTab tab) => tab switch
    {
        BrowserTab browser => this.ViewModel.CanMoveBrowserTab(browser),
        ToolTab { Tool: ToolKind.Favorites } => this.ViewModel.Tabs.Contains(tab) && this.CanReceiveTab(tab),
        _ => this.CanMoveToolTab(tab)
    };

    private bool CanReceiveTab(WindowTab tab)
    {
        if (this.IsClosed || !this.ViewModel.CanReceiveTab)
        {
            return false;
        }

        return this.ViewModel.FindMatchingToolTab(tab) switch
        {
            ToolTab { Tool: ToolKind.Favorites } existing => this._views.GetValueOrDefault(existing) is not FavoritesView
            {
                ViewModel.IsBusy: true
            },
            { } existing => this.CanMoveToolTab(existing),
            null => true
        };
    }

    private bool CanMoveToolTab(WindowTab tab) =>
        this.ViewModel.CanMoveToolTab(tab) && this._views.GetValueOrDefault(tab) is not ToolView { CanMoveToNewWindow: false };

    private async Task MoveTabToWindowAsync(
        WindowTab tab,
        MainWindow? destination,
        TabPlacement? placement = null,
        PointInt32? newWindowPosition = null)
    {
        if (!this.CanMoveTab(tab) || destination is not null && !destination.CanReceiveTab(tab))
        {
            return;
        }

        var newWindow = destination is null;
        var moved = false;
        try
        {
            if (newWindow
                && newWindowPosition is { } position
                && this.ViewModel.Tabs.Count == 1
                && this.ViewModel.BottomTabs.Count == 0)
            {
                this._windowPlacement.MoveToDropPoint(position);
                return;
            }

            if (tab is ToolTab { Tool: ToolKind.Favorites })
            {
                this.MoveFavoritesToWindow(this._views.GetValueOrDefault(tab) as FavoritesView, destination, placement, newWindowPosition);
                return;
            }

            if (tab is ToolTab { Tool: ToolKind.Notes })
            {
                if (!this.ViewModel.NoteStore.Flush())
                {
                    this.ShowApplicationNotice(AppStrings.NoteScope_MoveFailed, AppStrings.Window_RetryNoteSave, NoticeKind.Warning);
                    return;
                }

                if (destination is not null
                    && this.GetView(tab) is ToolView { Notes.Selected: { } note }
                    && destination.ViewModel.NoteStore.Find(note.Target) is { IsDirty: true } draft
                    && draft.Text != note.Text)
                {
                    this.ShowApplicationNotice(AppStrings.NoteScope_MoveFailed, AppStrings.NoteSave_UnsavedDestination, NoticeKind.Warning);
                    return;
                }

                destination?.ViewModel.NoteStore.ReloadSavedNotes();
            }

            destination ??= this.CreateTabWindow(newWindowPosition);
            if (tab is BrowserTab browser)
            {
                moved = this.ViewModel.TryMoveBrowserTabTo(
                    browser, destination.ViewModel,
                    model => destination._views.Add(
                        tab, new BrowserPage(destination, model, model.HasSnapshot ? null : browser.InitialValue, restoreSelection: true)),
                    placement?.Index);
                if (moved)
                {
                    this.ReleaseView(tab);
                    destination.ActivateTabWindow();
                    destination.RevealActiveTab(bottom: false);
                }

                return;
            }

            if (tab is ToolTab { Tool: ToolKind.Journal })
            {
                await destination.JournalHistory.RefreshAsync();
            }

            if (!this.CanMoveTab(tab) || !destination.CanReceiveTab(tab))
            {
                return;
            }

            var source = this.GetView(tab);
            moved = this.ViewModel.TryMoveToolTabTo(
                tab, destination.ViewModel, replacement =>
                {
                    switch (source, destination.GetView(replacement))
                    {
                        case (IToolSurface from, IToolSurface to):
                            to.CopyContextFrom(from);
                            to.RequestFocus(true);
                            break;
                        case (InvestigationPage from, InvestigationPage to):
                            to.CopyContextFrom(from);
                            break;
                        case (SettingsPage from, SettingsPage to):
                            to.CopyContextFrom(from);
                            break;
                    }

                    destination.ActivateTabWindow();
                    destination.RevealActiveTab(destination.ViewModel.BottomTabs.Contains(replacement));
                }, placement);
        }
        catch (Exception error)
        {
            this.Logger.LogFailure(LogLevel.Warning, "Move tab", error);
            this.ShowApplicationNotice(AppStrings.TabCommand_MoveFailed, error.Message, NoticeKind.Error);
        }
        finally
        {
            if (moved)
            {
                this.CloseAfterTabMove();
            }
            else if (destination is { IsClosed: false })
            {
                if (tab is BrowserTab)
                {
                    destination.ReleaseView(tab);
                }

                if (newWindow)
                {
                    destination.Close();
                }
            }
        }
    }

    private void CloseAfterTabMove()
    {
        if (this.ViewModel.Tabs.Count == 0 && this.ViewModel.BottomTabs.Count == 0)
        {
            this.ViewModel.ExitCommand.Execute(null);
        }
    }

    internal void OpenLaunchTabs(IReadOnlyList<RegistryLaunchTarget> targets)
    {
        try
        {
            this.ViewModel.OpenLaunchTabs(targets);
            this.RevealActiveTab(bottom: false);
            this.ActivateTabWindow();
            PInvoke.SetForegroundWindow(new HWND(this.Handle));
        }
        catch (Exception ex)
        {
            this.Logger.LogFailure(LogLevel.Warning, "Open requested tabs", ex);
            this.ShowApplicationNotice(AppStrings.Window_StartupNotice, ex.Message, NoticeKind.Error);
        }
    }

    internal void ActivateTabWindow()
    {
        if (this.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        this.Activate();
    }

    private async Task OpenWorkspaceInNewWindowAsync(RegistryWorkspace workspace, WorkspaceRestoreOptions options, CancellationToken token)
    {
        var destination = this.CreateTabWindow();
        var opened = false;
        try
        {
            var result = await destination.ViewModel.RestoreWorkspaceAsync(workspace, options, token);
            token.ThrowIfCancellationRequested();
            if (result is { Tabs: 0, Watches: 0 } && result.Errors.Length > 0)
            {
                throw new InvalidOperationException(string.Join("\n", result.Errors));
            }

            if (destination.ViewModel.Tabs.Count == 0)
            {
                destination.ViewModel.NewTabCommand.Execute(null);
            }

            destination.Activate();
            opened = true;
            var (title, message, kind) = WorkspacesViewModel.RestoreNotice(result, options);
            destination.ShowApplicationNotice(title, message, kind);
        }
        finally
        {
            if (!opened && !destination.IsClosed)
            {
                destination.Close();
            }
        }
    }

    private MainWindow CreateTabWindow(PointInt32? position = null)
    {
        var placement = this.ViewModel.CapturePlacement?.Invoke();
        if (placement is not null)
        {
            var bounds = placement.Bounds;
            var offset = position is null ? (int)(32 * placement.Scale) : 0;
            placement = placement with { Bounds = bounds with { X = bounds.X + offset, Y = bounds.Y + offset }, Maximized = false };
        }

        return ((App)Application.Current).CreateMainWindow(empty: true, placement: placement, position: position);
    }
}
