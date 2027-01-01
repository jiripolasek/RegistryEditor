// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage : Page
{
    internal event Action? RestartRequested;

    private readonly Func<Task<bool>> _confirmExperimentalTerminal;
    private RegeditOverride? _regeditOverride;

    internal SettingsViewModel ViewModel { get; }

    private AppPreferences Preferences => this.ViewModel.Model;

    internal Button MenuButton => this.GlobalMenuButton;

    private string AppVersion => ApplicationVersion.Label;

    internal SettingsPage(
        SettingsViewModel viewModel,
        Func<Task<bool>> confirmExperimentalTerminal,
        AgentChatStore? agentStore,
        WindowDialogPresenter dialogs)
    {
        this.ViewModel = viewModel;
        this._confirmExperimentalTerminal = confirmExperimentalTerminal;
        this._searchTimer = this.DispatcherQueue.CreateTimer();
        this._searchTimer.Interval = TimeSpan.FromMilliseconds(180);
        this._searchTimer.IsRepeating = false;
        this._searchTimer.Tick += (_, _) => this.RefreshSearch();
        this.InitializeComponent();
        this.TrackResultSliderDrag();
        // Radio menu groups must stay independent when multiple windows have Settings open.
        this.AllSettingsFilter.GroupName = this.ModifiedFilter.GroupName = Guid.NewGuid().ToString("N");
        this.SetSearchScope(modified: false);
        this.InitializeNavigation(agentStore, dialogs);
        this.Loaded += (_, _) =>
        {
            this._regeditOverride = WindowsIntegration.ReadRegeditOverride();
            this.UpdateRegeditWarning();
            this.ViewModel.PreferencesChanged += this.WarningPreferencesChanged;
            this.ViewModel.PropertyChanged += this.SearchPreferenceChanged;
            this.RefreshSearch(preferencesChanged: this.SearchResults.Visibility == Visibility.Visible);
            this.UpdatePreviews();
        };
        this.Unloaded += (_, _) =>
        {
            this.ViewModel.PreferencesChanged -= this.WarningPreferencesChanged;
            this.ViewModel.PropertyChanged -= this.SearchPreferenceChanged;
            this._searchTimer.Stop();
            this._sliderPointerId = null;
            this._keyboardEdit = null;
            this.CancelDeferredFocus();
        };
        this.AddShortcutGroup(
            "TabsAndNavigation", AppStrings.Shortcut_TabsAndNavigation,
            ("OpenTheApplicationMenu", AppStrings.Shortcut_OpenTheApplicationMenu, "Alt+F"),
            ("OpenSettings", AppStrings.Settings_OpenSettings, "Ctrl+,"),
            ("OpenKeyboardShortcuts", AppStrings.Settings_OpenKeyboardShortcuts, "Ctrl+/"),
            ("OpenHelpAndAbout", AppStrings.Settings_OpenHelpAndAbout, "F1"), ("NewTab", AppStrings.TabCommand_NewTab, "Ctrl+T"),
            ("ReopenClosedTab", AppStrings.TabCommand_ReopenClosedTab, "Ctrl+Shift+T"),
            ("CloseTab", AppStrings.TabCommand_CloseTab, "Ctrl+W"),
            ("NextPreviousTab", AppStrings.Shortcut_NextPreviousTab, "Ctrl+Tab / Ctrl+Shift+Tab"),
            ("FocusTheAddressBar", AppStrings.Shortcut_FocusTheAddressBar, "Ctrl+L / Alt+D"),
            ("OpenCommandPaletteFromRegistry", AppStrings.Shortcut_RegistryCommandPalette, "Ctrl+Shift+P"),
            ("OpenCommandPaletteFromOmnibox", AppStrings.Shortcut_OmniboxCommandPalette, ">"),
            ("BackForward", AppStrings.Shortcut_BackForward, "Alt+Left / Alt+Right"),
            ("BackListSelectParentTree", AppStrings.Shortcut_BackOrParent, "Backspace"),
            ("OpenTheParentKey", AppStrings.Shortcut_OpenTheParentKey, "Alt+Up"),
            ("SwitchBetweenHKLMAndHKCU", AppStrings.Navigation_SwitchBetweenHKLMAndHKCU, "Ctrl+Shift+H"),
            ("ShowOrHideTheNavigationPane", AppStrings.Shortcut_ShowOrHideTheNavigationPane, "Alt+L"),
            ("SyncTreeToCurrentKey", AppStrings.RegistryBrowser_SyncTreeToCurrentKey, "Alt+Shift+L"),
            ("RefreshTheCurrentKey", AppStrings.Shortcut_RefreshTheCurrentKey, "F5"),
            ("CycleThroughVisiblePanes", AppStrings.Shortcut_CycleThroughVisiblePanes, "F6"),
            ("ShowToolbarKeyHints", AppStrings.Settings_ShowToolbarKeyHints, "Alt"));
        this.AddShortcutGroup(
            "SearchAndFiltering", AppStrings.Shortcut_SearchAndFiltering,
            ("SearchTheRegistry", AppStrings.Shortcut_SearchTheRegistry, "Ctrl+F"),
            ("SearchKeyboard", AppStrings.SettingsSearch_Keyboard, "Ctrl+F"),
            ("OpenAdvancedSearch", AppStrings.AddressBar_OpenAdvancedSearch, "Ctrl+Shift+F"),
            ("SearchFromTheOmnibox", AppStrings.Settings_SearchFromTheOmnibox, "?"),
            ("FindTheNextMatch", AppStrings.Shortcut_FindTheNextMatch, "F3"),
            ("FilterTheCurrentKey", AppStrings.RegistryFilter_FilterTheCurrentKey, "Ctrl+Alt+F"),
            ("FilterByTypingRegistryList", AppStrings.Shortcut_TypeToFilter, AppStrings.Shortcut_StartTyping));
        this.AddShortcutGroup(
            "SelectionAndEditing", AppStrings.Shortcut_SelectionAndEditing,
            ("CopyTheKeyPath", AppStrings.Shortcut_CopyTheKeyPath, "Ctrl+Shift+C"),
            ("UndoRedoTabsLastRegistry", AppStrings.Shortcut_UndoRedo, "Ctrl+Z / Ctrl+Y"),
            ("InspectTheSelectedValue", AppStrings.Shortcut_InspectTheSelectedValue, "Ctrl+I"),
            ("ShowOrCloseTheDetailPanel", AppStrings.Shortcut_ShowOrCloseTheDetailPanel, "Alt+P"),
            ("OpenNewMenuRegistryList", AppStrings.Shortcut_NewMenu, "Ctrl+N"),
            ("CopyTheSelectedKeyOrValue", AppStrings.Shortcut_CopyTheSelectedKeyOrValue, "Ctrl+C"),
            ("PasteKeysOrValues", AppStrings.Shortcut_PasteKeysOrValues, "Ctrl+V"),
            ("RenameSelectedRegistryItemFavorite", AppStrings.Shortcut_RenameSelection, "F2"),
            ("DeleteSelectedRegistryItemsRemove", AppStrings.Shortcut_DeleteSelection, "Delete"));
        this.AddShortcutGroup(
            "ToolsAndFavorites", AppStrings.Shortcut_ToolsAndFavorites,
            ("OpenCloseTheRightSidebar", AppStrings.Shortcut_OpenCloseTheRightSidebar, "F9"),
            ("OpenCloseTheBottomPanel", AppStrings.Shortcut_OpenCloseTheBottomPanel, "Ctrl+J"),
            ("ShowOrHideTheFavoritesBar", AppStrings.Shortcut_ShowOrHideTheFavoritesBar, "Ctrl+Shift+B"),
            ("OpenFavoritesInTheSidebar", AppStrings.Favorites_OpenFavoritesInTheSidebar, "Ctrl+Shift+O"),
            ("OpenAPowerShellTerminal", AppStrings.Terminal_OpenAPowerShellTerminal, "Ctrl+;"),
            ("AddRemoveSelectedKeyCurrent", AppStrings.Shortcut_ToggleFavorite, "Ctrl+D"),
            ("SaveTheCurrentNoteInNotes", AppStrings.NoteCommand_SaveTheCurrentNoteInNotes, "Ctrl+S"));
        this.AddShortcutGroup(
            "RegistryFileEditor", AppStrings.Settings_RegistryFileEditor, ("OpenTheFileMenu", AppStrings.Shortcut_OpenTheFileMenu, "Alt+F"),
            ("OpenSaveARegistryFile", AppStrings.Shortcut_OpenSaveARegistryFile, "Ctrl+O / Ctrl+S"),
            ("SaveAs", AppStrings.Shortcut_SaveAs, "Ctrl+Shift+S"),
            ("EditorSplitPreviewAllChanges", AppStrings.RegistryFileLayout_EditorSplitPreviewAllChanges, "Alt+1 / Alt+2 / Alt+3 / Alt+4"),
            ("OpenEditorSettings", AppStrings.RegistryFileEditor_OpenEditorSettings, "Ctrl+,"),
            ("CloseThePreviewWindow", AppStrings.Shortcut_ClosePreviewWindow, "Ctrl+W / Alt+F4"));
        this.AddShortcutGroup(
            "MouseActions", AppStrings.Shortcut_MouseActions,
            ("BackForward", AppStrings.Shortcut_BackForward, AppStrings.Shortcut_MouseBackForwardButtons),
            ("OpenLocationBackgroundTab", AppStrings.Shortcut_OpenBackgroundTab, AppStrings.Shortcut_MiddleClickTheLocation),
            ("CloseATab", AppStrings.Shortcut_CloseATab, AppStrings.Shortcut_MiddleClickTheTab));
    }

    internal void StopTrackingBindings()
    {
        this.Bindings.StopTracking();
        foreach (var preset in this.WebSearchPresets.Items.OfType<MenuFlyoutItem>())
        {
            preset.Command = null;
        }
    }

    private void DismissRegeditOverrideWarning_Click(object sender, RoutedEventArgs args)
    {
        if (this._regeditOverride is { } current)
        {
            this.ViewModel.DismissRegeditOverride(current.Id);
        }
    }

    private void WarningPreferencesChanged(IReadOnlyList<string> properties)
    {
        if (properties.Contains(nameof(AppPreferences.DismissedRegeditOverrides)))
        {
            this.UpdateRegeditWarning();
        }
    }

    private void UpdateRegeditWarning()
    {
        var notice = this.RegeditOverrideWarning;
        if (this._regeditOverride is not { } current)
        {
            notice.IsOpen = false;
            return;
        }

        var otherApp = current.Target == RegeditOverrideTarget.OtherApp;
        notice.Severity = otherApp ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        notice.Title = current.Target == RegeditOverrideTarget.ModernRegistryEditor
            ? AppStrings.Settings_RegeditOverrideEditorTitle
            : AppStrings.Settings_RegeditOverrideTitle;
        notice.Message = current.Target switch
        {
            RegeditOverrideTarget.ModernRegistryEditor => AppStrings.Settings_RegeditOverrideEditorMessage,
            RegeditOverrideTarget.OtherApp => AppStrings.Settings_RegeditOverrideOtherMessage,
            _ => AppStrings.Settings_RegeditOverrideMessage
        };

        var prominent = !otherApp && !this.ViewModel.IsRegeditOverrideDismissed(current.Id);
        this.DismissRegeditOverrideWarning.Visibility = prominent ? Visibility.Visible : Visibility.Collapsed;
        notice.IsOpen = true;
        var children = this.GeneralSection.Children;
        var index = prominent ? 0 : children.Count - 1;
        if (children[index] != notice)
        {
            children.Remove(notice);
            children.Insert(index, notice);
        }
    }

    private void RestartNow_Click(object sender, RoutedEventArgs args)
    {
        this.RestartRequested?.Invoke();
    }

    private void RestartLater_Click(object sender, RoutedEventArgs args)
    {
        this.Preferences.DeferLanguageRestart();
    }

    private async void ExperimentalTerminal_Toggled(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleSwitch toggle || toggle.IsOn == this.ViewModel.ExperimentalTerminalEnabled)
        {
            return;
        }

        if (!toggle.IsOn)
        {
            this.ViewModel.ExperimentalTerminalEnabled = false;
            return;
        }

        toggle.IsEnabled = false;
        toggle.IsOn = false;
        try
        {
            if (await this._confirmExperimentalTerminal())
            {
                this.ViewModel.ExperimentalTerminalEnabled = true;
            }
        }
        finally
        {
            toggle.IsEnabled = true;
        }
    }

    private void AddShortcutGroup(string id, string heading, params (string Id, string Action, string Keys)[] shortcuts)
    {
        var group = new SettingsExpander { Header = heading, IsExpanded = true };
        AutomationProperties.SetAutomationId(group, $"Shortcuts{id}Expander");
        foreach (var shortcut in shortcuts)
        {
            var card = new SettingsCard
            {
                Header = shortcut.Action,
                MinHeight = 44,
                Padding = new Thickness(16, 8, 16, 8),
                Content = new TextBlock
                {
                    Text = shortcut.Keys,
                    FontFamily = new FontFamily("Consolas"),
                    MaxWidth = 240,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    HorizontalAlignment = HorizontalAlignment.Right
                }
            };
            AutomationProperties.SetAutomationId(card, $"Shortcuts{id}{shortcut.Id}Card");
            group.Items.Add(card);
        }

        this.ShortcutGroups.Children.Add(group);
    }

    private void ToolbarButton_Toggled(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleSwitch { Tag: ToolbarButtons button } toggle
            && toggle.IsOn != SettingsEditor.ToolbarButtonChecked(this.ViewModel.ToolbarButtons, button))
        {
            this.ViewModel.ToggleToolbarButtonCommand.Execute(button);
        }
    }

    private void KeyboardShortcuts_Click(object sender, RoutedEventArgs args)
    {
        this.NavigateTo(SettingsTarget.KeyboardShortcuts);
    }

    private void FontFamily_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (sender is ComboBox { SelectedItem: string family } selector)
        {
            this.SetFontFamily(selector, family);
        }
    }

    private void FontFamily_Submitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;
        this.SetFontFamily(sender, args.Text);
    }

    private void FontFamily_LostFocus(object sender, RoutedEventArgs args)
    {
        var selector = (ComboBox)sender;
        this.SetFontFamily(selector, selector.Text);
    }

    private void SetFontFamily(ComboBox selector, string family)
    {
        if (selector == this.EditorFontSelector)
        {
            this.ViewModel.EditorFontFamily = family;
        }
        else if (selector == this.TerminalFontSelector)
        {
            this.ViewModel.TerminalFontFamily = family;
        }
        else
        {
            this.ViewModel.DataFontFamily = family;
        }
    }

    private void WebSearchUrl_LostFocus(object sender, RoutedEventArgs args)
    {
        this.ViewModel.WebSearchUrl = ((TextBox)sender).Text;
    }

    private void WebSearchUrl_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            this.WebSearchUrl_LostFocus(sender, args);
        }
    }
}
