// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private Section? _currentSection;
    private int _navigationVersion;
    private (Control Target, RoutedEventHandler Loaded)? _pendingFocus;

    internal void NavigateTo(SettingsTarget target)
    {
        this.CancelDeferredFocus();
        this.SettingsSearchBox.Text = string.Empty;
        this.RefreshSearch();
        var shortcuts = target == SettingsTarget.KeyboardShortcuts;
        this.PageTitle.Text = shortcuts ? AppStrings.KeyboardShortcuts : AppStrings.Settings;
        this.ShortcutsScroll.Visibility = this.ShortcutsBackButton.Visibility = shortcuts ? Visibility.Visible : Visibility.Collapsed;
        this.SettingsContent.Visibility = this.SearchHost.Visibility = shortcuts ? Visibility.Collapsed : Visibility.Visible;
        this.SearchResults.Visibility = Visibility.Collapsed;
        if (shortcuts)
        {
            this.FocusWhenReady(this.ShortcutsBackButton, this.ShortcutsScroll, 0);
            return;
        }

        foreach (var section in this._sections)
        {
            if (section.Target == target)
            {
                this.SelectSection(section);
                this.FocusWhenReady(section.Items[0].Control, this.SettingsScroll, 0);
                return;
            }

            foreach (var item in section.Items)
            {
                if (item.Target != target)
                {
                    continue;
                }

                this.SelectSection(section);
                if (item.Expander is not null)
                {
                    item.Expander.IsExpanded = true;
                }

                this.FocusWhenReady(item.Control, this.SettingsScroll, prerequisite: item.Prerequisite, heading: item.Heading);
                return;
            }
        }

        // Elevated windows do not expose agent settings.
        this.NavigateTo(SettingsTarget.General);
    }

    private void Section_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (sender is Selector { SelectedIndex: >= 0 } selector && selector.SelectedIndex < this._sections.Count)
        {
            var section = this._sections[selector.SelectedIndex];
            if (section != this._currentSection)
            {
                this.CancelDeferredFocus();
                this.SelectSection(section);
            }
        }
    }

    private void SelectSection(Section section)
    {
        if (this._currentSection == section)
        {
            return;
        }

        if (this._currentSection is { } previous)
        {
            previous.Offset = this.SettingsScroll.VerticalOffset;
            previous.Panel.Visibility = Visibility.Collapsed;
        }

        this._currentSection = section;
        section.Panel.Visibility = Visibility.Visible;
        this.SectionTitle.Text = section.Title;
        AutomationProperties.SetAutomationId(this.SectionTitle, $"Settings{section.Target}Heading");
        this.SectionList.SelectedIndex = this.SectionPicker.SelectedIndex = this._sections.IndexOf(section);
        if (section.Target is SettingsTarget.RegistryView or SettingsTarget.FileEditor or SettingsTarget.Terminal)
        {
            _ = this.ViewModel.LoadFontFamiliesAsync(SystemFonts.GetFontFamilies);
        }

        if (this.IsLoaded)
        {
            this.SettingsScroll.UpdateLayout();
            this.SettingsScroll.ChangeView(null, section.Offset, null, true);
        }
    }

    private void CancelDeferredFocus()
    {
        this._navigationVersion++;
        if (this._pendingFocus is { } pending)
        {
            pending.Target.Loaded -= pending.Loaded;
            this._pendingFocus = null;
        }
    }

    private void FocusWhenReady(
        Control target,
        ScrollViewer scroll,
        double? offset = null,
        Control? prerequisite = null,
        FrameworkElement? heading = null)
    {
        var version = this._navigationVersion;
        if (!target.IsLoaded)
        {
            this._pendingFocus = (target, TargetLoaded);
            target.Loaded += TargetLoaded;
            return;
        }

        // Let newly visible cards measure before scrolling. A newer navigation always wins.
        this.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (version != this._navigationVersion || !this.IsLoaded || !target.IsLoaded)
                {
                    return;
                }

                scroll.UpdateLayout();
                if (offset.HasValue)
                {
                    scroll.ChangeView(null, offset.Value, null, true);
                }

                var focus = !target.IsEnabled && prerequisite is not null ? prerequisite : target;
                focus.Focus(FocusState.Keyboard);
                if (!offset.HasValue)
                {
                    (heading ?? target).StartBringIntoView(
                        new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = heading is null ? 0.45 : 0 });
                }
            });

        void TargetLoaded(object sender, RoutedEventArgs args)
        {
            target.Loaded -= TargetLoaded;
            if (version == this._navigationVersion)
            {
                this._pendingFocus = null;
                this.FocusWhenReady(target, scroll, offset, prerequisite, heading);
            }
        }
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var compact = args.NewSize.Width < 760;
        this.Layout.Padding = new Thickness(compact ? 16 : 24);
        this.SectionList.Visibility = this.SectionTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        this.SectionPicker.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;

        var stacked = args.NewSize.Width < 640;
        Grid.SetRow(this.SearchHost, stacked ? 1 : 0);
        Grid.SetColumn(this.SearchHost, stacked ? 0 : 2);
        Grid.SetColumnSpan(this.SearchHost, stacked ? 4 : 1);
        this.SearchHost.Width = stacked ? double.NaN : 340;
        this.SearchHost.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        this.SearchHost.Margin = stacked ? new Thickness(0) : new Thickness(16, 0, 16, 0);
    }
}
