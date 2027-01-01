// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;


namespace JPSoftworks.Regedit.Tests.Application;

internal static class SettingsViewModelTests
{
    internal static SettingsViewModel CreateForWindow(AppSettings settings)
    {
        var profile = new AppSettings();
        settings.CapturePreferences().CopyTo(profile);
        var writer = new PreferenceWriter(profile, PreferenceWriterTests.SaveInMemory);
        return new SettingsViewModel(new AppPreferences(writer), settings);
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        await CheckRestoreDefaultsAsync(check);
        await CheckStartupWorkspaceAsync(check);
        await CheckDefaultDataFontAsync(check);
        await CheckFontFamiliesAsync(check);
        await CheckLanguageAsync(check);
        await CheckBackdropAsync(check);
        await CheckIconColorAsync(check);
        await CheckForwardButtonModeAsync(check);
        await CheckAgentChatControlsAsync(check);
        await CheckSharedPreferencesAsync(check);
        await CheckRegeditWarningDismissalAsync(check);
        var directory = Directory.CreateTempSubdirectory("RegeditPreferences.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var writes = 0;
            var applied = new List<string>();
            using var monitor = new SharedSettingsMonitor(
                AppSettings.Load(path), path, save: (current, snapshot) =>
                {
                    var result = current.SavePreferences(snapshot, path);
                    writes++;
                    return result;
                });
            using var model = new SettingsViewModel(new AppPreferences(monitor.Writer), AppSettings.Load(path));
            model.PreferencesChanged += applied.AddRange;
            var refreshed = new List<string?>();
            model.PropertyChanged += (_, args) => refreshed.Add(args.PropertyName);

            model.ThemeIndex = model.ThemeIndex;
            model.DataFontFamily = model.DataFontFamily;
            model.DataFontSize = model.DataFontSize;
            model.ShowKeysInList = model.ShowKeysInList;
            check(model.ToolbarButtons == ToolbarButtons.None, "All optional toolbar buttons start hidden");
            check(writes == 0 && !File.Exists(path) && applied.Count == 0, "Reading and initializing preferences performs no writes");

            model.ShowKeysInList = true;
            model.ShowParentKeyInList = true;
            model.ShowKeysInList = false;
            model.ThemeIndex = 2;
            model.UseCustomDataFont = true;
            model.DataFontFamily = "  Consolas  ";
            model.DataFontSize = 17;
            await model.Model.FlushAsync();
            var saved = AppSettings.Load(path);
            check(
                !saved.ShowKeysInList
                && saved.ShowParentKeyInList
                && saved.Theme == "Dark"
                && saved.DataFont == new RegistryFont("Consolas", 17)
                && applied.Count == 7
                && writes is >= 1 and <= 7, "The writer saves the latest values and retains the hidden parent-row choice");

            model.DataFontSize = double.NaN;
            check(
                model.DataFontSize == 17
                && model.IsSaveErrorOpen
                && !string.IsNullOrEmpty(model.SaveError)
                && applied.Count == 7
                && refreshed.Contains(nameof(model.DataFontSize)), "Validation restores the accepted font size and exposes the save error");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.ShowStatusBar = false;
                await model.Model.FlushAsync();
                check(
                    model.ShowStatusBar && model.IsSaveErrorOpen && applied.Count == 9 && AppSettings.Load(path).ShowStatusBar,
                    "A failed write restores the previous value in memory and leaves the file unchanged");
            }

            model.ShowStatusBar = false;
            await model.Model.FlushAsync();
            check(
                !AppSettings.Load(path).ShowStatusBar && !model.IsSaveErrorOpen && model.SaveError is null && applied.Count == 10,
                "Retry persists the preference once and clears the failure");

            var other = AppSettings.Load(path);
            other.SavePreferences(other.CapturePreferences() with { DataFont = other.DataFont! with { Size = 20 } }, path);
            model.DataFontSize = 19;
            await model.Model.FlushAsync();
            check(
                model.IsSaveErrorOpen && model.DataFontSize == 20 && AppSettings.Load(path).DataFont?.Size == 20 && applied.Count == 12,
                "Conflicting preferences adopt the other instance's committed value immediately");
            model.ListRowPadding = 8;
            await model.Model.FlushAsync();
            check(
                AppSettings.Load(path).ListRowPadding == 8 && model.ListRowPadding == 8,
                "List spacing persists independently of font size");
            model.ListRowPadding = 99;
            check(model.ListRowPadding == 10, "The list spacing slider clamps to the comfortable end");
            model.ListRowPadding = double.NaN;
            await model.Model.FlushAsync();
            check(model.ListRowPadding == 10, "Nonfinite list spacing cannot enter settings");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.ListRowPadding = 0;
                await model.Model.FlushAsync();
                check(
                    model.ListRowPadding == 10 && AppSettings.Load(path).ListRowPadding == 10 && model.IsSaveErrorOpen,
                    "Failed density saves roll back the slider and preserve its last committed value");
            }

            model.ListRowPadding = 0;
            await model.Model.FlushAsync();
            check(AppSettings.Load(path).ListRowPadding == 0, "Retry can persist fully compact list spacing");

            var buttons = Enum.GetValues<ToolbarButtons>().Where(button => button is not (ToolbarButtons.None or ToolbarButtons.All));
            foreach (var button in buttons)
            {
                model.ToggleToolbarButtonCommand.Execute(button);
                await model.Model.FlushAsync();
                check(
                    model.ToolbarButtons == button
                    && AppSettings.Load(path).ToolbarButtons == button
                    && refreshed.Last() == nameof(model.ToolbarButtons),
                    $"The {button} toolbar shortcut can be enabled independently and survives reload");
                model.ToggleToolbarButtonCommand.Execute(button);
                await model.Model.FlushAsync();
                check(AppSettings.Load(path).ToolbarButtons == ToolbarButtons.None, $"The {button} toolbar shortcut can be removed");
            }

            model.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Favorites);
            model.ToggleToolbarButtonCommand.Execute(ToolbarButtons.BottomPanel);
            await model.Model.FlushAsync();
            var selection = ToolbarButtons.Favorites | ToolbarButtons.BottomPanel;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
                await model.Model.FlushAsync();
                check(
                    model.ToolbarButtons == selection && AppSettings.Load(path).ToolbarButtons == selection && model.IsSaveErrorOpen,
                    "Failed toolbar changes restore the selected shortcuts and preserve the saved configuration");
            }

            model.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
            await model.Model.FlushAsync();
            check(
                AppSettings.Load(path).ToolbarButtons == (selection | ToolbarButtons.Notes) && !model.IsSaveErrorOpen,
                "Retry saves several toolbar shortcuts together without resetting the other choices");
            model.HideToolbarButtonCommand.Execute(ToolbarButtons.Favorites);
            await model.Model.FlushAsync();
            check(
                model.ToolbarButtons == (ToolbarButtons.BottomPanel | ToolbarButtons.Notes)
                && AppSettings.Load(path).ToolbarButtons == model.ToolbarButtons,
                "Hide from toolbar removes only the requested shortcut and persists the other choices");
            var writesBeforeHide = writes;
            model.HideToolbarButtonCommand.Execute(ToolbarButtons.Favorites);
            check(writes == writesBeforeHide, "Hiding an already hidden shortcut does not re-enable it or write settings");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.HideToolbarButtonCommand.Execute(ToolbarButtons.BottomPanel);
                await model.Model.FlushAsync();
                check(
                    model.ToolbarButtons == (ToolbarButtons.BottomPanel | ToolbarButtons.Notes) && model.IsSaveErrorOpen,
                    "A failed Hide from toolbar save restores the shortcut alongside the other enabled buttons");
            }

            model.HideToolbarButtonCommand.Execute(ToolbarButtons.BottomPanel);
            await model.Model.FlushAsync();
            check(
                AppSettings.Load(path).ToolbarButtons == ToolbarButtons.Notes && !model.IsSaveErrorOpen,
                "Retrying Hide from toolbar persists the removal and clears the save error");
            var toolbar = new (string Name, Func<bool> Get, Action<bool> Set, Func<AppSettings, bool> Saved)[]
            {
                ("Back", () => model.ShowBackButton, value => model.ShowBackButton = value, value => value.ShowBackButton),
                ("Up", () => model.ShowUpButton, value => model.ShowUpButton = value, value => value.ShowUpButton),
                ("Refresh", () => model.ShowRefreshButton, value => model.ShowRefreshButton = value, value => value.ShowRefreshButton),
                ("separate search box", () => model.ShowSearchBox, value => model.ShowSearchBox = value, value => value.ShowSearchBox)
            };
            check(toolbar.All(item => item.Get()), "Navigation buttons and the separate search box are visible by default");
            foreach (var item in toolbar)
            {
                var writesBefore = writes;
                item.Set(true);
                check(writes == writesBefore, $"Initializing the {item.Name} toggle performs no writes");
                item.Set(false);
                await model.Model.FlushAsync();
                var toolbarSaved = AppSettings.Load(path);
                check(
                    !item.Get()
                    && !item.Saved(toolbarSaved)
                    && toolbar.Count(choice => !choice.Saved(toolbarSaved)) == 1
                    && toolbarSaved.ToolbarButtons == ToolbarButtons.Notes,
                    $"Hiding {item.Name} persists independently and preserves other toolbar choices");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    item.Set(true);
                    await model.Model.FlushAsync();
                    check(
                        !item.Get() && !item.Saved(AppSettings.Load(path)) && model.IsSaveErrorOpen,
                        $"A failed {item.Name} visibility save restores the last committed choice");
                }

                item.Set(true);
                await model.Model.FlushAsync();
                check(
                    item.Get() && item.Saved(AppSettings.Load(path)) && !model.IsSaveErrorOpen,
                    $"Retry can restore {item.Name} in the toolbar");
            }

            check(!model.AlwaysShowAddressAsText, "Address breadcrumbs remain the default");
            model.AlwaysShowAddressAsText = true;
            await model.Model.FlushAsync();
            check(
                model.AlwaysShowAddressAsText
                && AppSettings.Load(path).AlwaysShowAddressAsText
                && applied.Last() == nameof(model.AlwaysShowAddressAsText), "Text address mode persists and notifies open views");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.AlwaysShowAddressAsText = false;
                await model.Model.FlushAsync();
                check(
                    model.AlwaysShowAddressAsText && AppSettings.Load(path).AlwaysShowAddressAsText && model.IsSaveErrorOpen,
                    "Failed address mode saves preserve the last committed choice");
            }

            model.AlwaysShowAddressAsText = false;
            await model.Model.FlushAsync();
            check(
                !AppSettings.Load(path).AlwaysShowAddressAsText && !model.IsSaveErrorOpen,
                "Breadcrumb mode can be restored and survives reload");
            var legacy = Path.Combine(directory.FullName, "legacy.json");
            File.WriteAllText(legacy, "{}");
            check(
                !AppSettings.Load(legacy).ConfirmCloseMultipleTabs && !model.ConfirmCloseMultipleTabs,
                "Profiles without a close confirmation preference retain the existing close behavior");
            model.ConfirmCloseMultipleTabs = true;
            await model.Model.FlushAsync();
            check(AppSettings.Load(path).ConfirmCloseMultipleTabs, "The window close preference survives a reload");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.ConfirmCloseMultipleTabs = false;
                await model.Model.FlushAsync();
                check(model.ConfirmCloseMultipleTabs && model.IsSaveErrorOpen, "A failed save keeps the accepted close preference");
            }

            var otherWindow = AppSettings.Load(path);
            otherWindow.SavePreferences(otherWindow.CapturePreferences() with { ConfirmCloseMultipleTabs = false }, path);
            await monitor.ReloadAsync();
            model.ConfirmCloseMultipleTabs = true;
            await model.Model.FlushAsync();
            check(
                AppSettings.Load(path).ConfirmCloseMultipleTabs && !model.IsSaveErrorOpen,
                "An open window can change a close preference that another window saved");
            check(!AppSettings.Load(legacy).AlwaysShowAddressAsText, "Legacy settings retain breadcrumbs");
            check(AppSettings.Load(legacy).ToolbarButtons == ToolbarButtons.None, "Existing settings keep every new toolbar button off");
            check(
                toolbar.All(item => item.Saved(AppSettings.Load(legacy))),
                "Legacy settings show navigation buttons and the separate search box");
            File.WriteAllText(legacy, "{\"ToolbarButtons\":1025}");
            check(
                AppSettings.Load(legacy).ToolbarButtons == ToolbarButtons.Favorites,
                "Unsupported toolbar buttons are ignored while valid choices survive");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckRegeditWarningDismissalAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditWarning.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, "{}");
            var settings = AppSettings.Load(path);
            using var writer = new PreferenceWriter(settings, path);
            var preferences = new AppPreferences(writer);
            using var source = new SettingsViewModel(preferences, settings);
            using var peer = new SettingsViewModel(preferences, AppSettings.Load(path));
            var first = RegeditOverride.FromCommand("first command", "", []).Id;
            var second = RegeditOverride.FromCommand("second command", "", []).Id;
            check(!source.IsRegeditOverrideDismissed(first), "Existing profiles initially show the override warning at the top");

            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                source.DismissRegeditOverride(first);
                await preferences.FlushAsync();
                check(
                    source.IsSaveErrorOpen && !source.IsRegeditOverrideDismissed(first) && !peer.IsRegeditOverrideDismissed(first),
                    "A failed dismissal restores the prominent warning in both windows");
            }

            source.DismissRegeditOverride(first);
            await preferences.FlushAsync();
            check(
                !source.IsSaveErrorOpen && peer.IsRegeditOverrideDismissed(first) && !peer.IsRegeditOverrideDismissed(second)
                && AppSettings.Load(path).DismissedRegeditOverrides.SequenceEqual([first]),
                "Dismissing a warning updates other windows and survives a profile reload for only that override");
            peer.DismissRegeditOverride(second);
            source.DismissRegeditOverride(first);
            await preferences.FlushAsync();
            check(
                source.IsRegeditOverrideDismissed(second) && AppSettings.Load(path).DismissedRegeditOverrides.SequenceEqual([first, second])
                && !File.ReadAllText(path).Contains("command", StringComparison.Ordinal),
                "Returning to an earlier override remembers both dismissals without storing commands or duplicate entries");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckSharedPreferencesAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditSharedPreferences.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var writes = 0;
            var missing = false;
            using var monitor = new SharedSettingsMonitor(
                AppSettings.Load(path), path, known => missing ? new AppSettings() : AppSettings.LoadIfChanged(path, known),
                (current, snapshot) =>
                {
                    var result = current.SavePreferences(snapshot, path);
                    writes++;
                    return result;
                });
            var preferences = new AppPreferences(monitor.Writer);
            using var source = new SettingsViewModel(preferences, AppSettings.Load(path));
            using var peer = new SettingsViewModel(preferences, AppSettings.Load(path));
            var committed = new List<string?>();
            preferences.PropertyChanged += (_, args) => committed.Add(args.PropertyName);
            var applied = new List<IReadOnlyList<string>>();
            var refreshed = new List<string?>();
            peer.PreferencesChanged += applied.Add;
            peer.PropertyChanged += (_, args) => refreshed.Add(args.PropertyName);

            source.EditorFontSize = double.NaN;
            check(
                source.IsSaveErrorOpen
                && !peer.IsSaveErrorOpen
                && applied.Count == 0
                && refreshed.Count == 0
                && committed.Count == 0
                && writes == 0, "A rejected preference stays in its originating window");
            source.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
            await preferences.FlushAsync();
            source.SetListColumns([RegistrySortColumn.Data, RegistrySortColumn.Name]);
            await preferences.FlushAsync();
            check(
                peer.ToolbarButtons == ToolbarButtons.Notes
                && peer.ListColumns.SequenceEqual(source.ListColumns)
                && ReferenceEquals(peer.ListColumns, source.ListColumns)
                && peer.ListColumns is not RegistrySortColumn[]
                && committed.SequenceEqual([nameof(AppPreferences.ToolbarButtons), nameof(AppPreferences.ListColumns)])
                && applied.Count == 2
                && writes == 2, "Both windows see the same read-only columns and one notification per committed preference");

            applied.Clear();
            refreshed.Clear();
            var external = AppSettings.Load(path);
            external.SavePreferences(
                external.CapturePreferences() with
                {
                    DataFont = new RegistryFont("Consolas", 19),
                    EditorFont = new RegistryFont("Courier New", 18),
                    Backdrop = "Acrylic",
                    ForwardButtonMode = ForwardButtonMode.Never,
                    ShowKeysInList = true,
                    AgentChatSendOnEnter = true
                }, path);
            var sawFullBatch = false;
            peer.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(peer.BackdropIndex))
                {
                    sawFullBatch = peer.ShowKeysInList && peer.EditorFontSize == 18;
                    peer.ShowKeysInList = false;
                }
            };
            await monitor.ReloadAsync();
            await monitor.ReloadAsync();
            check(
                sawFullBatch && peer.ShowKeysInList && writes == 2,
                "Bindings see the entire new profile and cannot write back transient values during refresh");
            check(
                applied.Count == 1
                && writes == 2
                && peer.BackdropIndex == 1
                && peer.DataFontSize == 19
                && peer.EditorFontFamily == "Courier New"
                && peer.ShowKeysInList
                && peer.AgentChatEnterBehaviorIndex == 1
                && refreshed.ToHashSet().SetEquals(
                [
                    nameof(peer.UseCustomDataFont), nameof(peer.DataFontFamily), nameof(peer.DataFontSize),
                    nameof(peer.EditorFontFamily), nameof(peer.EditorFontSize), nameof(peer.BackdropIndex),
                    nameof(peer.ForwardButtonModeIndex), nameof(peer.ShowKeysInList), nameof(peer.AgentChatEnterBehaviorIndex)
                ]), "Repeated file notifications refresh the affected bindings in one batch without saving");
            peer.UseCustomDataFont = false;
            await preferences.FlushAsync();
            peer.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
            await preferences.FlushAsync();
            var restored = AppSettings.Load(path);
            check(
                !source.UseCustomDataFont
                && source.ToolbarButtons == ToolbarButtons.None
                && restored.DataFont is null
                && restored.ToolbarButtons == ToolbarButtons.None
                && !peer.IsSaveErrorOpen
                && writes == 4, "Reverting shared font and toolbar settings updates the other window and the saved profile");
            restored.SavePreferences(restored.CapturePreferences() with { Theme = "Light" }, path);
            source.ThemeIndex = 2;
            await preferences.FlushAsync();
            check(
                source.IsSaveErrorOpen && peer.ThemeIndex == 1 && !peer.IsSaveErrorOpen && applied.Count == 5,
                "An edit racing an external write adopts the winning value and reports the error at the source");
            await monitor.ReloadAsync();
            check(
                source.ThemeIndex == 1 && peer.ThemeIndex == 1 && applied.Count == 5,
                "The next valid notification does not reapply the committed value");
            peer.ShowStatusBar = false;
            await preferences.FlushAsync();
            check(
                source.IsSaveErrorOpen && !peer.IsSaveErrorOpen && !source.ShowStatusBar,
                "Saving from another window leaves the original error with its owner");
            missing = true;
            await monitor.ReloadAsync();
            missing = false;
            check(
                source.ThemeIndex == 1 && !peer.ShowStatusBar && applied.Count == 6,
                "A missing profile cannot reset live preferences during a reload");
            File.WriteAllText(path, "{");
            await monitor.ReloadAsync();
            check(
                peer.ShowKeysInList && source.BackdropIndex == 1 && applied.Count == 6 && writes == 6,
                "An unreadable profile cannot reset live preferences");
            var broken = AppSettings.Load(path);
            using var recoveryWriter = new PreferenceWriter(broken, path);
            using var recovery = new SettingsViewModel(new AppPreferences(recoveryWriter), broken);
            recovery.ThemeIndex = 2;
            await recovery.Model.FlushAsync();
            await monitor.ReloadAsync();
            check(
                source.ThemeIndex == 2
                && peer.ThemeIndex == 2
                && File.ReadAllText(Directory.GetFiles(directory.FullName, "*.unreadable.*").Single()) == "{",
                "A successful recovery preserves the broken file and publishes the committed preference");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckAgentChatControlsAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditAgentChatControls.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, "{}");
            var settings = AppSettings.Load(path);
            using var monitor = new SharedSettingsMonitor(settings, path);
            using var model = new SettingsViewModel(new AppPreferences(monitor.Writer), settings);
            check(
                model.AgentChatEnterBehaviorIndex == 0 && model.AgentChatShortcut is null && model.AgentChatShortcutLabel == "Ctrl+Shift+J",
                "Existing profiles default to Enter inserting a new line and Ctrl+Shift+J opening Agent chat");

            var shortcut = new AgentChatShortcut(ConsoleKey.K, ConsoleModifiers.Control | ConsoleModifiers.Shift);
            model.AgentChatEnterBehaviorIndex = 1;
            model.AgentChatShortcut = shortcut;
            await model.Model.FlushAsync();
            var saved = AppSettings.Load(path);
            check(
                saved.AgentChatSendOnEnter
                && saved.AgentChatShortcut == shortcut
                && saved.EffectiveAgentChatShortcut == shortcut
                && model.AgentChatShortcutLabel == "Ctrl+Shift+K",
                "The Enter behavior and recorded shortcut survive a restart, and the recorded shortcut takes precedence");

            model.AgentChatShortcut = new AgentChatShortcut(ConsoleKey.T, ConsoleModifiers.Control);
            check(
                model.IsSaveErrorOpen && model.AgentChatShortcut == shortcut && AppSettings.Load(path).AgentChatShortcut == shortcut,
                "Reserved shortcuts are rejected and preserve the accepted shortcut");
            check(
                new AgentChatShortcut(ConsoleKey.A, ConsoleModifiers.Shift).ValidationError() is not null
                && new AgentChatShortcut(ConsoleKey.F8, 0).ValidationError() is null,
                "An Agent chat shortcut preserves ordinary typing and can use a spare function key");

            saved.SavePreferences(saved.CapturePreferences() with { AgentChatSendOnEnter = false, AgentChatShortcut = null }, path);
            await monitor.ReloadAsync();
            check(
                model.AgentChatEnterBehaviorIndex == 0 && model.AgentChatShortcut is null && model.AgentChatShortcutLabel == "Ctrl+Shift+J",
                "An open window adopts changes to the Enter behavior and falls back to the default shortcut when the override is cleared");
            model.AgentChatShortcut = shortcut;
            await model.Model.FlushAsync();
            check(
                !model.IsSaveErrorOpen && AppSettings.Load(path).AgentChatShortcut == shortcut,
                "The shortcut can be assigned again after another window clears it");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckForwardButtonModeAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditForwardButton.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.WhenAvailable, "New profiles show Forward when available");
            File.WriteAllText(path, "{}");
            check(
                AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.WhenAvailable,
                "A missing Forward preference uses the default");
            File.WriteAllText(path, """{"ForwardButtonMode":99}""");
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.WhenAvailable, "An unknown Forward mode uses the default");
            File.WriteAllText(path, """{"ShowForwardButton":true}""");
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.Always, "A previously enabled Forward stays visible");
            File.WriteAllText(path, """{"ShowForwardButton":false}""");
            var settings = AppSettings.Load(path);
            using var writer = new PreferenceWriter(settings, path);
            using var model = new SettingsViewModel(new AppPreferences(writer), settings);
            check(model.ForwardButtonModeIndex == (int)ForwardButtonMode.Never, "A previously disabled Forward stays hidden");

            model.ForwardButtonModeIndex = (int)ForwardButtonMode.WhenAvailable;
            await model.Model.FlushAsync();
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.WhenAvailable, "Conditional Forward survives a reload");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.ForwardButtonModeIndex = (int)ForwardButtonMode.Never;
                await model.Model.FlushAsync();
                check(
                    model.IsSaveErrorOpen && model.ForwardButtonModeIndex == (int)ForwardButtonMode.WhenAvailable,
                    "A failed save restores the previous Forward choice");
            }

            model.ForwardButtonModeIndex = (int)ForwardButtonMode.Never;
            await model.Model.FlushAsync();
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.Never, "Never show Forward survives a reload");
            model.ForwardButtonModeIndex = (int)ForwardButtonMode.Always;
            await model.Model.FlushAsync();
            check(AppSettings.Load(path).ForwardButtonMode == ForwardButtonMode.Always, "Always show Forward survives a reload");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckRestoreDefaultsAsync(Action<bool, string> check)
    {
        using var first = CreateForWindow(new AppSettings());
        using var second = new SettingsViewModel(first.Model, new AppSettings());
        var targets = Enum.GetValues<SettingsTarget>();
        check(!targets.Any(first.IsModified), "A new profile has no modified settings");
        first.StartupModeIndex = (int)StartupMode.StartAtComputer;
        first.StartupModeIndex = -1;
        check(
            second.StartupModeIndex == (int)StartupMode.StartAtComputer && second.IsModified(SettingsTarget.StartupMode)
            && second.NewTabModeIndex == (int)NewTabMode.CurrentLocation && !second.IsModified(SettingsTarget.NewTabMode),
            "The startup choice applies across windows and ignores an empty dropdown selection");
        first.NewTabModeIndex = (int)NewTabMode.StartAtComputer;
        first.NewTabModeIndex = -1;
        check(
            second.NewTabModeIndex == (int)NewTabMode.StartAtComputer && second.IsModified(SettingsTarget.NewTabMode),
            "The new tab choice applies across windows and ignores an empty dropdown selection");
        second.RestoreDefault(SettingsTarget.StartupMode);
        check(
            first.StartupModeIndex == (int)StartupMode.RestorePreviousTabs && first.NewTabModeIndex == (int)NewTabMode.StartAtComputer,
            "Resetting startup restores previous tabs without changing the new tab choice");
        second.RestoreDefault(SettingsTarget.NewTabMode);
        check(
            first.NewTabModeIndex == (int)NewTabMode.CurrentLocation && !targets.Any(first.IsModified),
            "Resetting new tabs restores the current location option");
        first.CheckRemoteSubKeys = false;
        check(
            !second.CheckRemoteSubKeys && second.IsModified(SettingsTarget.CheckRemoteSubKeys) && second.AutoSyncTree,
            "Disabling remote subkey checks applies across windows independently of automatic tree tracking");
        second.RestoreDefault(SettingsTarget.CheckRemoteSubKeys);
        check(first.CheckRemoteSubKeys && !targets.Any(first.IsModified), "Restoring remote subkey checks enables them across windows");
        first.ListRowPadding = 7;
        check(
            second.ListRowPadding == 7 && targets.Where(second.IsModified).SequenceEqual([SettingsTarget.ListSpacing]),
            "Both List spacing placements share one modified preference across windows");
        second.RestoreDefault(SettingsTarget.ListSpacing);
        check(
            first.ListRowPadding == 3 && !targets.Any(first.IsModified),
            "Resetting List spacing restores the shared value and removes the single modified preference");
        first.ThemeIndex = 2;
        first.ForwardButtonModeIndex = (int)ForwardButtonMode.Never;
        first.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Watches);
        first.ToggleToolbarButtonCommand.Execute(ToolbarButtons.Notes);
        first.EditorFontFamily = "Courier New";
        first.EditorFontSize = 17;
        first.UseCustomDataFont = true;
        first.DataFontSize = 19;
        first.ShowParentKeyInList = true;
        check(
            second.IsModified(SettingsTarget.AppTheme)
            && second.IsModified(SettingsTarget.ShowParentKey)
            && second.IsModified(SettingsTarget.NotesButton)
            && !second.IsModified(SettingsTarget.FavoritesButton),
            "Both windows see individual edits, including a disabled setting and individual toolbar flags");
        second.RestoreDefault(SettingsTarget.NotesButton);
        second.RestoreDefault(SettingsTarget.EditorFontFamily);
        second.RestoreDefault(SettingsTarget.DataFontSize);
        second.RestoreDefault(SettingsTarget.ForwardButton);
        check(
            first.ToolbarButtons == ToolbarButtons.Watches
            && first.EditorFontSize == 17
            && first.EditorFontFamily == AppSettings.DefaultEditorFont.Family
            && first.UseCustomDataFont
            && first.DataFontSize == first.Model.FontSize
            && first.Model.ForwardButtonMode == ForwardButtonMode.WhenAvailable,
            "Restoring one preference uses its actual default without resetting sibling fields or buttons");
        foreach (var target in targets.Where(first.IsModified))
        {
            first.RestoreDefault(target);
        }

        await first.Model.FlushAsync();
        check(
            !targets.Any(second.IsModified) && !second.UseCustomDataFont && second.ThemeIndex == 0 && !second.ShowParentKeyInList,
            "Restoring the remaining changes clears the filter in both windows");
    }

    private static async Task CheckStartupWorkspaceAsync(Action<bool, string> check)
    {
        var store = new InvestigationStore(new AppSettings(), () => { });
        using var writer = new PreferenceWriter(new AppSettings(), PreferenceWriterTests.SaveInMemory);
        var preferences = new AppPreferences(writer);
        using var first = new SettingsViewModel(preferences, new AppSettings(), store);
        using var second = new SettingsViewModel(preferences, new AppSettings(), store);
        var refreshed = new List<string?>();
        second.PropertyChanged += (_, args) => refreshed.Add(args.PropertyName);
        first.StartupModeIndex = (int)StartupMode.OpenWorkspace;
        check(
            second.UsesStartupWorkspace && !second.CanChooseStartupWorkspace && second.StartupWorkspaceIndex == -1,
            "Opening a workspace at startup allows an empty workspace list");

        var selected = new RegistryWorkspace("Projects", [new RegistryLocation()], [], []);
        store.SaveWorkspace(selected);
        check(
            second.CanChooseStartupWorkspace && second.WorkspaceNames is ["Projects"] && second.StartupWorkspaceIndex == -1
            && preferences.StartupWorkspace is null && refreshed.Contains(nameof(second.WorkspaceNames)),
            "Saving the first workspace enables its selector without choosing it automatically");
        refreshed.Clear();
        first.StartupWorkspaceIndex = 0;
        check(
            second.StartupWorkspaceIndex == 0 && second.IsModified(SettingsTarget.StartupWorkspace)
            && refreshed.Contains(nameof(second.StartupWorkspaceIndex)),
            "Choosing the startup workspace applies across windows");
        store.SaveWorkspace(selected with { Name = "Diagnostics" });
        check(
            second.WorkspaceNames is ["Diagnostics", "Projects"] && second.StartupWorkspaceIndex == 1,
            "Adding a workspace keeps the selected name when its position changes");
        store.RemoveWorkspaces(new HashSet<RegistryWorkspace> { selected });
        first.StartupWorkspaceIndex = -1;
        check(
            second.WorkspaceNames is ["Diagnostics"] && second.StartupWorkspaceIndex == -1 && preferences.StartupWorkspace == "Projects",
            "Removing the startup workspace leaves the remaining workspace unselected");
        store.SaveWorkspace(selected with { Name = "PROJECTS" });
        check(
            second.StartupWorkspaceIndex == 1 && preferences.StartupWorkspace == "Projects",
            "The saved workspace name matches a recreated workspace regardless of casing");
        second.RestoreDefault(SettingsTarget.StartupWorkspace);
        await preferences.FlushAsync();
        check(
            first.UsesStartupWorkspace && first.StartupWorkspaceIndex == -1 && !first.IsModified(SettingsTarget.StartupWorkspace),
            "Resetting the workspace clears the selection without changing the startup mode");
    }

    private static async Task CheckDefaultDataFontAsync(Action<bool, string> check)
    {
        var settings = new AppSettings();
        var writes = 0;
        using var writer = new PreferenceWriter(
            settings, (current, snapshot) =>
            {
                writes++;
                return PreferenceWriterTests.SaveInMemory(current, snapshot);
            });
        using var model = new SettingsViewModel(new AppPreferences(writer), settings);
        var fontChanges = 0;
        model.PropertyChanged += (_, args) => fontChanges += args.PropertyName == nameof(model.DataFont) ? 1 : 0;
        check(
            !model.UseCustomDataFont && model.DataFont == new RegistryFont(MonospaceFonts.FallbackFamily, 14) && writes == 0,
            "Registry value data starts with the monospace fallback chain without enabling or saving an override");
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int writesBeforeFontLoaded;
        var loading = model.LoadDefaultDataFontAsync(() =>
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("The default font test did not release its worker.");
            }

            return "JetBrains Mono";
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            model.ThemeIndex = 2;
            model.UseCustomDataFont = true;
            check(model.DataFontFamily == MonospaceFonts.FallbackFamily, "Enabling an override starts with the current automatic font");
            model.DataFontFamily = "Manual choice";
            await model.Model.FlushAsync();
            writesBeforeFontLoaded = writes;
            check(
                !loading.IsCompleted && model.ThemeIndex == 2 && writes is >= 1 and <= 3,
                "Slow preferred-font discovery leaves other settings and manual font selection usable");
        }
        finally
        {
            release.Set();
            await loading.WaitAsync(TimeSpan.FromSeconds(10));
        }

        await model.Model.FlushAsync();
        check(
            model.DefaultDataFontFamily == "JetBrains Mono"
            && fontChanges == 0
            && model.DataFontFamily == "Manual choice"
            && writes == writesBeforeFontLoaded,
            "Preferred-font discovery leaves a user-selected font and its editor untouched without saving preferences");
        model.UseCustomDataFont = false;
        await model.Model.FlushAsync();
        check(
            model.DataFontFamily == "JetBrains Mono" && model.DataFont.Size == 14 && settings.DataFont is null,
            "Disabling the override restores the detected automatic monospace font");
        await model.LoadDefaultDataFontAsync(() => throw new InvalidOperationException("A second preference scan started."));
        check(model.DataFontFamily == "JetBrains Mono", "The automatic font is resolved once per window");

        var automaticSettings = new AppSettings();
        using var automaticWriter = new PreferenceWriter(
            automaticSettings, (_, _) => throw new InvalidOperationException("Automatic fonts were saved."));
        using var automatic = new SettingsViewModel(new AppPreferences(automaticWriter), automaticSettings);
        var automaticChanges = new List<string?>();
        automatic.PropertyChanged += (_, args) => automaticChanges.Add(args.PropertyName);
        await automatic.LoadDefaultDataFontAsync(() => "Consolas");
        check(
            automatic.DataFontFamily == "Consolas"
            && automaticSettings.DataFont is null
            && automaticChanges.Contains(nameof(automatic.DataFont))
            && automaticChanges.Contains(nameof(automatic.DataFontFamily)),
            "Resolving the automatic font refreshes open lists and the picker without persisting a custom override");

        var savedFont = new RegistryFont("Previously saved font", 19);
        var savedSettings = new AppSettings { DataFont = savedFont };
        using var savedWriter = new PreferenceWriter(savedSettings, PreferenceWriterTests.SaveInMemory);
        using var saved = new SettingsViewModel(new AppPreferences(savedWriter), savedSettings);
        await saved.LoadDefaultDataFontAsync(() => "Consolas");
        check(saved.DataFont == savedFont && saved.UseCustomDataFont, "Existing explicit Data fonts retain their family and size");

        foreach (var failure in new Exception[]
                 {
                     new IOException("Settings unavailable."), new TypeInitializationException("Win2D", null)
                 })
        {
            var fallbackSettings = new AppSettings();
            using var fallbackWriter = new PreferenceWriter(fallbackSettings, PreferenceWriterTests.SaveInMemory);
            using var fallback = new SettingsViewModel(new AppPreferences(fallbackWriter), fallbackSettings);
            await fallback.LoadDefaultDataFontAsync(() => throw failure);
            fallback.ThemeIndex = 1;
            await fallback.Model.FlushAsync();
            check(
                fallback.DataFontFamily == MonospaceFonts.FallbackFamily
                && fallback.ThemeIndex == 1
                && fallback.FontFamiliesError is null
                && !fallback.IsSaveErrorOpen,
                $"A default-font {failure.GetType().Name} preserves the monospace fallback and leaves Settings usable");
        }
    }

    private static async Task CheckFontFamiliesAsync(Action<bool, string> check)
    {
        var settings = new AppSettings { DataFont = new RegistryFont("Saved font", 14) };
        var writes = 0;
        using var writer = new PreferenceWriter(
            settings, (current, snapshot) =>
            {
                writes++;
                return PreferenceWriterTests.SaveInMemory(current, snapshot);
            });
        using var model = new SettingsViewModel(new AppPreferences(writer), settings);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerIsThreadPool = false;
        var scans = 0;
        int writesBeforeFontLoaded;
        var loading = model.LoadFontFamiliesAsync(() =>
        {
            scans++;
            workerIsThreadPool = Thread.CurrentThread.IsThreadPoolThread;
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("The font loading test did not release its worker.");
            }

            return ["zeta", "Alpha", "beta"];
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            check(
                !loading.IsCompleted && model.IsLoadingFontFamilies && model.FontFamilies is null && workerIsThreadPool,
                "A slow font scan runs off the calling thread and exposes its loading state without blocking");
            await model.LoadFontFamiliesAsync(() => throw new InvalidOperationException("A second font scan started."));
            model.DataFontFamily = "Typed while loading";
            model.ThemeIndex = 2;
            await model.Model.FlushAsync();
            writesBeforeFontLoaded = writes;
            check(
                scans == 1 && model.DataFontFamily == "Typed while loading" && model.ThemeIndex == 2 && writes is >= 1 and <= 2,
                "Settings and manual font entry remain usable while duplicate font loads are ignored");
        }
        finally
        {
            release.Set();
            await loading.WaitAsync(TimeSpan.FromSeconds(10));
        }

        await model.Model.FlushAsync();
        check(
            model.FontFamilies!.SequenceEqual(["Alpha", "beta", "zeta"])
            && !model.IsLoadingFontFamilies
            && model.FontFamiliesError is null
            && model.DataFontFamily == "Typed while loading"
            && writes == writesBeforeFontLoaded,
            "Loaded font families are sorted alphabetically without replacing manual input or saving preferences");
        await model.LoadFontFamiliesAsync(() => throw new InvalidOperationException("Cached fonts were scanned again."));
        check(model.FontFamiliesError is null && scans == 1, "Reopening Settings reuses the loaded font families");

        foreach (var failure in new Exception[]
                 {
                     new IOException("Font enumeration failed."), new COMException("Win2D activation failed."),
                     new TypeInitializationException(
                         "Microsoft.Graphics.Canvas.Text.CanvasTextFormat", new DllNotFoundException("Microsoft.Graphics.Canvas.dll"))
                 })
        {
            var failedSettings = new AppSettings { DataFont = new RegistryFont("Saved font", 14) };
            using var failedWriter = new PreferenceWriter(failedSettings, PreferenceWriterTests.SaveInMemory);
            using var failed = new SettingsViewModel(new AppPreferences(failedWriter), failedSettings);
            await failed.LoadFontFamiliesAsync(() => throw failure);
            check(
                !failed.IsLoadingFontFamilies
                && failed.FontFamilies is null
                && !string.IsNullOrEmpty(failed.FontFamiliesError)
                && failed.DataFontFamily == "Saved font",
                $"A font scan {failure.GetType().Name} clears loading and preserves the selected font with a visible error");
            failed.ThemeIndex = 2;
            failed.BackdropIndex = 1;
            failed.ShowStatusBar = false;
            failed.DataFontSize = 18;
            check(
                failed.Model is { Theme: "Dark", Backdrop: "Acrylic", ShowStatusBar: false, DataFont.Size: 18 } && !failed.IsSaveErrorOpen,
                $"Theme backdrop status bar and font size remain editable after {failure.GetType().Name}");
            failed.DataFontFamily = "Manual fallback";
            await failed.Model.FlushAsync();
            await failed.LoadFontFamiliesAsync(() => ["Arial"]);
            check(
                failed.FontFamilies!.SequenceEqual(["Arial"])
                && failed.FontFamiliesError is null
                && !failed.IsLoadingFontFamilies
                && failed.DataFontFamily == "Manual fallback",
                $"Manual entry and a later font load recover after {failure.GetType().Name}");
        }
    }

    private static async Task CheckLanguageAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditLanguage.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            using var monitor = new SharedSettingsMonitor(AppSettings.Load(path), path);
            var preferences = new AppPreferences(monitor.Writer);
            var window = AppSettings.Load(path);
            using var model = new SettingsViewModel(preferences, window);
            using var peer = new SettingsViewModel(preferences, AppSettings.Load(path));
            var refreshed = new List<string?>();
            peer.PropertyChanged += (_, args) => refreshed.Add(args.PropertyName);
            check(
                model.LanguageIndex == 0
                && preferences.Language is null
                && model.LanguageNames[0] == AppStrings.Settings_UseWindowsLanguage, "Language defaults to following Windows");
            model.LanguageIndex = 0;
            model.LanguageIndex = -1;
            model.LanguageIndex = model.LanguageNames.Length;
            await preferences.FlushAsync();
            check(
                !File.Exists(path) && refreshed.Count == 0 && !preferences.ShowLanguageRestart,
                "Opening the selector and invalid selections never write preferences or offer a restart");

            var english = Array.FindIndex(AppLanguages.Supported, culture => culture.Name == "en-US") + 1;
            model.LanguageIndex = english;
            check(
                english > 0
                && peer.LanguageIndex == english
                && preferences.Language == "en-US"
                && !preferences.ShowLanguageRestart
                && refreshed.SequenceEqual([nameof(peer.LanguageIndex)]), "Both selectors reflect the shared language immediately");
            await preferences.FlushAsync();
            check(peer.Model.ShowLanguageRestart, "Settings offers to restart after the language is saved");
            window.SaveSession([new SavedTab("HKCU")], false, path);
            var reopened = AppSettings.Load(path);
            using var restored = CreateForWindow(reopened);
            check(
                reopened.Language == "en-US" && restored.LanguageIndex == english && !restored.Model.ShowLanguageRestart,
                "Saving an older window session preserves the explicit language for the next launch");

            peer.Model.DeferLanguageRestart();
            model.ThemeIndex = 2;
            await preferences.FlushAsync();
            check(
                !model.Model.ShowLanguageRestart && AppSettings.Load(path).Language == "en-US",
                "Later dismisses the prompt across windows and keeps the language through unrelated saves");

            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.LanguageIndex = 0;
                await preferences.FlushAsync();
                check(
                    model.IsSaveErrorOpen
                    && !peer.IsSaveErrorOpen
                    && model.LanguageIndex == english
                    && peer.LanguageIndex == english
                    && !preferences.ShowLanguageRestart
                    && AppSettings.Load(path).Language == "en-US",
                    "A failed save rolls back both selectors without reopening a deferred restart prompt");
            }

            model.LanguageIndex = Array.FindIndex(AppLanguages.Supported, culture => culture.Name == "es-ES") + 1;
            await preferences.FlushAsync();
            check(preferences.ShowLanguageRestart, "Choosing a different language after Later offers to restart again");
            model.RestoreDefault(SettingsTarget.AppLanguage);
            await preferences.FlushAsync();
            check(
                !model.IsSaveErrorOpen && AppSettings.Load(path).Language is null && peer.LanguageIndex == 0
                && !preferences.ShowLanguageRestart,
                "Restoring the startup language clears the override and removes the restart prompt");

            File.WriteAllText(path, """{"Language":"en-us","Theme":"Dark"}""");
            await monitor.ReloadAsync();
            check(
                model.LanguageIndex == english && peer.LanguageIndex == english && preferences.Language == "en-US"
                && preferences.ShowLanguageRestart,
                "An external language selection is normalized and offers a restart in the running instance");
            peer.ThemeIndex = 1;
            await preferences.FlushAsync();
            check(
                AppSettings.Load(path) is { Language: "en-US", Theme: "Light" },
                "An unrelated preference save retains the language selected by another instance");
            peer.LanguageIndex = 0;
            await preferences.FlushAsync();
            check(AppSettings.Load(path).Language is null, "A reloaded language becomes the baseline for subsequent saves");

            File.WriteAllText(path, """{"Language":"unknown-language","Theme":"Dark"}""");
            var unknown = AppSettings.Load(path);
            check(
                unknown.LoadError is null && unknown.Language is null && unknown.Theme == "Dark",
                "An unavailable language restores the default without discarding other preferences");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckIconColorAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditIconColor.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var settings = AppSettings.Load(path);
            using var writer = new PreferenceWriter(settings, path);
            var shared = new AppPreferences(writer);
            using var model = new SettingsViewModel(shared, settings);
            using var peer = new SettingsViewModel(shared, settings);
            var changes = new List<string?>();
            peer.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            check(shared.IconColor == IconColorMode.SystemAccent && !model.IsModified(SettingsTarget.IconColor),
                "Icon color follows the system accent by default");
            model.IconColorIndex = -1;
            model.IconColorIndex = 3;
            check(!File.Exists(path) && model.IconColorIndex == 0, "Invalid icon color selections are ignored");

            foreach (var mode in new[] { IconColorMode.FluentBlue, IconColorMode.Monochrome })
            {
                changes.Clear();
                model.IconColorIndex = (int)mode;
                check(peer.IconColorIndex == (int)mode && peer.IsModified(SettingsTarget.IconColor)
                      && changes.Contains(nameof(peer.IconColorIndex)), $"{mode} updates open windows immediately");
                check(await shared.FlushAsync() && AppSettings.Load(path).IconColor == mode, $"{mode} survives a restart");
            }

            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                peer.IconColorIndex = 1;
                check(!await shared.FlushAsync() && model.IconColorIndex == 2 && peer.IconColorIndex == 2,
                    "A failed save restores the icon color in all windows");
            }

            peer.RestoreDefault(SettingsTarget.IconColor);
            check(await shared.FlushAsync() && !model.IsModified(SettingsTarget.IconColor)
                  && AppSettings.Load(path).IconColor == IconColorMode.SystemAccent, "Reset restores the system accent");
            foreach (var json in new[] { "{}", "{\"IconColor\":99}" })
            {
                var legacy = Path.Combine(directory.FullName, "legacy.json");
                File.WriteAllText(legacy, json);
                check(AppSettings.Load(legacy) is { IconColor: IconColorMode.SystemAccent, LoadError: null },
                    "Missing and unknown icon color values use the system accent");
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckBackdropAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditBackdrop.");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var settings = AppSettings.Load(path);
            var applied = new List<string>();
            using var writer = new PreferenceWriter(settings, path);
            using var model = new SettingsViewModel(new AppPreferences(writer), settings);
            model.PreferencesChanged += applied.AddRange;
            check(settings.Backdrop == "Mica" && model.BackdropIndex == 0, "New windows default to Mica");
            model.BackdropIndex = 0;
            model.BackdropIndex = -1;
            model.BackdropIndex = 2;
            check(!File.Exists(path) && applied.Count == 0, "Unchanged or invalid backdrop selections do not save");

            model.BackdropIndex = 1;
            await model.Model.FlushAsync();
            check(
                settings.Backdrop == "Acrylic"
                && AppSettings.Load(path).Backdrop == "Acrylic"
                && applied.SequenceEqual([nameof(AppPreferences.Backdrop)]), "Acrylic persists and applies once after a successful save");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.BackdropIndex = 0;
                await model.Model.FlushAsync();
                check(
                    model.BackdropIndex == 1
                    && settings.Backdrop == "Acrylic"
                    && model.IsSaveErrorOpen
                    && AppSettings.Load(path).Backdrop == "Acrylic"
                    && applied.Count == 3, "A failed backdrop save restores the previous selection and material");
            }

            model.BackdropIndex = 0;
            await model.Model.FlushAsync();
            check(
                AppSettings.Load(path).Backdrop == "Mica" && !model.IsSaveErrorOpen && applied.Count == 4,
                "Retry restores Mica and clears the backdrop save error");
            var before = File.ReadAllText(path);
            try
            {
                settings.SavePreferences(settings.CapturePreferences() with { Backdrop = "Glass" }, path);
                check(false, "Unsupported backdrops cannot be saved");
            }
            catch (ArgumentException)
            {
                check(
                    settings.Backdrop == "Mica" && File.ReadAllText(path) == before,
                    "Invalid backdrops restore the accepted preference and preserve the saved file");
            }

            var other = AppSettings.Load(path);
            model.BackdropIndex = 1;
            await model.Model.FlushAsync();
            other.SavePreferences(other.CapturePreferences() with { Theme = "Dark" }, path);
            check(
                AppSettings.Load(path) is { Backdrop: "Acrylic", Theme: "Dark" },
                "Saving another window's theme preserves the selected backdrop");
            foreach (var json in new[] { "{}", "{\"Backdrop\":\"Unknown\"}", "{\"Backdrop\":null}" })
            {
                var legacy = Path.Combine(directory.FullName, "legacy.json");
                File.WriteAllText(legacy, json);
                check(
                    AppSettings.Load(legacy) is { Backdrop: "Mica", LoadError: null },
                    "Missing or unsupported backdrop preferences fall back to Mica");
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
