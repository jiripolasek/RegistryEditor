// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private readonly List<Section> _sections = [];
    private readonly List<SettingsSearchItem> _searchIndex = [];
    private readonly Dictionary<SettingsTarget, SettingsCard> _editors = [];

    private Item Editor(
        SettingsTarget target,
        SettingsCard card,
        string automationId,
        string keywords = "",
        Control? prerequisite = null,
        string[]? options = null)
    {
        ((ContentPresenter)card.Content).Content = new SettingsEditor(this.ViewModel, automationId, options);
        this._editors.Add(target, card);
        return new Item(
            target, (string)card.Header, card, keywords, prerequisite, Description: card.Description as string, Options: options);
    }

    private void InitializeNavigation(AgentChatStore? agentStore, WindowDialogPresenter dialogs)
    {
        var general = this.AddSection(SettingsTarget.General, AppStrings.Settings_General, this.GeneralSection);
        general.AddGroup(
            SettingsTarget.AppearanceHeading, this.AppearanceHeading,
            this.Editor(
                SettingsTarget.AppTheme, this.AppThemeCard, "ThemeSelector", AppStrings.SettingsSearch_ThemeKeywords,
                options: [AppStrings.SettingsTheme_UseWindowsSetting, AppStrings.SettingsTheme_Light, AppStrings.SettingsTheme_Dark]),
            this.Editor(
                SettingsTarget.AppLanguage, this.AppLanguageCard, "LanguageSelector", AppStrings.SettingsSearch_LanguageKeywords,
                options: this.ViewModel.LanguageNames),
            this.Editor(
                SettingsTarget.WindowBackdrop, this.WindowBackdropCard, "BackdropSelector", AppStrings.SettingsSearch_BackdropKeywords,
                options: [AppStrings.SettingsBackdrop_Mica, AppStrings.SettingsBackdrop_Acrylic]),
            this.Editor(
                SettingsTarget.IconColor, this.IconColorCard, "IconColorSelector", AppStrings.SettingsSearch_IconColorKeywords,
                options: [AppStrings.SettingsIconColor_SystemAccent, AppStrings.SettingsIconColor_FluentBlue, AppStrings.SettingsIconColor_Monochrome]),
            this.Editor(
                SettingsTarget.ListSpacing, this.ListSpacingCard, "ListSpacingSlider",
                $"{AppStrings.SettingsSearch_SpacingKeywords} {AppStrings.Settings_RegistryBrowser} {AppStrings.Settings_RegistryList}"));
        general.AddGroup(
            SettingsTarget.WindowsAndTabsHeading, this.WindowsAndTabsHeading,
            this.Editor(
                SettingsTarget.StartupMode, this.StartupModeCard, "StartupModeSelector", AppStrings.SettingsSearch_StartupKeywords,
                options: [AppStrings.SettingsStartup_RestorePreviousTabs, AppStrings.SettingsStartup_StartAtComputer,
                    AppStrings.SettingsStartup_OpenWorkspace]),
            this.Editor(
                SettingsTarget.StartupWorkspace, this.StartupWorkspaceCard, "StartupWorkspaceSelector",
                AppStrings.SettingsStartup_OpenWorkspace, this.StartupModeCard) with
            {
                Description = AppStrings.Settings_StartupWorkspaceDescription
            },
            this.Editor(
                SettingsTarget.NewTabMode, this.NewTabModeCard, "NewTabModeSelector",
                options: [AppStrings.SettingsNewTabs_CurrentLocation, AppStrings.SettingsNewTabs_Computer]),
            this.Editor(
                SettingsTarget.ConfirmCloseMultipleTabs, this.ConfirmCloseMultipleTabsCard, "ConfirmCloseMultipleTabsSwitch",
                AppStrings.SettingsSearch_CloseKeywords),
            this.Editor(SettingsTarget.PanelTabsAtBottom, this.PanelTabsAtBottomCard, "PanelTabsAtBottomSwitch"));
        this.AddWindowsIntegration(general);

        var toolbar = this.AddSection(SettingsTarget.Toolbar, AppStrings.Settings_Toolbar, this.ToolbarSection);
        toolbar.AddGroup(
            SettingsTarget.AddressAndSearchHeading, this.AddressAndSearchHeading,
            this.Editor(SettingsTarget.AddressText, this.AddressTextCard, "AddressTextSwitch", AppStrings.SettingsSearch_AddressKeywords),
            this.Editor(
                SettingsTarget.SeparateSearchBox, this.SeparateSearchBoxCard, "ShowSearchBoxSwitch",
                AppStrings.SettingsSearch_SearchKeywords));
        toolbar.AddGroup(
            SettingsTarget.NavigationButtonsHeading, this.NavigationButtonsHeading,
            this.Editor(SettingsTarget.BackButton, this.BackButtonCard, "ToolbarBackOption"), this.Editor(
                SettingsTarget.ForwardButton, this.ForwardButtonCard, "ToolbarForwardOption", options:
                [
                    AppStrings.SettingsForwardButton_Always, AppStrings.SettingsForwardButton_WhenAvailable,
                    AppStrings.SettingsForwardButton_Never
                ]), this.Editor(SettingsTarget.UpButton, this.UpButtonCard, "ToolbarUpOption"),
            this.Editor(SettingsTarget.RefreshButton, this.RefreshButtonCard, "ToolbarRefreshOption"));
        toolbar.AddGroup(
            SettingsTarget.FavoritesHeading, this.FavoritesHeading,
            this.Editor(
                SettingsTarget.FavoritesBar, this.FavoritesBarCard, "FavoritesBarOption", AppStrings.SettingsSearch_FavoritesKeywords),
            this.Editor(SettingsTarget.FavoritesButton, this.FavoritesButtonCard, "ToolbarFavoritesOption"),
            this.Editor(SettingsTarget.FavoritesMenu, this.FavoritesMenuCard, "FavoritesMenuOption"));
        toolbar.AddGroup(
            SettingsTarget.ToolButtonsHeading, this.ToolButtonsHeading,
            this.Editor(SettingsTarget.NotesButton, this.NotesButtonCard, "ToolbarNotesOption"),
            this.Editor(SettingsTarget.WatchesButton, this.WatchesButtonCard, "ToolbarWatchesOption"),
            this.Editor(SettingsTarget.ChangeJournalButton, this.ChangeJournalButtonCard, "ToolbarJournalOption"),
            this.Editor(SettingsTarget.SavedSearchesButton, this.SavedSearchesButtonCard, "ToolbarSavedSearchesOption"),
            this.Editor(SettingsTarget.WorkspacesButton, this.WorkspacesButtonCard, "ToolbarWorkspacesOption"),
            this.Editor(SettingsTarget.AgentChatButton, this.AgentChatButtonCard, "ToolbarAgentChatOption"),
            this.Editor(SettingsTarget.SidebarButton, this.SidebarButtonCard, "ToolbarSidebarOption"),
            this.Editor(SettingsTarget.BottomPanelButton, this.BottomPanelButtonCard, "ToolbarBottomPanelOption"));

        var registry = this.AddSection(SettingsTarget.RegistryView, AppStrings.Settings_RegistryBrowser, this.RegistrySection);
        registry.AddGroup(
            SettingsTarget.NavigationHeading, this.NavigationHeading,
            this.Editor(SettingsTarget.AutoSyncTree, this.AutoSyncTreeCard, "AutoSyncTreeSwitch", AppStrings.SettingsSearch_TreeKeywords),
            this.Editor(
                SettingsTarget.CheckRemoteSubKeys, this.CheckRemoteSubKeysCard, "CheckRemoteSubKeysSwitch",
                AppStrings.SettingsSearch_RemoteTreeKeywords),
            this.Editor(SettingsTarget.StatusBar, this.StatusBarCard, "StatusBarSwitch"));
        registry.AddGroup(
            SettingsTarget.RegistryListHeading, this.RegistryListHeading,
            this.Editor(SettingsTarget.ListToolbar, this.ListToolbarCard, "ListToolbarSwitch", AppStrings.RegistryFilter_Filter),
            this.Editor(SettingsTarget.ShowKeys, this.ShowKeysCard, "ShowKeysSwitch"),
            this.Editor(SettingsTarget.ShowParentKey, this.ShowParentKeyCard, "ParentKeySwitch", prerequisite: this.ShowKeysCard),
            this.Editor(
                SettingsTarget.ValuePreview, this.ValuePreviewCard, "ValuePreviewSwitch", AppStrings.SettingsSearch_PreviewKeywords));
        // Register the second placement for navigation only. General owns the search result and Reset action.
        registry.Items.Add(this.Editor(SettingsTarget.RegistryListSpacing, this.RegistryListSpacingCard, "RegistryListSpacingSlider"));
        registry.AddGroup(
            SettingsTarget.DataColumnFontHeading, this.DataColumnFontHeading,
            this.Editor(
                SettingsTarget.CustomDataFont, this.CustomDataFontCard, "CustomDataFontSwitch", AppStrings.SettingsSearch_DataFontKeywords),
            new(
                SettingsTarget.DataFontFamily, AppStrings.Settings_FontFamily, this.DataFontSelector,
                AppStrings.SettingsSearch_DataFontKeywords, this.CustomDataFontCard),
            new(
                SettingsTarget.DataFontSize, AppStrings.Settings_FontSize, this.DataFontSizeBox, AppStrings.SettingsSearch_DataFontKeywords,
                this.CustomDataFontCard));
        registry.AddGroup(
            SettingsTarget.WebSearchHeading, this.WebSearchHeading,
            new(
                SettingsTarget.WebSearch, AppStrings.Settings_SearchProvider, this.WebSearchExpander, AppStrings.SettingsSearch_WebKeywords,
                Expander: this.WebSearchExpander, Description: this.WebSearchExpander.Description as string),
            new(
                SettingsTarget.WebSearchUrl, AppStrings.Settings_WebSearchURL, this.WebSearchUrlBox,
                $"{AppStrings.SettingsSearch_WebKeywords} {AppStrings.Settings_SearchProvider}", Expander: this.WebSearchExpander,
                Description: this.WebSearchUrlCard.Description as string));

        var editor = this.AddSection(SettingsTarget.FileEditor, AppStrings.Settings_RegistryFileEditor, this.EditorSection);
        editor.AddGroup(
            SettingsTarget.RegistryFileEditorHeading, this.RegistryFileEditorHeading, this.Editor(
                SettingsTarget.EditorLayout, this.EditorLayoutCard, "EditorLayoutSelector", AppStrings.SettingsSearch_EditorKeywords,
                options:
                [
                    AppStrings.RegistryFileLayout_EditorOnly, AppStrings.RegistryFileLayout_EditorAndPreview,
                    AppStrings.RegistryFileLayout_PreviewOnly, AppStrings.RegistryFileGrouping_AllChanges
                ]), new(SettingsTarget.EditorFontFamily, AppStrings.Settings_FontFamily, this.EditorFontSelector),
            new(
                SettingsTarget.EditorFontSize, AppStrings.Settings_FontSize, this.EditorFontSizeBox,
                Description: this.EditorFontSizeCard.Description as string));

        var terminal = this.AddSection(SettingsTarget.Terminal, AppStrings.Settings_Terminal, this.TerminalSection);
        terminal.AddGroup(
            SettingsTarget.PowerShellHeading, this.PowerShellHeading,
            new(
                SettingsTarget.EnableTerminal, AppStrings.Settings_EnableExperimentalTerminal, this.ExperimentalTerminalSwitch,
                AppStrings.SettingsSearch_TerminalKeywords, Description: this.EnableTerminalCard.Description as string),
            new(
                SettingsTarget.PowerShellPath, AppStrings.Settings_PowerShell7Executable, this.PowerShellPathBox,
                AppStrings.SettingsSearch_TerminalKeywords, Description: this.PowerShellPathCard.Description as string),
            this.Editor(
                SettingsTarget.PowerShellFallback, this.PowerShellFallbackCard, "PowerShellFallbackSwitch",
                AppStrings.SettingsSearch_TerminalKeywords));
        terminal.AddGroup(
            SettingsTarget.TerminalAppearanceHeading, this.TerminalAppearanceHeading,
            new(
                SettingsTarget.TerminalFontFamily, AppStrings.Settings_FontFamily, this.TerminalFontSelector,
                AppStrings.SettingsSearch_TerminalKeywords),
            new(
                SettingsTarget.TerminalFontSize, AppStrings.Settings_FontSize, this.TerminalFontSizeBox,
                AppStrings.SettingsSearch_TerminalKeywords, Description: this.TerminalFontSizeCard.Description as string));

        if (agentStore is not null)
        {
            var agents = this.AddSection(SettingsTarget.Agents, AppStrings.Settings_Agents, this.AgentSettingsSection);
            this.AddAgentSettings(agentStore, dialogs, agents);
        }

        var help = this.AddSection(SettingsTarget.Help, AppStrings.Settings_HelpAndAbout, this.HelpSection);
        help.Add(
            new SettingsSearchItem(help.Target, help.Title, "", "") { IsHeading = true },
            new(
                SettingsTarget.ShortcutsButton, AppStrings.Settings_KeyboardShortcuts, this.KeyboardShortcutsButton,
                AppStrings.SettingsSearch_ShortcutsKeywords, Description: this.ShortcutsButtonCard.Description as string),
            new(
                SettingsTarget.Logs, AppStrings.Settings_Logs, this.OpenLogsFolderButton, AppStrings.Settings_OpenLogsFolder,
                Description: this.LogsCard.Description as string),
            new(
                SettingsTarget.JournalRecovery, AppStrings.Settings_JournalRecovery, this.JournalRecoveryCard,
                Description: this.JournalRecoveryCard.Description as string),
            new(
                SettingsTarget.About, AppStrings.AppTitle_ModernRegistryEditor, this.AboutExpander, AppStrings.SettingsSearch_AboutKeywords,
                Expander: this.AboutExpander),
            new(SettingsTarget.GitHub, AppStrings.Settings_GitHub, this.GitHubLink, Expander: this.AboutExpander),
            new(SettingsTarget.Homepage, AppStrings.Settings_Homepage, this.HomepageLink, Expander: this.AboutExpander));

        this.SelectSection(general);
    }

    private void AddWindowsIntegration(Section general)
    {
        var integration = WindowsIntegration.Read();
        this.DefaultAppsLink.NavigateUri = integration.DefaultAppsUri;
        var files = new Item(
            SettingsTarget.RegistryFileDefault, AppStrings.Settings_RegistryFileDefault, this.DefaultAppsLink,
            AppStrings.Settings_OpenDefaultApps, Description: AppStrings.Settings_RegistryFileDefaultDescription);
        if (integration.InstalledForAllUsers)
        {
            this.InstallerLink.Visibility = Visibility.Collapsed;
            this.InstallationCard.Header = AppStrings.Settings_InstalledForAllUsers;
            this.InstallationCard.Description = AppStrings.Settings_InstalledForAllUsersDescription;
            general.AddGroup(
                SettingsTarget.WindowsIntegrationHeading, this.WindowsIntegrationHeading, files,
                new(SettingsTarget.Installation, AppStrings.Settings_InstalledForAllUsers, this.UserGuideLink,
                    AppStrings.Settings_UserGuide, Description: AppStrings.Settings_InstalledForAllUsersDescription));
            return;
        }

        general.AddGroup(
            SettingsTarget.WindowsIntegrationHeading, this.WindowsIntegrationHeading, files,
            new(SettingsTarget.Installation, AppStrings.Settings_InstallForAllUsers, this.InstallerLink,
                AppStrings.Settings_GetInstaller, Description: AppStrings.Settings_InstallForAllUsersDescription),
            new(SettingsTarget.UserGuide, AppStrings.Settings_UserGuide, this.UserGuideLink, "regedit.exe"));
    }

    private Section AddSection(SettingsTarget target, string title, StackPanel panel)
    {
        var section = new Section(target, title, panel, this._searchIndex);
        this._searchIndex.Add(new SettingsSearchItem(target, title, AppStrings.Settings_Title, ""));
        this._sections.Add(section);
        var label = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        var item = new ListViewItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
                Children = { SettingsIcons.Create(target), label }
            }
        };
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetAutomationId(item, $"SettingsSection{target}");
        this.SectionList.Items.Add(item);
        this.SectionPicker.Items.Add(title);
        return section;
    }

    private sealed record Item(
        SettingsTarget Target,
        string Title,
        Control Control,
        string Keywords = "",
        Control? Prerequisite = null,
        SettingsExpander? Expander = null,
        TextBlock? Heading = null,
        string? Description = null,
        string[]? Options = null);

    private sealed class Section(SettingsTarget target, string title, StackPanel panel, List<SettingsSearchItem> index)
    {
        public SettingsTarget Target { get; } = target;

        public string Title { get; } = title;

        public StackPanel Panel { get; } = panel;

        public double Offset { get; set; }

        public List<Item> Items { get; } = [];

        public void AddGroup(SettingsTarget headingTarget, TextBlock heading, params Item[] items)
        {
            // A heading scrolls into view while keyboard focus goes to the first control in its group.
            var first = items[0];
            this.Items.Add(new Item(headingTarget, heading.Text, first.Expander ?? first.Control, Heading: heading));
            var group = new SettingsSearchItem(headingTarget, heading.Text, this.Title, "") { IsHeading = true };
            index.Add(group);
            this.Add(group, items);
        }

        public void Add(SettingsSearchItem group, params Item[] items)
        {
            var location = group.HeadingLabel;
            var controls = new Dictionary<Control, SettingsSearchItem>();
            foreach (var item in items)
            {
                this.Items.Add(item);
                var destination = item.Target == SettingsTarget.ShortcutsButton ? SettingsTarget.KeyboardShortcuts : item.Target;
                var result = new SettingsSearchItem(destination, item.Title, location, item.Keywords, item.Description, item.Options)
                {
                    Group = group, Prerequisite = item.Prerequisite is null ? null : controls[item.Prerequisite]
                };
                controls[item.Control] = result;
                index.Add(result);
            }
        }
    }
}
