// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Controls.Omnibox;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class BrowserPage
{
    private const string SearchScopeKeyword = "@search";
    private const string TabsGlyph = "\uE7C4";

    private RegistryLocation? AgentQueryTarget => this.ViewModel.Location is { } location && RegistryProposal.SupportsReadTarget(location)
        ? location
        : null;

    private void InitializeOmniboxScopes()
    {
        var window = this._window.ViewModel;
        var openFavorite = new AsyncRelayCommand<string>(
            id => this.GuardAsync(
                AppStrings.Browser_OpenKeyFailed, AppStrings.Navigation_Canceled,
                () => this.ViewModel.NavigateAsync(this._window.Favorites.Bookmark(id!).GetLocation()), nameof(this.SuggestFavorites)),
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        var openHistoryEntry = new AsyncRelayCommand<(int Index, RegistryLocation Location)>(
            entry => this.GuardAsync(
                AppStrings.Browser_OpenKeyFailed, AppStrings.Navigation_Canceled,
                () => this.ViewModel.NavigateHistoryAsync(entry.Index, entry.Location), nameof(this.SuggestHistory)),
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        var switchTab = new RelayCommand<WindowTab>(
            tab => window.SelectTab(tab!), tab => tab is not null && (window.Tabs.Contains(tab) || window.BottomTabs.Contains(tab)));
        var quickSearch = new RelayCommand<string>(query => this.RunQuickSearch(query!));
        var askAgent = new AsyncRelayCommand<string>(
            query => this.GuardAsync(
                AppStrings.AgentQuery_SendFailed, AppStrings.AgentQuery_Canceled, () => this.SendAgentQueryAsync(query!),
                nameof(this.SendAgentQueryAsync)),
            query => !string.IsNullOrWhiteSpace(query) && !window.IsClosing && !this._window.IsAdministrator,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);

        const string toolsGroupId = "Tools";
        var application = (Id: "Application", Label: AppStrings.AddressGroup_Application);
        var registry = (Id: "Registry", Label: AppStrings.AddressGroup_Registry);
        OmniboxItem[] commands =
        [
            Command(AppStrings.TabCommand_NewTab, window.NewTabCommand, "Ctrl+T", Symbol.Add, application),
            Command(AppStrings.Settings_OpenSettings, window.OpenSettingsCommand, "Ctrl+,", Symbol.Setting, application),
            Command(AppStrings.Settings_OpenKeyboardShortcuts, window.OpenShortcutsCommand, "Ctrl+/", Symbol.Keyboard, application),
            Command(AppStrings.Shortcut_RefreshTheCurrentKey, this.ViewModel.RefreshCommand, "F5", Symbol.Refresh, registry),
            Command(AppStrings.Shortcut_SearchTheRegistry, this.ViewModel.Search.FindCommand, "Ctrl+Shift+F", Symbol.Find, registry),
            Command(
                AppStrings.SearchCommand_FindAnomaliesEllipsis, this.ViewModel.Search.FindAnomaliesCommand, string.Empty, Symbol.Find,
                registry),
            Command(AppStrings.Navigation_GoBack, this.ViewModel.BackCommand, "Alt+Left", Symbol.Back, registry),
            Command(AppStrings.Navigation_GoForward, this.ViewModel.ForwardCommand, "Alt+Right", Symbol.Forward, registry),
            ..this._window.ToolbarCommands.Select(entry =>
                new OmniboxItem(
                    string.Format(
                        entry.Command.IsToggle ? AppStrings.ToolPanel_ToggleTool : AppStrings.AddressBar_OpenTool, entry.Command.Label),
                    string.Empty)
                {
                    Command = entry.Command.Command,
                    CommandParameter = entry.Command.CommandParameter,
                    IconGlyph = SymbolGlyphs.Get(entry.Command.Symbol),
                    RightText = entry.Command.ShortcutText,
                    Group = AppStrings.Shell_Tools,
                    GroupId = toolsGroupId
                })
        ];

        var commandScope = new OmniboxScope(
            "@commands", AppStrings.AddressGroup_Commands, AppStrings.AddressBar_TypeACommand, query =>
            {
                var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                return commands.Where(item =>
                    terms.All(term => Matches(term, item.Label, item.RightText ?? string.Empty))
                    && item.Command?.CanExecute(item.CommandParameter) == true).ToArray();
            }, ">")
        {
            IconGlyph = "\uE756",
            EmptyMessage = AppStrings.AddressBar_NoMatchingCommands,
            GroupPreviewCounts = new Dictionary<string, int> { [toolsGroupId] = 3 }
        };
        this.AddressBar.AddressPlaceholder = AppStrings.AddressBar_EnterAnAddressOrType;
        this.AddressBar.SuggestionActionProvider = id => (OmniboxAction[])
        [
            new(
                AppStrings.Favorites_ShowInFavoritesOrganizer, () => this._window.RunFavoriteActionAsync(
                    AppStrings.Favorites_ShowInFavoritesOrganizer, () =>
                    {
                        this._window.ShowFavoriteInOrganizer(id);
                        return Task.CompletedTask;
                    }), CloseEditor: true),
            new(
                AppStrings.Favorites_RemoveFavoriteEllipsis,
                () => this._window.RunFavoriteActionAsync(
                    AppStrings.Favorites_RemoveFavorite,
                    () => FavoritesViewModel.RemoveItemsAsync(
                        this._window.Favorites, new FavoriteDialogs(this._window.Dialogs), (FavoriteItemId[])[new(id, false)])))
        ];
        this.AddressBar.Scopes = (OmniboxScope[])
        [
            new(
                "@favorites", AppStrings.Tool_Favorites, AppStrings.Favorites_FindFavorites,
                query => this.SuggestFavorites(query.Trim(), openFavorite), "*") { IconGlyph = SymbolGlyphs.Get(Symbol.Favorite) },
            new(
                "@history", AppStrings.AddressGroup_History, AppStrings.AddressBar_SearchThisTabsHistory,
                query => this.SuggestHistory(query.Trim(), openHistoryEntry)) { IconGlyph = SymbolGlyphs.Get(Symbol.Clock) },
            new(
                "@tabs", AppStrings.AddressGroup_Tabs, AppStrings.AddressBar_SearchOpenTabs,
                query => this.SuggestTabs(query.Trim(), switchTab)) { IconGlyph = TabsGlyph },
            new(
                SearchScopeKeyword, AppStrings.AddressBar_SearchScope, AppStrings.AddressBar_SearchHere,
                query => this.SuggestRegistrySearch(query, quickSearch), "?") { IconGlyph = SymbolGlyphs.Get(Symbol.Find) },
            new("@agent", AppStrings.Tool_AgentChat, AppStrings.AgentChat_AskTheAgent, query => this.SuggestAgent(query.Trim(), askAgent))
            {
                IconGlyph = ToolKind.Agent.Choice().Glyph,
                EmptyMessage = this._window.IsAdministrator ? AppStrings.AgentChat_AccessWarning : AppStrings.AgentChat_QueryHint
            },
            commandScope
        ];
        this.AddShortcut(
            VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
            {
                if (!this._window.Dialogs.IsOpen && !window.IsClosing)
                {
                    this.AddressBar.BeginEdit(commandScope);
                }
            });
    }

    private OmniboxItem[] SuggestAgent(string query, ICommand askAgent)
    {
        return askAgent.CanExecute(query)
            ?
            [
                new OmniboxItem(AppStrings.AgentChat_SendToAgentChat, string.Empty)
                {
                    Description
                        = this.AgentQueryTarget is { } target
                            ? ToolPresentation.Address(target)
                            : AppStrings.AgentChat_ChatWithoutARegistryKey,
                    IconGlyph = ToolKind.Agent.Choice().Glyph,
                    Command = askAgent,
                    CommandParameter = query
                }
            ]
            : [];
    }

    private Task SendAgentQueryAsync(string prompt)
    {
        return this._window.ViewModel.ActiveTab is BrowserTab tab && ReferenceEquals(tab.OpenBrowser, this.ViewModel)
            ? this._window.SubmitAgentQueryAsync(prompt, this.AgentQueryTarget, tab.Id)
            : Task.CompletedTask;
    }

    private OmniboxItem[] SuggestFavorites(string query, ICommand openFavorite)
    {
        var store = this._window.Favorites;
        return store.Favorites.Where(favorite => Matches(query, favorite.Name, favorite.Address))
            .Take(RegistryAddressSuggestions.SuggestionLimit).Select(favorite => new OmniboxItem(favorite.Name, favorite.Address)
            {
                IconGlyph = SymbolGlyphs.Get(Symbol.Favorite),
                RightText = favorite.Is32Bit ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64,
                ActionsKey = favorite.Id,
                Command = openFavorite,
                CommandParameter = favorite.Id
            }).ToArray();
    }

    private OmniboxItem[] SuggestHistory(string query, ICommand openHistoryEntry)
    {
        return this.ViewModel.GetHistory(false).Concat(this.ViewModel.GetHistory(true))
            .Where(entry => Matches(query, entry.Location.GetDisplayName(), entry.Location.Address))
            .Take(RegistryAddressSuggestions.SuggestionLimit).Select(entry =>
                new OmniboxItem(entry.Location.GetDisplayName(), entry.Location.Address)
                {
                    IconGlyph = SymbolGlyphs.Get(Symbol.Clock),
                    RightText = entry.Location.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : null,
                    Command = openHistoryEntry,
                    CommandParameter = entry
                }).ToArray();
    }

    private OmniboxItem[] SuggestTabs(string query, ICommand switchTab)
    {
        var window = this._window.ViewModel;
        return window.Tabs.Concat(window.BottomTabs).Where(tab => Matches(query, tab.Title, tab.Tooltip))
            .Take(RegistryAddressSuggestions.SuggestionLimit).Select(tab => new OmniboxItem(tab.Title, string.Empty)
            {
                Description = tab.Tooltip == tab.Title ? null : tab.Tooltip,
                IconGlyph = TabsGlyph,
                Command = switchTab,
                CommandParameter = tab
            }).ToArray();
    }

    private string[] SuggestRecentSearches(string query)
    {
        return this._window.ViewModel.RecentSearches.Where(term => term.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(5)
            .ToArray();
    }

    private OmniboxItem[] SuggestRegistrySearch(string query, ICommand quickSearch)
    {
        var history = this.SuggestRecentSearches(query.Trim()).Select(term => new OmniboxItem(term, string.Empty)
        {
            Group = AppStrings.AddressGroup_RecentSearches,
            GroupId = "RecentSearches",
            IconGlyph = SymbolGlyphs.Get(Symbol.Clock),
            Command = quickSearch,
            CommandParameter = term
        });
        var advancedSearch = new OmniboxItem(AppStrings.SearchCommand_AdvancedEllipsis, string.Empty)
        {
            IconGlyph = SymbolGlyphs.Get(Symbol.Filter), Command = this.ViewModel.Search.FindCommand, CommandParameter = query
        };
        if (string.IsNullOrWhiteSpace(query))
        {
            return [advancedSearch, ..history];
        }

        var location = this.ViewModel.Location;
        return
        [
            new OmniboxItem(
                location.IsComputer ? AppStrings.SearchCommand_SearchAllHives : AppStrings.SearchCommand_SearchThisBranch, string.Empty)
            {
                Description = location.IsComputer ? null : location.Address,
                IconGlyph = SymbolGlyphs.Get(Symbol.Find),
                Command = quickSearch,
                CommandParameter = query
            },
            advancedSearch,
            ..history
        ];
    }

    private static OmniboxItem Command(string label, ICommand command, string shortcut, Symbol icon, (string Id, string Label) group)
    {
        return new OmniboxItem(label, string.Empty)
        {
            Command = command,
            IconGlyph = SymbolGlyphs.Get(icon),
            RightText = shortcut,
            Group = group.Label,
            GroupId = group.Id
        };
    }

    private static bool Matches(string query, string label, string detail)
    {
        return label.Contains(query, StringComparison.OrdinalIgnoreCase) || detail.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
