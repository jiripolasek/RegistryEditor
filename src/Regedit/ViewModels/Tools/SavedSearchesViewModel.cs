// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.ViewModels.Tools;

internal sealed partial class SavedSearchesViewModel : InvestigationViewModel
{
    private readonly InvestigationStore _store;
    private readonly Action<SavedSearch> _run;

    internal override IRelayCommand ActivateCommand => this.RunCommand;

    internal SavedSearchesViewModel(InvestigationStore store, Action<SavedSearch> run)
        : base(
            AppStrings.Tool_SavedSearches, AppStrings.SavedSearch_SelectHint, AppStrings.SavedSearch_NoSavedSearches,
            AppStrings.SavedSearch_SaveHint)
    {
        this._store = store;
        this._run = run;
        this.Refresh();
        store.SearchesChanged += this.Refresh;
    }

    private void Refresh()
    {
        this.ReplaceNamedRows(
            this._store.Searches.Select(search =>
            {
                var query = SearchQueryText.Format(search.Options);
                return new InvestigationRow(
                    AppStrings.SavedSearch_Title, search.Name, string.Join(", ", search.Roots.Select(root => root.Address)), query,
                    string.Empty, query, search);
            }));
    }

    protected override void SelectionChanged()
    {
        base.SelectionChanged();
        this.RemoveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSingle))]
    private void Run()
    {
        if (this.Selected is [{ Source: SavedSearch search }])
        {
            this._run(search);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        try
        {
            if (this.HasSelection)
            {
                this._store.RemoveSearches(this.Selected.Select(row => (SavedSearch)row.Source).ToHashSet());
            }
        }
        catch (Exception ex)
        {
            this.Report(AppStrings.SavedSearch_RemoveFailed, ex.Message, NoticeKind.Error);
        }
    }

    internal override void Close()
    {
        this._store.SearchesChanged -= this.Refresh;
        base.Close();
    }
}
