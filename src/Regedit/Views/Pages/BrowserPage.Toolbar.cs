// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Models.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinRT;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class BrowserPage
{
    private readonly List<(ToolCommand Command, Button Pin)> _toolsMenuPins = [];

    private void InitializeToolbar()
    {
        this.ValueInspectorButtonIcon.SetHost(this.ToggleValueInspector);
        this.ToolbarShortcuts.SetCommands(this._window.ToolbarCommands.Select(item => item.Command));
        var contextMenu = this._window.CreateToolbarContextMenu();
        this.PathRow.ContextFlyout = this.ToolbarShortcuts.ContextFlyout = this.ToolsButton.ContextFlyout = contextMenu;
        this.FavoritesBar.ContextFlyout = this._favoriteBarContextMenu;
        this._favoriteBarContextMenu.Opening += (_, _) => this.PopulateFavoriteBarContextMenu();
        this.AttachFavoriteBarMenu(this.FavoriteBarOverflowButton, this._window.CreateFavoritesMenu(rootItems: this.OverflowFavoriteItems));
        this.UpdateToolbar();
    }

    internal void UpdateToolbar()
    {
        this._window.UpdateToolbarCommands();
        this.UpdateToolsMenuPins();
        var favoritesBarVisibility = this.Settings.ShowFavoritesBar ? Visibility.Visible : Visibility.Collapsed;
        if (this.FavoritesBar.Visibility != favoritesBarVisibility)
        {
            this.FavoritesBar.Visibility = favoritesBarVisibility;
            this.InvalidateFavoritesBar();
            if (this.IsLoaded)
            {
                this.RefreshFavoritesBar();
            }
        }

        this.BackButton.Visibility = this.Settings.ShowBackButton ? Visibility.Visible : Visibility.Collapsed;
        this.UpButton.Visibility = this.Settings.ShowUpButton ? Visibility.Visible : Visibility.Collapsed;
        this.RefreshButton.Visibility = this.Settings.ShowRefreshButton ? Visibility.Visible : Visibility.Collapsed;
        this.UpdateNavigationButtons();
        var showSearch = this.Settings.ShowSearchBox;
        this.SearchArea.Visibility = this.SearchSplitter.Visibility = showSearch ? Visibility.Visible : Visibility.Collapsed;
        this.SearchColumn.MinWidth = showSearch ? 180 : 0;
        this.SearchColumn.MaxWidth = showSearch ? double.PositiveInfinity : 0;
        this.ToolbarShortcuts.Visibility = this.Settings.ToolbarButtons == ToolbarButtons.None ? Visibility.Collapsed : Visibility.Visible;
        this.ToolbarShortcuts.MaxWidth = Math.Clamp(this.LayoutRoot.ActualWidth - 700, 40, 360);
        const double buttonWidth = 36;
        var count = this._window.ToolbarCommands.Count(item => item.Command.IsVisible);
        var spacing = this.ToolbarShortcuts.Spacing;
        var width = count * buttonWidth + Math.Max(0, count - 1) * spacing;
        this.ToolbarShortcuts.SetMaxPrimaryCommands(
            width <= this.ToolbarShortcuts.MaxWidth
                ? int.MaxValue
                : (int)((this.ToolbarShortcuts.MaxWidth - buttonWidth - spacing) / (buttonWidth + spacing)));
    }

    private void UpdateStatusBar()
    {
        var showStatus = this.Settings.ShowStatusBar;
        var button = this.ShowNavigationPane;
        // Settings can change while the browser tab is detached from the visual tree.
        Panel previous = showStatus ? this.NavigationButtons : this.StatusBar;
        if (previous.Children.Remove(button))
        {
            Panel host = showStatus ? this.StatusBar : this.NavigationButtons;
            button.Style = (Style)Application.Current.Resources[showStatus ? "StatusButtonStyle" : "NavigationButton"];
            host.Children.Insert(0, button);
        }

        this.StatusBar.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNavigationButtons()
    {
        var showForward = this.Settings.ForwardButtonMode == ForwardButtonMode.Always
                          || this.Settings.ForwardButtonMode == ForwardButtonMode.WhenAvailable && this.ViewModel.CanGoForward;
        this.ForwardButton.Visibility = showForward ? Visibility.Visible : Visibility.Collapsed;
        this.NavigationButtons.Visibility
            = this.Settings.ShowBackButton || showForward || this.Settings.ShowUpButton || this.Settings.ShowRefreshButton
              || (!this.Settings.ShowStatusBar && !this.IsTreeVisible)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void ToolsMenu_Opening(object sender, object args)
    {
        this._toolsMenuPins.Clear();
        var menu = (MenuFlyout)sender;
        this._window.FillToolsMenu(menu, menu.Items, this.AttachToolsMenuPin);
        this.UpdateToolsMenuPins();
    }

    [DynamicWindowsRuntimeCast(typeof(ControlTemplate))]
    private void AttachToolsMenuPin(ToolbarButtons button, ToolCommand command, MenuFlyoutItem item)
    {
        var pin = new Button
        {
            Style = (Style)this.Resources["ToolsMenuPinButtonStyle"],
            Content = new PreparedIcon { Size = 14 },
            Command = this.Preferences.ToggleToolbarButtonCommand,
            CommandParameter = button,
            AllowFocusOnInteraction = false
        };
        // The pin handles pointer input separately from the menu item.
        pin.AddHandler(
            PointerEnteredEvent, new PointerEventHandler((_, _) => VisualStateManager.GoToState(item, "PointerOver", false)), true);
        pin.AddHandler(
            PointerExitedEvent, new PointerEventHandler((_, args) =>
            {
                var point = args.GetCurrentPoint(item).Position;
                if (point.X < 0 || point.X >= item.ActualWidth || point.Y < 0 || point.Y >= item.ActualHeight)
                {
                    VisualStateManager.GoToState(item, "Normal", false);
                }
            }), true);
        AutomationProperties.SetAutomationId(pin, $"ToolsMenuPin{button}");
        AutomationProperties.SetAutomationId(item, $"ToolsMenu{button}");
        item.Template = (ControlTemplate)this.Resources["PinnableToolsMenuItemTemplate"];
        item.Tag = pin;
        item.KeyDown += ToolsMenuItem_KeyDown;
        this._toolsMenuPins.Add((command, pin));
    }

    private static void ToolsMenuItem_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        var item = (MenuFlyoutItem)sender;
        var pin = (Button)item.Tag;
        var towardPin = item.FlowDirection == FlowDirection.RightToLeft ? VirtualKey.Left : VirtualKey.Right;
        var towardItem = towardPin == VirtualKey.Left ? VirtualKey.Right : VirtualKey.Left;
        if (args.Key == towardPin && item.FocusState != FocusState.Unfocused)
        {
            args.Handled = pin.Focus(FocusState.Keyboard);
        }
        else if (args.Key == towardItem && pin.FocusState != FocusState.Unfocused)
        {
            args.Handled = item.Focus(FocusState.Keyboard);
        }
    }

    private void UpdateToolsMenuPins()
    {
        foreach (var (command, pin) in this._toolsMenuPins)
        {
            var label = command.IsVisible
                ? string.Format(AppStrings.Toolbar_UnpinFromToolbarFormat, command.Label)
                : string.Format(AppStrings.Toolbar_PinToToolbarFormat, command.Label);
            ((PreparedIcon)pin.Content).Glyph = command.IsVisible ? "\uE77A" : "\uE718";
            AutomationProperties.SetName(pin, label);
            ToolTipService.SetToolTip(pin, label);
        }
    }
}
