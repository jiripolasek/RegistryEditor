// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Models.Settings;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private readonly DispatcherQueueTimer _searchTimer;
    private string _displayedQuery = string.Empty;
    private SettingsSearchItem[] _results = [];

    private void SearchSettings_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (this.SearchHost.Visibility == Visibility.Visible)
        {
            args.Handled = true;
            this.CancelDeferredFocus();
            this.SettingsSearchBox.Focus(FocusState.Keyboard);
            this.SettingsSearchBox.SelectAll();
        }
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
        this._searchTimer.Start();
    }

    private void RefreshSearch()
    {
        this._searchTimer.Stop();
        var query = this.SettingsSearchBox.Text;
        if (this._displayedQuery == query || this.ShortcutsScroll.Visibility == Visibility.Visible)
        {
            return;
        }

        this._displayedQuery = query;
        if (string.IsNullOrWhiteSpace(query))
        {
            this.SearchResults.Visibility = Visibility.Collapsed;
            this.SettingsContent.Visibility = Visibility.Visible;
            this._results = [];
            this.ResultRepeater.ItemsSource = null;
            return;
        }

        this._results = SettingsSearchItem.Find(this._searchIndex, query);
        this.SettingsContent.Visibility = Visibility.Collapsed;
        this.SearchResults.Visibility = Visibility.Visible;
        this.NoMatchesHint.Visibility = this._results.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        this.ResultCount.Text = this._results.Length == 0
            ? AppStrings.SettingsNoMatches
            : string.Format(AppStrings.SettingsMatchesFormat, this._results.Length);
        this.ResultRepeater.ItemsSource = this._results;
        this.ResultScroll.ChangeView(null, 0, null, true);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && this.SettingsSearchBox.Text.Length > 0)
        {
            args.Handled = true;
            this.SettingsSearchBox.Text = string.Empty;
            return;
        }

        if (args.Key is not (VirtualKey.Enter or VirtualKey.Up or VirtualKey.Down))
        {
            return;
        }

        // Enter and arrows must use the current text even before the debounce timer fires.
        this.RefreshSearch();
        if (this._results.Length == 0)
        {
            return;
        }

        args.Handled = true;
        if (args.Key == VirtualKey.Enter)
        {
            this.NavigateTo(this._results[0].Target);
        }
        else
        {
            this.FocusResult(args.Key == VirtualKey.Up ? this._results.Length - 1 : 0);
        }
    }

    private void ResultCard_Invoked(object? sender, EventArgs args)
    {
        if (this._displayedQuery != this.SettingsSearchBox.Text)
        {
            this.RefreshSearch();
            return;
        }

        var index = this.ResultRepeater.GetElementIndex((UIElement)sender!);
        if (index >= 0 && index < this._results.Length)
        {
            this.NavigateTo(this._results[index].Target);
        }
    }

    private void ResultCard_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            this.SettingsSearchBox.Focus(FocusState.Keyboard);
            this.SettingsSearchBox.Text = string.Empty;
        }
        else if (args.Key is VirtualKey.Up or VirtualKey.Down)
        {
            args.Handled = true;
            var index = this.ResultRepeater.GetElementIndex((UIElement)sender);
            this.FocusResult(index + (args.Key == VirtualKey.Up ? -1 : 1));
        }
    }

    private void FocusResult(int index)
    {
        if (index < 0 || index >= this._results.Length)
        {
            this.SettingsSearchBox.Focus(FocusState.Keyboard);
            return;
        }

        this.ResultScroll.UpdateLayout();
        var card = (Control)this.ResultRepeater.GetOrCreateElement(index);
        card.Focus(FocusState.Keyboard);
        card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }
}
