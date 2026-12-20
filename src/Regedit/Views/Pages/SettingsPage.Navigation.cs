// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private Section? _currentSection;
    private (string Query, bool Modified, double Offset)? _previousSearch;
    private int _navigationVersion;
    private (Control Target, RoutedEventHandler Loaded)? _pendingFocus;

    internal void CopyContextFrom(SettingsPage source)
    {
        this._previousSearch = source._previousSearch;

        var current = this._sections.First(section => section.Target == source._currentSection?.Target);
        this.SelectSection(current);
        foreach (var (section, original) in this._sections.Zip(source._sections))
        {
            section.Offset = original.Offset;
        }

        foreach (var (expander, original) in this.Expanders().Zip(source.Expanders()))
        {
            expander.IsExpanded = original.IsExpanded;
        }

        var shortcuts = source.ShortcutsScroll.Visibility == Visibility.Visible;
        this.ShowSettingsPage(shortcuts);
        if (shortcuts)
        {
            this.FocusWhenReady(this.PageBackButton, this.ShortcutsScroll, source.ShortcutsScroll.VerticalOffset);
            return;
        }

        this.SetSearchScope(source.ModifiedOnly);
        this.SettingsSearchBox.Text = source.SettingsSearchBox.Text;
        this.RefreshSearch();
        current.Offset = source.SearchResults.Visibility == Visibility.Visible
            ? source._currentSection!.Offset
            : source.SettingsScroll.VerticalOffset;
        if (this.SearchResults.Visibility == Visibility.Visible)
        {
            this.FocusWhenReady(this.SettingsSearchBox, this.ResultScroll, source.IsCurrentSearch ? source.ResultScroll.VerticalOffset : 0);
        }
        else
        {
            this.FocusWhenReady(this.SettingsSearchBox, this.SettingsScroll, current.Offset);
        }
    }

    private IEnumerable<SettingsExpander> Expanders() =>
        this._sections.SelectMany(section => section.Items).Select(item => item.Expander).OfType<SettingsExpander>().Distinct()
            .Concat(this.ShortcutGroups.Children.OfType<SettingsExpander>());

    internal void NavigateTo(SettingsTarget target, bool fromSearch = false)
    {
        this.CancelDeferredFocus();
        if (target == SettingsTarget.Search
            && this.SearchHost.Visibility == Visibility.Visible
            && (this.SettingsSearchBox.Text.Length > 0 || this.ModifiedOnly))
        {
            this.FocusWhenReady(this.SettingsSearchBox, this.ResultScroll, this.ResultScroll.VerticalOffset);
            return;
        }

        this._previousSearch = fromSearch ? (this._displayedQuery, this._displayedModified, this.ResultScroll.VerticalOffset) : null;
        this.ClearSearch();
        var shortcuts = target == SettingsTarget.KeyboardShortcuts;
        this.ShowSettingsPage(shortcuts);
        if (shortcuts)
        {
            this.FocusWhenReady(this.PageBackButton, this.ShortcutsScroll, 0);
            return;
        }

        if (target == SettingsTarget.Search)
        {
            this.SelectSection(this._sections.First(section => section.Target == SettingsTarget.General));
            this.FocusWhenReady(this.SettingsSearchBox, this.SettingsScroll, 0);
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

    private void ShowSettingsPage(bool shortcuts)
    {
        this.PageTitle.Text = shortcuts ? AppStrings.Settings_KeyboardShortcuts : AppStrings.Settings_Title;
        this.ShortcutsScroll.Visibility = shortcuts ? Visibility.Visible : Visibility.Collapsed;
        this.SettingsContent.Visibility = this.SearchHost.Visibility = shortcuts ? Visibility.Collapsed : Visibility.Visible;
        var returnToResults = this._previousSearch is not null;
        this.PageBackButton.Visibility = shortcuts || returnToResults ? Visibility.Visible : Visibility.Collapsed;
        var label = returnToResults ? AppStrings.Settings_BackToResults : AppStrings.Settings_BackToSettings;
        AutomationProperties.SetAutomationId(this.PageBackButton, returnToResults ? "ResultsBackButton" : "ShortcutsBackButton");
        AutomationProperties.SetName(this.PageBackButton, label);
        ToolTipService.SetToolTip(this.PageBackButton, label);
    }

    private void PageBack_Click(object sender, RoutedEventArgs args)
    {
        if (this._previousSearch is not { } previous)
        {
            this.NavigateTo(SettingsTarget.ShortcutsButton);
            return;
        }

        this.CancelDeferredFocus();
        this._previousSearch = null;
        this.ShowSettingsPage(shortcuts: false);
        this.SetSearchScope(previous.Modified);
        this.SettingsSearchBox.Text = previous.Query;
        this.RefreshSearch();
        this.ResultScroll.UpdateLayout();
        this.ResultScroll.ChangeView(null, previous.Offset, null, true);
        this.SettingsSearchBox.Focus(FocusState.Keyboard);
        this.SettingsSearchBox.SelectAll();
    }

    private void ClearSearchReturn()
    {
        this._previousSearch = null;
        this.PageBackButton.Visibility = Visibility.Collapsed;
    }

    private void Section_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (sender is Selector { SelectedIndex: >= 0 } selector && selector.SelectedIndex < this._sections.Count)
        {
            var section = this._sections[selector.SelectedIndex];
            if (section != this._currentSection || this.SearchResults.Visibility == Visibility.Visible)
            {
                this.CancelDeferredFocus();
                this.ClearSearchReturn();
                this.ClearSearch();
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
        this.SetSectionSelection(section);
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

    private void SetSectionSelection(Section? section)
    {
        // Tabbing through the sidebar must not dismiss the results.
        this.SectionList.SingleSelectionFollowsFocus = section is not null;
        this.SectionList.SelectedIndex = this.SectionPicker.SelectedIndex = section is null ? -1 : this._sections.IndexOf(section);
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

                var focus = FocusTarget(target);
                if (focus is not { IsEnabled: true } && prerequisite is not null)
                {
                    focus = FocusTarget(prerequisite);
                }

                focus?.Focus(FocusState.Keyboard);
                if (focus == this.SettingsSearchBox)
                {
                    this.SettingsSearchBox.SelectAll();
                }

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

    private static Control? FocusTarget(Control target) =>
        target is CommunityToolkit.WinUI.Controls.SettingsCard { Content: ContentPresenter }
            ? FocusManager.FindFirstFocusableElement(target) as Control
            : target;

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var compact = args.NewSize.Width < 760;
        this.Layout.Padding = new Thickness(compact ? 16 : 24);
        this.SectionList.Visibility = this.SectionTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        this.SectionPicker.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;

        var stacked = args.NewSize.Width < 720;
        Grid.SetRow(this.SearchHost, stacked ? 1 : 0);
        Grid.SetColumn(this.SearchHost, stacked ? 0 : 2);
        Grid.SetColumnSpan(this.SearchHost, stacked ? 4 : 1);
        this.SearchHost.Width = stacked ? double.NaN : 400;
        this.SearchHost.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        this.SearchHost.Margin = stacked ? new Thickness(0) : new Thickness(16, 0, 16, 0);
    }
}
