// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Reflection;
using JPSoftworks.Regedit.Models.Lists;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class PreferenceWriterTests
{
    internal static PreferenceSaveResult SaveInMemory(AppSettings settings, PreferenceSnapshot snapshot)
    {
        var saved = snapshot.Validate();
        saved.CopyTo(settings);
        return new PreferenceSaveResult(saved, new Dictionary<string, Exception>());
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var fields = typeof(PreferenceSnapshot).GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(property => property.CanWrite).Select(property => property.Name).Except(
                [nameof(PreferenceSnapshot.FontFamily), nameof(PreferenceSnapshot.ColumnLayouts)]);
        foreach (var name in fields)
        {
            check(
                Preference.IsShared(name) && typeof(AppPreferences).GetProperty(name) is not null,
                $"Shared preference {name} has a descriptor and an observable property");
        }

        var directory = Directory.CreateTempSubdirectory("RegeditPreferenceWriter.");
        try
        {
            await CheckNormalizationAsync(Path.Combine(directory.FullName, "normalized.json"), check);
            await CheckCallbacksAsync(Path.Combine(directory.FullName, "callbacks.json"), check);
            await CheckCommittedValuesAsync(Path.Combine(directory.FullName, "merged.json"), check);
            await CheckBlockedWriterAsync(Path.Combine(directory.FullName, "blocked.json"), check);
            await CheckFailureAsync(Path.Combine(directory.FullName, "recovery.json"), false, check);
            await CheckFailureAsync(Path.Combine(directory.FullName, "superseded.json"), true, check);
            await CheckConflictAsync(Path.Combine(directory.FullName, "conflict.json"), false, check);
            await CheckConflictAsync(Path.Combine(directory.FullName, "in-flight.json"), true, check);
            var path = Path.Combine(directory.FullName, "exit.json");
            using (var writer = new PreferenceWriter(AppSettings.Load(path), path))
            {
                using var window = new SettingsViewModel(new AppPreferences(writer), AppSettings.Load(path));
                window.ThemeIndex = 2;
            }

            check(AppSettings.Load(path).Theme == "Dark", "Shutdown drains queued preferences without a running UI dispatcher");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckNormalizationAsync(string path, Action<bool, string> check)
    {
        using var writer = new PreferenceWriter(AppSettings.Load(path), path);
        var preferences = new AppPreferences(writer);
        using var source = new SettingsViewModel(preferences, AppSettings.Load(path));
        using var peer = new SettingsViewModel(preferences, AppSettings.Load(path));
        var refreshed = new List<string?>();
        var otherChanges = 0;
        source.PropertyChanged += (_, args) => refreshed.Add(args.PropertyName);
        peer.PropertyChanged += (_, _) => otherChanges++;
        source.EditorFontFamily += " ";
        source.WebSearchUrl += " ";
        source.PowerShellPath += " ";
        source.TerminalFontFamily += " ";
        source.ThemeIndex = source.ThemeIndex;
        check(
            await writer.FlushAsync() && !File.Exists(path) && otherChanges == 0,
            "Normalized inputs that match the current preference do not write or refresh another window");
        check(
            refreshed.SequenceEqual(
            [
                nameof(source.EditorFontFamily), nameof(source.WebSearchUrl),
                nameof(source.PowerShellPath), nameof(source.TerminalFontFamily)
            ]), "Only controls with trimmed input are refreshed");
    }

    private static async Task CheckCallbacksAsync(string path, Action<bool, string> check)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var monitor = new SharedSettingsMonitor(
            AppSettings.Load(path), path, save: (settings, values) =>
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15)))
                {
                    throw new TimeoutException("The test did not release the writer.");
                }

                return settings.SavePreferences(values, path);
            });
        var writer = monitor.Writer;
        var preferences = new AppPreferences(writer);
        using var first = new SettingsViewModel(preferences, AppSettings.Load(path));
        using var second = new SettingsViewModel(preferences, AppSettings.Load(path));
        var reconciliations = 0;
        var completed = false;
        var peerUpdates = 0;
        first.PropertyChanged += (_, _) => throw new InvalidOperationException("Broken window binding");
        second.PropertyChanged += (_, _) => peerUpdates++;
        writer.Reconciled += _ => throw new InvalidOperationException("Broken reload callback");
        writer.Reconciled += _ => reconciliations++;
        try
        {
            _ = writer.Enqueue(Preference.Theme.Set("Dark"), _ => throw new InvalidOperationException("Broken completion"));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            check(
                await second.FlushForCloseAsync().WaitAsync(TimeSpan.FromSeconds(2)),
                "A window with no edits does not wait for another window's blocked save");
            _ = writer.Enqueue(Preference.ShowStatusBar.Set(false), _ => completed = true);
        }
        finally
        {
            release.Set();
        }

        check(
            await writer.FlushAsync() && completed && !preferences.ShowStatusBar,
            "An exception in a completion does not strand overlapping edits or prevent delivery");
        peerUpdates = 0;
        second.ListRowPadding = 7;
        check(
            await writer.FlushAsync() && peerUpdates > 0 && AppSettings.Load(path).ListRowPadding == 7,
            "A throwing window does not interrupt live notifications or future writes");
        var external = AppSettings.Load(path);
        external.SavePreferences(external.CapturePreferences() with { Theme = "Light" }, path);
        var before = reconciliations;
        await monitor.ReloadAsync();
        check(
            preferences.Theme == "Light" && reconciliations > before,
            "Reload and subsequent subscribers still run after a callback throws");
    }

    private static async Task CheckCommittedValuesAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        using var writer = new PreferenceWriter(AppSettings.Load(path), path);
        var preferences = new AppPreferences(writer);
        using var source = new SettingsViewModel(preferences, AppSettings.Load(path));
        using var peer = new SettingsViewModel(preferences, AppSettings.Load(path));
        var other = AppSettings.Load(path);
        other.SavePreferences(other.CapturePreferences() with { Theme = "Dark" }, path);
        source.ShowStatusBar = false;
        check(
            await writer.FlushAsync() && preferences.Theme == "Dark" && writer.Saved.Theme == "Dark" && !peer.ShowStatusBar,
            "An independent merge adopts the committed theme without waiting for a file notification");

        other.SavePreferences(other.CapturePreferences() with { Theme = "Light" }, path);
        var content = File.ReadAllText(path);
        source.ThemeIndex = 0;
        check(
            !await writer.FlushAsync() && peer.ThemeIndex == 1 && writer.Saved.Theme == "Light" && File.ReadAllText(path) == content,
            "A conflict without other edits adopts the winning theme without changing the saved document");
        peer.ShowBackButton = false;
        check(
            await writer.FlushAsync() && source.IsSaveErrorOpen && !await source.FlushForCloseAsync(),
            "Another window's subsequent success cannot acknowledge this window's error");
        check(await source.FlushForCloseAsync(), "A second close proceeds after the failed edit has been acknowledged");
        source.ThemeIndex = 2;
        check(
            await writer.FlushAsync() && AppSettings.Load(path).Theme == "Dark",
            "The next edit merges against the acknowledged external value");
    }

    private static async Task CheckBlockedWriterAsync(string path, Action<bool, string> check)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var saves = 0;
        var active = 0;
        var overlapped = false;
        using var writer = new PreferenceWriter(
            AppSettings.Load(path), (settings, snapshot) =>
            {
                if (Interlocked.Increment(ref active) != 1)
                {
                    overlapped = true;
                }

                try
                {
                    if (Interlocked.Increment(ref saves) == 1)
                    {
                        entered.SetResult();
                        if (!release.Wait(TimeSpan.FromSeconds(15)))
                        {
                            throw new TimeoutException("The test did not release the preference writer.");
                        }
                    }

                    return settings.SavePreferences(snapshot, path);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            });
        var preferences = new AppPreferences(writer);
        using var first = new SettingsViewModel(preferences, AppSettings.Load(path));
        using var second = new SettingsViewModel(preferences, AppSettings.Load(path));
        try
        {
            first.ThemeIndex = 2;
            check(second.ThemeIndex == 2, "A second window sees the new theme before the setter returns");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            second.ThemeIndex = 0;
            for (var padding = 0; padding <= 10; padding++)
            {
                first.ListRowPadding = padding;
            }

            first.SaveColumnLayout("Tool.Journal", new ColumnLayout([new ColumnState("Name", 200, true)]));
            second.SaveColumnLayout("Tool.Journal", new ColumnLayout([new ColumnState("Name", 220, true)]));
            ColumnState[] layout = [new ColumnState("Name", 240, true)];
            first.SaveColumnLayout("Tool.Journal", new ColumnLayout(layout));
            layout[0] = new ColumnState("Name", 300, true);
            RegistrySortColumn[] columns = [RegistrySortColumn.Name, RegistrySortColumn.Data];
            second.SetListColumns(columns);
            columns[1] = RegistrySortColumn.Type;
            first.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Favorites);
            second.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
            check(
                first.ThemeIndex == 0 && second.ListRowPadding == 10 && !preferences.FlushAsync().IsCompleted && !File.Exists(path),
                "A blocked writer leaves both windows editable and flushing waits for the pending write");
        }
        finally
        {
            release.Set();
        }

        check(await writer.FlushAsync(), "A flush succeeds after all queued edits reach disk");
        var saved = AppSettings.Load(path);
        check(
            first.ColumnLayout("Tool.Journal")?.Columns[0].Width == 240
            && second.ColumnLayout("Tool.Journal")?.Columns[0].Width == 220
            && saved.ColumnLayouts["Tool.Journal"].Columns[0].Width == 240,
            "Coalescing keeps layouts local and saves the most recent resize across windows");
        check(
            first.ListColumns.SequenceEqual([RegistrySortColumn.Name, RegistrySortColumn.Data])
            && first.ListColumns.SequenceEqual(saved.ListColumns), "Changing an input array cannot alter the live or queued column order");
        check(
            !overlapped
            && saves == 2
            && saved.Theme == "Default"
            && saved.ListRowPadding == 10
            && saved.ToolbarButtons == (ToolbarButtons.Favorites | ToolbarButtons.Notes),
            "One writer combines queued slider and toolbar edits and saves a return to the original theme");
    }

    private static async Task CheckFailureAsync(string path, bool superseded, Action<bool, string> check)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var attempts = 0;
        using var writer = new PreferenceWriter(
            new AppSettings(), (settings, snapshot) =>
            {
                if (++attempts == 1)
                {
                    entered.SetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                    throw new IOException("Test save failure");
                }

                return settings.SavePreferences(snapshot, path);
            });
        var preferences = new AppPreferences(writer);
        using var source = new SettingsViewModel(preferences, new AppSettings());
        using var peer = new SettingsViewModel(preferences, new AppSettings());
        var failed = 0;
        source.SaveFailed += _ => failed++;
        try
        {
            source.ThemeIndex = 2;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (superseded)
            {
                peer.ThemeIndex = 1;
            }

            peer.ListRowPadding = 7;
        }
        finally
        {
            release.Set();
        }

        check(await writer.FlushAsync() == superseded, "A flush reports only failures that still affect the requested edits");
        var saved = AppSettings.Load(path);
        check(
            source.ThemeIndex == (superseded ? 1 : 0)
            && peer.ListRowPadding == 7
            && saved.Theme == (superseded ? "Light" : "Default")
            && saved.ListRowPadding == 7,
            superseded ? "An older failure cannot undo the second window's theme" : "A failed theme rolls back while later edits persist");
        check(
            failed == (superseded ? 0 : 1) && source.IsSaveErrorOpen == !superseded && !peer.IsSaveErrorOpen,
            superseded ? "Superseded failures do not show stale errors" : "Only the originating window receives a save failure");
    }

    private static async Task CheckConflictAsync(string path, bool importDuringFirstSave, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var attempts = 0;
        var sawBothEdits = false;
        using var writer = new PreferenceWriter(
            AppSettings.Load(path), (settings, snapshot) =>
            {
                if (++attempts == 1)
                {
                    var committed = importDuringFirstSave ? null : settings.SavePreferences(snapshot, path);
                    entered.SetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                    return committed ?? settings.SavePreferences(snapshot, path);
                }

                sawBothEdits |= snapshot.Theme == "Dark" && !snapshot.ShowStatusBar;
                return settings.SavePreferences(snapshot, path);
            });
        var preferences = new AppPreferences(writer);
        using var first = new SettingsViewModel(preferences, AppSettings.Load(path));
        using var second = new SettingsViewModel(preferences, AppSettings.Load(path));
        try
        {
            // Hold the first save so the two edits below always share the next batch.
            first.ShowKeysInList = true;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var external = AppSettings.Load(path);
            external.SavePreferences(external.CapturePreferences() with { Theme = "Light" }, path);
            first.ThemeIndex = 2;
            second.ShowStatusBar = false;
            first.ShowParentKeyInList = true;
        }
        finally
        {
            release.Set();
        }

        check(
            !await writer.FlushAsync() && sawBothEdits != importDuringFirstSave,
            importDuringFirstSave
                ? "A queued edit cannot overwrite a change imported by an earlier save before the UI saw it"
                : "A partial write reports the conflict in a shared batch");
        check(
            first.SaveError == string.Format(AppStrings.Preferences_SharedSettingConflict, nameof(AppSettings.Theme)),
            "The conflict message describes the retained preference while independent edits are saved");
        check(
            first.IsSaveErrorOpen
            && !second.IsSaveErrorOpen
            && first.ThemeIndex == 1
            && !first.ShowStatusBar
            && second.ThemeIndex == 1
            && !second.ShowStatusBar, "All windows adopt the winning theme and only the origin receives an error");
        check(
            AppSettings.Load(path) is { Theme: "Light", ShowStatusBar: false, ShowKeysInList: true, ShowParentKeyInList: true },
            "A theme conflict preserves the external theme and the other window's status bar edit");
        check(await second.FlushForCloseAsync(), "A peer's failed edit does not prevent this window from closing");
        check(
            !await first.FlushForCloseAsync() && await first.FlushForCloseAsync(),
            "The originating window pauses close once after rolling back an unsaved preference");
    }
}
