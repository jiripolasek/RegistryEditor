// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Infrastructure.Collections;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Shell;

namespace JPSoftworks.Regedit.ViewModels.Tools;

internal sealed partial class SearchResultsViewModel : InvestigationViewModel
{
    internal event Action? RunStarted;

    internal event Action<InvestigationRow>? ResultSelected;

    internal event Func<RegistryEntry, Action, Task>? InspectCurrentValueRequested;

    private readonly IDisposable _connection;
    private readonly InvestigationStore _store;
    private readonly Func<SavedSearch, CancellationToken, Task<RegistrySearchResults>> _find;

    private readonly Func<SavedSearch, Action<RegistrySearchMatch[]>, CancellationToken, Task<RegistrySearchResults>>? _findProgressively;

    private readonly Func<RegistrySearchMatch, CancellationToken, Task> _navigate;
    private readonly Action<RegistrySearchMatch, bool> _open;
    private readonly Func<RegistryLocation, string, RegistryValue?>? _readValue;
    private readonly InspectionHistoryStore? _inspectionHistory;
    private readonly HashSet<InvestigationRow> _inspecting = [];
    private readonly BulkObservableCollection<InvestigationRow> _filteredRows = [];
    private WeakReference<BrowserTab>? _destination;
    private int _destinationVersion;
    private int _run;
    private int _navigation;
    private string _filterText = string.Empty;

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    public override BulkObservableCollection<InvestigationRow> DisplayRows =>
        this._filterText.Length == 0 ? this.Rows : this._filteredRows;

    public override string DisplayEmptyTitle =>
        this._filterText.Length == 0 ? this.EmptyTitle : AppStrings.Investigation_NoResultsMatchTheFilter;

    public override string DisplayEmptyDescription => this._filterText.Length == 0
        ? this.EmptyDescription
        : AppStrings.SearchResults_NoMatchesHint;

    public override string HeaderTitle => this._filterText.Length == 0
        ? $"{this.Title} ({this.Rows.Count:N0})"
        : $"{this.Title} ({this.DisplayRows.Count:N0}/{this.Rows.Count:N0})";

    public override string Tooltip => this.Description;

    public override bool IsBusy => this.RunCommand.IsRunning;

    internal SavedSearch Search { get; }

    internal bool CanMoveTab => !this.IsClosed && !this.IsBusy && !this.OpenCommand.IsRunning
                                && this._inspecting.Count == 0 && !this.SaveCommand.IsRunning;

    // A move keeps the tab but replaces its browser. A closed and reopened tab can reuse the same saved ID.
    internal BrowserTab? Destination =>
        this._destination is not null && this._destination.TryGetTarget(out var tab)
        && tab.OpenBrowser?.NavigationVersion == this._destinationVersion ? tab : null;

    internal void LinkTo(BrowserTab tab)
    {
        if (this._destination is null || !this._destination.TryGetTarget(out var current) || current != tab)
        {
            this._destination = new WeakReference<BrowserTab>(tab);
        }

        this._destinationVersion = tab.Browser.NavigationVersion;
    }

    internal void CopyResultsFrom(SearchResultsViewModel source)
    {
        this._destination = source._destination;
        this._destinationVersion = source._destinationVersion;
        this.Description = source.Description;
        this.EmptyTitle = source.EmptyTitle;
        this.EmptyDescription = source.EmptyDescription;
        this.Rows.ReplaceAll(source.Rows);
        this.Filter = source.Filter;
        this.Selected = source.Selected;
    }

    public string ScopeDescription => Scope(this.Search);

    internal override IRelayCommand ActivateCommand => this.OpenCommand;

    private bool CanInspectCurrentValue => !this.IsClosed
                                           && this._readValue is not null
                                           && this.Selected is
                                               [{ Source: RegistrySearchMatch { ValuePreview: not null, ValueName: not null } } row]
                                           && !this._inspecting.Contains(row);

    private RegistrySearchMatch? SelectedNavigableMatch =>
        this.Selected is [{ Source: RegistrySearchMatch { CanNavigate: true } match }] ? match : null;

    internal SearchResultsViewModel(
        SavedSearch search,
        InvestigationStore store,
        Func<SavedSearch, CancellationToken, Task<RegistrySearchResults>> find,
        Action<RegistrySearchMatch, bool> open,
        Func<RegistrySearchMatch, CancellationToken, Task>? navigate = null,
        Func<SavedSearch, Action<RegistrySearchMatch[]>, CancellationToken, Task<RegistrySearchResults>>? findProgressively = null,
        Func<RegistryLocation, string, RegistryValue?>? readValue = null,
        InspectionHistoryStore? inspectionHistory = null)
        : base(
            string.Format(AppStrings.SearchResults_FindFormat, SearchQueryText.Format(search.Options, quotePlainText: false)),
            string.Format(AppStrings.SearchResults_ScopeFormat, Scope(search)), AppStrings.SearchResults_ReadyToSearch,
            AppStrings.SearchResults_RunSavedHint)
    {
        this.Search = search;
        this._connection = RemoteRegistryCredentials.Retain(search.Roots.Select(root => root.Machine));
        this._store = store;
        this._find = find;
        this._findProgressively = findProgressively;
        this._open = open;
        this._readValue = readValue;
        this._inspectionHistory = inspectionHistory;
        this._navigate = navigate
                         ?? ((match, _) =>
                         {
                             open(match, true);
                             return Task.CompletedTask;
                         });
        ((INotifyPropertyChanged)this.Rows).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "Item[]")
            {
                this.OnPropertyChanged(nameof(this.HeaderTitle));
            }
        };
        this.RunCommand.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(this.RunCommand.IsRunning))
            {
                this.OnPropertyChanged(nameof(this.IsBusy));
            }
        };
        this.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(this.Description))
            {
                this.OnPropertyChanged(nameof(this.Tooltip));
            }
        };
    }

    partial void OnFilterChanged(string value)
    {
        this.UpdateDisplayedRows(() =>
        {
            this._filterText = value.Trim();
            this._filteredRows.ReplaceAll(this._filterText.Length == 0 ? [] : this.Rows.Where(this.MatchesFilter));
            this.OnPropertyChanged(nameof(this.DisplayRows));
        });
        this.OnPropertyChanged(nameof(this.HeaderTitle));
        this.OnPropertyChanged(nameof(this.DisplayEmptyTitle));
        this.OnPropertyChanged(nameof(this.DisplayEmptyDescription));
    }

    private bool MatchesFilter(InvestigationRow row)
    {
        return row.Title.Contains(this._filterText, StringComparison.OrdinalIgnoreCase)
               || row.Path.Contains(this._filterText, StringComparison.OrdinalIgnoreCase)
               || row.TableSummary.Contains(this._filterText, StringComparison.OrdinalIgnoreCase);
    }

    private void PublishRows(InvestigationRow[] rows, bool append = false)
    {
        if (append)
        {
            if (this._filterText.Length > 0)
            {
                this._filteredRows.AddRange(rows.Where(this.MatchesFilter), reset: false);
            }

            this.Rows.AddRange(rows, reset: false);
            return;
        }

        this.UpdateDisplayedRows(() =>
        {
            if (this._filterText.Length > 0)
            {
                this._filteredRows.ReplaceAll(rows.Where(this.MatchesFilter));
            }

            this.Rows.ReplaceAll(rows);
        });
    }

    internal RegistrySearchMatch? SelectNext()
    {
        var index = this.Selected.Count == 0 ? 0 : this.DisplayRows.IndexOf(this.Selected[^1]) + 1;
        if (this.IsClosed || index >= this.DisplayRows.Count)
        {
            return null;
        }

        var row = this.DisplayRows[index];
        this.Selected = (InvestigationRow[])[row];
        this.ResultSelected?.Invoke(row);
        return (RegistrySearchMatch)row.Source;
    }

    private static string Scope(SavedSearch query)
    {
        return string.Join(
            ", ",
            query.Roots.Select(root =>
                root.Address
                + (root.View == Microsoft.Win32.RegistryView.Registry32
                    ? AppStrings.RegistryView_View32BitSuffix
                    : AppStrings.RegistryView_View64BitSuffix)));
    }

    private bool IsCurrent(int run)
    {
        return !this.IsClosed && run == this._run;
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken token)
    {
        if (this.IsClosed)
        {
            return;
        }

        using var connection = RemoteRegistryCredentials.Retain(this.Search.Roots.Select(root => root.Machine));
        var run = ++this._run;
        var scope = Scope(this.Search);
        this.RunStarted?.Invoke();
        this.Description = string.Format(AppStrings.SearchResults_SearchingFormat, scope);
        this.EmptyTitle = AppStrings.SearchResults_SearchingTheRegistryEllipsis;
        this.EmptyDescription = AppStrings.SearchResults_ScanningHint;
        try
        {
            var (result, published) = await this.FindAsync(run, token);
            token.ThrowIfCancellationRequested();
            if (!this.IsCurrent(run))
            {
                return;
            }

            if (!published)
            {
                var rows = await Task.Run(
                    () => Array.ConvertAll(
                        result.Matches, match =>
                        {
                            token.ThrowIfCancellationRequested();
                            return new InvestigationRow(match);
                        }), token);
                token.ThrowIfCancellationRequested();
                if (!this.IsCurrent(run))
                {
                    return;
                }

                this.Selected = [];
                this.PublishRows(rows);
            }

            if (!this.IsCurrent(run))
            {
                return;
            }

            var journalStatus = result.SkippedJournalEntries == 0
                ? string.Empty
                : string.Format(AppStrings.SearchResults_SkippedUnreadableJournalCount, result.SkippedJournalEntries);
            var timestampStatus = result.SkippedUnknownTimestamps == 0
                ? string.Empty
                : string.Format(AppStrings.SearchResults_SkippedMissingTimestampCount, result.SkippedUnknownTimestamps);
            var anomalies = this.Search.Options.FindAnomalies;
            var coverage = anomalies
                ? this.DescribeAnomalyCoverage(result)
                : string.Format(AppStrings.SearchResults_SkippedInaccessibleKeyCount, result.SkippedKeys);
            var coverageStatus = coverage.Length == 0 ? string.Empty : coverage + " · ";
            this.Description = string.Format(
                AppStrings.SearchResults_SearchMatchSummary, result.Matches.Length, coverageStatus, journalStatus, timestampStatus, scope);
            this.EmptyTitle = anomalies ? AppStrings.AnomalyScan_NoAnomaliesFound : AppStrings.SearchResults_NoMatchesFound;
            this.EmptyDescription = anomalies
                ? coverage
                :
                this.Search.Options.Activity is SearchActivity.Inspected or SearchActivity.Either
                    ?
                    AppStrings.SearchResults_WidenScopeHint
                    : AppStrings.SearchResults_AdjustCriteriaHint;
            if (result.Truncated)
            {
                this.Report(
                    AppStrings.SearchResults_ResultLimitReached,
                    anomalies ? AppStrings.SearchResults_MatchLimit : AppStrings.SearchResults_MatchLimitFilterHint, NoticeKind.Warning);
            }
            else if (anomalies && (result.SkippedKeys > 0 || result.SkippedKeyNameBranches > 0))
            {
                this.Report(AppStrings.AnomalyScan_Incomplete, coverage, NoticeKind.Warning);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!this.IsCurrent(run))
            {
                return;
            }

            this.Description = string.Format(AppStrings.SearchResults_SearchCanceledSummary, this.Rows.Count, scope);
            this.EmptyTitle = AppStrings.SearchResults_SearchCanceled;
            this.EmptyDescription = AppStrings.SearchResults_RetryHint;
            if (this.Rows.Count > 0)
            {
                this.Report(AppStrings.SearchResults_SearchCanceled, AppStrings.SearchResults_ExistingMatchesKept);
            }
        }
        catch (Exception ex)
        {
            if (!this.IsCurrent(run))
            {
                return;
            }

            if (token.IsCancellationRequested)
            {
                this.Description = string.Format(AppStrings.SearchResults_SearchCanceledSummary, this.Rows.Count, scope);
                this.EmptyTitle = AppStrings.SearchResults_SearchCanceled;
                this.EmptyDescription = AppStrings.SearchResults_RetryHint;
                return;
            }

            this.Description = string.Format(AppStrings.SearchResults_SearchFailedFormat, scope);
            this.EmptyTitle = AppStrings.SearchResults_SearchCouldNotFinish;
            this.EmptyDescription = AppStrings.SearchResults_ReviewErrorHint;
            this.Report(AppStrings.SearchResults_SearchFailed, ex.Message, NoticeKind.Error);
        }
    }

    private string DescribeAnomalyCoverage(RegistrySearchResults result)
    {
        var messages = new List<string>(3);
        if (result.SkippedKeys > 0)
        {
            messages.Add(
                string.Format(
                    result.SkippedKeys == 1
                        ? AppStrings.AnomalyScan_IncompleteKeyCheckSingular
                        : AppStrings.AnomalyScan_IncompleteKeyCheckPlural, result.SkippedKeys));
        }

        if (result.SkippedKeyNameBranches > 0)
        {
            messages.Add(
                string.Format(
                    result.SkippedKeyNameBranches == 1
                        ? AppStrings.AnomalyScan_IncompleteBranchCheckSingular
                        : AppStrings.AnomalyScan_IncompleteBranchCheckPlural, result.SkippedKeyNameBranches));
        }

        if (this.Search.Roots.Any(root => root.Machine is not null))
        {
            messages.Add(ToolPresentation.RemoteKeyNameScanCoverage);
        }

        return string.Join(" ", messages);
    }

    private async Task<(RegistrySearchResults Result, bool Published)> FindAsync(int run, CancellationToken token)
    {
        if (this._findProgressively is null)
        {
            return (await this._find(this.Search, token), false);
        }

        var batches = Channel.CreateBounded<RegistrySearchMatch[]>(
            new BoundedChannelOptions(2) { SingleReader = true, SingleWriter = true });
        using var producer = CancellationTokenSource.CreateLinkedTokenSource(token);

        async Task<RegistrySearchResults> ScanAsync()
        {
            try
            {
                return await this._findProgressively(
                    this.Search, batch => batches.Writer.WriteAsync(batch, producer.Token).AsTask().GetAwaiter().GetResult(),
                    producer.Token);
            }
            finally
            {
                batches.Writer.TryComplete();
            }
        }

        var scan = Task.Run(ScanAsync);
        var published = false;
        try
        {
            await foreach (var batch in batches.Reader.ReadAllAsync())
            {
                if (!this.IsCurrent(run) || token.IsCancellationRequested)
                {
                    continue;
                }

                var rows = Array.ConvertAll(batch, match => new InvestigationRow(match));
                if (!published)
                {
                    this.Selected = [];
                    this.PublishRows(rows);
                    published = true;
                }
                else
                {
                    this.PublishRows(rows, append: true);
                }

                this.Description = string.Format(AppStrings.SearchResults_SearchProgress, this.Rows.Count, Scope(this.Search));
                await Task.Yield();
            }

            return (await scan, published);
        }
        finally
        {
            producer.Cancel();
            try
            {
                await scan;
            }
            catch
            {
                // Observe producer failure without replacing a presentation exception.
            }
        }
    }

    protected override void SelectionChanged()
    {
        base.SelectionChanged();
        this.OpenNewTabCommand.NotifyCanExecuteChanged();
        this.InspectCurrentValueCommand.Cancel();
        this.InspectCurrentValueCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanInspectCurrentValue), AllowConcurrentExecutions = true)]
    private async Task InspectCurrentValueAsync(CancellationToken token)
    {
        if (this.IsClosed
            || this._readValue is not { } readValue
            || this.Selected is not [{ Source: RegistrySearchMatch { ValuePreview: not null, ValueName: { } name } match } row]
            || !this._inspecting.Add(row))
        {
            return;
        }

        this.InspectCurrentValueCommand.NotifyCanExecuteChanged();
        try
        {
            using var connection = match.Location.Machine is { } machine ? RemoteRegistryCredentials.Retain(machine) : null;
            var value = await Task.Run(() => readValue(match.Location, name), token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (value is null)
            {
                this.Report(AppStrings.SearchResults_ValueNoLongerExists, match.Location.Address, NoticeKind.Warning);
            }
            else if (this.InspectCurrentValueRequested is { } show)
            {
                Task? recording = null;
                await show(
                    RegistryEntry.ForValue(value, null, match.Location), () =>
                    {
                        if (recording is null && !token.IsCancellationRequested && this._inspectionHistory is { } history)
                        {
                            recording = history.RecordAsync(match.Location, name);
                        }
                    });
                if (recording is not null)
                {
                    await recording;
                }
            }
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                this.Report(AppStrings.SearchResults_InspectFailed, error.Message, NoticeKind.Error);
            }
        }
        finally
        {
            this._inspecting.Remove(row);
            this.InspectCurrentValueCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanOpenSelected() => !this.IsClosed && this.SelectedNavigableMatch is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSelected), AllowConcurrentExecutions = true)]
    private async Task OpenAsync(CancellationToken token)
    {
        if (this.IsClosed || this.SelectedNavigableMatch is not { } match)
        {
            return;
        }

        var navigation = ++this._navigation;
        try
        {
            await this._navigate(match, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (navigation == this._navigation && !token.IsCancellationRequested)
            {
                this.Report(AppStrings.SearchResults_OpenResultFailed, match.Location.Address + "\n" + error.Message, NoticeKind.Error);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private void OpenNewTab()
    {
        if (!this.IsClosed && this.SelectedNavigableMatch is { } match)
        {
            this._open(match, true);
        }
    }

    [RelayCommand]
    private void OpenInBackground(InvestigationRow? row)
    {
        if (!this.IsClosed && row?.Source is RegistrySearchMatch { CanNavigate: true } match)
        {
            this._open(match, false);
        }
    }

    [RelayCommand]
    private void CopyQuery()
    {
        this.CopyText(SearchQueryText.Format(this.Search.Options), null, null, AppStrings.SearchResults_CopyQueryFailed);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            if (await this.RequestNameAsync(this.Search.Name) is { } name && !this.IsClosed)
            {
                this._store.SaveSearch(this.Search with { Name = name.Trim() });
                this.Report(AppStrings.SavedSearch_SearchSaved, name.Trim(), NoticeKind.Success);
            }
        }
        catch (Exception ex)
        {
            this.Report(AppStrings.SavedSearch_SaveFailed, ex.Message, NoticeKind.Error);
        }
    }

    internal override void Close()
    {
        base.Close();
        ++this._run;
        ++this._navigation;
        this.RunCommand.Cancel();
        this.OpenCommand.Cancel();
        this.InspectCurrentValueCommand.Cancel();
        this.InspectCurrentValueCommand.NotifyCanExecuteChanged();
        this._connection.Dispose();
    }
}
