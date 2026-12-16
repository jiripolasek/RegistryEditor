// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Persistence;
using Microsoft.Extensions.Logging;

namespace JPSoftworks.Regedit.Services;

/// <summary>Reads a changed profile once and publishes it to the application stores on the UI thread.</summary>
internal sealed class SharedSettingsMonitor : IDisposable
{
    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly Func<string?, AppSettings?> _load;
    private readonly ILogger<SharedSettingsMonitor>? _logger;
    private FileSystemWatcher? _watcher;
    private int _queued;
    private string? _knownContent;
    private Task? _reload;
    private TaskCompletionSource? _nextRead;
    private bool _disposed;

    internal PreferenceWriter Writer { get; }

    internal FavoritesStore Favorites { get; }

    internal SharedSettingsMonitor(
        AppSettings initial,
        string path,
        Func<string?, AppSettings?>? load = null,
        Func<AppSettings, PreferenceSnapshot, PreferenceSaveResult>? save = null,
        ILogger<SharedSettingsMonitor>? logger = null,
        ILogger<PreferenceWriter>? writerLogger = null)
    {
        this._path = path;
        this._logger = logger;
        this._load = load ?? (known => AppSettings.LoadIfChanged(path, known));
        this._knownContent = initial.LoadedContent;
        this.Favorites = new FavoritesStore(initial, this.SaveFavorites);
        this.Writer = new PreferenceWriter(initial.CreatePreferenceProfile(initial.CapturePreferences()), SavePreferences, writerLogger);

        PreferenceSaveResult SavePreferences(AppSettings profile, PreferenceSnapshot values)
        {
            var result = save is null ? profile.SavePreferences(values, path) : save(profile, values);
            lock (this._gate)
            {
                // A merge can bring in unseen favorites. Only skip parsing when both stores knew the prior document.
                this._knownContent = this._knownContent is not null && result.PreviousContentMatched ? profile.LoadedContent : null;
            }

            return result;
        }
    }

    public void Dispose()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            this._nextRead?.TrySetResult();
            this._nextRead = null;
            this._reload = null;
        }

        this._watcher?.Dispose();
        this.Writer.Dispose();
    }

    private void SaveFavorites(AppSettings profile)
    {
        profile.Save(this._path);
        lock (this._gate)
        {
            // Even a return to the last observed document now matters.
            this._knownContent = null;
            this._nextRead?.TrySetResult();
        }
    }

    internal void Start(Func<Action, bool> tryEnqueue)
    {
        ObjectDisposedException.ThrowIf(this._disposed, this);
        if (this._watcher is not null)
        {
            return;
        }

        try
        {
            this._watcher = new FileSystemWatcher(Path.GetDirectoryName(this._path)!, Path.GetFileName(this._path))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            this._watcher.Changed += QueueReload;
            this._watcher.Created += QueueReload;
            this._watcher.Renamed += QueueReload;
            this._watcher.Error += QueueReload;
            this._watcher.EnableRaisingEvents = true;
            this.ReloadFromWatcher();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            this._watcher?.Dispose();
            this._watcher = null;
            this._logger?.LogFailure(LogLevel.Warning, "Watch shared settings", ex);
        }

        void QueueReload(object? sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref this._queued, 1) == 0 && !tryEnqueue(this.ReloadFromWatcher))
            {
                Interlocked.Exchange(ref this._queued, 0);
            }
        }
    }

    private async void ReloadFromWatcher()
    {
        Interlocked.Exchange(ref this._queued, 0);
        try
        {
            await this.ReloadAsync();
        }
        catch (Exception ex)
        {
            this._logger?.LogFailure(LogLevel.Warning, "Reload shared settings", ex);
        }
    }

    internal Task ReloadAsync()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return Task.CompletedTask;
            }

            this._nextRead?.TrySetResult();
            return this._reload ??= this.ReadLatestAsync();
        }
    }

    private ReloadedProfile? ReadProfile(string? knownContent)
    {
        var saved = this._load(knownContent);
        if (saved is not { LoadError: null, LoadedContent: not null })
        {
            return null;
        }

        var values = saved.CapturePreferences();
        return new ReloadedProfile(saved, saved.CreatePreferenceProfile(values), values);
    }

    private async Task ReadLatestAsync()
    {
        await Task.Yield();
        while (true)
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string? known;
            lock (this._gate)
            {
                if (this._disposed)
                {
                    return;
                }

                this._nextRead = next;
                known = this._knownContent;
            }

            bool applied;
            try
            {
                applied = await this.ReadOnceAsync(known, next.Task);
            }
            catch
            {
                lock (this._gate)
                {
                    this._nextRead = null;
                    this._reload = null;
                }

                throw;
            }

            lock (this._gate)
            {
                // A notification must either trigger another pass here or start a new reload.
                if (applied && !next.Task.IsCompleted)
                {
                    this._nextRead = null;
                    this._reload = null;
                    return;
                }
            }
        }
    }

    private async Task<bool> ReadOnceAsync(string? known, Task nextRead)
    {
        var delivery = this.Writer.FlushAsync();
        var idle = delivery.IsCompleted;
        var profile = await Task.Run(() => this.ReadProfile(known));
        lock (this._gate)
        {
            if (nextRead.IsCompleted)
            {
                return false;
            }

            if (profile is not null)
            {
                // A preference subscriber can request another read before favorites catch up.
                this._knownContent = null;
            }
        }

        var applied = idle
                      && (profile is null
                          ? delivery == this.Writer.FlushAsync()
                          : this.Writer.TryReconcile(delivery, profile.PreferenceProfile, profile.Values));
        if (profile is not null)
        {
            this.PublishFavorites(profile.FullProfile, applied, nextRead);
        }

        if (!applied)
        {
            // New favorites can arrive while a save is blocked. Only preference reconciliation has to wait.
            await Task.WhenAny(this.Writer.FlushAsync(), nextRead);
        }

        return applied;
    }

    private void PublishFavorites(AppSettings profile, bool applied, Task nextRead)
    {
        lock (this._gate)
        {
            if (nextRead.IsCompleted)
            {
                return;
            }

            this._knownContent = applied ? profile.LoadedContent : null;
        }

        try
        {
            this.Favorites.Reload(profile);
        }
        catch (Exception ex)
        {
            this._logger?.LogFailure(LogLevel.Warning, "Reload favorites", ex);
        }
    }

    private sealed record ReloadedProfile(AppSettings FullProfile, AppSettings PreferenceProfile, PreferenceSnapshot Values);
}
