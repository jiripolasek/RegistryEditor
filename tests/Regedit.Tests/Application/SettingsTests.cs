// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Watching;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class SettingsTests
{
    public static void Run(Action<bool, string> check)
    {
        var folder = Path.Combine(Path.GetTempPath(), "RegeditSettingsTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "settings.json");
        try
        {
            CheckOverlappingRecovery(Path.Combine(folder, "overlap.json"), check);
            CheckCloseConfirmation(Path.Combine(folder, "close.json"), check);
            check(new AppSettings().AutoSyncTree, "New settings keep automatic tree tracking enabled");
            check(new AppSettings().CheckRemoteSubKeys, "New profiles check visible remote keys for subkeys");
            File.WriteAllText(file, """{"StartupMode":99,"NewTabMode":99,"Theme":"Dark"}""");
            var unknown = AppSettings.Load(file);
            check(
                unknown.LoadError is null && unknown.Theme == "Dark"
                && unknown.StartupMode == StartupMode.RestorePreviousTabs && unknown.NewTabMode == NewTabMode.CurrentLocation,
                "Unknown startup and new tab modes use their defaults without discarding other preferences");
            File.WriteAllText(file, "{}");
            var settings = AppSettings.Load(file);
            check(
                settings.StartupMode == StartupMode.RestorePreviousTabs && settings.StartupWorkspace is null
                && settings.NewTabMode == NewTabMode.CurrentLocation,
                "Existing profiles restore previous tabs and open new tabs at the current location");
            check(settings.AutoSyncTree, "Legacy settings retain automatic tree tracking when the preference is absent");
            check(settings.CheckRemoteSubKeys, "Legacy profiles keep remote subkey checks enabled");
            check(!settings.ShowFavoritesBar && !settings.OpenFavoritesMenu, "Legacy settings keep both favorites access options off");
            check(
                settings.Theme == "Default"
                && settings.FontFamily == "Segoe UI Variable"
                && settings.FontSize == 14
                && settings.ShowStatusBar, "Settings page retains existing appearance defaults");
            check(
                settings.TerminalFontFamily == "Consolas" && settings.TerminalFontSize == 14,
                "Legacy settings retain the terminal renderer's default font");
            check(!settings.ExperimentalTerminalEnabled, "Legacy settings keep the experimental terminal disabled");
            settings.Favorites.Add(new Favorite("Example", "HKCU\\Software"));
            settings.Tabs.Add(new SavedTab("HKCU"));
            settings.ToolPanePinned = true;
            settings.SavePreferences(
                settings.CapturePreferences() with
                {
                    Theme = "Dark",
                    FontFamily = " Consolas ",
                    FontSize = 18,
                    TerminalFontFamily = " Courier New ",
                    TerminalFontSize = 24,
                    ExperimentalTerminalEnabled = true,
                    NewTabMode = NewTabMode.StartAtComputer,
                    ShowStatusBar = false,
                    ShowKeysInList = true,
                    ShowParentKeyInList = true,
                    ShowValuePreview = true,
                    AutoSyncTree = false,
                    CheckRemoteSubKeys = false,
                    ShowFavoritesBar = true,
                    OpenFavoritesMenu = true
                }, file);
            var loaded = AppSettings.Load(file);
            check(
                loaded.StartupMode == StartupMode.RestorePreviousTabs && loaded.NewTabMode == NewTabMode.StartAtComputer,
                "Starting new tabs at Computer leaves session restoration enabled");
            check(!loaded.AutoSyncTree, "Disabled automatic tree tracking survives saving and loading");
            check(!loaded.CheckRemoteSubKeys, "The remote subkey check opt-out survives saving and loading");
            check(
                loaded.TerminalFontFamily == "Courier New" && loaded.TerminalFontSize == 24,
                "Terminal font preferences round-trip through the settings file");
            check(loaded.ExperimentalTerminalEnabled, "Experimental terminal consent survives saving and loading");
            check(loaded.ShowFavoritesBar && loaded.OpenFavoritesMenu, "Favorites access options survive saving and loading");
            check(
                loaded.LoadError is null
                && loaded.Theme == "Dark"
                && loaded.FontFamily == "Consolas"
                && loaded.FontSize == 18
                && !loaded.ShowStatusBar
                && loaded.ShowKeysInList
                && loaded.ShowParentKeyInList
                && loaded.ShowValuePreview, "Settings page preferences round-trip through the existing settings file");
            check(
                loaded.Favorites.SequenceEqual(settings.Favorites) && loaded.Tabs.SequenceEqual(settings.Tabs) && loaded.ToolPanePinned,
                "Changing preferences preserves favorites tabs and panel state");

            var saved = File.ReadAllBytes(file);

            void Reject(PreferenceSnapshot change, string message)
            {
                var rejected = false;
                try
                {
                    settings.SavePreferences(change, file);
                }
                catch (ArgumentException)
                {
                    rejected = true;
                }

                check(
                    rejected
                    && settings.Theme == "Dark"
                    && settings.FontFamily == "Consolas"
                    && settings.FontSize == 18
                    && settings.TerminalFontFamily == "Courier New"
                    && settings.TerminalFontSize == 24
                    && settings.ExperimentalTerminalEnabled
                    && saved.SequenceEqual(File.ReadAllBytes(file)), message);
            }

            Reject(
                settings.CapturePreferences() with { Theme = "Light", FontFamily = " " },
                "Invalid font restores all changed preferences and leaves the file intact");
            Reject(settings.CapturePreferences() with { Theme = "Blue" }, "Unknown themes cannot be saved");
            Reject(settings.CapturePreferences() with { StartupMode = (StartupMode)99 }, "Unknown startup modes cannot be saved");
            Reject(settings.CapturePreferences() with { NewTabMode = (NewTabMode)99 }, "Unknown new tab modes cannot be saved");
            Reject(
                settings.CapturePreferences() with { TerminalFontFamily = "Consolas", TerminalFontSize = 33 },
                "Invalid terminal font size restores both terminal font preferences");
            foreach (var size in new[] { double.NaN, double.PositiveInfinity, 7, 33 })
            {
                Reject(settings.CapturePreferences() with { FontSize = size }, $"Invalid font size {size} leaves saved preferences intact");
            }

            var failed = false;
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    settings.SavePreferences(
                        settings.CapturePreferences() with
                        {
                            Theme = "Light",
                            FontFamily = "Arial",
                            FontSize = 12,
                            ShowStatusBar = true,
                            ShowKeysInList = false,
                            ShowParentKeyInList = false,
                            ShowValuePreview = false,
                            AutoSyncTree = true,
                            CheckRemoteSubKeys = true,
                            ShowFavoritesBar = false,
                            OpenFavoritesMenu = false
                        }, file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed = true;
                }
            }

            check(
                failed
                && settings.Theme == "Dark"
                && settings.FontFamily == "Consolas"
                && settings.FontSize == 18
                && !settings.ShowStatusBar
                && settings.ShowKeysInList
                && settings.ShowParentKeyInList
                && settings.ShowValuePreview
                && !settings.AutoSyncTree
                && !settings.CheckRemoteSubKeys
                && settings.ShowFavoritesBar
                && settings.OpenFavoritesMenu
                && saved.SequenceEqual(File.ReadAllBytes(file)),
                "Failed settings writes restore every preference without replacing the file");
            check(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "Failed preference writes leave no temporary settings files");
            settings.SavePreferences(
                settings.CapturePreferences() with { Theme = "Default", ShowKeysInList = false, AutoSyncTree = true }, file);
            loaded = AppSettings.Load(file);
            check(loaded.AutoSyncTree, "Automatic tree tracking can be re-enabled after a failed settings write");
            check(!loaded.CheckRemoteSubKeys, "Changing tree tracking preserves the remote subkey check opt-out");
            check(
                loaded.Theme == "Default" && !loaded.ShowKeysInList && loaded.ShowParentKeyInList,
                "Settings can be saved after a failure and retain the parent-row preference while keys are hidden");

            var locations = new[]
            {
                new RegistryLocation(RegistryHive.CurrentUser, "Software\\Tail "),
                new RegistryLocation(RegistryHive.CurrentUser, "Software\\ ", View: RegistryView.Registry32),
                new RegistryLocation(RegistryHive.LocalMachine, "Software\\ \t\\Tail\u2003", "SERVER", RegistryView.Registry32)
            };
            foreach (var location in locations)
            {
                settings.AddFavorite("Exact " + location.Address, location.Address, location.View == RegistryView.Registry32, null);
                settings.Tabs.Add(new SavedTab(location.Address, location.View == RegistryView.Registry32));
                settings.Notes.Add(new KeyNote(location, "Note for " + location.SubKey));
                settings.Searches.Add(new SavedSearch("Exact", [location], new SearchOptions("Marker")));
            }

            settings.Workspaces.Add(
                new RegistryWorkspace(
                    "Exact paths", locations, settings.Searches.ToArray(),
                    locations.Where(location => location.Machine is null).Select(location => new WatchDefinition(location)).ToArray()));
            settings.Save(file);
            loaded = AppSettings.Load(file);
            check(loaded.LoadError is null, "Settings accept saved locations with significant whitespace");
            foreach (var location in locations)
            {
                check(
                    loaded.Favorites.Any(favorite => favorite.Matches(location))
                    && !loaded.Favorites.Any(favorite => favorite.Matches(location with { SubKey = location.SubKey.TrimEnd() })),
                    "Favorite persistence never redirects a whitespace-suffixed key to its trimmed neighbor");
                check(
                    loaded.Tabs.Any(tab => RegistryLocation.Parse(
                                               tab.Address, tab.Is32Bit ? RegistryView.Registry32 : RegistryView.Registry64)
                                           == location), "Saved tabs restore exact whitespace, computer, and view");
                check(
                    loaded.Notes.Any(note => note.Location == location)
                    && loaded.Searches.Any(search => search.Roots.Contains(location))
                    && loaded.Workspaces.Single().Tabs.Contains(location),
                    "Notes, saved searches, and workspaces retain exact key identity");
            }

            check(
                loaded.Workspaces.Single().Watches.Select(watch => watch.Location)
                    .SequenceEqual(locations.Where(location => location.Machine is null)),
                "Saved watches retain whitespace-only and trailing-space targets");

            settings.SavePreferences(
                settings.CapturePreferences() with { StartupMode = StartupMode.OpenWorkspace, StartupWorkspace = "Exact paths" }, file);
            loaded = AppSettings.Load(file);
            check(
                loaded.StartupMode == StartupMode.OpenWorkspace && loaded.StartupWorkspace == "Exact paths"
                && loaded.NewTabMode == NewTabMode.StartAtComputer,
                "Choosing a startup workspace preserves the independent new tab mode");
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                File.Delete(path);
            }

            Directory.Delete(folder);
        }
    }

    private static void CheckOverlappingRecovery(string path, Action<bool, string> check)
    {
        var loader = new AppSettings.ProfileLoader(path);
        File.WriteAllText(path, "{");
        var first = loader.Load();

        // Pause a successful read just before it reports recovery.
        File.WriteAllText(path, "{}");
        var pending = loader.BeginRead();
        var readable = AppSettings.Load(path);
        File.WriteAllText(path, "[");
        var second = loader.Load();
        var third = loader.Load();
        check(
            readable.LoadError is null && first.LoadError is not null && second.LoadError is not null && third.LoadError is not null,
            "Repeated read failures keep each affected window's error visible");

        loader.Resolve(pending);
        check(
            first.LoadError is null && second.LoadError is not null && third.LoadError is not null,
            "A successful read clears only failures recorded before that read started");

        second.SaveSession([new SavedTab("HKCU")], false, path);
        loader.Resolve(pending);
        check(
            second.LoadError is null
            && third.LoadError is null
            && AppSettings.Load(path).Tabs.Count == 1
            && File.ReadAllText(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "overlap.json.unreadable.*").Single()) == "[",
            "A repair backs up the latest damaged file and a late read cannot undo recovery");
    }

    private static void CheckCloseConfirmation(string path, Action<bool, string> check)
    {
        var loader = new AppSettings.ProfileLoader(path);
        File.WriteAllText(path, """{"ConfirmCloseMultipleTabs":true,"Notes":[null]}""");
        var damaged = loader.Load();
        check(
            damaged.LoadError is not null && AppSettings.ReadCloseConfirmation(path, null) == true,
            "The close check reads the flag even when an unrelated note cannot be loaded");

        const string repaired = """{"ConfirmCloseMultipleTabs":false}""";
        File.WriteAllText(path, repaired);
        check(
            AppSettings.ReadCloseConfirmation(path, null) == false && damaged.LoadError is not null,
            "Reading the close flag cannot certify that a damaged profile has recovered");
        check(AppSettings.ReadCloseConfirmation(path, repaired) is null, "Unchanged content keeps the live close preference");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            check(AppSettings.ReadCloseConfirmation(path, null) is null, "A locked profile keeps the live close preference");
        }

        File.WriteAllText(path, """{"Other":{"ConfirmCloseMultipleTabs":true}}""");
        check(AppSettings.ReadCloseConfirmation(path, null) == false, "Only the root close flag overrides the legacy default");
        File.WriteAllText(path, """{"ConfirmCloseMultipleTabs":"true"}""");
        check(AppSettings.ReadCloseConfirmation(path, null) is null, "An invalid flag keeps the live close preference");
        File.WriteAllText(path, """{"ConfirmCloseMultipleTabs":false,"Notes":[""");
        check(AppSettings.ReadCloseConfirmation(path, null) is null, "A truncated document cannot suppress a live close prompt");
    }
}
