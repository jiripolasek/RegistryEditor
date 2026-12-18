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

    private void InitializeNavigation(AgentChatStore? agentStore, WindowDialogPresenter dialogs)
    {
        var general = this.AddSection(SettingsTarget.General, AppStrings.SettingsGeneral, this.GeneralSection);
        general.AddGroup(
            SettingsTarget.AppearanceHeading, this.AppearanceHeading,
            new(SettingsTarget.AppTheme, AppStrings.AppTheme, this.ThemeSelector, AppStrings.SettingsThemeKeywords),
            new(
                SettingsTarget.AppLanguage, AppStrings.AppLanguage, this.LanguageSelector,
                $"{AppStrings.SettingsLanguageKeywords} {string.Join(' ', this.ViewModel.LanguageNames)}"),
            new(SettingsTarget.WindowBackdrop, AppStrings.WindowBackdrop, this.BackdropSelector, AppStrings.SettingsBackdropKeywords),
            new(SettingsTarget.ListSpacing, AppStrings.ListSpacing, this.ListSpacingSlider, AppStrings.SettingsSpacingKeywords));
        general.AddGroup(
            SettingsTarget.WindowsAndTabsHeading, this.WindowsAndTabsHeading,
            new(
                SettingsTarget.ConfirmCloseMultipleTabs, AppStrings.SettingsAskBeforeClosingWindowMultiple,
                this.ConfirmCloseMultipleTabsSwitch, AppStrings.SettingsCloseKeywords),
            new(SettingsTarget.PanelTabsAtBottom, AppStrings.PanelTabsAtBottom, this.PanelTabsAtBottomSwitch));

        var toolbar = this.AddSection(SettingsTarget.Toolbar, AppStrings.SettingsToolbar, this.ToolbarSection);
        toolbar.AddGroup(
            SettingsTarget.AddressAndSearchHeading, this.AddressAndSearchHeading,
            new(SettingsTarget.AddressText, AppStrings.AlwaysShowAddressAsText, this.AddressTextSwitch, AppStrings.SettingsAddressKeywords),
            new(
                SettingsTarget.SeparateSearchBox, AppStrings.SeparateSearchBox, this.ShowSearchBoxSwitch,
                AppStrings.SettingsSearchKeywords));
        toolbar.AddGroup(
            SettingsTarget.NavigationButtonsHeading, this.NavigationButtonsHeading,
            new(SettingsTarget.BackButton, AppStrings.Back, this.ToolbarBackOption),
            new(SettingsTarget.ForwardButton, AppStrings.Forward, this.ToolbarForwardOption, AppStrings.WhenAvailable),
            new(SettingsTarget.UpButton, AppStrings.Up, this.ToolbarUpOption),
            new(SettingsTarget.RefreshButton, AppStrings.Refresh, this.ToolbarRefreshOption));
        toolbar.AddGroup(
            SettingsTarget.FavoritesHeading, this.FavoritesHeading,
            new(SettingsTarget.FavoritesBar, AppStrings.FavoritesBar, this.FavoritesBarOption, AppStrings.SettingsFavoritesKeywords),
            new(SettingsTarget.FavoritesButton, AppStrings.SettingsFavoritesButton, this.ToolbarFavoritesOption),
            new(SettingsTarget.FavoritesMenu, AppStrings.FavoritesDropdownMenu, this.FavoritesMenuOption));
        toolbar.AddGroup(
            SettingsTarget.ToolButtonsHeading, this.ToolButtonsHeading,
            new(SettingsTarget.NotesButton, AppStrings.Notes, this.ToolbarNotesOption),
            new(SettingsTarget.WatchesButton, AppStrings.Watches, this.ToolbarWatchesOption),
            new(SettingsTarget.ChangeJournalButton, AppStrings.ChangeJournal, this.ToolbarJournalOption),
            new(SettingsTarget.SavedSearchesButton, AppStrings.SavedSearches, this.ToolbarSavedSearchesOption),
            new(SettingsTarget.WorkspacesButton, AppStrings.Workspaces, this.ToolbarWorkspacesOption),
            new(SettingsTarget.AgentChatButton, AppStrings.AgentChat, this.ToolbarAgentChatOption),
            new(SettingsTarget.SidebarButton, AppStrings.RightSidebar, this.ToolbarSidebarOption),
            new(SettingsTarget.BottomPanelButton, AppStrings.BottomPanel, this.ToolbarBottomPanelOption));

        var registry = this.AddSection(SettingsTarget.RegistryView, AppStrings.SettingsRegistryBrowser, this.RegistrySection);
        registry.AddGroup(
            SettingsTarget.NavigationHeading, this.NavigationHeading,
            new(SettingsTarget.AutoSyncTree, AppStrings.AutomaticallySyncTree, this.AutoSyncTreeSwitch, AppStrings.SettingsTreeKeywords),
            new(SettingsTarget.StatusBar, AppStrings.StatusBar, this.StatusBarSwitch));
        registry.AddGroup(
            SettingsTarget.RegistryListHeading, this.RegistryListHeading,
            new(SettingsTarget.ListToolbar, AppStrings.ListToolbar, this.ListToolbarSwitch, AppStrings.Filter),
            new(SettingsTarget.ShowKeys, AppStrings.ShowKeysInList, this.ShowKeysSwitch),
            new(SettingsTarget.ShowParentKey, AppStrings.ShowParentKey, this.ParentKeySwitch, Prerequisite: this.ShowKeysSwitch),
            new(SettingsTarget.ValuePreview, AppStrings.BrowserValuePreview, this.ValuePreviewSwitch, AppStrings.SettingsPreviewKeywords));
        registry.AddGroup(
            SettingsTarget.DataColumnFontHeading, this.DataColumnFontHeading,
            new(SettingsTarget.CustomDataFont, AppStrings.UseACustomFont, this.CustomDataFontSwitch, AppStrings.SettingsDataFontKeywords),
            new(
                SettingsTarget.DataFontFamily, AppStrings.FontFamily, this.DataFontSelector, AppStrings.SettingsDataFontKeywords,
                this.CustomDataFontSwitch),
            new(
                SettingsTarget.DataFontSize, AppStrings.FontSize, this.DataFontSizeBox, AppStrings.SettingsDataFontKeywords,
                this.CustomDataFontSwitch));
        registry.AddGroup(
            SettingsTarget.WebSearchHeading, this.WebSearchHeading,
            new(
                SettingsTarget.WebSearch, AppStrings.SettingsSearchProvider, this.WebSearchExpander, AppStrings.SettingsWebKeywords,
                Expander: this.WebSearchExpander),
            new(SettingsTarget.WebSearchUrl, AppStrings.WebSearchURL, this.WebSearchUrlBox, Expander: this.WebSearchExpander));

        var editor = this.AddSection(SettingsTarget.FileEditor, AppStrings.RegistryFileEditor, this.EditorSection);
        editor.AddGroup(
            SettingsTarget.RegistryFileEditorHeading, this.RegistryFileEditorHeading,
            new(SettingsTarget.EditorLayout, AppStrings.DefaultView, this.EditorLayoutSelector, AppStrings.SettingsEditorKeywords),
            new(SettingsTarget.EditorFontFamily, AppStrings.FontFamily, this.EditorFontSelector),
            new(SettingsTarget.EditorFontSize, AppStrings.FontSize, this.EditorFontSizeBox));

        var terminal = this.AddSection(SettingsTarget.Terminal, AppStrings.Terminal, this.TerminalSection);
        terminal.AddGroup(
            SettingsTarget.PowerShellHeading, this.PowerShellHeading,
            new(
                SettingsTarget.EnableTerminal, AppStrings.EnableExperimentalTerminal, this.ExperimentalTerminalSwitch,
                AppStrings.SettingsTerminalKeywords),
            new(
                SettingsTarget.PowerShellPath, AppStrings.PowerShell7Executable, this.PowerShellPathBox,
                AppStrings.SettingsTerminalKeywords),
            new(
                SettingsTarget.PowerShellFallback, AppStrings.OfferWindowsPowerShell51, this.PowerShellFallbackSwitch,
                AppStrings.SettingsTerminalKeywords));
        terminal.AddGroup(
            SettingsTarget.TerminalAppearanceHeading, this.TerminalAppearanceHeading,
            new(SettingsTarget.TerminalFontFamily, AppStrings.FontFamily, this.TerminalFontSelector, AppStrings.SettingsTerminalKeywords),
            new(SettingsTarget.TerminalFontSize, AppStrings.FontSize, this.TerminalFontSizeBox, AppStrings.SettingsTerminalKeywords));

        if (agentStore is not null)
        {
            var agents = this.AddSection(SettingsTarget.Agents, AppStrings.Agents, this.AgentSettingsSection);
            this.AddAgentSettings(agentStore, dialogs, agents);
        }

        var help = this.AddSection(SettingsTarget.Help, AppStrings.HelpAndAbout, this.HelpSection);
        help.Add(
            string.Empty,
            new(
                SettingsTarget.ShortcutsButton, AppStrings.KeyboardShortcuts, this.KeyboardShortcutsButton,
                AppStrings.SettingsShortcutsKeywords),
            new(SettingsTarget.Logs, AppStrings.Logs, this.OpenLogsFolderButton, AppStrings.OpenLogsFolder),
            new(SettingsTarget.JournalRecovery, AppStrings.JournalRecovery, this.JournalRecoveryCard),
            new(
                SettingsTarget.About, AppStrings.ModernRegistryEditor, this.AboutExpander, AppStrings.SettingsAboutKeywords,
                Expander: this.AboutExpander), new(SettingsTarget.GitHub, AppStrings.GitHub, this.GitHubLink, Expander: this.AboutExpander),
            new(SettingsTarget.Homepage, AppStrings.Homepage, this.HomepageLink, Expander: this.AboutExpander));

        this.SelectSection(general);
    }

    private Section AddSection(SettingsTarget target, string title, StackPanel panel)
    {
        var section = new Section(target, title, panel, this._searchIndex);
        this._searchIndex.Add(new SettingsSearchItem(target, title, AppStrings.Settings, ""));
        this._sections.Add(section);
        var item = new ListViewItem
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    SettingsIcons.Create(target), new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }
                }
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
        TextBlock? Heading = null);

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
            this.Add(string.Empty, new Item(headingTarget, heading.Text, first.Expander ?? first.Control, Heading: heading));
            this.Add(heading.Text, items);
        }

        public void Add(string group, params Item[] items)
        {
            var location = group.Length == 0 ? this.Title : string.Format(AppStrings.SettingsLocationFormat, this.Title, group);
            foreach (var item in items)
            {
                this.Items.Add(item);
                var destination = item.Target == SettingsTarget.ShortcutsButton ? SettingsTarget.KeyboardShortcuts : item.Target;
                index.Add(new SettingsSearchItem(destination, item.Title, location, item.Keywords));
            }
        }
    }
}
