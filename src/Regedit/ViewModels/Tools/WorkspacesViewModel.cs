// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.ViewModels.Tools;

internal sealed partial class WorkspacesViewModel : InvestigationViewModel
{
    internal event Func<RegistryWorkspace, Task<WorkspaceRestoreOptions?>>? PreviewRequested;

    internal event Func<string[], Task<bool>>? ConfirmRemote;

    internal event Func<RegistryWorkspace, WorkspaceRestoreOptions, CancellationToken, Task>? OpenInNewWindowRequested;

    private readonly InvestigationStore _store;
    private readonly Func<string, RegistryWorkspace> _capture;

    private readonly Func<RegistryWorkspace, WorkspaceRestoreOptions, CancellationToken, Task<WorkspaceRestoreResult>> _restore;

    private int _open;

    internal override IRelayCommand ActivateCommand => this.OpenCommand;

    internal WorkspacesViewModel(
        InvestigationStore store,
        Func<string, RegistryWorkspace> capture,
        Func<RegistryWorkspace, WorkspaceRestoreOptions, CancellationToken, Task<WorkspaceRestoreResult>> restore)
        : base(
            AppStrings.Workspaces, AppStrings.WorkspacesSaveGroupsRegistryTabsSearch, AppStrings.NoSavedWorkspaces,
            AppStrings.WorkspacesSaveCurrentTabsSearchesWatches)
    {
        this._store = store;
        this._capture = capture;
        this._restore = restore;
        this.Refresh();
        store.WorkspacesChanged += this.Refresh;
    }

    internal static string Target(RegistryLocation location)
    {
        return (location.Machine ?? Environment.MachineName)
               + " · "
               + location.Address
               + (location.View == Microsoft.Win32.RegistryView.Registry32 ? AppStrings.View32BitSuffix : AppStrings.View64BitSuffix);
    }

    private static string TabsLabel(int count) =>
        string.Format(count == 1 ? AppStrings.WorkspaceTabCountSingular : AppStrings.WorkspaceTabCountPlural, count);

    private static string SearchesLabel(int count) =>
        string.Format(count == 1 ? AppStrings.WorkspaceSearchCountSingular : AppStrings.WorkspaceSearchCountPlural, count);

    private static string WatchesLabel(int count) =>
        string.Format(count == 1 ? AppStrings.WorkspaceWatchCountSingular : AppStrings.WorkspaceWatchCountPlural, count);

    internal static string CountSummary(int tabs, int searches, int watches)
    {
        return $"{TabsLabel(tabs)} · {SearchesLabel(searches)} · {WatchesLabel(watches)}";
    }

    internal static (string Title, string Message, NoticeKind Kind) RestoreNotice(
        WorkspaceRestoreResult result,
        WorkspaceRestoreOptions options)
    {
        var summary
            = string.Format(
                  AppStrings.WorkspaceRestoreSummary, TabsLabel(result.Tabs), SearchesLabel(result.Searches), WatchesLabel(result.Watches))
              + (options.ReplaceTabs
                  ? result.Replaced ? AppStrings.PreviousBrowserSearchTabsReplaced : AppStrings.ExistingTabsKept
                  : string.Empty)
              + (!options.StartInvestigations ? AppStrings.WorkspacesSavedSearchesAreReadyRun : string.Empty);
        return result.Errors.Length == 0
            ? (AppStrings.WorkspaceOpened, summary, NoticeKind.Success)
            : (AppStrings.SomeWorkspaceItemsCouldntBeOpened, summary + "\n\n" + string.Join("\n", result.Errors), NoticeKind.Warning);
    }

    private void Refresh()
    {
        this.ReplaceNamedRows(
            this._store.Workspaces.Select(workspace => new InvestigationRow(
                AppStrings.Workspace, workspace.Name,
                CountSummary(workspace.Tabs.Length, workspace.Searches.Length, workspace.Watches.Length), string.Empty,
                string.Join("\n", workspace.Tabs.Select(tab => tab.Address)),
                string.Join(
                    "\n",
                    workspace.Searches.Select(search => string.Format(AppStrings.SearchFormat, search.Name)).Concat(
                        workspace.Watches.Select(watch => string.Format(
                            AppStrings.WorkspacesWatchFormat, watch.Location.Address,
                            (watch.ValueName is null ? string.Empty : " · " + watch.ValueName))))), workspace)));
    }

    protected override void SelectionChanged()
    {
        base.SelectionChanged();
        this.RemoveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            if (await this.RequestNameAsync(string.Empty) is { } name && !this.IsClosed)
            {
                var workspace = this._capture(name.Trim());
                this._store.SaveWorkspace(workspace);
                this.Report(AppStrings.WorkspaceSaved, workspace.Name, NoticeKind.Success);
            }
        }
        catch (Exception ex)
        {
            this.Report(AppStrings.CouldNotSaveWorkspace, ex.Message, NoticeKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSingle), IncludeCancelCommand = true)]
    private async Task OpenAsync(CancellationToken token)
    {
        if (this.Selected is not [{ Source: RegistryWorkspace workspace }])
        {
            return;
        }

        var open = ++this._open;
        try
        {
            workspace.Validate();
            var options = this.PreviewRequested is null ? null : await this.PreviewRequested(workspace);
            token.ThrowIfCancellationRequested();
            if (options is null || this.IsClosed || open != this._open)
            {
                return;
            }

            var machines = workspace.Tabs.Concat(workspace.Searches.SelectMany(search => search.Roots)).Select(location => location.Machine)
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (machines.Length > 0 && (this.ConfirmRemote is null || !await this.ConfirmRemote(machines)))
            {
                return;
            }

            token.ThrowIfCancellationRequested();
            if (this.IsClosed || open != this._open)
            {
                return;
            }

            if (options.OpenInNewWindow)
            {
                var openInNewWindow = this.OpenInNewWindowRequested
                                      ?? throw new InvalidOperationException(AppStrings.ANewWindowIsUnavailable);
                await openInNewWindow(workspace, options, token);
                return;
            }

            var result = await this._restore(workspace, options, token);
            if (this.IsClosed || open != this._open)
            {
                return;
            }

            var (title, message, kind) = RestoreNotice(result, options);
            this.Report(title, message, kind);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (open == this._open)
            {
                this.Report(AppStrings.CouldNotOpenWorkspace, ex.Message, NoticeKind.Error);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        try
        {
            if (this.HasSelection)
            {
                this._store.RemoveWorkspaces(this.Selected.Select(row => (RegistryWorkspace)row.Source).ToHashSet());
            }
        }
        catch (Exception ex)
        {
            this.Report(AppStrings.CouldNotRemoveWorkspaces, ex.Message, NoticeKind.Error);
        }
    }

    internal override void Close()
    {
        this._store.WorkspacesChanged -= this.Refresh;
        ++this._open;
        this.OpenCommand.Cancel();
        base.Close();
    }
}
