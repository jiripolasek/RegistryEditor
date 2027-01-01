// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Immutable;
using JPSoftworks.Regedit.Models.Lists;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.Persistence;

/// <summary>Preference values that can cross the UI and writer threads without sharing a mutable profile.</summary>
internal sealed record PreferenceSnapshot
{
    internal string Theme { get; init; }

    internal string? Language { get; init; }

    internal string Backdrop { get; init; }

    internal IconColorMode IconColor { get; init; }

    internal string WebSearchUrl { get; init; }

    internal string FontFamily { get; init; }

    internal double FontSize { get; init; }

    internal double ListRowPadding { get; init; }

    internal RegistryFont? DataFont { get; init; }

    internal RegistryFont EditorFont { get; init; }

    internal RegistryFileLayout RegistryFileLayout { get; init; }

    internal string PowerShellPath { get; init; }

    internal bool OfferWindowsPowerShellFallback { get; init; }

    internal bool ExperimentalTerminalEnabled { get; init; }

    internal string TerminalFontFamily { get; init; }

    internal int TerminalFontSize { get; init; }

    internal bool ShowListToolbar { get; init; }

    internal bool PanelTabsAtBottom { get; init; }

    internal StartupMode StartupMode { get; init; }

    internal string? StartupWorkspace { get; init; }

    internal NewTabMode NewTabMode { get; init; }

    internal bool ConfirmCloseMultipleTabs { get; init; }

    internal ImmutableArray<string> DismissedRegeditOverrides { get; init; }

    internal bool AgentChatSendOnEnter { get; init; }

    internal AgentChatShortcut? AgentChatShortcut { get; init; }

    internal bool ShowBackButton { get; init; }

    internal ForwardButtonMode ForwardButtonMode { get; init; }

    internal bool ShowUpButton { get; init; }

    internal bool ShowRefreshButton { get; init; }

    internal bool ShowSearchBox { get; init; }

    internal ToolbarButtons ToolbarButtons { get; init; }

    internal bool ShowFavoritesBar { get; init; }

    internal bool OpenFavoritesMenu { get; init; }

    internal ImmutableArray<RegistrySortColumn> ListColumns { get; init; }

    internal bool ShowStatusBar { get; init; }

    internal bool AlwaysShowAddressAsText { get; init; }

    internal bool ShowKeysInList { get; init; }

    internal bool ShowParentKeyInList { get; init; }

    internal bool AutoSyncTree { get; init; }

    internal bool CheckRemoteSubKeys { get; init; }

    internal bool ShowValuePreview { get; init; }

    internal ImmutableDictionary<string, ColumnLayout> ColumnLayouts { get; init; }

    internal PreferenceSnapshot(AppSettings settings)
    {
        this.Theme = settings.Theme;
        this.Language = settings.Language;
        this.Backdrop = settings.Backdrop;
        this.IconColor = settings.IconColor;
        this.WebSearchUrl = settings.WebSearchUrl;
        this.FontFamily = settings.FontFamily;
        this.FontSize = settings.FontSize;
        this.ListRowPadding = settings.ListRowPadding;
        this.DataFont = settings.DataFont;
        this.EditorFont = settings.EditorFont;
        this.RegistryFileLayout = settings.RegistryFileLayout;
        this.PowerShellPath = settings.PowerShellPath;
        this.OfferWindowsPowerShellFallback = settings.OfferWindowsPowerShellFallback;
        this.ExperimentalTerminalEnabled = settings.ExperimentalTerminalEnabled;
        this.TerminalFontFamily = settings.TerminalFontFamily;
        this.TerminalFontSize = settings.TerminalFontSize;
        this.ShowListToolbar = settings.ShowListToolbar;
        this.PanelTabsAtBottom = settings.PanelTabsAtBottom;
        this.StartupMode = settings.StartupMode;
        this.StartupWorkspace = settings.StartupWorkspace;
        this.NewTabMode = settings.NewTabMode;
        this.ConfirmCloseMultipleTabs = settings.ConfirmCloseMultipleTabs;
        this.DismissedRegeditOverrides = settings.DismissedRegeditOverrides.ToImmutableArray();
        this.AgentChatSendOnEnter = settings.AgentChatSendOnEnter;
        this.AgentChatShortcut = settings.AgentChatShortcut;
        this.ShowBackButton = settings.ShowBackButton;
        this.ForwardButtonMode = settings.ForwardButtonMode;
        this.ShowUpButton = settings.ShowUpButton;
        this.ShowRefreshButton = settings.ShowRefreshButton;
        this.ShowSearchBox = settings.ShowSearchBox;
        this.ToolbarButtons = settings.ToolbarButtons;
        this.ShowFavoritesBar = settings.ShowFavoritesBar;
        this.OpenFavoritesMenu = settings.OpenFavoritesMenu;
        this.ListColumns = settings.ListColumns.ToImmutableArray();
        this.ShowStatusBar = settings.ShowStatusBar;
        this.AlwaysShowAddressAsText = settings.AlwaysShowAddressAsText;
        this.ShowKeysInList = settings.ShowKeysInList;
        this.ShowParentKeyInList = settings.ShowParentKeyInList;
        this.AutoSyncTree = settings.AutoSyncTree;
        this.CheckRemoteSubKeys = settings.CheckRemoteSubKeys;
        this.ShowValuePreview = settings.ShowValuePreview;
        this.ColumnLayouts = settings.ColumnLayouts.ToImmutableDictionary(
            pair => pair.Key, pair => pair.Value with { Columns = pair.Value.Columns.ToImmutableArray() }, StringComparer.Ordinal);
    }

    internal void CopyTo(AppSettings settings)
    {
        settings.Theme = this.Theme;
        settings.Language = this.Language;
        settings.Backdrop = this.Backdrop;
        settings.IconColor = this.IconColor;
        settings.WebSearchUrl = this.WebSearchUrl;
        settings.FontFamily = this.FontFamily;
        settings.FontSize = this.FontSize;
        settings.ListRowPadding = this.ListRowPadding;
        settings.DataFont = this.DataFont;
        settings.EditorFont = this.EditorFont;
        settings.RegistryFileLayout = this.RegistryFileLayout;
        settings.PowerShellPath = this.PowerShellPath;
        settings.OfferWindowsPowerShellFallback = this.OfferWindowsPowerShellFallback;
        settings.ExperimentalTerminalEnabled = this.ExperimentalTerminalEnabled;
        settings.TerminalFontFamily = this.TerminalFontFamily;
        settings.TerminalFontSize = this.TerminalFontSize;
        settings.ShowListToolbar = this.ShowListToolbar;
        settings.PanelTabsAtBottom = this.PanelTabsAtBottom;
        settings.StartupMode = this.StartupMode;
        settings.StartupWorkspace = this.StartupWorkspace;
        settings.NewTabMode = this.NewTabMode;
        settings.ConfirmCloseMultipleTabs = this.ConfirmCloseMultipleTabs;
        settings.DismissedRegeditOverrides = this.DismissedRegeditOverrides.ToArray();
        settings.AgentChatSendOnEnter = this.AgentChatSendOnEnter;
        settings.AgentChatShortcut = this.AgentChatShortcut;
        settings.ShowBackButton = this.ShowBackButton;
        settings.ForwardButtonMode = this.ForwardButtonMode;
        settings.ShowUpButton = this.ShowUpButton;
        settings.ShowRefreshButton = this.ShowRefreshButton;
        settings.ShowSearchBox = this.ShowSearchBox;
        settings.ToolbarButtons = this.ToolbarButtons;
        settings.ShowFavoritesBar = this.ShowFavoritesBar;
        settings.OpenFavoritesMenu = this.OpenFavoritesMenu;
        settings.ListColumns = this.ListColumns.ToArray();
        settings.ShowStatusBar = this.ShowStatusBar;
        settings.AlwaysShowAddressAsText = this.AlwaysShowAddressAsText;
        settings.ShowKeysInList = this.ShowKeysInList;
        settings.ShowParentKeyInList = this.ShowParentKeyInList;
        settings.AutoSyncTree = this.AutoSyncTree;
        settings.CheckRemoteSubKeys = this.CheckRemoteSubKeys;
        settings.ShowValuePreview = this.ShowValuePreview;
        settings.ColumnLayouts = this.ColumnLayouts;
    }

    internal PreferenceSnapshot Validate()
    {
        if (this.Theme is not ("Default" or "Light" or "Dark"))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidTheme);
        }

        if (this.Language is not null && AppLanguages.Find(this.Language)?.Name != this.Language)
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidLanguage);
        }

        if (!Enum.IsDefined(this.IconColor))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidIconColor);
        }

        if (this.Backdrop is not ("Mica" or "Acrylic"))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidBackdrop);
        }

        if (string.IsNullOrWhiteSpace(this.FontFamily) || !double.IsFinite(this.FontSize) || this.FontSize is < 8 or > 32)
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidFont);
        }

        if (this.DataFont is { } dataFont)
        {
            if (string.IsNullOrWhiteSpace(dataFont.Family) || !double.IsFinite(dataFont.Size) || dataFont.Size is < 8 or > 32)
            {
                throw new ArgumentException(AppStrings.Preferences_InvalidDataFont);
            }
        }

        if (!Enum.IsDefined(this.RegistryFileLayout))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidEditorLayout);
        }

        if (this.EditorFont is not { } editorFont
            || string.IsNullOrWhiteSpace(editorFont.Family)
            || !double.IsFinite(editorFont.Size)
            || editorFont.Size is < 8 or > 32)
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidEditorFont);
        }

        if (string.IsNullOrWhiteSpace(this.TerminalFontFamily) || this.TerminalFontSize is < 8 or > 32)
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidTerminalFont);
        }

        if (!double.IsFinite(this.ListRowPadding) || this.ListRowPadding is < 0 or > 10)
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidListSpacing);
        }

        if ((this.ToolbarButtons & ~ToolbarButtons.All) != 0)
        {
            throw new ArgumentException(AppStrings.Preferences_UnsupportedToolbarButtons);
        }

        if (!Enum.IsDefined(this.StartupMode))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidStartupMode);
        }

        if (!Enum.IsDefined(this.NewTabMode))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidNewTabMode);
        }

        if (!Enum.IsDefined(this.ForwardButtonMode))
        {
            throw new ArgumentException(AppStrings.Preferences_InvalidForwardButton);
        }

        if (this.AgentChatShortcut?.ValidationError() is { } error)
        {
            throw new ArgumentException(error);
        }

        return this with
        {
            DataFont = this.DataFont is { } font ? font with { Family = font.Family.Trim() } : null,
            EditorFont = editorFont with { Family = editorFont.Family.Trim() },
            FontFamily = this.FontFamily.Trim(),
            PowerShellPath = this.PowerShellPath.Trim(),
            TerminalFontFamily = this.TerminalFontFamily.Trim(),
            WebSearchUrl = RegistryWebSearch.ValidateTemplate(this.WebSearchUrl)
        };
    }
}
