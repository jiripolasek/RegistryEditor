// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class SharedSettingsMonitorTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditSharedSettings.");
        try
        {
            await CheckSharedReadAsync(Path.Combine(directory.FullName, "watcher.json"), check);
            await CheckReentrantReloadAsync(Path.Combine(directory.FullName, "restored.json"), check);
            await CheckSupersededReadAsync(Path.Combine(directory.FullName, "local.json"), check, dispose: false);
            await CheckSupersededReadAsync(Path.Combine(directory.FullName, "shutdown.json"), check, dispose: true);
            await CheckIndependentReadsAsync(Path.Combine(directory.FullName, "busy.json"), check);
            await CheckCloseDuringEditAsync(Path.Combine(directory.FullName, "close.json"), check);
            await CheckReloadAsync(Path.Combine(directory.FullName, "reload.json"), check);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckSharedReadAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var reads = 0;
        var parsed = 0;
        var background = true;
        var isolated = true;
        AppSettings? full = null;
        using var monitor = new SharedSettingsMonitor(
            AppSettings.Load(path), path, known =>
            {
                reads++;
                background &= Thread.CurrentThread.IsThreadPoolThread;
                var loaded = AppSettings.LoadIfChanged(path, known);
                if (loaded is not null)
                {
                    full = loaded;
                    parsed++;
                }

                return loaded;
            }, (profile, values) =>
            {
                isolated &= !ReferenceEquals(profile, full);
                return profile.SavePreferences(values, path);
            });
        var writer = monitor.Writer;
        var preferences = new AppPreferences(writer);
        using var window = new SettingsViewModel(preferences, AppSettings.Load(path));
        var favorites = monitor.Favorites;
        await monitor.ReloadAsync();
        check(reads == 1 && parsed == 0 && full is null, "The startup watcher checks for changes without parsing the same file again");
        var external = AppSettings.Load(path);
        external.AddFavorite("First", "HKCU", false, null);
        external.Theme = "Light";
        external.Save(path);
        await monitor.ReloadAsync();
        check(
            background && reads == 2 && parsed == 1 && window.ThemeIndex == 1 && favorites.Favorites.Single().Name == "First",
            "A single background profile read refreshes favorites and preferences");
        await monitor.ReloadAsync();
        window.ThemeIndex = 2;
        check(await writer.FlushAsync(), "A local save succeeds against the shared read baseline");
        await monitor.ReloadAsync();
        check(
            reads == 4 && parsed == 1 && isolated && full?.Theme == "Light",
            "Duplicate notifications and local writes skip parsing while the stores own separate mutable profiles");

        var other = AppSettings.Load(path);
        other.AddFavorite("Second", "HKLM", false, null);
        other.Save(path);
        window.ShowStatusBar = false;
        await writer.FlushAsync();
        await monitor.ReloadAsync();
        check(
            parsed == 2 && favorites.Favorites.Count == 2 && !window.ShowStatusBar,
            "An independently merged favorite still reaches the store after a local preference save");
        favorites.Add("Third", "HKCR", false, null);
        check(
            AppSettings.Load(path) is { Theme: "Dark", ShowStatusBar: false, Favorites.Count: 3 },
            "Saving favorites after a shared read preserves the writer's committed preferences");
    }

    private static async Task CheckReentrantReloadAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var original = File.ReadAllText(path);
        using var monitor = new SharedSettingsMonitor(AppSettings.Load(path), path);
        var preferences = new AppPreferences(monitor.Writer);
        var themes = new List<string>();
        var favoriteUpdates = 0;
        monitor.Favorites.Changed += (_, _) => favoriteUpdates++;
        preferences.Changed += changes =>
        {
            if (!changes.Contains(nameof(preferences.Theme)))
            {
                return;
            }

            themes.Add(preferences.Theme);
            if (preferences.Theme == "Light")
            {
                File.WriteAllText(path, original);
                _ = monitor.ReloadAsync();
            }
        };

        var other = AppSettings.Load(path);
        other.Theme = "Light";
        other.AddFavorite("Temporary", "HKLM", false, null);
        other.Save(path);
        await monitor.ReloadAsync();
        check(
            themes.SequenceEqual(["Light", "Default"]) && favoriteUpdates == 0,
            "A notification during preference delivery can restore the original file without publishing stale favorites");
    }

    private static async Task CheckSupersededReadAsync(string path, Action<bool, string> check, bool dispose)
    {
        new AppSettings().Save(path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = 0;
        using var monitor = new SharedSettingsMonitor(
            AppSettings.Load(path), path, known =>
            {
                var profile = AppSettings.LoadIfChanged(path, known);
                if (++reads == 1)
                {
                    entered.SetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                }

                return profile;
            });
        var preferences = new AppPreferences(monitor.Writer);
        var favorites = monitor.Favorites;
        var seen = new List<string[]>();
        favorites.Changed += (_, _) => seen.Add(favorites.Favorites.Select(item => item.Name).ToArray());
        var other = AppSettings.Load(path);
        other.Theme = "Light";
        other.AddFavorite("External", "HKLM", false, null);
        other.Save(path);

        var reload = monitor.ReloadAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (dispose)
            {
                monitor.Dispose();
            }
            else
            {
                favorites.Add("Local", "HKCU", false, null);
            }
        }
        finally
        {
            release.Set();
        }

        await reload;
        if (dispose)
        {
            await monitor.ReloadAsync();
            check(
                reads == 1 && preferences.Theme == "Default" && seen.Count == 0,
                "Shutdown discards an in-flight read and ignores later notifications");
        }
        else
        {
            check(
                reads == 2
                && preferences.Theme == "Light"
                && seen.Count == 2
                && seen.All(names => names.Contains("Local"))
                && seen.Last().Contains("External"),
                "An older read cannot temporarily replace a local favorite while the monitor refreshes the merge");
        }
    }

    private static async Task CheckIndependentReadsAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var monitor = new SharedSettingsMonitor(
            AppSettings.Load(path), path, save: (profile, values) =>
            {
                entered.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15)))
                {
                    throw new TimeoutException("The test did not release the writer.");
                }

                return profile.SavePreferences(values, path);
            });
        var writer = monitor.Writer;
        var preferences = new AppPreferences(writer, known => AppSettings.ReadCloseConfirmation(path, known));
        using var window = new SettingsViewModel(preferences, AppSettings.Load(path));
        var favorites = monitor.Favorites;
        using var published = new SemaphoreSlim(0);
        favorites.Changed += (_, _) => published.Release();
        var other = AppSettings.Load(path);
        other.ConfirmCloseMultipleTabs = true;
        other.AddFavorite("First", "HKCU", false, null);
        other.Save(path);
        window.ThemeIndex = 2;
        Task reload;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            check(
                await preferences.ShouldConfirmCloseAsync().WaitAsync(TimeSpan.FromSeconds(2)),
                "A close decision reads the external value without waiting for an unrelated write");
            reload = monitor.ReloadAsync();
            check(
                await published.WaitAsync(TimeSpan.FromSeconds(3)) && favorites.Favorites.Count == 1 && window.ThemeIndex == 2,
                "Favorites publish during a blocked save without reverting the pending theme");

            other.AddFavorite("Second", "HKLM", false, null);
            other.Save(path);
            _ = monitor.ReloadAsync();
            check(
                await published.WaitAsync(TimeSpan.FromSeconds(3)) && favorites.Favorites.Count == 2,
                "Further file notifications refresh favorites while the same save is blocked");
        }
        finally
        {
            release.Set();
        }

        await reload;
        check(
            await writer.FlushAsync()
            && window.ThemeIndex == 2
            && preferences.ConfirmCloseMultipleTabs
            && AppSettings.Load(path) is { Theme: "Dark", Favorites.Count: 2 },
            "A delayed preference reconciliation adopts independent changes and preserves the local edit");
    }

    private static async Task CheckCloseDuringEditAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var writer = new PreferenceWriter(
            AppSettings.Load(path), (profile, values) =>
            {
                release.Wait(TimeSpan.FromSeconds(15));
                return profile.SavePreferences(values, path);
            });
        var preferences = new AppPreferences(
            writer, known =>
            {
                var read = AppSettings.ReadCloseConfirmation(path, known);
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(15));
                return read;
            });
        using var window = new SettingsViewModel(preferences, AppSettings.Load(path));
        var external = AppSettings.Load(path);
        external.ShowStatusBar = false;
        external.Save(path);
        var decision = preferences.ShouldConfirmCloseAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.ConfirmCloseMultipleTabs = true;
            check(
                await preferences.ShouldConfirmCloseAsync().WaitAsync(TimeSpan.FromSeconds(2)),
                "A pending confirmation edit is used immediately without reading stale disk state");
        }
        finally
        {
            release.Set();
        }

        check(await decision && await writer.FlushAsync(), "A local confirmation change supersedes an in-flight close check");
        File.WriteAllText(path, "{");
        check(await preferences.ShouldConfirmCloseAsync(), "An unreadable profile preserves the live close decision");
    }

    private static async Task CheckReloadAsync(string path, Action<bool, string> check)
    {
        new AppSettings().Save(path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = 0;
        using var monitor = new SharedSettingsMonitor(
            AppSettings.Load(path), path, known =>
            {
                var loaded = AppSettings.LoadIfChanged(path, known);
                if (++reads == 1)
                {
                    entered.SetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                }

                return loaded;
            });
        var preferences = new AppPreferences(monitor.Writer);
        using var window = new SettingsViewModel(preferences, AppSettings.Load(path));
        var reload = monitor.ReloadAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.ThemeIndex = 2;
            await preferences.FlushAsync();
            var external = AppSettings.Load(path);
            external.SavePreferences(external.CapturePreferences() with { ShowStatusBar = false }, path);
        }
        finally
        {
            release.Set();
        }

        await reload;
        check(
            reads == 2 && window.ThemeIndex == 2 && !window.ShowStatusBar,
            "A watcher read that overlaps a local edit is refreshed and retains the other instance's independent change");
    }
}
