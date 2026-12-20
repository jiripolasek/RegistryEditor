// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Watching;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Infrastructure.Collections;

namespace JPSoftworks.Regedit.Models.Tools;

public sealed class WatchSession : ObservableObject
{
    private readonly object _gate = new();

    private readonly TaskCompletionSource<bool> _baselineReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly BulkObservableCollection<WatchObservation> _observations = [];
    private CancellationTokenSource? _cancellation = new();
    private Exception? _error;
    private string _status = AppStrings.WatchStatus_CapturingBaseline;
    private bool _running = true;

    public WatchDefinition Definition { get; }

    public ObservableCollection<WatchObservation> Observations => this._observations;

    public DateTimeOffset Started { get; } = DateTimeOffset.Now;

    public Exception? Error { get => this._error; private set => this.SetProperty(ref this._error, value); }

    public string Target => Environment.MachineName
                            + " · "
                            + this.Definition.Location.Address
                            + (this.Definition.Location.View == Microsoft.Win32.RegistryView.Registry32
                                ? AppStrings.RegistryView_View32BitSuffix
                                : AppStrings.RegistryView_View64BitSuffix)
                            + (this.Definition.ValueName is { } name
                                ? string.Format(
                                    AppStrings.WatchScope_WatchValueSuffix,
                                    name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name)
                                : AppStrings.WatchScope_WatchBranchSuffix);

    public string Title => this.Definition.Location.Name
                           + (this.Definition.ValueName is { } name
                               ? " · " + (name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name)
                               : string.Empty);

    public string Status
    {
        get => this._status;
        private set
        {
            if (this.SetProperty(ref this._status, value))
            {
                this.OnPropertyChanged(nameof(this.DisplayTitle));
                this.OnPropertyChanged(nameof(this.CaptureLabel));
            }
        }
    }

    public string DisplayTitle => this.ToString();

    public string CaptureLabel => (this.IsRunning ? AppStrings.WatchStatus_Active : AppStrings.WatchStatus_Stopped)
                                  + " · "
                                  + this.Started.ToString("d")
                                  + " "
                                  + this.Started.ToString("HH:mm:ss.fff")
                                  + " · "
                                  + this.Title;

    public bool IsRunning
    {
        get => this._running;
        private set
        {
            if (this.SetProperty(ref this._running, value))
            {
                this.OnPropertyChanged(nameof(this.CaptureLabel));
            }
        }
    }

    public Task Completion { get; }

    internal Task<bool> BaselineReady => this._baselineReady.Task;

    public WatchSession(RegistryService registry, WatchDefinition definition, Func<Action, Task> dispatch)
    {
        RegistryWorkspace.ValidateLocation(definition.Location);
        if (definition.Location.Machine is not null)
        {
            throw new ArgumentException(AppStrings.Watch_LocalOnly);
        }

        if (definition.ValueName is { } valueName)
        {
            RegistryService.ValidateValueName(valueName);
        }

        this.Definition = definition;
        this._observations.CollectionChanged += (_, _) => this.UpdateObservationStatus();
        this.Completion = this.RunAsync(registry, dispatch, this._cancellation.Token);
    }

    public override string ToString()
    {
        return this.Definition.Location.Address
               + (this.Definition.Location.View == Microsoft.Win32.RegistryView.Registry32
                   ? AppStrings.RegistryView_View32BitSuffix
                   : AppStrings.RegistryView_View64BitSuffix)
               + (this.Definition.ValueName is { } name
                   ? " · " + (name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name)
                   : string.Empty)
               + " · "
               + this.Started.ToString("d")
               + " "
               + this.Started.ToString("HH:mm:ss.fff")
               + " · "
               + this.Status;
    }

    public void Stop()
    {
        lock (this._gate)
        {
            this._cancellation?.Cancel();
        }
    }

    private void UpdateObservationStatus()
    {
        if (this.IsRunning)
        {
            this.Status = this._observations.Count switch
            {
                0 => AppStrings.WatchStatus_Watching,
                1 => AppStrings.WatchStatus_OneObservation,
                var count => string.Format(AppStrings.WatchStatus_Observations, count)
            };
        }
    }

    private async Task RunAsync(RegistryService registry, Func<Action, Task> dispatch, CancellationToken token)
    {
        Exception? failure = null;
        Task? watcher = null;
        try
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher = RegistryWatcher.RunAsync(
                registry, this.Definition.Location, comparison => dispatch(() =>
                {
                    token.ThrowIfCancellationRequested();
                    var changes = comparison.Differences;
                    if (this.Observations.Count + changes.Count > 10000)
                    {
                        throw new IOException(AppStrings.Watch_ObservationLimit);
                    }

                    this._observations.AddRange(changes.Select(change => new WatchObservation(change, comparison.After.Completed)));
                }), () => ready.TrySetResult(), token, this.Definition.ValueName);
            await Task.WhenAny(ready.Task, watcher).ConfigureAwait(false);
            if (ready.Task.IsCompleted)
            {
                await dispatch(() =>
                {
                    token.ThrowIfCancellationRequested();
                    this.UpdateObservationStatus();
                }).ConfigureAwait(false);
                this._baselineReady.TrySetResult(true);
            }

            await watcher.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            this.Stop();
            if (watcher is not null)
            {
                try
                {
                    await watcher.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            var status = failure is null
                ? AppStrings.WatchStatus_Stopped
                : string.Format(AppStrings.WatchStatus_StoppedFormat, failure.Message);
            try
            {
                await dispatch(() =>
                {
                    this.Error = failure;
                    this.Status = status;
                    this.IsRunning = false;
                }).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The window dispatcher can disappear during shutdown; retain state without notifying detached views.
                this._error = failure;
                this._status = status;
                this._running = false;
            }

            lock (this._gate)
            {
                this._cancellation?.Dispose();
                this._cancellation = null;
            }

            this._baselineReady.TrySetResult(false);
        }
    }
}
