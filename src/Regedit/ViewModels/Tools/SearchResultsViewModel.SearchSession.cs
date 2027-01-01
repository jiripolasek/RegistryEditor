// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Threading.Channels;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.ViewModels.Tools;

internal sealed partial class SearchResultsViewModel
{
    // One reader drains the scan for its entire lifetime. Transfers and result publication
    // both run on the UI thread, so each batch goes to exactly one window.
    private sealed partial class SearchSession
    {
        private int _run;

        internal SearchResultsViewModel? Owner { get; set; }

        internal SearchSession(SearchResultsViewModel owner)
        {
            this.Owner = owner;
            this.RunCommand.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(this.RunCommand.IsRunning))
                {
                    this.Owner?.OnPropertyChanged(nameof(IsBusy));
                }
            };
        }

        private SearchResultsViewModel? Current(int run) => run == this._run ? this.Owner : null;

        [RelayCommand(IncludeCancelCommand = true)]
        private async Task RunAsync(CancellationToken token)
        {
            if (this.Owner is not { IsClosed: false })
            {
                return;
            }

            var search = this.Owner.Search;
            using var connection = RemoteRegistryCredentials.Retain(search.Roots.Select(root => root.Machine));
            var run = ++this._run;
            var scope = Scope(search);
            this.Owner.BeginSearch(scope);
            try
            {
                var (result, published) = this.Owner._prepareScan is null
                    ? (await this.Owner._find(search, token), false)
                    : await this.StreamAsync(this.Owner._prepareScan(search), scope, run, token);
                token.ThrowIfCancellationRequested();
                if (this.Current(run) is null)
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
                    if (this.Current(run) is { } target)
                    {
                        target.Selected = [];
                        target.PublishRows(rows);
                    }
                }

                this.Current(run)?.CompleteSearch(result, scope);
            }
            catch (Exception error) when (token.IsCancellationRequested)
            {
                this.Current(run)?.CancelSearch(scope, notify: error is OperationCanceledException);
            }
            catch (Exception error)
            {
                this.Current(run)?.FailSearch(scope, error);
            }
        }

        private async Task<(RegistrySearchResults Result, bool Published)> StreamAsync(
            RegistrySearchScan find, string scope, int run, CancellationToken token)
        {
            var batches = Channel.CreateBounded<RegistrySearchMatch[]>(
                new BoundedChannelOptions(2) { SingleReader = true, SingleWriter = true });
            using var producer = CancellationTokenSource.CreateLinkedTokenSource(token);

            async Task<RegistrySearchResults> ScanAsync()
            {
                try
                {
                    return await find(
                        batch => batches.Writer.WriteAsync(batch, producer.Token).AsTask().GetAwaiter().GetResult(), producer.Token);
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
                    if (!token.IsCancellationRequested && this.Current(run) is { } target)
                    {
                        target.PublishBatch(batch, scope, append: published);
                        published = true;
                    }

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
    }
}
