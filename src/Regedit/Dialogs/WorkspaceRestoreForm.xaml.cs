// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Dialogs;

public sealed partial class WorkspaceRestoreForm : UserControl
{
    internal CheckBox ReplaceTabs => this.ReplaceInput;

    internal WorkspaceRestoreOptions Options => new(this.ReplaceInput.IsChecked == true, this.StartInput.IsChecked == true);

    internal WorkspaceRestoreForm(RegistryWorkspace workspace)
    {
        this.InitializeComponent();
        this.SummaryText.Text = workspace.Name
                                + " · "
                                + WorkspacesViewModel.CountSummary(
                                    workspace.Tabs.Length, workspace.Searches.Length, workspace.Watches.Length);
        this.Targets.ItemsSource = workspace.Tabs
            .Select(location => string.Format(AppStrings.Workspace_TabFormat, WorkspacesViewModel.Target(location))).Concat(
                workspace.Searches.Select(search => string.Format(
                    AppStrings.Workspace_SearchDetails, search.Name, SearchQueryText.Format(search.Options),
                    string.Join("\n", search.Roots.Select(WorkspacesViewModel.Target))))).Concat(
                workspace.Watches.Select(watch => string.Format(
                    AppStrings.WorkspaceRestore_WatchLocation, WatchSurfaceViewModel.FormatTarget(watch.Location, watch.ValueName))))
            .ToArray();
    }
}
