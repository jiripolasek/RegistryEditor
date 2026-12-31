// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;

namespace JPSoftworks.Regedit.ViewModels;

internal sealed partial class SettingsViewModel
{
    private static readonly PreferenceSnapshot Defaults = new AppSettings().CapturePreferences();

    internal bool IsModified(SettingsTarget target) => this.DefaultChange(target) is { } change && !this.Model.IsCurrent(change);

    internal void RestoreDefault(SettingsTarget target)
    {
        if (this.DefaultChange(target) is { } change)
        {
            this.Update(change, change.Key);
        }
    }

    // Build the change against the latest values. A toolbar button or a font field shares storage with other controls.
    private PreferenceChange? DefaultChange(SettingsTarget target) => target switch
    {
        SettingsTarget.AppTheme => Preference.Theme.Set(Defaults.Theme),
        SettingsTarget.AppLanguage => Preference.Language.Set(Defaults.Language),
        SettingsTarget.WindowBackdrop => Preference.Backdrop.Set(Defaults.Backdrop),
        SettingsTarget.IconColor => Preference.IconColor.Set(Defaults.IconColor),
        SettingsTarget.ListSpacing => Preference.ListRowPadding.Set(Defaults.ListRowPadding),
        SettingsTarget.StartupMode => Preference.StartupMode.Set(Defaults.StartupMode),
        SettingsTarget.StartupWorkspace => Preference.StartupWorkspace.Set(Defaults.StartupWorkspace),
        SettingsTarget.NewTabMode => Preference.NewTabMode.Set(Defaults.NewTabMode),
        SettingsTarget.ConfirmCloseMultipleTabs => Preference.ConfirmCloseMultipleTabs.Set(Defaults.ConfirmCloseMultipleTabs),
        SettingsTarget.PanelTabsAtBottom => Preference.PanelTabsAtBottom.Set(Defaults.PanelTabsAtBottom),
        SettingsTarget.AddressText => Preference.AlwaysShowAddressAsText.Set(Defaults.AlwaysShowAddressAsText),
        SettingsTarget.SeparateSearchBox => Preference.ShowSearchBox.Set(Defaults.ShowSearchBox),
        SettingsTarget.BackButton => Preference.ShowBackButton.Set(Defaults.ShowBackButton),
        SettingsTarget.ForwardButton => Preference.ForwardButtonMode.Set(Defaults.ForwardButtonMode),
        SettingsTarget.UpButton => Preference.ShowUpButton.Set(Defaults.ShowUpButton),
        SettingsTarget.RefreshButton => Preference.ShowRefreshButton.Set(Defaults.ShowRefreshButton),
        SettingsTarget.FavoritesBar => Preference.ShowFavoritesBar.Set(Defaults.ShowFavoritesBar),
        SettingsTarget.FavoritesMenu => Preference.OpenFavoritesMenu.Set(Defaults.OpenFavoritesMenu),
        SettingsTarget.FavoritesButton => this.DefaultButton(ToolbarButtons.Favorites),
        SettingsTarget.NotesButton => this.DefaultButton(ToolbarButtons.Notes),
        SettingsTarget.WatchesButton => this.DefaultButton(ToolbarButtons.Watches),
        SettingsTarget.ChangeJournalButton => this.DefaultButton(ToolbarButtons.Journal),
        SettingsTarget.SavedSearchesButton => this.DefaultButton(ToolbarButtons.SavedSearches),
        SettingsTarget.WorkspacesButton => this.DefaultButton(ToolbarButtons.Workspaces),
        SettingsTarget.AgentChatButton => this.DefaultButton(ToolbarButtons.AgentChat),
        SettingsTarget.SidebarButton => this.DefaultButton(ToolbarButtons.Sidebar),
        SettingsTarget.BottomPanelButton => this.DefaultButton(ToolbarButtons.BottomPanel),
        SettingsTarget.AutoSyncTree => Preference.AutoSyncTree.Set(Defaults.AutoSyncTree),
        SettingsTarget.CheckRemoteSubKeys => Preference.CheckRemoteSubKeys.Set(Defaults.CheckRemoteSubKeys),
        SettingsTarget.StatusBar => Preference.ShowStatusBar.Set(Defaults.ShowStatusBar),
        SettingsTarget.ListToolbar => Preference.ShowListToolbar.Set(Defaults.ShowListToolbar),
        SettingsTarget.ShowKeys => Preference.ShowKeysInList.Set(Defaults.ShowKeysInList),
        SettingsTarget.ShowParentKey => Preference.ShowParentKeyInList.Set(Defaults.ShowParentKeyInList),
        SettingsTarget.ValuePreview => Preference.ShowValuePreview.Set(Defaults.ShowValuePreview),
        SettingsTarget.CustomDataFont => Preference.DataFont.Set(Defaults.DataFont),
        SettingsTarget.DataFontFamily when this.Model.DataFont is { } font => Preference.DataFont.Set(
            font with { Family = this.DefaultDataFontFamily }),
        SettingsTarget.DataFontSize when this.Model.DataFont is { } font => Preference.DataFont.Set(
            font with { Size = this.Model.FontSize }),
        SettingsTarget.WebSearchUrl => Preference.WebSearchUrl.Set(Defaults.WebSearchUrl),
        SettingsTarget.EditorLayout => Preference.RegistryFileLayout.Set(Defaults.RegistryFileLayout),
        SettingsTarget.EditorFontFamily => Preference.EditorFont.Set(this.Model.EditorFont with { Family = Defaults.EditorFont.Family }),
        SettingsTarget.EditorFontSize => Preference.EditorFont.Set(this.Model.EditorFont with { Size = Defaults.EditorFont.Size }),
        SettingsTarget.EnableTerminal => Preference.ExperimentalTerminalEnabled.Set(Defaults.ExperimentalTerminalEnabled),
        SettingsTarget.PowerShellPath => Preference.PowerShellPath.Set(Defaults.PowerShellPath),
        SettingsTarget.PowerShellFallback => Preference.OfferWindowsPowerShellFallback.Set(Defaults.OfferWindowsPowerShellFallback),
        SettingsTarget.TerminalFontFamily => Preference.TerminalFontFamily.Set(Defaults.TerminalFontFamily),
        SettingsTarget.TerminalFontSize => Preference.TerminalFontSize.Set(Defaults.TerminalFontSize),
        SettingsTarget.AgentEnterKey => Preference.AgentChatSendOnEnter.Set(Defaults.AgentChatSendOnEnter),
        _ => null
    };

    private PreferenceChange DefaultButton(ToolbarButtons button) =>
        Preference.ToolbarButtons.Set((this.ToolbarButtons & ~button) | (Defaults.ToolbarButtons & button));
}
