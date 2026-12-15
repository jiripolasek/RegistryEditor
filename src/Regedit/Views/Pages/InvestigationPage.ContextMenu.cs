// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class InvestigationPage
{
    private MenuFlyout CreateResultMenu()
    {
        var menu = new MenuFlyout();
        if (this.Search is { } search)
        {
            menu.Items.Add(
                new MenuFlyoutItem
                {
                    Text = AppStrings.OpenResult,
                    Command = search.OpenCommand,
                    Icon = new FontIcon { Glyph = SymbolGlyphs.Get(Symbol.Forward) },
                    KeyboardAcceleratorTextOverride = "Enter"
                });
            menu.Items.Add(
                new MenuFlyoutItem
                {
                    Text = AppStrings.OpenInNewTab,
                    Command = search.OpenNewTabCommand,
                    Icon = new IconSourceElement { IconSource = (IconSource)Application.Current.Resources["OpenInNewTabIcon"] }
                });
        }

        ListContextMenu.Add(
            menu, AppStrings.ShowDetails, () =>
            {
                this._detailsExpanded = true;
                this._detailsCollapsed = false;
                this.ShowSelection(this.ViewModel.Selected);
                this.Details.FocusComparison();
            }, this.ViewModel.Selected.Count == 1, icon: Symbol.View, shortcut: this.IsWide ? null : "Alt+P");
        if (this.ViewModel.Selected is [{ Source: RegistrySearchMatch { Value: { } value } }])
        {
            ListContextMenu.Add(menu, AppStrings.InspectValue, () => this.InspectValue(value), icon: Symbol.View);
        }
        else if (this.Search is { } previewSearch
                 && this.ViewModel.Selected is [{ Source: RegistrySearchMatch { ValuePreview: not null } }])
        {
            menu.Items.Add(
                new MenuFlyoutItem
                {
                    Text = InspectCurrentValueLabel,
                    Command = previewSearch.InspectCurrentValueCommand,
                    Icon = new FontIcon { Glyph = SymbolGlyphs.Get(Symbol.View) }
                });
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = this.ViewModel.Selected.Any(row => row.Source is RegistrySearchMatch { IsAnomaly: true } match
                                                          && row.Path != match.Location.Address)
                    ? AppStrings.CopyDisplayedPath
                    : AppStrings.CopyPath,
                Command = this.ViewModel.CopyPathsCommand,
                Icon = new FontIcon { Glyph = "\uE62F" }
            });
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.CopyResults,
                Command = this.ViewModel.CopyResultsCommand,
                Icon = new FontIcon { Glyph = SymbolGlyphs.Get(Symbol.Copy) }
            });
        menu.Items.Add(new MenuFlyoutSeparator());
        ListContextMenu.Add(
            menu, AppStrings.SelectAll, () => this.Results.SelectAll(), this.ViewModel.DisplayRows.Count > 0, icon: Symbol.SelectAll,
            shortcut: "Ctrl+A");
        return menu;
    }
}
