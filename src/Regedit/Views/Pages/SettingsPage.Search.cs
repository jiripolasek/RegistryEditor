// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using JPSoftworks.Regedit.Models.Settings;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private readonly DispatcherQueueTimer _searchTimer;
    private string _displayedQuery = string.Empty;
    private bool _refreshPending;
    private SettingsSearchRow[] _results = [];
    private SettingsSearchItem? _firstMatch;

    private bool IsCurrentSearch => this._displayedQuery == this.SettingsSearchBox.Text;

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
        if (this.ShortcutsScroll.Visibility == Visibility.Visible || !this.IsLoaded)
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

    private void ClearSearch()
    {
        this.SettingsSearchBox.Text = string.Empty;
        this.RefreshSearch();
    }

    private bool NeedsPrerequisite(SettingsTarget target) => target switch
    {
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
        this._displayedQuery = query;
        if (string.IsNullOrWhiteSpace(query))
        {
            this.SearchResults.Visibility = Visibility.Collapsed;
            this.SettingsScroll.Visibility = Visibility.Visible;
            this.SetSectionSelection(this._currentSection);
            this._results = [];
            this._firstMatch = null;
            this.ResultRepeater.ItemsSource = null;
            return;
        }

        var search = SettingsSearchItem.Find(this._searchIndex, query);
        var matches = search.Items;
        this._firstMatch = matches.FirstOrDefault();
        var items = SettingsSearchItem.GroupMatches(matches, this.NeedsPrerequisite).ToArray();
        var count = matches.Count(item => !item.IsHeading);
        this.ResultCount.Text = items.Length == 0
            ? AppStrings.SettingsNoMatches
            : string.Format(AppStrings.SettingsMatchesFormat, count == 0 ? matches.Length : count);

        // A live edit should not recreate a slider or combo box while it's in use.
        if (sameQuery && items.SequenceEqual(this._results.Select(row => row.Item)))
        {
            return;
        }

        var offset = sameQuery ? this.ResultScroll.VerticalOffset : 0;
        this._results = items.Select(item => new SettingsSearchRow(
            item, this._editors.GetValueOrDefault(item.Target), search.Terms)).ToArray();
        this.UpdatePreviews();
        if (this.SearchResults.Visibility != Visibility.Visible)
        {
            this.SettingsScroll.Visibility = Visibility.Collapsed;
            this.SearchResults.Visibility = Visibility.Visible;
            // Keep the current section for Escape, leaving every section available for navigation.
            this.SetSectionSelection(null);
        }

        this.NoMatchesHint.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        this.NoMatchesHint.Text = AppStrings.SettingsNoMatchesHint;
        this.ResultRepeater.ItemsSource = this._results;
        this.ResultScroll.ChangeView(null, offset, null, true);
    }

    private void UpdatePreviews()
    {
        foreach (var row in this._results)
        {
            if (row.Editor is null && row.Item.Group is not null)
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
        if (args.PropertyName is not (nameof(this.ViewModel.ShowKeysInList) or nameof(this.ViewModel.UseCustomDataFont)))
        {
            return;
        }

        this.QueueSearchRefresh();
    }

    private void QueueSearchRefresh()
    {
        if (this._refreshPending)
        {
            return;
        }

        // Let two-way bindings and the preference notification finish before changing the repeater.
        this._refreshPending = this.DispatcherQueue.TryEnqueue(() =>
        {
            this._refreshPending = false;
            if (this.IsLoaded
                && this.IsCurrentSearch
                && this.SearchResults.Visibility == Visibility.Visible)
            {
                this.UpdatePreviews();
                this.RefreshSearch(preferencesChanged: true);
            }
        });
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && this.SettingsSearchBox.Text.Length > 0)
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
        // The repeater indexes the template root.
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
