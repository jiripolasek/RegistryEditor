// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly Func<Task<bool>> _confirmExperimentalTerminal;
    private int _focusRequest;
    private (FrameworkElement Target, RoutedEventHandler Handler)? _pendingFocus;

    internal SettingsViewModel ViewModel { get; }

    internal Button MenuButton => this.PageHeader.MenuButton;

    private string AppVersion => string.Format(AppStrings.VersionFormat, typeof(SettingsPage).Assembly.GetName().Version?.ToString(3));

    private Visibility TerminalSettingsVisibility => Visibility.Visible;

    internal SettingsPage(
        SettingsViewModel viewModel,
        Func<Task<bool>> confirmExperimentalTerminal,
        AgentChatStore? agentStore,
        WindowDialogPresenter dialogs)
    {
        this.ViewModel = viewModel;
        this._confirmExperimentalTerminal = confirmExperimentalTerminal;
        this.InitializeComponent();
        if (agentStore is not null)
        {
            this.AddAgentSettings(agentStore, dialogs);
        }

        this.Unloaded += (_, _) => this.CancelDeferredFocus();
        this.AddShortcutGroup(
            AppStrings.TabsAndNavigation, (AppStrings.OpenTheApplicationMenu, "Alt+F"), (AppStrings.OpenSettings, "Ctrl+,"),
            (AppStrings.OpenKeyboardShortcuts, "Ctrl+/"), (AppStrings.OpenHelpAndAbout, "F1"), (AppStrings.NewTab, "Ctrl+T"),
            (AppStrings.ReopenClosedTab, "Ctrl+Shift+T"), (AppStrings.CloseTab, "Ctrl+W"),
            (AppStrings.NextPreviousTab, "Ctrl+Tab / Ctrl+Shift+Tab"), (AppStrings.FocusTheAddressBar, "Ctrl+L / Alt+D"),
            (AppStrings.SettingsOpenCommandPaletteFromRegistry, "Ctrl+Shift+P"), (AppStrings.SettingsOpenCommandPaletteFromOmnibox, ">"),
            (AppStrings.BackForward, "Alt+Left / Alt+Right"), (AppStrings.SettingsBackListSelectParentTree, "Backspace"),
            (AppStrings.OpenTheParentKey, "Alt+Up"), (AppStrings.SwitchBetweenHKLMAndHKCU, "Ctrl+Shift+H"),
            (AppStrings.SyncTreeToCurrentKey, "Alt+Shift+L"), (AppStrings.RefreshTheCurrentKey, "F5"),
            (AppStrings.CycleThroughVisiblePanes, "F6"), (AppStrings.ShowToolbarKeyHints, "Alt"));
        this.AddShortcutGroup(
            AppStrings.SearchAndFiltering, (AppStrings.SearchTheRegistry, "Ctrl+F"), (AppStrings.OpenAdvancedSearch, "Ctrl+Shift+F"),
            (AppStrings.SearchFromTheOmnibox, "?"), (AppStrings.FindTheNextMatch, "F3"), (AppStrings.FilterTheCurrentKey, "Ctrl+Alt+F"),
            (AppStrings.SettingsFilterByTypingRegistryList, AppStrings.StartTyping));
        this.AddShortcutGroup(
            AppStrings.SelectionAndEditing, (AppStrings.CopyTheKeyPath, "Ctrl+Shift+C"),
            (AppStrings.SettingsUndoRedoTabsLastRegistry, "Ctrl+Z / Ctrl+Y"), (AppStrings.InspectTheSelectedValue, "Ctrl+I"),
            (AppStrings.ShowOrCloseTheDetailPanel, "Alt+P"), (AppStrings.SettingsOpenNewMenuRegistryList, "Ctrl+N"),
            (AppStrings.CopyTheSelectedKeyOrValue, "Ctrl+C"), (AppStrings.PasteKeysOrValues, "Ctrl+V"),
            (AppStrings.SettingsRenameSelectedRegistryItemFavorite, "F2"),
            (AppStrings.SettingsDeleteSelectedRegistryItemsRemove, "Delete"));
        this.AddShortcutGroup(
            AppStrings.ToolsAndFavorites, (AppStrings.OpenCloseTheRightSidebar, "F9"), (AppStrings.OpenCloseTheBottomPanel, "Ctrl+J"),
            (AppStrings.ShowOrHideTheFavoritesBar, "Ctrl+Shift+B"), (AppStrings.OpenFavoritesInTheSidebar, "Ctrl+Shift+O"),
            (AppStrings.OpenAPowerShellTerminal, "Ctrl+;"), (AppStrings.SettingsAddRemoveSelectedKeyCurrent, "Ctrl+D"),
            (AppStrings.SaveTheCurrentNoteInNotes, "Ctrl+S"));
        this.AddShortcutGroup(
            AppStrings.RegistryFileEditor, (AppStrings.OpenTheFileMenu, "Alt+F"), (AppStrings.OpenSaveARegistryFile, "Ctrl+O / Ctrl+S"),
            (AppStrings.SaveAs, "Ctrl+Shift+S"), (AppStrings.EditorSplitPreviewAllChanges, "Alt+1 / Alt+2 / Alt+3 / Alt+4"),
            (AppStrings.OpenEditorSettings, "Ctrl+,"), (AppStrings.CloseThePreviewWindow, "Ctrl+W / Alt+F4"));
        this.AddShortcutGroup(
            AppStrings.MouseActions, (AppStrings.BackForward, AppStrings.MouseBackForwardButtons),
            (AppStrings.SettingsOpenLocationBackgroundTab, AppStrings.MiddleClickTheLocation),
            (AppStrings.CloseATab, AppStrings.MiddleClickTheTab));
    }

    internal void StopTrackingBindings()
    {
        this.Bindings.StopTracking();
        foreach (var preset in this.WebSearchPresets.Items.OfType<MenuFlyoutItem>())
        {
            preset.Command = null;
        }
    }

    internal void ShowTerminalSettings() => this.ShowShortcuts(false, this.PowerShellPathBox);

    private async void FontExpander_Expanded(object? sender, EventArgs args)
    {
        await this.ViewModel.LoadFontFamiliesAsync(SystemFonts.GetFontFamilies);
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

    private void AddShortcutGroup(string heading, params (string Action, string Keys)[] shortcuts)
    {
        var group = new SettingsExpander { Header = heading, IsExpanded = true };
        foreach (var shortcut in shortcuts)
        {
            group.Items.Add(
                new SettingsCard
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
                });
        }

        this.ShortcutGroups.Children.Add(group);
    }

    private bool ToolbarButtonChecked(ToolbarButtons selected, ToolbarButtons button)
    {
        return (selected & button) != 0;
    }

    private void ToolbarButton_Toggled(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleSwitch { Tag: ToolbarButtons button } toggle
            && toggle.IsOn != this.ToolbarButtonChecked(this.ViewModel.ToolbarButtons, button))
        {
            this.ViewModel.ToggleToolbarButtonCommand.Execute(button);
        }
    }

    private void CancelDeferredFocus()
    {
        this._focusRequest++;
        if (this._pendingFocus is { } pending)
        {
            pending.Target.Loaded -= pending.Handler;
            this._pendingFocus = null;
        }
    }

    internal void ShowShortcuts(bool show, Control? focusTarget = null, FrameworkElement? scrollTarget = null)
    {
        this.CancelDeferredFocus();
        var request = this._focusRequest;
        this.SettingsScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        this.ShortcutsScroll.Visibility = this.ShortcutsBackButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        this.PageHeader.Title = show ? AppStrings.KeyboardShortcuts : AppStrings.Settings;
        var target = focusTarget ?? (show ? (Control)this.ShortcutsBackButton : this.ThemeSelector);
        if (!target.IsLoaded)
        {
            this._pendingFocus = (target, Target_Loaded);
            target.Loaded += Target_Loaded;
            return;
        }

        void Target_Loaded(object sender, RoutedEventArgs args)
        {
            target.Loaded -= Target_Loaded;
            if (request == this._focusRequest)
            {
                this._pendingFocus = null;
                this.ShowShortcuts(show, target, scrollTarget);
            }
        }

        this.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (request != this._focusRequest || !this.IsLoaded)
                {
                    return;
                }

                if (scrollTarget is not null)
                {
                    // The initial Settings layout changes as its cards finish loading.
                    CompositionTarget.Rendered += RevealSection;
                    return;
                }

                var scroll = show ? this.ShortcutsScroll : this.SettingsScroll;
                scroll.UpdateLayout();
                scroll.ChangeView(
                    null, target == this.KeyboardShortcutsButton || target == this.AboutExpander ? scroll.ScrollableHeight : 0, null, true);
                target.Focus(FocusState.Keyboard);
                target.StartBringIntoView();
            });

        void RevealSection(object? sender, object args)
        {
            CompositionTarget.Rendered -= RevealSection;
            if (request != this._focusRequest || scrollTarget is not { IsLoaded: true } section)
            {
                return;
            }

            target.Focus(FocusState.Programmatic);
            section.StartBringIntoView(
                new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0, VerticalOffset = section.Margin.Top });
        }
    }

    private void KeyboardShortcuts_Click(object sender, RoutedEventArgs args)
    {
        this.ShowShortcuts(true);
    }

    internal void ShowAbout()
    {
        this.AboutExpander.IsExpanded = true;
        this.ShowShortcuts(false, this.AboutExpander);
    }

    internal void ShowToolbarButtons()
    {
        this.ToolbarButtonsExpander.IsExpanded = true;
        this.ShowShortcuts(false, this.ToolbarBackOption);
    }

    internal void ShowListSpacing()
    {
        this.ShowShortcuts(false, this.ListSpacingSlider);
    }

    internal void ShowRegistryFileEditor()
    {
        this.RegistryFileEditorExpander.IsExpanded = true;
        this.ShowShortcuts(false, this.EditorLayoutSelector);
    }

    private void ShortcutsBack_Click(object sender, RoutedEventArgs args)
    {
        this.ShowShortcuts(false, this.KeyboardShortcutsButton);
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

    internal void RevealSaveError()
    {
        this.DispatcherQueue.TryEnqueue(() => this.SaveError.StartBringIntoView());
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

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        this.Layout.Padding = new Thickness(args.NewSize.Width < 760 ? 16 : 24);
    }
}
