// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Notifications;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Snapshots;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Input;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Tools;
using JPSoftworks.Regedit.Views.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class InvestigationPage : Page, IPanelView
{
    private readonly WindowDialogPresenter _dialogs;
    private readonly ToolCommand _inspectCommand;
    private readonly Button? _inspectCurrentValue;
    private readonly List<ToolCommand> _itemCommands = [];
    private NotificationHandle? _notification;
    private Action? _detachRunCommands;
    private bool _detailsExpanded, _detailsCollapsed;
    private bool _docked;
    private bool _restoringSelection;

    private static string InspectCurrentValueLabel => AppStrings.SearchResults_InspectCurrentValue;

    internal InvestigationViewModel ViewModel { get; }

    internal SearchResultsViewModel? Search => this.ViewModel as SearchResultsViewModel;

    internal WorkspacesViewModel? Workspaces => this.ViewModel as WorkspacesViewModel;

    internal SavedSearchesViewModel? Saved => this.ViewModel as SavedSearchesViewModel;

    internal bool IsSearch => this.Search is not null;

    internal string? SearchScopeDescription => this.Search?.ScopeDescription;

    internal bool IsWorkspace => this.Workspaces is not null;

    internal bool IsSaved => this.Saved is not null;

    internal Button MenuButton => this.PageHeader.MenuButton;

    // The inner list of the column control; selection, menus, density and scrolling helpers act on it.
    private ListView Results => this.ResultColumns.ListView;

    private bool IsWide => !this._docked && this.Layout.ActualWidth - this.Layout.Padding.Left - this.Layout.Padding.Right >= 1000;

    internal InvestigationPage(
        InvestigationViewModel viewModel,
        WindowDialogPresenter dialogs,
        INotificationService notifications,
        double listSpacing,
        ColumnLayoutPersistence? layouts = null)
    {
        this.ViewModel = viewModel;
        this._dialogs = dialogs;
        this.InitializeComponent();
        this.LocalControls.PresentationChanged += (_, _) => this.ResultColumns.ShowColumns = this.LocalControls.ShowColumns;
        this.InitializeResults(layouts);
        if (this.IsSearch)
        {
            ListContextMenu.Attach(this.Results, this.CreateResultMenu);
        }

        this.SearchContext.Visibility = this.IsSearch ? Visibility.Visible : Visibility.Collapsed;
        this.Count.Visibility = this.IsSearch ? Visibility.Collapsed : Visibility.Visible;
        this.ApplyListSpacing(listSpacing);
        var inspect = new ToolCommand(
            AppStrings.ToolPanel_ShowDetails, Symbol.View, this.IsSearch ? ToolCommandPlacement.Overflow : ToolCommandPlacement.Primary)
        {
            AutomationId = "InspectDetails", IsToggle = true, ShortcutText = "Alt+P"
        };
        inspect.Command = new RelayCommand(() =>
        {
            this._detailsExpanded = inspect.IsChecked;
            this._detailsCollapsed = !inspect.IsChecked;
            this.ShowSelection(this.ViewModel.Selected);
        });
        this._inspectCommand = inspect;
        this.LocalControls.SetPreviewCommand(inspect);
        this.BuildItemCommands();
        this.ItemCommands.SetCommands(this._itemCommands.Where(command => command != this._inspectCommand));
        var panelSearch = new PanelSearch(
            this.IsSearch ? AppStrings.Investigation_FilterSearchResults : AppStrings.Investigation_FilterToolItems,
            this.IsSearch ? "SearchResultFilter" : "ToolSearch",
            this.IsSearch ? AppStrings.Investigation_FilterResultsEllipsis :
            this.IsWorkspace ? AppStrings.Workspace_SearchWorkspacesEllipsis : AppStrings.SavedSearch_SearchSavedSearchesEllipsis,
            AppStrings.Investigation_FilterByNameOrPath, () => this.Search?.Filter ?? viewModel.Query, text => this.SetFilter(text));
        this.PanelSearch = panelSearch;
        this.LocalControls.SearchPlaceholder = panelSearch.Placeholder;
        this.LocalControls.SearchName
            = this.IsSearch ? AppStrings.Investigation_FilterSearchResults : AppStrings.Investigation_FilterToolItems;
        this.LocalControls.SearchText = this.Search?.Filter ?? viewModel.Query;
        AutomationProperties.SetAutomationId(this.LocalControls.SearchBox, this.IsSearch ? "SearchResultFilter" : "ToolSearch");
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SearchResultsViewModel.Filter) or nameof(InvestigationViewModel.Query))
            {
                this.LocalControls.SearchText = this.Search?.Filter ?? viewModel.Query;
                panelSearch.NotifyTextChanged();
            }
        };

        this.Details.InspectValueRequested += this.InspectValue;
        this.Details.CopyBytesRequested += value => viewModel.CopyExactBytesCommand.Execute(value);
        viewModel.CopyTextRequested += ClipboardText.Set;
        var notificationKey = "investigation-" + Guid.NewGuid().ToString("N");
        viewModel.Notice += (title, message, kind) =>
        {
            this._notification = StatusNotifications.Show(notifications, title, message, kind, key: notificationKey);
        };
        viewModel.NameRequested += this.RequestNameAsync;
        Action? restoreViewport = null;
        viewModel.RowsReplacing += () =>
        {
            restoreViewport = ResultListViewport.Capture(this.Results, viewModel.DisplayRows);
            this._restoringSelection = true;
        };
        viewModel.SelectionRestored += selected =>
        {
            try
            {
                this.ResultColumns.RestoreSelection(selected);
            }
            finally
            {
                this._restoringSelection = false;
            }

            this.ShowSelection(selected);
            restoreViewport?.Invoke();
            restoreViewport = null;
        };
        if (this.Workspaces is { } workspaces)
        {
            workspaces.PreviewRequested += this.PreviewWorkspaceAsync;
            workspaces.ConfirmRemote += this._dialogs.ConfirmWorkspaceConnectionsAsync;
        }

        if (this.Search is { } search)
        {
            this._inspectCurrentValue = new Button { Content = InspectCurrentValueLabel, Command = search.InspectCurrentValueCommand };
            AutomationProperties.SetAutomationId(this._inspectCurrentValue, "InspectCurrentValue");
            search.InspectCurrentValueRequested += this.ShowCurrentValueAsync;
            search.RunStarted += this.DismissNotification;
            search.ResultSelected += row =>
            {
                this._restoringSelection = true;
                try
                {
                    this.ResultColumns.RestoreSelection((object[])[row]);
                }
                finally
                {
                    this._restoringSelection = false;
                }

                this.ShowSelection(search.Selected);
                this.Results.ScrollIntoView(row);
            };
            this.Results.Loaded += (_, _) =>
            {
                if (search.Selected is [var row])
                {
                    this.Results.ScrollIntoView(row);
                }
            };
            MiddleClick.Attach(
                this.Results, args => MiddleClick.Container<ListViewItem>(this.Results, args)?.Content as InvestigationRow,
                row => search.OpenInBackgroundCommand.Execute(row));
        }
    }

    public string PanelCommandsId => "ItemCommands";

    public IReadOnlyList<ToolCommand> PanelCommands =>
        (ToolCommand[])[.. this._itemCommands, this.LocalControls.ViewCommand];

    public PanelSearch? PanelSearch { get; }

    public void SetDocked(bool docked)
    {
        this._docked = docked;
        this.Layout.Style = docked ? null : (Style)Application.Current.Resources["ToolPageSurfaceStyle"];
        this.PageHeader.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        this.Count.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        this.ResultColumns.ShowColumns = this.LocalControls.ShowColumns;
        this.Collection.RowSpacing = docked ? 0 : 8;
        this.SearchContext.Margin = docked ? new Thickness(12, 0, 12, 0) : new Thickness(0);

        // The panel header renders the filter and item commands; the page keeps its own bar in place.
        this.LocalControls.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        this.ShowSelection(this.ViewModel.Selected);
    }

    internal void CopyContextFrom(InvestigationPage source)
    {
        this._detailsExpanded = source._detailsExpanded;
        this._detailsCollapsed = source._detailsCollapsed;
        this.LocalControls.ShowColumns = source.LocalControls.ShowColumns;
        var firstRow = this.IsSearch ? source.ViewModel.DisplayRows.FirstOrDefault() : null;
        var offset = firstRow is null ? null : ResultListViewport.FindScrollViewer(source.Results)?.VerticalOffset;
        HashSet<string>? names = null;
        if (!this.IsSearch)
        {
            names = source.ViewModel.Selected.Select(row => row.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
            this.ViewModel.Query = source.ViewModel.Query;
        }

        if (this.Results.IsLoaded)
        {
            Restore();
        }
        else
        {
            this.Results.Loaded += RestoreSelection;
        }

        void RestoreSelection(object sender, RoutedEventArgs args)
        {
            this.Results.Loaded -= RestoreSelection;
            Restore();
        }

        void Restore()
        {
            // A rerun can replace the copied search rows before the new list loads.
            var selected = this.ViewModel.Selected;
            if (names is not null)
            {
                selected = this.ViewModel.DisplayRows.Where(row => names.Contains(row.Title)).ToArray();
            }

            this._restoringSelection = true;
            try
            {
                this.ResultColumns.RestoreSelection(selected);
            }
            finally
            {
                this._restoringSelection = false;
            }

            this.ViewModel.Selected = selected;
            this.ShowSelection(selected);
            if (offset.HasValue)
            {
                // Allow the new list to measure and finish bringing the selection into view first.
                this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (this.Results.IsLoaded && this.ViewModel.Selected == selected
                        && this.ViewModel.DisplayRows.FirstOrDefault() == firstRow)
                    {
                        this.Results.UpdateLayout();
                        ResultListViewport.FindScrollViewer(this.Results)?.ChangeView(null, offset, null, true);
                    }
                });
            }
        }
    }

    private void InitializeResults(ColumnLayoutPersistence? layouts)
    {
        var anomalySearch = this.Search?.Search.Options.FindAnomalies == true;
        if (anomalySearch || !this.IsSearch)
        {
            var declared = this.ResultColumns.Columns.ToArray();
            if (anomalySearch)
            {
                declared[0].Header = AppStrings.InvestigationColumn_Name;
                declared[2].Header = AppStrings.InvestigationColumn_Finding;
            }
            else
            {
                declared[0].Header = AppStrings.InvestigationColumn_Name;
                declared[1].Header
                    = this.IsWorkspace ? AppStrings.InvestigationColumn_Contents : AppStrings.InvestigationColumn_RegistryScope;
                declared[2].Header = AppStrings.SavedSearch_FindColumn;
            }

            this.ResultColumns.Columns.Clear();
            foreach (var column in this.IsWorkspace ? declared.Take(2) : declared)
            {
                this.ResultColumns.Columns.Add(column);
            }
        }

        var list = this.Results;
        AutomationProperties.SetName(list, this.IsSearch ? AppStrings.Investigation_Results : AppStrings.Investigation_Items);
        list.ItemContainerStyle = (Style)Application.Current.Resources["ToolListItemStyle"];
        list.DoubleTapped += this.Results_DoubleTapped;
        list.PreviewKeyDown += this.Results_KeyDown;
        list.SelectionChanged += this.Selection_Changed;
        this.ResultColumns.ItemAutomationName = item => (item as InvestigationRow)?.AccessibleName;
        if (layouts is not null)
        {
            var listId = anomalySearch ? "AnomalyResults" :
                this.IsSearch ? "SearchResults" :
                this.IsWorkspace ? "Workspaces" : "SavedSearches";
            layouts.Attach(this.ResultColumns, listId);
        }
    }

    private void BuildItemCommands()
    {
        if (this.Search is { } search)
        {
            this.AddRunCommands(search.RunCommand, search.RunCancelCommand);
            this._itemCommands.Add(
                new ToolCommand(AppStrings.SearchResults_OpenResult, Symbol.Forward)
                {
                    AutomationName = AppStrings.SearchResults_OpenSelectedResult,
                    ToolTip = AppStrings.SearchResults_OpenSelectedResultEnter,
                    ShortcutText = "Enter",
                    Command = search.OpenCommand,
                    Attach = button => MiddleClick.Attach(
                        button, _ => this.ViewModel.Selected is [var row] ? row : null,
                        row => search.OpenInBackgroundCommand.Execute(row))
                });
            this._itemCommands.Add(
                new ToolCommand(AppStrings.Navigation_OpenInNewTab, Symbol.NewWindow, ToolCommandPlacement.Overflow)
                {
                    IconSource = (IconSource)Application.Current.Resources["OpenInNewTabIcon"],
                    Command = search.OpenNewTabCommand,
                    Attach = button => MiddleClick.Attach(
                        button, _ => this.ViewModel.Selected is [var row] ? row : null,
                        row => search.OpenInBackgroundCommand.Execute(row))
                });
            this._itemCommands.Add(this._inspectCommand);
            this._itemCommands.Add(
                new ToolCommand(AppStrings.SearchFilter_SearchScope, Symbol.Filter, ToolCommandPlacement.Overflow)
                {
                    Flyout = this.SearchScopeFlyout
                });
            this._itemCommands.Add(
                new ToolCommand(AppStrings.SearchResults_CopyQuery, Symbol.Copy, ToolCommandPlacement.Overflow)
                {
                    Command = search.CopyQueryCommand
                });
            this._itemCommands.Add(
                new ToolCommand(AppStrings.SavedSearch_SaveSearch, Symbol.Save, ToolCommandPlacement.Overflow)
                {
                    Command = search.SaveCommand
                });
            return;
        }

        this._itemCommands.Add(this._inspectCommand);
        if (this.Saved is { } saved)
        {
            this._itemCommands.Add(new ToolCommand(AppStrings.SavedSearch_RunSearch, Symbol.Find) { Command = saved.RunCommand });
            this._itemCommands.Add(new ToolCommand(AppStrings.SavedSearch_RemoveSelected, Symbol.Delete) { Command = saved.RemoveCommand });
        }
        else if (this.Workspaces is { } workspaces)
        {
            this._itemCommands.Add(
                new ToolCommand(AppStrings.Workspace_SaveWorkspaceEllipsis, Symbol.Save) { Command = workspaces.SaveCommand });
            this._itemCommands.Add(
                new ToolCommand(AppStrings.Workspace_OpenWorkspace, Symbol.OpenFile) { Command = workspaces.OpenCommand });
            this._itemCommands.Add(
                new ToolCommand(AppStrings.Workspace_RemoveSelected, Symbol.Delete) { Command = workspaces.RemoveCommand });
        }
    }

    private void AddRunCommands(IAsyncRelayCommand runCommand, ICommand cancelCommand)
    {
        var run = new ToolCommand(AppStrings.SavedSearch_RunSearch, Symbol.Refresh) { Command = runCommand };
        var cancel = new ToolCommand(AppStrings.SearchResults_CancelSearch, Symbol.Stop) { Command = cancelCommand };

        void UpdateRunState()
        {
            run.IsVisible = !runCommand.IsRunning;
            cancel.IsVisible = runCommand.IsRunning;
        }

        UpdateRunState();
        PropertyChangedEventHandler handler = (_, _) => UpdateRunState();
        runCommand.PropertyChanged += handler;
        this._detachRunCommands = () =>
        {
            runCommand.PropertyChanged -= handler;
            run.Command = null;
            cancel.Command = null;
        };
        this._itemCommands.Add(run);
        this._itemCommands.Add(cancel);
    }

    private void SetFilter(string text)
    {
        if (this.Search is { } search)
        {
            search.Filter = text;
        }
        else
        {
            this.ViewModel.Query = text;
        }
    }

    private void Filter_Changed(object sender, TextChangedEventArgs args)
    {
        this.SetFilter(this.LocalControls.SearchBox.Text);
    }

    private async Task<string?> RequestNameAsync(string initial)
    {
        var form = new NameForm(this.IsSearch ? AppStrings.SavedSearch_SearchName : AppStrings.Workspace_Name, initial);
        var dialog = new AppDialog(
            this.IsSearch ? AppStrings.SavedSearch_SaveSearch : AppStrings.Workspace_SaveCurrentWorkspace, form, AppStrings.Dialog_Save);
        dialog.FocusOnOpen(form.Input);
        return await this._dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? form.Value : null;
    }

    private async Task<WorkspaceRestoreOptions?> PreviewWorkspaceAsync(RegistryWorkspace workspace)
    {
        var form = new WorkspaceRestoreForm(workspace);
        var dialog = new AppDialog(AppStrings.Workspace_OpenWorkspace, form, AppStrings.Workspace_Add)
        {
            SecondaryButtonText = AppStrings.Navigation_OpenInNewWindow
        };
        form.ReplaceTabs.Checked += (_, _) => dialog.PrimaryButtonText = AppStrings.Workspace_ReplaceTabs;
        form.ReplaceTabs.Unchecked += (_, _) => dialog.PrimaryButtonText = AppStrings.Workspace_Add;
        return await this._dialogs.ShowAsync(dialog) switch
        {
            ContentDialogResult.Primary => form.Options,
            ContentDialogResult.Secondary => form.Options with { ReplaceTabs = false, OpenInNewWindow = true },
            _ => null
        };
    }

    private void Results_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter && this.ViewModel.ActivateCommand is { } command && command.CanExecute(null))
        {
            args.Handled = true;
            command.Execute(null);
        }
    }

    private void Results_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (this.ViewModel.Selected.Count == 1 && this.ViewModel.ActivateCommand is { } command && command.CanExecute(null))
        {
            args.Handled = true;
            command.Execute(null);
        }
    }

    internal void SetToolsAction(Action<Button> action)
    {
        this.PageHeader.SetAction(
            AppStrings.Shell_Tools, "ToolsButton", action,
            new PreparedIcon
            {
                Glyph = "\uEE7F",
                Size = 16,
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center
            });
    }

    internal void SetDockAction(Action action, Func<bool> returnsToBrowser)
    {
        this.PageHeader.SetAction(
            AppStrings.ToolPanel_ShowInPanel, "ShowInPanelButton", _ => action(), Symbol.DockBottom,
            () => returnsToBrowser() ? AppStrings.TabCommand_ReturnToBrowserWindow : AppStrings.ToolPanel_ShowInPanel);
    }

    internal void ApplyListSpacing(double spacing)
    {
        ListDensity.SetSpacing(this.Results, spacing);
    }

    internal void Close()
    {
        this._detachRunCommands?.Invoke();
        this.DismissNotification();
    }

    private void DismissNotification()
    {
        this._notification?.Dismiss();
        this._notification = null;
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!this._restoringSelection)
        {
            this.ViewModel.Selected = this.Results.SelectedItems.OfType<InvestigationRow>().ToArray();
            this.ShowSelection(this.ViewModel.Selected);
        }
    }

    private void SearchScope_Click(object sender, RoutedEventArgs args)
    {
        FlyoutBase.ShowAttachedFlyout(this.Collection);
    }

    private void ShowSelection(IReadOnlyList<InvestigationRow> selected)
    {
        var wide = this.IsWide;
        var visible = selected.Count > 0 && (wide ? !this._detailsCollapsed : this._detailsExpanded);
        var previewOnly = selected is [{ Source: RegistrySearchMatch { ValuePreview: not null } }];
        this.Details.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        this.Details.RelatedContent = previewOnly ? this._inspectCurrentValue : null;
        this._inspectCommand.IsEnabled = selected.Count > 0;
        this._inspectCommand.IsChecked = visible;
        this._inspectCommand.Label = visible ? AppStrings.ToolPanel_HideDetails : AppStrings.ToolPanel_ShowDetails;
        if (selected.Count == 0)
        {
            this.Details.Show(string.Empty, string.Empty, string.Empty);
        }
        else if (selected.Count > 1)
        {
            this.Details.Show(
                string.Format(AppStrings.Selection_ItemsSelected, selected.Count), string.Empty,
                AppStrings.Investigation_SelectForInspection);
        }
        else if (selected is [var row])
        {
            if (row.Source is RegistryWorkspace workspace)
            {
                this.Details.Show(row.Title, string.Empty, row.Path, ToolPresentation.WorkspaceComparisons(workspace));
            }
            else if (row.Source is SavedSearch search)
            {
                this.Details.Show(
                    search.Name, string.Join("\n", search.Roots.Select(ToolPresentation.Address)), string.Empty, (ToolComparison[])
                    [
                        new ToolComparison(
                            string.Empty, SearchQueryText.Format(search.Options), ToolPresentation.SearchOptionsText(search.Options),
                            AppStrings.InvestigationColumn_Query, AppStrings.SearchFilter_MatchOptions)
                    ]);
            }
            else if (row.Source is RegistrySearchMatch { IsAnomaly: true })
            {
                this.Details.Show(row.Title, row.Path, row.Subtitle);
            }
            else
            {
                var comparison = row.Source switch
                {
                    RegistrySearchMatch match => new ToolComparison(
                        string.Empty, row.Before, row.After,
                        previewOnly ? AppStrings.SearchResults_CapturedValuePreview :
                        match.ValueName is null ? AppStrings.RegistryType_Key : AppStrings.RegistryType_Value,
                        AppStrings.InvestigationColumn_Match, AfterValue: match.Value),
                    RegistryDifference difference => ToolPresentation.Compare(difference) with { Name = string.Empty },
                    _ => new ToolComparison(
                        string.Empty, row.Before, row.After, AppStrings.ToolPanel_Details, AppStrings.InvestigationColumn_Contents)
                };
                this.Details.Show(
                    row.Title, row.Path, row.Subtitle, (ToolComparison[])[comparison],
                    limit: previewOnly ? AppStrings.SearchResults_ValueMayHaveChanged : string.Empty);
            }
        }

        this.UpdateLayoutForWidth();
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        this.UpdateLayoutForWidth();
        if (this.Details is not null)
        {
            this.ShowSelection(this.ViewModel.Selected);
        }
    }

    private void UpdateLayoutForWidth()
    {
        if (this.Details is null)
        {
            return;
        }

        this.Layout.Padding = ToolPageLayout.GetPadding(this.Layout.ActualWidth, this._docked);
        var beside = this._docked || this.IsWide;
        var visible = this.Details.Visibility == Visibility.Visible;
        this.InspectorWidth.Width = visible && beside ? new GridLength(285) : new GridLength(0);
        this.InspectorHeight.Height = visible && !beside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(this.Details, beside ? 1 : 0);
        Grid.SetRow(this.Details, beside ? 0 : 1);
        Grid.SetColumnSpan(this.Details, beside ? 1 : 2);
        this.Workspace.ColumnSpacing = visible && beside ? 16 : 0;
        this.Workspace.RowSpacing = visible && !beside ? 12 : 0;
        this.DetailsSplitter.Arrange(
            this.Details, this.InspectorWidth, this.InspectorHeight, beside, visible,
            () => this.Collection.ActualWidth + this.InspectorWidth.ActualWidth);
    }

    private void InspectDetails_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (this.ViewModel.Selected.Count > 0)
        {
            args.Handled = true;
            this._detailsExpanded = this.Details.Visibility != Visibility.Visible;
            this._detailsCollapsed = !this._detailsExpanded;
            this.ShowSelection(this.ViewModel.Selected);
            (this._detailsExpanded ? (Control)this.Details : this.Results).Focus(FocusState.Keyboard);
        }
    }

    private async void InspectValue(RegistryValue value)
    {
        await ValueInspector.ShowDialogAsync(new ValueInspectorViewModel(value), this._dialogs);
    }

    private Task ShowCurrentValueAsync(RegistryEntry entry, Action opened)
    {
        if (!this.IsLoaded)
        {
            return Task.CompletedTask;
        }

        return ValueInspector.ShowDialogAsync(
            new ValueInspectorViewModel(entry), this._dialogs, (_, dialog) =>
            {
                dialog.Title = AppStrings.SearchResults_CurrentValue;
                dialog.Opened += (_, _) => opened();
            });
    }
}
