// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.Views.Pages;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow
{
    internal void ShowFavorites()
    {
        if (!(this.ViewModel.IsPaneOpen && this.ToolContent.Content is FavoritesView)
            && this.ViewModel.Tabs.OfType<ToolTab>().Any(tab => tab.Tool == ToolKind.Favorites))
        {
            this.OpenToolTab(ToolKind.Favorites);
            return;
        }

        this.ShowTools(ToolKind.Favorites, true);
    }

    private void MoveFavoritesToWindow(
        FavoritesView? source,
        MainWindow? destination = null,
        TabPlacement? placement = null,
        PointInt32? newWindowPosition = null)
    {
        if (this.IsClosed || this.ViewModel.IsClosing || this.ViewModel.CanCloseWindow || this.Dialogs.IsOpen)
        {
            return;
        }

        var tab = this.ViewModel.Tabs.OfType<ToolTab>().FirstOrDefault(item => item.Tool == ToolKind.Favorites);
        var panel = this._toolPanels.GetValueOrDefault(ToolKind.Favorites) as FavoritesView;
        var organizer = tab is null ? null : this._views.GetValueOrDefault(tab) as FavoritesView;
        var panelOpen = panel is not null && this.ViewModel.IsPaneOpen && ReferenceEquals(this.ToolContent.Content, panel);
        source ??= panelOpen ? panel : organizer ?? panel;
        if (source?.ViewModel.IsBusy == true || organizer?.ViewModel.IsBusy == true || panel?.ViewModel.IsBusy == true)
        {
            return;
        }

        var newWindow = destination is null;
        try
        {
            destination ??= this.CreateTabWindow(newWindowPosition);
            destination.OpenToolTab(ToolKind.Favorites, source);
            if (placement is { } drop)
            {
                destination.ViewModel.PlaceTab(destination.ViewModel.ActiveTab!, drop);
                destination.RevealActiveTab(bottom: false);
            }

            destination.ActivateTabWindow();
        }
        catch (Exception ex)
        {
            if (newWindow)
            {
                destination?.Close();
            }

            this.Logger.LogFailure(LogLevel.Warning, "Move Favorites", ex);
            var title = tab is null ? AppStrings.Favorites_OpenFailed : AppStrings.TabCommand_MoveFailed;
            this.ShowApplicationNotice(title, ex.Message, NoticeKind.Error);
            return;
        }

        if (panelOpen)
        {
            this.CloseTools(false);
        }

        if (tab is not null)
        {
            this.ViewModel.RemoveMovedToolTab(tab);
            this.CloseAfterTabMove();
        }
    }

    private void AddFavoritesMenuActions(MenuFlyout menu, FavoritesView? panel = null)
    {
        var separator = new MenuFlyoutSeparator();
        var showBar = new ToggleMenuFlyoutItem
        {
            Text = AppStrings.Favorites_ShowFavoritesBar,
            Icon = PreparedIcon.ForSymbol(Symbol.Favorite),
            KeyboardAcceleratorTextOverride = "Ctrl+Shift+B"
        };
        showBar.Click += (_, _) => this.ToggleFavoritesBar();
        var manage = new MenuFlyoutItem { Text = AppStrings.Favorites_ManageFavoritesEllipsis, Icon = new PreparedIcon { Glyph = "\uE8A7" } };
        manage.Click += (_, _) => this.OpenToolTab(ToolKind.Favorites, panel);
        var popOut = new MenuFlyoutItem { Text = AppStrings.Favorites_OpenFavoritesInNewWindow, Icon = new PreparedIcon { Glyph = "\uE8A7" } };
        popOut.Click += (_, _) => this.RunAfterMenuCloses(menu, () => this.MoveFavoritesToWindow(panel));
        menu.Items.Add(separator);
        menu.Items.Add(showBar);
        menu.Items.Add(manage);
        menu.Items.Add(popOut);

        menu.Opening += (_, _) =>
        {
            showBar.IsChecked = this.Preferences.ShowFavoritesBar;
            separator.Visibility = showBar.Visibility = manage.Visibility
                = popOut.Visibility = panel is null || menu.Target is Button ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    private void ToggleFavoritesBar()
    {
        this.Preferences.ShowFavoritesBar = !this.Preferences.ShowFavoritesBar;
    }

    private void FavoritesBar_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        this.ToggleFavoritesBar();
        args.Handled = true;
    }

    private void FavoritesSidebar_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        this.ShowFavorites();
        args.Handled = true;
    }

    private void Favorites_Changed(object? sender, EventArgs args)
    {
        foreach (var page in this._views.Values.OfType<BrowserPage>())
        {
            page.InvalidateFavoritesBar();
        }

        (this.SelectedTabContent as BrowserPage)?.RefreshFavoritesBar();
    }

    internal MenuFlyout CreateFavoritesMenu(string? folderId = null, Func<HashSet<FavoriteItemId>>? rootItems = null)
    {
        var menu = new MenuFlyout
        {
            Placement = rootItems is null ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight
        };
        menu.Opening += (_, _) =>
        {
            var folders = this.Favorites.Folders.ToLookup(folder => folder.ParentId);
            var favorites = this.Favorites.Favorites.ToLookup(favorite => favorite.FolderId);
            menu.Items.Clear();
            Fill(menu.Items, folderId, rootItems?.Invoke());
            if (folderId is null)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                var sidebar = new MenuFlyoutItem
                {
                    Text = AppStrings.Favorites_ShowFavorites,
                    Icon = PreparedIcon.ForSymbol(Symbol.DockRight),
                    KeyboardAcceleratorTextOverride = "Ctrl+Shift+O"
                };
                sidebar.Click += (_, _) => this.ShowFavorites();
                menu.Items.Add(sidebar);
            }

            void Fill(IList<MenuFlyoutItemBase> items, string? parent, HashSet<FavoriteItemId>? included = null)
            {
                foreach (var folder in folders[parent])
                {
                    if (included is not null && !included.Contains(new FavoriteItemId(folder.Id, true)))
                    {
                        continue;
                    }

                    var submenu = new MenuFlyoutSubItem { Text = folder.Name, Icon = PreparedIcon.ForSymbol(Symbol.Folder) };
                    AutomationProperties.SetAutomationId(submenu, $"FavoriteMenuFolder_{folder.Id}");
                    Fill(submenu.Items, folder.Id);
                    items.Add(submenu);
                }

                foreach (var favorite in favorites[parent])
                {
                    if (included is not null && !included.Contains(new FavoriteItemId(favorite.Id, false)))
                    {
                        continue;
                    }

                    var item = new MenuFlyoutItem { Text = favorite.Name, Icon = PreparedIcon.ForSymbol(Symbol.Favorite) };
                    AutomationProperties.SetAutomationId(item, $"FavoriteMenuBookmark_{favorite.Id}");
                    AutomationProperties.SetHelpText(item, favorite.Address);
                    item.Click += async (_, _) => await this.OpenFavoriteAsync(favorite);
                    items.Add(item);
                }

                if (items.Count == 0)
                {
                    items.Add(
                        new MenuFlyoutItem
                        {
                            Text = parent is null ? AppStrings.Favorites_NoFavoritesYet : AppStrings.Favorites_EmptyFolder,
                            IsEnabled = false
                        });
                }
            }
        };
        return menu;
    }

    internal Task OpenFavoriteAsync(Favorite favorite, bool newTab = false)
    {
        return this.RunFavoriteActionAsync("Open favorite", () => this.ViewModel.NavigateFromToolsAsync(favorite.GetLocation(), newTab));
    }

    internal void ShowFavoriteInOrganizer(string id)
    {
        var favorite = this.Favorites.Bookmark(id);
        var organizer = (FavoritesView)this.OpenToolTab(ToolKind.Favorites);
        organizer.ViewModel.OpenFolder(favorite.FolderId ?? string.Empty);
        organizer.ViewModel.SelectRows((FavoriteItemId[])[new(id, false)]);
    }

    internal async Task RunFavoriteActionAsync(string operation, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            this.Logger.LogFailure(LogLevel.Warning, operation, ex);
            this.ShowApplicationNotice(AppStrings.Favorites_ActionFailed, ex.Message, NoticeKind.Error);
        }
    }
}
