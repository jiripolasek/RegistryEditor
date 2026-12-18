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
        var general = this.AddSection(SettingsTarget.General, AppStrings.SettingsGeneral, this.GeneralSection);
        general.AddGroup(
            SettingsTarget.AppearanceHeading, this.AppearanceHeading,
            this.Editor(
                SettingsTarget.AppTheme, this.AppThemeCard, "ThemeSelector", AppStrings.SettingsThemeKeywords,
                options: [AppStrings.UseWindowsSetting, AppStrings.Light, AppStrings.Dark]),
            this.Editor(
                SettingsTarget.AppLanguage, this.AppLanguageCard, "LanguageSelector", AppStrings.SettingsLanguageKeywords,
                options: this.ViewModel.LanguageNames),
            this.Editor(
                SettingsTarget.WindowBackdrop, this.WindowBackdropCard, "BackdropSelector", AppStrings.SettingsBackdropKeywords,
                options: [AppStrings.Mica, AppStrings.Acrylic]),
            this.Editor(
                SettingsTarget.ListSpacing, this.ListSpacingCard, "ListSpacingSlider",
                $"{AppStrings.SettingsSpacingKeywords} {AppStrings.SettingsRegistryBrowser} {AppStrings.RegistryList}"));
        general.AddGroup(
            SettingsTarget.WindowsAndTabsHeading, this.WindowsAndTabsHeading,
            this.Editor(
                SettingsTarget.ConfirmCloseMultipleTabs, this.ConfirmCloseMultipleTabsCard, "ConfirmCloseMultipleTabsSwitch",
                AppStrings.SettingsCloseKeywords),
            this.Editor(SettingsTarget.PanelTabsAtBottom, this.PanelTabsAtBottomCard, "PanelTabsAtBottomSwitch"));

        var toolbar = this.AddSection(SettingsTarget.Toolbar, AppStrings.SettingsToolbar, this.ToolbarSection);
        toolbar.AddGroup(
            SettingsTarget.AddressAndSearchHeading, this.AddressAndSearchHeading,
            this.Editor(SettingsTarget.AddressText, this.AddressTextCard, "AddressTextSwitch", AppStrings.SettingsAddressKeywords),
            this.Editor(
                SettingsTarget.SeparateSearchBox, this.SeparateSearchBoxCard, "ShowSearchBoxSwitch", AppStrings.SettingsSearchKeywords));
        toolbar.AddGroup(
            SettingsTarget.NavigationButtonsHeading, this.NavigationButtonsHeading,
            this.Editor(SettingsTarget.BackButton, this.BackButtonCard, "ToolbarBackOption"),
            this.Editor(
                SettingsTarget.ForwardButton, this.ForwardButtonCard, "ToolbarForwardOption",
                options: [AppStrings.Always, AppStrings.WhenAvailable, AppStrings.Never]),
            this.Editor(SettingsTarget.UpButton, this.UpButtonCard, "ToolbarUpOption"),
            this.Editor(SettingsTarget.RefreshButton, this.RefreshButtonCard, "ToolbarRefreshOption"));
        toolbar.AddGroup(
            SettingsTarget.FavoritesHeading, this.FavoritesHeading,
            this.Editor(SettingsTarget.FavoritesBar, this.FavoritesBarCard, "FavoritesBarOption", AppStrings.SettingsFavoritesKeywords),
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

        var registry = this.AddSection(SettingsTarget.RegistryView, AppStrings.SettingsRegistryBrowser, this.RegistrySection);
        registry.AddGroup(
            SettingsTarget.NavigationHeading, this.NavigationHeading,
            this.Editor(SettingsTarget.AutoSyncTree, this.AutoSyncTreeCard, "AutoSyncTreeSwitch", AppStrings.SettingsTreeKeywords),
            this.Editor(SettingsTarget.StatusBar, this.StatusBarCard, "StatusBarSwitch"));
        registry.AddGroup(
            SettingsTarget.RegistryListHeading, this.RegistryListHeading,
            this.Editor(SettingsTarget.ListToolbar, this.ListToolbarCard, "ListToolbarSwitch", AppStrings.Filter),
            this.Editor(SettingsTarget.ShowKeys, this.ShowKeysCard, "ShowKeysSwitch"),
            this.Editor(SettingsTarget.ShowParentKey, this.ShowParentKeyCard, "ParentKeySwitch", prerequisite: this.ShowKeysCard),
            this.Editor(SettingsTarget.ValuePreview, this.ValuePreviewCard, "ValuePreviewSwitch", AppStrings.SettingsPreviewKeywords));
        // Register the second placement for navigation only. General owns the search result and Reset action.
        registry.Items.Add(this.Editor(SettingsTarget.RegistryListSpacing, this.RegistryListSpacingCard, "RegistryListSpacingSlider"));
        registry.AddGroup(
            SettingsTarget.DataColumnFontHeading, this.DataColumnFontHeading,
            this.Editor(
                SettingsTarget.CustomDataFont, this.CustomDataFontCard, "CustomDataFontSwitch", AppStrings.SettingsDataFontKeywords),
            new(
                SettingsTarget.DataFontFamily, AppStrings.FontFamily, this.DataFontSelector, AppStrings.SettingsDataFontKeywords,
                this.CustomDataFontCard),
            new(
                SettingsTarget.DataFontSize, AppStrings.FontSize, this.DataFontSizeBox, AppStrings.SettingsDataFontKeywords,
                this.CustomDataFontCard));
        registry.AddGroup(
            SettingsTarget.WebSearchHeading, this.WebSearchHeading,
            new(
                SettingsTarget.WebSearch, AppStrings.SettingsSearchProvider, this.WebSearchExpander, AppStrings.SettingsWebKeywords,
                Expander: this.WebSearchExpander, Description: this.WebSearchExpander.Description as string),
            new(
                SettingsTarget.WebSearchUrl, AppStrings.WebSearchURL, this.WebSearchUrlBox,
                $"{AppStrings.SettingsWebKeywords} {AppStrings.SettingsSearchProvider}", Expander: this.WebSearchExpander,
                Description: this.WebSearchUrlCard.Description as string));

        var editor = this.AddSection(SettingsTarget.FileEditor, AppStrings.RegistryFileEditor, this.EditorSection);
        editor.AddGroup(
            SettingsTarget.RegistryFileEditorHeading, this.RegistryFileEditorHeading,
            this.Editor(
                SettingsTarget.EditorLayout, this.EditorLayoutCard, "EditorLayoutSelector", AppStrings.SettingsEditorKeywords,
                options: [AppStrings.EditorOnly, AppStrings.EditorAndPreview, AppStrings.PreviewOnly, AppStrings.AllChanges]),
            new(SettingsTarget.EditorFontFamily, AppStrings.FontFamily, this.EditorFontSelector),
            new(
                SettingsTarget.EditorFontSize, AppStrings.FontSize, this.EditorFontSizeBox,
                Description: this.EditorFontSizeCard.Description as string));

        var terminal = this.AddSection(SettingsTarget.Terminal, AppStrings.Terminal, this.TerminalSection);
        terminal.AddGroup(
            SettingsTarget.PowerShellHeading, this.PowerShellHeading,
            new(
                SettingsTarget.EnableTerminal, AppStrings.EnableExperimentalTerminal, this.ExperimentalTerminalSwitch,
                AppStrings.SettingsTerminalKeywords, Description: this.EnableTerminalCard.Description as string),
            new(
                SettingsTarget.PowerShellPath, AppStrings.PowerShell7Executable, this.PowerShellPathBox,
                AppStrings.SettingsTerminalKeywords, Description: this.PowerShellPathCard.Description as string),
            this.Editor(
                SettingsTarget.PowerShellFallback, this.PowerShellFallbackCard, "PowerShellFallbackSwitch",
                AppStrings.SettingsTerminalKeywords));
        terminal.AddGroup(
            SettingsTarget.TerminalAppearanceHeading, this.TerminalAppearanceHeading,
            new(SettingsTarget.TerminalFontFamily, AppStrings.FontFamily, this.TerminalFontSelector, AppStrings.SettingsTerminalKeywords),
            new(
                SettingsTarget.TerminalFontSize, AppStrings.FontSize, this.TerminalFontSizeBox, AppStrings.SettingsTerminalKeywords,
                Description: this.TerminalFontSizeCard.Description as string));

        if (agentStore is not null)
        {
            var agents = this.AddSection(SettingsTarget.Agents, AppStrings.Agents, this.AgentSettingsSection);
            this.AddAgentSettings(agentStore, dialogs, agents);
        }

        var help = this.AddSection(SettingsTarget.Help, AppStrings.HelpAndAbout, this.HelpSection);
        help.Add(
            new SettingsSearchItem(help.Target, help.Title, "", "") { IsHeading = true },
            new(
                SettingsTarget.ShortcutsButton, AppStrings.KeyboardShortcuts, this.KeyboardShortcutsButton,
                AppStrings.SettingsShortcutsKeywords, Description: this.ShortcutsButtonCard.Description as string),
            new(
                SettingsTarget.Logs, AppStrings.Logs, this.OpenLogsFolderButton, AppStrings.OpenLogsFolder,
                Description: this.LogsCard.Description as string),
            new(
                SettingsTarget.JournalRecovery, AppStrings.JournalRecovery, this.JournalRecoveryCard,
                Description: this.JournalRecoveryCard.Description as string),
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
