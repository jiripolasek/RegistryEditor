// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JPSoftworks.Regedit.Tests.Infrastructure;

internal static class AppServicesTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditScopes.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            JumpListEntry[]? published = null;
            var backend = new TestJumpListBackend((entries, saveRemoved) =>
            {
                published = entries;
                saveRemoved(new HashSet<string>([entries.Single(entry => entry.FavoriteId is not null).Arguments]));
                return Task.CompletedTask;
            });
            await CheckProfileRecoveryAsync(directory, backend, check);
            await CheckLockedProfileAsync(directory, backend, check);
            CheckMovedNotesRecovery(directory, backend, check);
            IServiceCollection services = AppServices.Configure(backend, path);
            services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
            var reads = 0;
            services.AddSingleton<Func<AppSettings>>(_ => () =>
            {
                Interlocked.Increment(ref reads);
                return AppSettings.Load(path);
            });
            using var app = services.BuildServiceProvider(true);
            using var firstWindow = app.CreateScope();
            using var secondWindow = app.CreateScope();
            var first = firstWindow.ServiceProvider;
            var second = secondWindow.ServiceProvider;
            var registry = first.GetRequiredService<RegistryService>();
            var createWatch = first.GetRequiredService<Func<WatchSurfaceViewModel>>();
            var firstWatch = createWatch();
            var secondWatch = createWatch();
            firstWatch.Query = "independent reader";
            check(
                !ReferenceEquals(firstWatch, secondWatch) && secondWatch.Query.Length == 0,
                "DI creates independent watch readers in the owning window scope");
            check(
                ReferenceEquals(registry, first.GetRequiredService<RegistryService>())
                && ReferenceEquals(registry.Journal, first.GetRequiredService<RegistryJournal>())
                && ReferenceEquals(registry.Journal, first.GetRequiredService<JournalViewModel>().Journal)
                && !ReferenceEquals(registry.Journal, second.GetRequiredService<RegistryJournal>()),
                "Tabs share their window's registry service and journal");

            check(
                ReferenceEquals(first.GetRequiredService<MainWindowViewModel>(), first.GetRequiredService<MainWindowViewModel>())
                && !ReferenceEquals(first.GetRequiredService<MainWindowViewModel>(), second.GetRequiredService<MainWindowViewModel>()),
                "Tab selection and shell state belong to one window scope");

            check(
                ReferenceEquals(first.GetRequiredService<SettingsViewModel>(), first.GetRequiredService<SettingsViewModel>())
                && !ReferenceEquals(first.GetRequiredService<SettingsViewModel>(), second.GetRequiredService<SettingsViewModel>()),
                "The Settings page and browser View menu share their window's presentation state");

            var createTab = first.GetRequiredService<Func<RegistryLocation, BrowserViewModel>>();
            check(
                ReferenceEquals(
                    first.GetRequiredService<RegistryHistoryBroadcaster>(), second.GetRequiredService<RegistryHistoryBroadcaster>()),
                "Registry history broadcasts are shared across window scopes");
            var initial = RegistryLocation.Parse("HKCU");
            var left = createTab(initial);
            var right = createTab(initial);
            check(
                ReferenceEquals(left.Registry, registry) && ReferenceEquals(right.Registry, registry),
                "Both browser tabs read and edit through the registry service paired with their window journal");
            await left.NavigateAsync(initial.GetComputer());
            check(
                left.CanGoBack && !right.CanGoBack && right.Location == initial,
                "Tabs created by one window have independent location and history");

            var settings = first.GetRequiredService<AppSettings>();
            var otherSettings = second.GetRequiredService<AppSettings>();
            var favorites = first.GetRequiredService<FavoritesStore>();
            check(ReferenceEquals(favorites, second.GetRequiredService<FavoritesStore>()), "Window scopes share one live Favorites store");
            var investigations = first.GetRequiredService<InvestigationStore>();
            check(
                ReferenceEquals(investigations, second.GetRequiredService<InvestigationStore>()),
                "Saved searches and workspaces share a live store across window scopes");
            var otherWindow = second.GetRequiredService<MainWindowViewModel>();
            otherWindow.OpenWorkspacesCommand.Execute(null);
            var workspace = new RegistryWorkspace("Shared workspace", [initial], [], []);
            investigations.SaveWorkspace(workspace);
            check(
                otherWindow.ActiveTab is WorkspacesViewModel list && ReferenceEquals(list.Rows.Single().Source, workspace),
                "A workspace saved in one window appears in the already open page of another");
            check(
                ReferenceEquals(settings, first.GetRequiredService<AppSettings>()) && !ReferenceEquals(settings, otherSettings),
                "Each window scope owns its session and layout snapshot");
            var notes = first.GetRequiredService<NotesStore>();
            check(
                ReferenceEquals(notes, first.GetRequiredService<NotesStore>())
                && ReferenceEquals(notes, first.GetRequiredService<MainWindowViewModel>().NoteStore)
                && !ReferenceEquals(notes, second.GetRequiredService<NotesStore>()),
                "DI shares one Notes store and autosave coordinator within each window");
            settings.SaveSession([new SavedTab("HKCU")], false, path);
            otherSettings.SaveSession([new SavedTab("HKLM")], false, path);
            check(
                AppSettings.Load(path).Tabs.Select(tab => tab.Address).Order().SequenceEqual(["HKCU", "HKLM"]),
                "Saving both scoped sessions retains both windows' tabs");

            var preferences = first.GetRequiredService<SettingsViewModel>();
            var peer = second.GetRequiredService<SettingsViewModel>();
            var monitor = app.GetRequiredService<SharedSettingsMonitor>();
            check(
                ReferenceEquals(monitor, first.GetRequiredService<SharedSettingsMonitor>())
                && ReferenceEquals(monitor.Writer, second.GetRequiredService<SharedSettingsMonitor>().Writer),
                "All windows share one settings monitor and preference writer");
            var model = app.GetRequiredService<AppPreferences>();
            check(
                ReferenceEquals(preferences.Model, model) && ReferenceEquals(peer.Model, model),
                "All windows use the same observable preference model");
            notes.Pause();
            var draft = notes.Get(initial);
            draft.Text = "Unsaved note";
            preferences.ThemeIndex = 2;
            check(peer.ThemeIndex == 2 && model.Theme == "Dark", "Open windows adopt the theme immediately");
            peer.ThemeIndex = 0;
            await model.FlushAsync();
            check(
                preferences.ThemeIndex == 0 && AppSettings.Load(path).Theme == "Default",
                "A peer can restore the previous theme before a file watcher notification arrives");

            preferences.EditorLayoutIndex = (int)RegistryFileLayout.Preview;
            peer.SetListColumns([RegistrySortColumn.Data]);
            var newTab = createTab(initial);
            check(
                otherWindow.RegistryFileLayout == RegistryFileLayout.Preview && newTab.SortColumn == RegistrySortColumn.Data,
                "The shell and new tabs read shared preferences even when their window snapshots predate the change");
            newTab.CancelPending();
            await model.FlushAsync();

            var externalSettings = AppSettings.Load(path);
            externalSettings.SavePreferences(externalSettings.CapturePreferences() with { Theme = "Light" }, path);
            await monitor.ReloadAsync();
            var closedUpdates = 0;
            using (var newWindow = app.CreateScope())
            {
                var third = newWindow.ServiceProvider.GetRequiredService<SettingsViewModel>();
                preferences.ShowStatusBar = false;
                check(!third.ShowStatusBar && third.ThemeIndex == 1, "A newly opened window uses the same committed preferences");
                third.PropertyChanged += (_, _) => closedUpdates++;
            }

            await monitor.ReloadAsync();
            peer.ShowStatusBar = true;
            await model.FlushAsync();
            check(
                preferences.ThemeIndex == 1 && peer.ThemeIndex == 1 && preferences.ShowStatusBar && closedUpdates == 0,
                "Profile changes reach open windows and disposed scopes stop receiving updates");
            settings.SaveSession([new SavedTab("HKCU")], false, path);
            check(
                AppSettings.Load(path).Theme == "Light" && AppSettings.Load(path).RegistryFileLayout == RegistryFileLayout.Preview,
                "Saving a window session preserves preferences changed since that window opened");
            check(
                settings.Tabs.Single().Address == "HKCU"
                && otherSettings.Tabs.Single().Address == "HKLM"
                && AppSettings.Load(path).Tabs.Count == 2, "Sharing preferences preserves both windows' session ownership");
            check(
                draft.IsDirty && draft.Text == "Unsaved note" && AppSettings.Load(path).Notes.Count == 0,
                "A preference reload leaves a pending note in its original window");

            var jumpList = first.GetRequiredService<JumpListService>();
            check(
                ReferenceEquals(jumpList, second.GetRequiredService<JumpListService>())
                && ReferenceEquals(backend, app.GetRequiredService<IJumpListBackend>()),
                "DI shares one Jump List coordinator across windows and uses the supplied backend");
            var otherBrowser = second.GetRequiredService<Func<RegistryLocation, BrowserViewModel>>()(initial);
            favorites.Add("Saved", "HKCU\\Software", false, null);
            favorites.Add("Root", "HKCU", false, null);
            check(
                right.IsFavorite && otherBrowser.IsFavorite && settings.Favorites.Count == 0,
                "Changes update browsers in both windows immediately without changing their settings snapshots");
            favorites.RemoveLocation(initial);
            settings.Favorites.Add(new Favorite("Unsaved", "HKLM"));
            var previousReads = reads;
            await jumpList.UpdateAsync();
            check(
                reads == previousReads + 1 && published?.Count(entry => entry.FavoriteId is not null) == 1,
                "Jump List resolves the overridden settings factory afresh instead of capturing a window's unsaved state");
            check(
                AppSettings.Load(path).HiddenJumpListFavorites.Contains(favorites.Favorites[0].Id)
                && settings.HiddenJumpListFavorites.Count == 0,
                "Jump List removals use the configured profile without mutating a scoped settings snapshot");

            var external = AppSettings.Load(path);
            new FavoritesStore(external, current => current.Save(path)).Add("External", "HKLM", false, null);
            var notifications = 0;
            favorites.Changed += (_, _) => notifications++;
            await monitor.ReloadAsync();
            await monitor.ReloadAsync();
            check(
                favorites.Favorites.Select(favorite => favorite.Name).SequenceEqual(["Saved", "External"]) && notifications == 1,
                "Reloading a changed profile publishes once and keeps every favorite");
            var beforeFavorite = File.ReadAllText(path);
            favorites.Add("Temporary", "HKCR", false, null);
            var peerFavorites = new FavoritesStore(AppSettings.Load(path), current => current.Save(path));
            peerFavorites.RemoveLocation(RegistryLocation.Parse("HKCR"));
            await monitor.ReloadAsync();
            check(
                File.ReadAllText(path) == beforeFavorite && favorites.Favorites.Count == 2,
                "A coalesced notification still removes a local favorite when another instance restores the last observed document");
            favorites.RemoveLocation(RegistryLocation.Parse("HKLM"));
            check(
                AppSettings.Load(path).Favorites.Select(favorite => favorite.Name).SequenceEqual(["Saved"]),
                "A live reload becomes the baseline for later saves");
            left.CancelPending();
            right.CancelPending();
            otherBrowser.CancelPending();

            var history = first.GetRequiredService<SearchHistoryStore>();
            var stale = AppSettings.Load(path);
            await history.RecordAsync("First query");
            stale.RecordSearch("Other window", path);
            await history.RecordAsync("First query");
            check(
                ReferenceEquals(history, second.GetRequiredService<SearchHistoryStore>())
                && history.Queries.SequenceEqual(["First query", "Other window"])
                && AppSettings.Load(path).RecentSearches.SequenceEqual(history.Queries),
                "Search history retains another window's query and moves repeat searches to the front");

            const string firstQueued = "First queued query";
            const string secondQueued = " Second queued query ";
            Task firstWrite;
            Task secondWrite;
            using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                firstWrite = history.RecordAsync(firstQueued);
                secondWrite = history.RecordAsync(secondQueued);
                check(
                    !firstWrite.IsCompleted
                    && !secondWrite.IsCompleted
                    && history.Queries.Take(2).SequenceEqual([secondQueued, firstQueued]),
                    "Search history is available while its disk writes wait for the profile lock");
            }

            await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(10));
            check(
                AppSettings.Load(path).RecentSearches.Take(2).SequenceEqual([secondQueued, firstQueued]),
                "Queued search history persists in order with query whitespace intact");

            await Task.WhenAll(Enumerable.Range(1, 20).Select(index => history.RecordAsync($"Query {index}")));
            check(
                AppSettings.Load(path).RecentSearches.SequenceEqual(Enumerable.Range(1, 20).Reverse().Select(index => $"Query {index}")),
                "Search history persists the newest twenty queries");

            var readable = File.ReadAllText(path);
            const string unreadable = "{ damaged settings";
            File.WriteAllText(path, unreadable);
            using (var reopenedHistory = new SearchHistoryStore(
                       () => AppSettings.Load(path), path, NullLogger<SearchHistoryStore>.Instance))
            {
                await reopenedHistory.RecordAsync("Search on an unreadable profile");
                check(
                    File.ReadAllText(path) == unreadable && !directory.EnumerateFiles("settings.json.unreadable.*").Any(),
                    "Opening search on an unreadable profile preserves the original settings file");

                File.WriteAllText(path, readable);
                _ = reopenedHistory.RecordAsync("Search after profile recovery");
            }

            check(
                AppSettings.Load(path).RecentSearches.FirstOrDefault() == "Search after profile recovery",
                "Search history resumes after profile recovery and flushes on shutdown");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckProfileRecoveryAsync(DirectoryInfo directory, IJumpListBackend backend, Action<bool, string> check)
    {
        var path = Path.Combine(directory.FullName, "recovery.json");
        File.WriteAllText(path, "{");
        var services = AppServices.Configure(backend, path);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        using var app = services.BuildServiceProvider(true);
        using var first = app.CreateScope();
        using var second = app.CreateScope();
        var preferences = first.ServiceProvider.GetRequiredService<SettingsViewModel>();
        var left = first.ServiceProvider.GetRequiredService<AppSettings>();
        var right = second.ServiceProvider.GetRequiredService<AppSettings>();
        var favorites = app.GetRequiredService<FavoritesStore>();
        var investigations = app.GetRequiredService<InvestigationStore>();
        check(left.LoadError is not null && right.LoadError is not null, "Both windows see the unreadable profile");
        await preferences.Model.ShouldConfirmCloseAsync();
        check(left.LoadError is not null, "Reading the same damaged file for a close check does not resolve its failure");

        preferences.ThemeIndex = 2;
        check(await preferences.Model.FlushAsync(), "A preference edit recovers the unreadable profile");
        check(left.LoadError is null && right.LoadError is null, "Successful recovery clears the error in existing windows");
        left.SaveSession([new SavedTab("HKCU")], false, path);
        right.SaveSession([new SavedTab("HKLM")], false, path);
        favorites.Add("Root", "HKCU", false, null);
        investigations.SaveWorkspace(new RegistryWorkspace("Recovered", [RegistryLocation.Parse("HKCU")], [], []));
        var saved = AppSettings.Load(path);
        check(
            saved is { LoadError: null, Theme: "Dark", Favorites.Count: 1, Workspaces.Count: 1 }
            && saved.Tabs.Select(tab => tab.Address).Order().SequenceEqual(["HKCU", "HKLM"])
            && File.ReadAllText(directory.EnumerateFiles("recovery.json.unreadable.*").Single().FullName) == "{",
            "All existing profile owners can save after recovery while retaining both sessions and one backup");

        var load = app.GetRequiredService<Func<AppSettings>>();
        const string invalid = """{"Notes":[null]}""";
        File.WriteAllText(path, invalid);
        var session = load();
        using var writer = new PreferenceWriter(load(), path);
        using var window = new SettingsViewModel(new AppPreferences(writer), session);
        session.SaveSession([new SavedTab("HKCR")], false, path);
        window.ThemeIndex = 1;
        check(
            await writer.FlushAsync()
            && AppSettings.Load(path) is { Theme: "Light", Tabs.Count: 1 }
            && directory.EnumerateFiles("recovery.json.unreadable.*").Any(file => File.ReadAllText(file.FullName) == invalid),
            "The writer can save after a session recovers a profile that failed validation");

        File.WriteAllText(path, "{");
        var stale = load();
        const string replacement = """{"Theme":"Dark"}""";
        File.WriteAllText(path, replacement);
        try
        {
            stale.Save(path);
            check(false, "A new load failure cannot reuse an earlier recovery");
        }
        catch (IOException)
        {
            check(
                stale.LoadError is not null && File.ReadAllText(path) == replacement,
                "Another process's replacement of a damaged profile still requires an explicit reload");
        }

        var backups = directory.EnumerateFiles("recovery.json.unreadable.*").Count();
        await app.GetRequiredService<SharedSettingsMonitor>().ReloadAsync();
        check(stale.LoadError is null, "Observing a valid external repair clears earlier load errors");
        stale.SaveSession([new SavedTab("HKLM")], false, path);
        check(
            AppSettings.Load(path) is { Theme: "Dark", Tabs.Count: 1 }
            && directory.EnumerateFiles("recovery.json.unreadable.*").Count() == backups,
            "The original window can save after an external repair without backing up the repaired file");
    }

    private static void CheckMovedNotesRecovery(DirectoryInfo directory, IJumpListBackend backend, Action<bool, string> check)
    {
        var path = Path.Combine(directory.FullName, "moved-notes.json");
        var note = new KeyNote(RegistryLocation.Parse(@"HKCU\Software"), "From the configured profile");
        new AppSettings { Notes = [note] }.Save(path);
        var services = AppServices.Configure(backend, path);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        using var app = services.BuildServiceProvider(true);
        using var first = app.CreateScope();
        using var destination = app.CreateScope();
        AppSettings other;
        NotesStore notes;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            other = first.ServiceProvider.GetRequiredService<AppSettings>();
            notes = destination.ServiceProvider.GetRequiredService<NotesStore>();
            check(other.LoadError is not null && notes.SavedNotes.Count == 0, "Both windows start with a locked notes profile");
        }

        notes.ReloadSavedNotes();
        check(
            notes.SavedNotes.SequenceEqual([note]) && other.LoadError is null,
            "Moving Notes reloads the configured profile and recovers the other window without a watcher notification");
    }

    private static async Task CheckLockedProfileAsync(DirectoryInfo directory, IJumpListBackend backend, Action<bool, string> check)
    {
        var path = Path.Combine(directory.FullName, "locked.json");
        var saved = new AppSettings { Theme = "Light", ConfirmCloseMultipleTabs = true };
        saved.AddFavorite("Root", "HKCR", false, null);
        saved.SaveSession([new SavedTab("HKCU")], false, path);
        var services = AppServices.Configure(backend, path);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        using var app = services.BuildServiceProvider(true);
        using var first = app.CreateScope();
        using var second = app.CreateScope();
        var load = app.GetRequiredService<Func<AppSettings>>();
        AppSettings left;
        AppSettings right;
        SharedSettingsMonitor monitor;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            left = first.ServiceProvider.GetRequiredService<AppSettings>();
            right = second.ServiceProvider.GetRequiredService<AppSettings>();
            monitor = app.GetRequiredService<SharedSettingsMonitor>();
            check(
                left.LoadError is not null && right.LoadError is not null && left.LoadedContent is null,
                "A locked profile has no readable baseline");
        }

        await monitor.ReloadAsync();
        check(left.LoadError is null && right.LoadError is null, "A successful reload recovers both locked windows");
        left.SaveSession([new SavedTab("HKLM")], false, path);
        right.Save(path);
        check(
            AppSettings.Load(path) is { Theme: "Light", Favorites.Count: 1, Tabs.Count: 2 },
            "The first saves after unlocking keep the existing preferences, favorites and session");

        await monitor.ReloadAsync();
        AppSettings late;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            late = load();
        }

        await monitor.ReloadAsync();
        check(late.LoadError is null, "Reading unchanged settings recovers a window opened during a later lock");

        AppSettings single;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            single = load();
        }

        single.SaveSession([new SavedTab("HKCR")], false, path);
        check(
            AppSettings.Load(path) is { Theme: "Light", Favorites.Count: 1, Tabs.Count: 3 }
            && !directory.EnumerateFiles("locked.json.unreadable.*").Any(),
            "A single-tab window can save after the lock is released without a watcher notification");

        File.Delete(path);
        try
        {
            late.Save(path);
            check(false, "A recovered window must not recreate a removed profile");
        }
        catch (IOException)
        {
            check(!File.Exists(path), "A removed profile stays missing after recovery from a sharing violation");
        }
    }
}
