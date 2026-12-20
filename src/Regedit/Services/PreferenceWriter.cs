// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Persistence;
using Microsoft.Extensions.Logging;

namespace JPSoftworks.Regedit.Services;

/// <summary>Serializes saves for the entire application and delivers their results on the originating UI context.</summary>
internal sealed class PreferenceWriter : IDisposable
{
    internal event Action<PreferenceSnapshot>? Reconciled;

    private static readonly TimeSpan BatchDelay = TimeSpan.FromMilliseconds(60);

    // Only the writer touches this map. The UI can queue an edit while an earlier save imports an external value.
    private readonly Dictionary<string, long> _importedAt = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Edit> _pending = new(StringComparer.Ordinal);
    private readonly Func<AppSettings, PreferenceSnapshot, PreferenceSaveResult> _save;
    private long _nextBatch;
    private long _deliveredBatch;
    private AppSettings _profile;
    private List<Edit>? _queued;
    private Task _writer = Task.CompletedTask;
    private Task<bool> _delivery = Task.FromResult(true);
    private bool _disposed;

    internal PreferenceNotifications Notifications { get; }

    internal PreferenceSnapshot Saved { get; private set; }

    internal PreferenceWriter(AppSettings settings, string settingsPath, ILogger<PreferenceWriter>? logger = null)
        : this(settings, (current, values) => current.SavePreferences(values, settingsPath), logger)
    {
    }

    internal PreferenceWriter(
        AppSettings settings,
        Func<AppSettings, PreferenceSnapshot, PreferenceSaveResult> save,
        ILogger<PreferenceWriter>? logger = null)
    {
        this.Notifications = new PreferenceNotifications(logger);
        this._save = save;
        this._profile = settings;
        this.Saved = settings.CapturePreferences();
    }

    public void Dispose()
    {
        Task writer;
        lock (this._gate)
        {
            this._disposed = true;
            writer = this._writer;
        }

        // Process exit may run after the dispatcher has stopped. Normal window close awaits FlushAsync.
        writer.GetAwaiter().GetResult();
    }

    internal Task<bool>? Enqueue(PreferenceChange change, Action<Exception?> completed)
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return null;
            }

            var seen = this._pending.TryGetValue(change.Key, out var pending) ? pending.SeenBatch : this._deliveredBatch;
            var edit = new Edit(change, seen, completed);
            this._pending[change.Key] = edit;
            if (this._queued is null)
            {
                List<Edit> batch = [edit];
                this._queued = batch;
                var previous = this._writer;
                var number = ++this._nextBatch;
                var write = Task.Run(() => this.WriteAsync(previous, batch, number));
                this._writer = write;
                var delivery = this._delivery.IsCompleted ? Task.FromResult(true) : this._delivery;
                this._delivery = this.DeliverAsync(delivery, write, batch, number);
            }
            else
            {
                // Keep the order of the last edits when two windows resize the same list.
                this._queued.RemoveAll(queued => queued.Change.Key == change.Key);
                this._queued.Add(edit);
            }

            return this._delivery;
        }
    }

    // The writer owns the mutable profile and never waits on the UI thread, even at process exit.
    private async Task<PreferenceSaveResult> WriteAsync(Task previous, List<Edit> batch, long number)
    {
        await previous.ConfigureAwait(false);
        await Task.Delay(BatchDelay).ConfigureAwait(false);
        lock (this._gate)
        {
            this._queued = null;
        }

        try
        {
            var next = this.Saved;
            Dictionary<string, Exception>? conflicts = null;
            foreach (var edit in batch)
            {
                var change = edit.Change;
                if (this._importedAt.GetValueOrDefault(change.Key) > edit.SeenBatch && !change.IsCurrent(next))
                {
                    conflicts ??= new(StringComparer.Ordinal);
                    conflicts.Add(change.Key, new SettingsConflictException(change.Key, latestValueKept: true));
                    continue;
                }

                next = change.ApplyTo(next);
            }

            if (conflicts?.Count == batch.Count)
            {
                return new PreferenceSaveResult(this.Saved, conflicts);
            }

            var result = this._save(this._profile, next);
            foreach (var name in Preference.Changed(next, result.Saved))
            {
                this._importedAt[name] = number;
            }

            this.Saved = result.Saved;
            if (conflicts is null)
            {
                return result;
            }

            foreach (var (key, error) in result.Errors)
            {
                conflicts.Add(key, error);
            }

            return result with { Errors = conflicts };
        }
        catch (Exception ex)
        {
            return new PreferenceSaveResult(this.Saved, batch.ToDictionary(edit => edit.Change.Key, _ => ex, StringComparer.Ordinal));
        }
    }

    private async Task<bool> DeliverAsync(Task<bool> previous, Task<PreferenceSaveResult> write, List<Edit> batch, long number)
    {
        var success = await previous;
        var result = await write;
        PreferenceSnapshot visible;
        List<(Edit Edit, Exception Error)> failures = [];
        lock (this._gate)
        {
            if (this._disposed)
            {
                return success && result.Errors.Count == 0;
            }

            this._deliveredBatch = number;
            foreach (var edit in batch)
            {
                var key = edit.Change.Key;
                if (ReferenceEquals(this._pending[key], edit))
                {
                    this._pending.Remove(key);
                    if (result.Errors.TryGetValue(key, out var error))
                    {
                        failures.Add((edit, error));
                    }
                }
            }

            // The merged document can include external edits even on a successful save.
            visible = result.Saved;
            foreach (var edit in this._pending.Values)
            {
                visible = edit.Change.ApplyTo(visible);
            }
        }

        this.Notifications.Invoke(this.Reconciled, callback => callback(visible));

        // Deliver successes first so they cannot clear a sibling failure in the same window.
        foreach (var edit in batch)
        {
            if (!result.Errors.ContainsKey(edit.Change.Key))
            {
                this.Notifications.Invoke(edit.Completed, callback => callback(null));
            }
        }

        foreach (var (edit, error) in failures)
        {
            this.Notifications.Invoke(edit.Completed, callback => callback(error));
        }

        return success && failures.Count == 0;
    }

    internal Task<bool> FlushAsync()
    {
        lock (this._gate)
        {
            return this._delivery;
        }
    }

    internal bool TryGetBaseline(string key, out string? knownContent)
    {
        lock (this._gate)
        {
            // An in-flight save can already have changed the file before the UI sees its result.
            knownContent = this._delivery.IsCompleted ? this._profile.LoadedContent : null;
            return !this._disposed && !this._pending.ContainsKey(key);
        }
    }

    // Only a read that started and finished between edits can replace the writer's baseline.
    internal bool TryReconcile(Task idleDelivery, AppSettings profile, PreferenceSnapshot values)
    {
        lock (this._gate)
        {
            if (this._disposed || idleDelivery != this._delivery || !idleDelivery.IsCompleted)
            {
                return false;
            }

            this._profile = profile;
            this.Saved = values;
        }

        this.Notifications.Invoke(this.Reconciled, handler => handler(values));
        return true;
    }

    private sealed record Edit(PreferenceChange Change, long SeenBatch, Action<Exception?> Completed);
}
