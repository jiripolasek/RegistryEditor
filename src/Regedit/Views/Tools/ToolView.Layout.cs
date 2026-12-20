// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Views.Tools;

public sealed partial class ToolView
{
    private void UpdateCount()
    {
        var notes = this.Tool == ToolKind.Notes;
        var count = this.Rows.Count;
        var selected = this.Results.SelectedItems.Count;
        var status = notes ? this.NotesStatusText : this.Count;
        status.Text = ToolPresentation.ListCount(count, selected, notes)
                      + (this.Tool == ToolKind.Journal ? AppStrings.WatchStatus_RetainedUntilRemoved : string.Empty);
    }

    private void UpdateDetails()
    {
        this.UpdateCount();
        var selected = this.Selected;
        this.SyncResultSelection();
        var detailTool = this.Tool is ToolKind.Journal or ToolKind.Watches;
        var wide = !this._compact
                   && !this._docked
                   && this.Layout.ActualWidth - this.Layout.Padding.Left - this.Layout.Padding.Right >= 1000;
        var visible = detailTool && selected.Length > 0 && (wide ? !this._detailsCollapsed : this._detailsExpanded);
        this.Details.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (this.Tool == ToolKind.Notes)
        {
            visible = this._compact || this.Notes?.HasNote == true && !this._detailsCollapsed;
            this.NotePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        if (this._inspectCommand is { } inspect)
        {
            inspect.IsEnabled = selected.Length > 0 || this.Tool == ToolKind.Notes && visible;
            inspect.IsChecked = visible;
            inspect.Label = visible ? AppStrings.ToolPanel_HideDetails : AppStrings.ToolPanel_ShowDetails;
        }

        if (visible && detailTool)
        {
            if (selected.Length == 0)
            {
                this.Details.Show(AppStrings.ToolList_SelectAnItem, string.Empty, AppStrings.ToolDetails_SelectionHint);
            }
            else if (selected.Length > 1)
            {
                this.Details.Show(
                    string.Format(AppStrings.Selection_ItemsSelected, selected.Length), string.Empty, this.Tool switch
                    {
                        ToolKind.Journal => AppStrings.ScriptCommand_CopyJournalHint,
                        ToolKind.Watches => AppStrings.ScriptCommand_CopyWatchesHint,
                        _ => AppStrings.Favorites_CollectionActionsHint
                    });
            }
            else
            {
                var row = selected[0];
                switch (row.Source)
                {
                    case JournalEntry entry:
                        var changes = this.ResultActions.Differences(entry);
                        var conflict = this.JournalHistory.BlockingEdit(entry);
                        var views = entry.Before.Select(state => state.Scope.Location)
                            .Concat(entry.ActivityLocation is { } location ? (RegistryLocation[])[location] : [])
                            .Select(location => location.View).Distinct().Select(view =>
                                view == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64);
                        this.Details.Show(
                            entry.DisplayOperation, entry.Path, $"{row.Status}\n{string.Join(", ", views)}", entry.Activity is not null
                                ? (ToolComparison[])
                                [
                                    new ToolComparison(
                                        AppStrings.JournalDetails_ActivityLabel, entry.Activity, string.Empty,
                                        AppStrings.JournalDetails_ActivityDetails)
                                ]
                                : changes.Take(30).Select(change =>
                                    changes.Count == 1
                                        ? ToolPresentation.Compare(change) with { Name = string.Empty }
                                        : ToolPresentation.Compare(change)),
                            changes.Count > 30
                                ? string.Format(AppStrings.SnapshotComparison_DifferencePreviewLimit, changes.Count)
                                : string.Empty, entry.Time, conflict?.Reason ?? string.Empty);
                        break;
                    case WatchObservation observation:
                        this.Details.Show(
                            observation.Change.Change, observation.Change.Location.Address,
                            observation.Change.Location.View == RegistryView.Registry32
                                ? AppStrings.RegistryView_Bits32
                                : AppStrings.RegistryView_Bits64,
                            (ToolComparison[])[ToolPresentation.Compare(observation.Change) with { Name = string.Empty }],
                            timestamp: observation.Time);
                        break;
                }
            }
        }

        this.UpdateLayoutForWidth();
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (this.Tool is ToolKind.Journal or ToolKind.Watches)
        {
            this.UpdateDetails();
            return;
        }

        this.UpdateLayoutForWidth();
    }

    private void UpdateLayoutForWidth()
    {
        if (this.Workspace is null)
        {
            return;
        }

        var width = this.Layout.ActualWidth;
        var stacked = this._compact || this._docked || width < 900;
        this.CaptureStatus.MaxWidth = this.Tool == ToolKind.Watches ? (stacked ? 220 : 360) : double.PositiveInfinity;
        this.Layout.Padding = ToolPageLayout.GetPadding(width, this._compact || this._docked);
        this.LocalControls.Margin = new Thickness(0, 0, 0, 12);

        var notes = this.Tool == ToolKind.Notes;
        var compactNotes = notes && this._compact;
        this.ListWidth.Width = compactNotes ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        this.Collection.Visibility = compactNotes ? Visibility.Collapsed : Visibility.Visible;
        var inspector = notes ? (FrameworkElement)this.NotePanel : this.Details;
        var visible = inspector.Visibility == Visibility.Visible;
        var beside = this._docked || !this._compact && width - this.Layout.Padding.Left - this.Layout.Padding.Right >= (notes ? 760 : 1000);
        this.InspectorWidth.Width = visible && (beside || compactNotes)
            ? notes ? new GridLength(1, GridUnitType.Star) : new GridLength(285)
            : new GridLength(0);
        this.InspectorHeight.Height = visible && !beside && !compactNotes ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(inspector, beside || compactNotes ? 1 : 0);
        Grid.SetRow(inspector, beside || compactNotes ? 0 : 1);
        Grid.SetColumnSpan(inspector, beside || compactNotes ? 1 : 2);
        if (notes && !compactNotes)
        {
            this.NotePanel.BorderThickness = beside ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        }

        this.Workspace.ColumnSpacing = 0;
        this.Workspace.RowSpacing = visible && !beside && !notes ? 12 : 0;
        inspector.Margin = new Thickness(beside && !notes ? 16 : 0, 0, 0, 0);
        this.DetailsSplitter.Arrange(
            inspector, this.InspectorWidth, this.InspectorHeight, beside, visible && !compactNotes,
            () => this.ListWidth.ActualWidth + this.InspectorWidth.ActualWidth,
            notes
                ? () => this.Workspace.ActualHeight
                        - this.NotesStatusBar.ActualHeight
                        - this.Workspace.BorderThickness.Top
                        - this.Workspace.BorderThickness.Bottom
                : null);
    }
}
