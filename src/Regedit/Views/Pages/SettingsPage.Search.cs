// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private readonly DispatcherQueueTimer _searchTimer;
    private string _displayedQuery = string.Empty;
    private bool _displayedModified;
    private bool _refreshPending;
    private uint? _sliderPointerId;
    private SettingsTarget? _keyboardEdit;
    private SettingsSearchRow[] _results = [];
    private SettingsSearchItem? _firstMatch;

    private bool ModifiedOnly => this.ModifiedFilter.IsChecked;

    private bool IsCurrentSearch => this._displayedQuery == this.SettingsSearchBox.Text && this._displayedModified == this.ModifiedOnly;

    private void TrackResultSliderDrag()
    {
        // The slider thumb handles these events before they reach the repeater.
        this.ResultRepeater.AddHandler(PointerPressedEvent, new PointerEventHandler(this.Result_PointerPressed), true);
        var endDrag = new PointerEventHandler(this.Result_PointerEnded);
        this.ResultRepeater.AddHandler(PointerReleasedEvent, endDrag, true);
        this.ResultRepeater.AddHandler(PointerCanceledEvent, endDrag, true);
        this.ResultRepeater.AddHandler(PointerCaptureLostEvent, endDrag, true);
    }

    private void Result_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!this.ModifiedOnly
            || this._sliderPointerId is not null
            || !args.GetCurrentPoint(this.ResultRepeater).Properties.IsLeftButtonPressed)
        {
            return;
        }

        for (var element = args.OriginalSource as DependencyObject;
             element is not null && element != this.ResultRepeater;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is Slider)
            {
                this._keyboardEdit = null;
                this._sliderPointerId = args.Pointer.PointerId;
                break;
            }
        }
    }

    private void Result_PointerEnded(object sender, PointerRoutedEventArgs args)
    {
        if (this._sliderPointerId == args.Pointer.PointerId)
        {
            this._sliderPointerId = null;
            this.QueueSearchRefresh();
        }
    }

    private void SearchSettings_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = this.TryFocusSearch();
    }

    internal bool TryFocusSearch()
    {
        if (this.SearchHost.Visibility != Visibility.Visible)
        {
            return false;
        }

        this.CancelDeferredFocus();
        this.SettingsSearchBox.Focus(FocusState.Keyboard);
        this.SettingsSearchBox.SelectAll();
        return true;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs args)
    {
        this._searchTimer.Stop();
        if (this.ShortcutsScroll.Visibility == Visibility.Visible || !this.IsLoaded || this.IsCurrentSearch)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(this.SettingsSearchBox.Text))
        {
            this.RefreshSearch();
            return;
        }

        this.CancelDeferredFocus();
        this.ClearSearchReturn();
        this._searchTimer.Start();
    }

    private bool IsModified(SettingsTarget target) => target == SettingsTarget.RegistryAccess
        ? this._agentWorkspace is { RegistryAccessError: null, RegistryAccess: not AgentRegistryAccess.AskBeforeExpanding }
        : this.ViewModel.IsModified(target);

    private void SearchScope_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        // Reserve the measured width of the localized scope without covering the native clear button.
        this.SettingsSearchBox.Padding = new Thickness(args.NewSize.Width + 10, 5, 10, 6);
    }

    private void SetSearchScope(bool modified)
    {
        this.AllSettingsFilter.IsChecked = !modified;
        this.ModifiedFilter.IsChecked = modified;
        this.ModifiedScopeLabel.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
        var label = string.Format(AppStrings.SettingsSearch_ScopeFormat, modified ? this.ModifiedFilter.Text : this.AllSettingsFilter.Text);
        AutomationProperties.SetName(this.SearchScopeButton, label);
        ToolTipService.SetToolTip(this.SearchScopeButton, label);
    }

    private void SearchScope_Click(object sender, RoutedEventArgs args)
    {
        this.CancelDeferredFocus();
        this.ClearSearchReturn();
        this.SetSearchScope(ReferenceEquals(sender, this.ModifiedFilter));
        this.RefreshSearch();
        this.SettingsSearchBox.Focus(FocusState.Programmatic);
    }

    private void ClearSearch()
    {
        this.SetSearchScope(modified: false);
        this.SettingsSearchBox.Text = string.Empty;
        this.RefreshSearch();
    }

    private bool NeedsPrerequisite(SettingsTarget target) => target switch
    {
        SettingsTarget.StartupMode => !this.ViewModel.UsesStartupWorkspace,
        SettingsTarget.ShowKeys => !this.ViewModel.ShowKeysInList,
        SettingsTarget.CustomDataFont => !this.ViewModel.UseCustomDataFont,
        _ => false
    };

    private void RefreshSearch(bool preferencesChanged = false)
    {
        this._searchTimer.Stop();
        var sameQuery = this.IsCurrentSearch;
        if ((sameQuery && !preferencesChanged) || this.ShortcutsScroll.Visibility == Visibility.Visible)
        {
            return;
        }

        var query = this.SettingsSearchBox.Text;
        var modified = this.ModifiedOnly;
        if (!sameQuery)
        {
            this._sliderPointerId = null;
            this._keyboardEdit = null;
        }

        this._displayedQuery = query;
        this._displayedModified = modified;
        if (string.IsNullOrWhiteSpace(query) && !modified)
        {
            var wasSearching = this.SearchResults.Visibility == Visibility.Visible;
            this.SearchResults.Visibility = Visibility.Collapsed;
            this.SettingsScroll.Visibility = Visibility.Visible;
            this.SetSectionSelection(this._currentSection);
            if (wasSearching && this._currentSection is { } section)
            {
                this.SettingsScroll.UpdateLayout();
                this.SettingsScroll.ChangeView(null, section.Offset, null, true);
            }

            this._results = [];
            this._firstMatch = null;
            this.ResultRepeater.ItemsSource = null;
            return;
        }

        // Keep the focused editor and its reset button in place while arrowing through the default.
        bool Include(SettingsTarget target) => target == this._keyboardEdit || this.IsModified(target);
        var search = SettingsSearchItem.Find(this._searchIndex, query, modified ? Include : null);
        var matches = search.Items;
        this._firstMatch = matches.FirstOrDefault();
        var items = SettingsSearchItem.GroupMatches(matches, this.NeedsPrerequisite).ToArray();
        var count = matches.Count(item => !item.IsHeading);
        var emptyQuery = string.IsNullOrWhiteSpace(query);
        this.ResultCount.Text = items.Length == 0
            ? emptyQuery ? AppStrings.SettingsSearch_NoModified : AppStrings.SettingsSearch_NoMatches
            : string.Format(
                emptyQuery ? AppStrings.SettingsSearch_ModifiedFormat : AppStrings.SettingsSearch_MatchesFormat,
                count == 0 ? matches.Length : count);

        // A live edit should not recreate a slider or combo box while it's in use.
        bool CanRestore(SettingsSearchItem item) => modified && !item.IsHeading && Include(item.Target);
        if (sameQuery
            && items.Length == this._results.Length
            && items.Select((item, index) => this._results[index].Item == item && this._results[index].CanRestore == CanRestore(item))
                .All(same => same))
        {
            return;
        }

        var offset = sameQuery ? this.ResultScroll.VerticalOffset : 0;
        this._results = items.Select(item => new SettingsSearchRow(
            item, this._editors.GetValueOrDefault(item.Target), search.TermsFor(item), CanRestore(item))).ToArray();
        this.UpdatePreviews();
        if (this.SearchResults.Visibility != Visibility.Visible)
        {
            if (this._currentSection is { } section)
            {
                section.Offset = this.SettingsScroll.VerticalOffset;
            }

            this.SettingsScroll.Visibility = Visibility.Collapsed;
            this.SearchResults.Visibility = Visibility.Visible;
            // Keep the current section for Escape, leaving every section available for navigation.
            this.SetSectionSelection(null);
        }

        this.NoMatchesHint.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        this.NoMatchesHint.Text = modified ? AppStrings.SettingsSearch_ModifiedHint : AppStrings.SettingsSearch_NoMatchesHint;
        this.ResultRepeater.ItemsSource = this._results;
        this.ResultScroll.ChangeView(null, offset, null, true);
    }

    private void UpdatePreviews()
    {
        foreach (var row in this._results)
        {
            if (row.Item.Target == SettingsTarget.StartupWorkspace || row.Editor is null && row.Item.Group is not null)
            {
                row.UpdatePreview(this.ViewModel);
            }
        }
    }

    private void SearchPreferenceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (this.SearchResults.Visibility != Visibility.Visible || this._refreshPending)
        {
            return;
        }

        this.UpdatePreviews();
        if (!this.ModifiedOnly
            && args.PropertyName is not (nameof(this.ViewModel.ShowKeysInList) or nameof(this.ViewModel.UseCustomDataFont)
                or nameof(this.ViewModel.UsesStartupWorkspace)))
        {
            return;
        }

        this.QueueSearchRefresh();
    }

    private void QueueSearchRefresh()
    {
        if (this._refreshPending || this._sliderPointerId is not null)
        {
            return;
        }

        // Let two-way bindings and the preference notification finish before changing the repeater.
        this._refreshPending = this.DispatcherQueue.TryEnqueue(() =>
        {
            this._refreshPending = false;
            if (this.IsLoaded
                && this.IsCurrentSearch
                && this._sliderPointerId is null
                && this.SearchResults.Visibility == Visibility.Visible)
            {
                this.UpdatePreviews();
                this.RefreshSearch(preferencesChanged: true);
            }
        });
    }

    private void RestoreDefault_Click(object sender, RoutedEventArgs args)
    {
        if (this.CurrentResult((UIElement)sender) is { CanRestore: true } row)
        {
            this.SettingsSearchBox.Focus(FocusState.Keyboard);
            if (row.Item.Target == SettingsTarget.RegistryAccess && this._restoreRegistryAccess is { } restore)
            {
                if (!restore())
                {
                    this.NavigateTo(row.Item.Target, fromSearch: true);
                }

                return;
            }

            this.ViewModel.RestoreDefault(row.Item.Target);
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && (this.SettingsSearchBox.Text.Length > 0 || this.ModifiedOnly))
        {
            args.Handled = true;
            this.ClearSearch();
            return;
        }

        if (args.Key is not (VirtualKey.Enter or VirtualKey.Up or VirtualKey.Down))
        {
            return;
        }

        // Enter and arrows must use the current text even before the debounce timer fires.
        this.RefreshSearch();
        if (this._firstMatch is null)
        {
            return;
        }

        args.Handled = true;
        if (args.Key == VirtualKey.Enter)
        {
            this.NavigateTo(this._firstMatch.Target, fromSearch: true);
        }
        else
        {
            var direction = args.Key == VirtualKey.Up ? -1 : 1;
            this.FocusResult(direction < 0 ? this._results.Length - 1 : 0, direction);
        }
    }

    private void ResultHeading_Click(object sender, RoutedEventArgs args) => this.OpenResult((UIElement)sender);

    private void ResultCard_Invoked(object? sender, EventArgs args) => this.OpenResult((UIElement)sender!);

    private int ResultIndex(UIElement element)
    {
        // The repeater indexes the template root, which also contains the restore button for settings.
        while (VisualTreeHelper.GetParent(element) is UIElement parent && parent != this.ResultRepeater)
        {
            element = parent;
        }

        return this.ResultRepeater.GetElementIndex(element);
    }

    private SettingsSearchRow? CurrentResult(UIElement element)
    {
        if (!this.IsCurrentSearch)
        {
            this.RefreshSearch();
            return null;
        }

        return this._results.ElementAtOrDefault(this.ResultIndex(element));
    }

    private void OpenResult(UIElement element)
    {
        if (this.CurrentResult(element) is { } row)
        {
            this.NavigateTo(row.Item.Target, fromSearch: true);
        }
    }

    private void ResultEditor_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (this.ModifiedOnly
            && args.OriginalSource is Slider or ComboBox
            && args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End
                or VirtualKey.PageUp or VirtualKey.PageDown)
        {
            this._keyboardEdit = this.CurrentResult((UIElement)sender)?.Item.Target;
        }
    }

    private void ResultEditor_LostFocus(object sender, RoutedEventArgs args)
    {
        if (this._keyboardEdit is not null)
        {
            this._keyboardEdit = null;
            this.QueueSearchRefresh();
        }
    }

    private void ResultEditor_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        // Let dropdowns and sliders handle their own arrow keys.
        if (args.Key == VirtualKey.Escape || args.OriginalSource is ToggleSwitch)
        {
            this.ResultCard_PreviewKeyDown(sender, args);
        }
    }

    private void ResultCard_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            this.SettingsSearchBox.Focus(FocusState.Keyboard);
            this.ClearSearch();
        }
        else if (args.Key is VirtualKey.Up or VirtualKey.Down)
        {
            args.Handled = true;
            var index = this.ResultIndex((UIElement)sender);
            var direction = args.Key == VirtualKey.Up ? -1 : 1;
            this.FocusResult(index + direction, direction);
        }
    }

    private void FocusResult(int index, int direction)
    {
        this.ResultScroll.UpdateLayout();
        for (; index >= 0 && index < this._results.Length; index += direction)
        {
            // Tab reaches every heading. Arrows move between results, skipping context-only headings.
            if (this._results[index].Item is { IsHeading: true } heading && heading != this._firstMatch)
            {
                continue;
            }

            var row = this.ResultRepeater.GetOrCreateElement(index);
            row.UpdateLayout();
            var target = row as Button ?? FocusManager.FindFirstFocusableElement(row) as Control;
            if (target?.Focus(FocusState.Keyboard) == true)
            {
                row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                return;
            }
        }

        this.SettingsSearchBox.Focus(FocusState.Keyboard);
    }
}
