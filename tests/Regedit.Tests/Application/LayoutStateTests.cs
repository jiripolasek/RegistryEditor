// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class LayoutStateTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("RegeditLayout.");
        try
        {
            CheckStartAtComputer(Path.Combine(directory.FullName, "startup.json"), check);
            await CheckPreviewSessionsAsync(Path.Combine(directory.FullName, "preview.json"), check);
            await CheckWorkspaceSessionsAsync(Path.Combine(directory.FullName, "workspace.json"), check);
            var file = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(
                file, "{\"Tabs\":[{\"Address\":\"HKCU\"}],\"ToolPanePinned\":true,\"ToolPaneWidth\":420,\"SelectedTool\":\"Notes\"}");
            var legacy = AppSettings.Load(file);
            var restored = Shell(legacy);
            restored.Initialize(null);
            check(
                restored.IsPaneOpen
                && restored.IsPanePinned
                && restored.PaneWidth == 420
                && restored.SelectedTool == ToolKind.Notes
                && restored.Placement is null, "Legacy tool preferences initialize a window without requiring saved layout");
            var browser = ((BrowserTab)restored.Tabs[0]).Browser;
            check(
                browser.Layout == new BrowserLayout() && browser.SortColumn == RegistrySortColumn.Name && !browser.SortDescending,
                "Legacy tabs retain the existing default widths and ascending Name sort");
            browser.ResizeColumn(RegistrySortColumn.Name, 250, 60);
            browser.ResizeColumn(RegistrySortColumn.Type, 170, -20);
            browser.ResizeColumn(RegistrySortColumn.Data, 350, 50);
            browser.SetTreeLayout(480, true);
            browser.SortCommand.Execute(RegistrySortColumn.Type);
            browser.SortCommand.Execute(RegistrySortColumn.Type);
            var measured = new WindowPlacement(new WindowBounds(-1720, 100, 1200, 800), new WindowBounds(-1920, 0, 1920, 1040), 1.5, true);
            restored.CapturePlacement = () => measured;
            restored.ResizePane(40);
            restored.IsPaneOpen = false;
            restored.IsPanePinned = false;
            restored.SelectedTool = ToolKind.Journal;
            restored.SaveLayout(file);
            var loaded = AppSettings.Load(file);
            check(
                loaded.LoadError is null
                && loaded.RestoredLayout is { PaneOpen: false, PanePinned: false, PaneWidth: 460, SelectedTool: "Journal" }
                && loaded.RestoredLayout.Placement == measured,
                "Saving the window samples its current normal bounds, maximized state, work area and scale");
            check(
                loaded.ToolPanePinned && loaded.ToolPaneWidth == 420 && loaded.SelectedTool == "Notes",
                "Window layout does not replace another window's legacy tool defaults");
            var reopened = Shell(loaded);
            reopened.Initialize(null);
            var reopenedBrowser = ((BrowserTab)reopened.Tabs[0]).Browser;
            check(
                reopenedBrowser.Layout is { NameWidth: 310, TypeWidth: 150, DataWidth: 400, TreeWidth: 480, TreeHidden: true }
                && reopenedBrowser.SortColumn == RegistrySortColumn.Type
                && reopenedBrowser.SortDescending
                && !reopened.IsPaneOpen
                && !reopened.IsPanePinned
                && reopened.SelectedTool == ToolKind.Journal,
                "A restored tab retains independent column widths, tree layout and typed sort state");
            var explicitLaunch = Shell(loaded);
            explicitLaunch.Initialize([new(RegistryLocation.Parse("HKLM"))]);
            check(
                explicitLaunch.Tabs.Count == 1
                && explicitLaunch.IsPanePinned
                && explicitLaunch.PaneWidth == 420
                && explicitLaunch.SelectedTool == ToolKind.Notes
                && explicitLaunch.Placement is null,
                "An explicit launch opens its requested key with legacy defaults instead of consuming restored window layout");
            reopened.OpenBrowser(RegistryLocation.Parse("HKCR"));
            check(
                ((BrowserTab)reopened.Tabs[1]).Browser.Layout == new BrowserLayout(),
                "A new tab starts with its own column and tree preferences");
            reopened.ResizePane(20);
            reopened.IsPaneOpen = true;
            reopened.SaveLayout(file);
            loaded = AppSettings.Load(file);
            check(
                loaded.Tabs.Count == 2 && loaded.Tabs[0].Layout!.TreeHidden && !loaded.Tabs[1].Layout!.TreeHidden,
                "Saving a window preserves distinct layouts for every browser tab");
            var originalTab = (BrowserTab)reopened.Tabs[0];
            var duplicate = reopened.OpenBrowser(originalTab.Browser.Location);
            reopened.SaveLayout(file);
            var restoredDuplicates = Shell(AppSettings.Load(file));
            restoredDuplicates.Initialize(null);
            check(
                originalTab.Id != duplicate.Id
                && ((BrowserTab)restoredDuplicates.Tabs[0]).Id == originalTab.Id
                && ((BrowserTab)restoredDuplicates.Tabs[^1]).Id == duplicate.Id,
                "Tabs at the same registry key retain separate identities after a restart");
            restoredDuplicates.CloseTab(restoredDuplicates.Tabs[0]);
            restoredDuplicates.ReopenClosedTabCommand.Execute(null);
            check(
                restoredDuplicates.ActiveTab is BrowserTab tab && tab.Id == originalTab.Id,
                "Reopening a closed tab preserves its source-link identity");

            var before = File.ReadAllBytes(file);
            var previousTabs = loaded.Tabs;
            try
            {
                loaded.SaveSession([new SavedTab("HKLM")], true, Path.Combine(file, "cannot-save.json"), new WindowLayout(PaneWidth: 600));
                check(false, "The storage failure must be reported");
            }
            catch (IOException)
            {
                check(
                    ReferenceEquals(previousTabs, loaded.Tabs) && before.SequenceEqual(File.ReadAllBytes(file)),
                    "A failed layout save restores local tabs and leaves the existing session file intact");
            }

            var invalid = new BrowserLayout(-10, double.PositiveInfinity, 1e10, double.NaN, SortColumn: "unknown").Normalize();
            check(
                invalid is { NameWidth: 0, TypeWidth: 170, DataWidth: 1600, TreeWidth: 290, SortColumn: "Name" },
                "Unusable browser layout values fall back or clamp without discarding valid saved tabs");
            check(
                new WindowLayout(
                    new WindowPlacement(new WindowBounds(0, 0, -1, 100), new WindowBounds(0, 0, 1920, 1040)), PaneWidth: -1,
                    SelectedTool: "unknown").Normalize() is { Placement: null, PaneWidth: 300, SelectedTool: "Favorites" },
                "Invalid placement is ignored while bounded tool defaults remain usable");
            var normal = new WindowPlacement(new WindowBounds(100, 100, 1000, 700), new WindowBounds(0, 0, 1920, 1040));
            check(
                normal.Restore(new WindowBounds(0, 0, 2560, 1400), 1.5) == new WindowBounds(150, 150, 1500, 1050),
                "Placement scales both normal size and relative work-area offset on the restored display");
            check(
                normal.Restore(new WindowBounds(-1366, -768, 1366, 728), 1.5) == new WindowBounds(-1366, -768, 1366, 728),
                "A removed monitor and smaller work area clamp the entire scaled window to visible negative coordinates");
            var dropWorkArea = new WindowBounds(-1880, -170, 1880, 1010);
            check(
                normal.Restore(dropWorkArea, 1.25, (-1750, -135)) == new WindowBounds(-1750, -135, 1250, 875),
                "A drop on a higher-DPI monitor scales the window size and uses the absolute drop coordinates");
            check(
                normal.Restore(dropWorkArea, 1.25, (-10, 830)) == new WindowBounds(-1250, -35, 1250, 875),
                "A drop near a monitor edge clamps the window within that monitor's work area");
            var compact = normal with { Bounds = new WindowBounds(100, 100, 620, 400) };
            check(
                compact.Restore(normal.WorkArea, 1, (200, 200), enforceMinimumSize: false) == new WindowBounds(200, 200, 620, 400)
                && compact.Restore(dropWorkArea, 1.25, (-10, 830), enforceMinimumSize: false) == new WindowBounds(-775, 340, 775, 500),
                "Moving a compact window preserves its size, scaling and clamping it on the target monitor as needed");
            foreach (var firstClosesFirst in new[] { true, false })
            {
                var concurrentFile = Path.Combine(directory.FullName, firstClosesFirst + ".json");
                var first = AppSettings.Load(concurrentFile);
                var second = AppSettings.Load(concurrentFile);
                var firstLayout = new WindowLayout(normal, true, true, 400, "Notes");
                var secondLayout = new WindowLayout(normal with { Maximized = true }, false, false, 600, "Watches");

                void SaveFirst()
                {
                    first.SaveSession([new SavedTab("HKCU", Layout: new BrowserLayout(333))], false, concurrentFile, firstLayout);
                }

                void SaveSecond()
                {
                    second.SaveSession([new SavedTab("HKLM", Layout: new BrowserLayout(444))], false, concurrentFile, secondLayout);
                }

                if (firstClosesFirst)
                {
                    SaveFirst();
                    SaveSecond();
                }
                else
                {
                    SaveSecond();
                    SaveFirst();
                }

                SaveFirst();
                SaveSecond();
                using var json = JsonDocument.Parse(File.ReadAllText(concurrentFile));
                var sessions = json.RootElement.GetProperty("WindowSessions").EnumerateArray().ToArray();
                check(
                    sessions.Length == 2
                    && sessions.Single(item => item.GetProperty("Tabs")[0].GetProperty("Address").GetString() == "HKCU")
                        .GetProperty("Layout").GetProperty("PaneWidth").GetDouble()
                    == 400
                    && sessions.Single(item => item.GetProperty("Tabs")[0].GetProperty("Address").GetString() == "HKLM")
                        .GetProperty("Layout").GetProperty("PaneWidth").GetDouble()
                    == 600
                    && AppSettings.Load(concurrentFile).Tabs.Count == 2,
                    "Concurrent windows retain their own layout and tab session in closing order: " + firstClosesFirst);
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task CheckPreviewSessionsAsync(string path, Action<bool, string> check)
    {
        var target = RegistryLaunch.ParseArguments(["--preview", "example.reg", "--32"]);
        var saved = new SavedTab(@"HKEY_CURRENT_USER\Environment", Id: Guid.NewGuid());
        var layout = new WindowLayout(PaneWidth: 450);
        new AppSettings().SaveSession([saved], true, path, layout);
        for (var index = 0; index < 5; index++)
        {
            var preview = Shell(AppSettings.Load(path));
            preview.Initialize(target);
            preview.SaveLayout(path);
            preview.WindowClosed();
        }

        var restored = AppSettings.Load(path);
        check(restored.Tabs.SequenceEqual([saved]) && restored.RestoredLayout == layout,
            "Repeated previews preserve the exact saved tab identity and window layout");
        var reopened = Shell(restored);
        reopened.Initialize(null);
        check(reopened.Tabs is [BrowserTab { Browser.Location.SubKey: "Environment" }] && reopened.PaneWidth == 450,
            "Repeated registry file previews leave the previous tabs and window layout intact");
        reopened.WindowClosed();
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        check(document.RootElement.GetProperty("WindowSessions").GetArrayLength() == 1,
            "Preview windows leave no empty layout sessions behind");

        var browsed = Shell(AppSettings.Load(path), (_, _, _) => new RegistrySnapshot([], []));
        browsed.Initialize(target);
        await browsed.ContextBrowser!.NavigateAsync(RegistryLocation.Parse(@"HKCU\Software", RegistryView.Registry32));
        browsed.SaveLayout(path);
        browsed.WindowClosed();
        check(AppSettings.Load(path).Tabs is [_, { Address: @"HKEY_CURRENT_USER\Software", Is32Bit: true }],
            "Navigating in the preview's browser saves the chosen key and view");

        var extra = Shell(AppSettings.Load(path));
        extra.Initialize(target);
        extra.OpenBrowser(RegistryLocation.Parse("HKLM"));
        extra.SaveLayout(path);
        extra.WindowClosed();
        check(AppSettings.Load(path).Tabs is [_, _, { Address: "Computer", Is32Bit: true }, { Address: "HKEY_LOCAL_MACHINE" }],
            "Opening another browser in a preview window saves both tabs");

        var replaced = Shell(AppSettings.Load(path));
        replaced.Initialize(target);
        var replacement = replaced.OpenBrowser(new RegistryLocation());
        replaced.CloseTab(replaced.Tabs[0]);
        replaced.SaveLayout(path);
        replaced.WindowClosed();
        check(AppSettings.Load(path).Tabs[^1].Id == replacement.Id,
            "A different Computer tab is saved after closing the preview's original tab");

        var explicitComputer = Shell(AppSettings.Load(path));
        explicitComputer.Initialize(RegistryLaunch.ParseArguments(["Computer"]));
        var explicitId = explicitComputer.Tabs.OfType<BrowserTab>().Single().Id;
        explicitComputer.SaveLayout(path);
        explicitComputer.WindowClosed();
        check(AppSettings.Load(path).Tabs[^1].Id == explicitId,
            "An explicit Computer launch still saves its own tab");
    }

    private static async Task CheckWorkspaceSessionsAsync(string path, Action<bool, string> check)
    {
        var software = RegistryLocation.Parse(@"HKLM\Software", RegistryView.Registry32);
        var environment = RegistryLocation.Parse(@"HKCU\Environment");
        var settings = new AppSettings
        {
            Workspaces =
            [
                new RegistryWorkspace("Local", [software, environment], [], []),
                new RegistryWorkspace("Remote", [RegistryLocation.Parse(@"\\server\HKLM\Software")], [], [])
            ]
        };
        settings.SaveSession([new SavedTab("HKU")], true, path, new WindowLayout(PaneWidth: 450));

        async Task<MainWindowViewModel> LaunchAsync(string name)
        {
            var shell = Shell(AppSettings.Load(path), (_, _, _) => new RegistrySnapshot([], []));
            shell.Initialize(RegistryLaunch.ParseArguments(["--workspace", name]));
            await shell.OpenStartupWorkspaceAsync(_ => Task.FromResult(false));
            return shell;
        }

        foreach (var name in new[] { "Local", "Local", "Missing", "Remote" })
        {
            var shell = await LaunchAsync(name);
            check(name == "Local"
                    ? shell.Tabs.Count == 2 && shell.ContextLocation == environment
                    : shell.ContextLocation?.IsComputer == true,
                $"The explicit workspace opens the expected tabs for {name}");
            shell.SaveLayout(path);
            shell.WindowClosed();
            var saved = AppSettings.Load(path);
            check(saved.Tabs is [{ Address: "HKU" }] && saved.RestoredLayout?.PaneWidth == 450,
                $"An unchanged {name} workspace leaves the previous session intact");
        }

        var edited = await LaunchAsync("Local");
        await edited.ContextBrowser!.NavigateAsync(RegistryLocation.Parse(@"HKCU\Software"));
        edited.SaveLayout(path);
        edited.WindowClosed();
        check(AppSettings.Load(path).Tabs is [_, { Is32Bit: true }, { Address: @"HKEY_CURRENT_USER\Software" }],
            "Navigating in an explicit workspace saves its changed tabs and views");
    }

    private static void CheckStartAtComputer(string path, Action<bool, string> check)
    {
        var remote = RegistryLocation.Parse(@"\\server\HKLM\Software", RegistryView.Registry32);
        var profile = new AppSettings();
        profile.SaveSession(
            [new SavedTab("HKCU"), new SavedTab(remote.Address, true)], true, path,
            new WindowLayout(PaneWidth: 450, BottomPaneOpen: true, BottomTool: "Watches"));
        var settings = AppSettings.Load(path);
        var original = Shell(settings);
        original.Initialize(null);
        original.NewTabCommand.Execute(null);
        check(
            original.Tabs.Count == 3 && original.ContextLocation == remote,
            "By default, New tab inherits the last restored location, machine and registry view");
        original.WindowClosed();

        var tabsOnly = AppSettings.Load(path);
        tabsOnly.NewTabMode = NewTabMode.StartAtComputer;
        var restored = Shell(tabsOnly);
        restored.Initialize(null);
        check(
            restored.Tabs.Count == 2 && restored.ContextLocation == remote,
            "Starting new tabs at Computer still restores the previous session");
        restored.NewTabCommand.Execute(null);
        check(
            restored.Tabs.Count == 3 && restored.ContextLocation == new RegistryLocation(),
            "New tab opens Computer independently of session restoration");
        restored.WindowClosed();

        settings.SavePreferences(settings.CapturePreferences() with { StartupMode = StartupMode.StartAtComputer }, path);
        var fresh = Shell(AppSettings.Load(path));
        fresh.Initialize(null);
        check(
            fresh.Tabs is [BrowserTab { InitialValue: null }] && fresh.ContextLocation == new RegistryLocation()
            && fresh.PaneWidth == 450 && fresh.IsBottomPaneOpen && fresh.ActiveBottomTab is ToolTab { Tool: ToolKind.Watches },
            "Start at Computer skips all saved paths while preserving the window layout and bottom tool");
        fresh.SaveLayout(path);
        fresh.WindowClosed();
        check(
            AppSettings.Load(path).Tabs is [{ Address: "Computer" }],
            "Saving a fresh session replaces the skipped tabs without accumulating old sessions");

        var targeted = Shell(AppSettings.Load(path));
        targeted.Initialize([new(remote)]);
        check(targeted.ContextLocation == remote, "An explicit launch path takes precedence over Start at Computer");
        targeted.NewTabCommand.Execute(null);
        check(
            targeted.Tabs.Count == 2 && targeted.ContextLocation == remote,
            "Starting at Computer still lets New tab inherit the current location");
        targeted.WindowClosed();

        settings.NewTabMode = NewTabMode.StartAtComputer;
        var combined = Shell(settings);
        combined.Initialize(null);
        check(
            combined.Tabs.Count == 1 && combined.ContextLocation == new RegistryLocation(),
            "Choosing Computer for both options skips the saved remote tab on startup");
        var source = combined.OpenBrowser(remote, "Counter");
        combined.OpenSettingsCommand.Execute(null);
        combined.NewTabCommand.Execute(null);
        check(
            combined.ActiveTab is BrowserTab { InitialValue: null } && combined.ContextLocation == new RegistryLocation()
            && source.InitialValue == "Counter" && source.Browser.Location == remote,
            "New tab from Settings opens the local hive list and leaves the remote source tab intact");
        combined.DuplicateTab(source);
        check(combined.ContextLocation == remote, "Duplicating a tab still opens its original location");
        combined.WindowClosed();
    }

    private static MainWindowViewModel Shell(
        AppSettings settings, Func<RegistryLocation, bool, CancellationToken, RegistrySnapshot>? readSnapshot = null)
    {
        var registry = new RegistryService();
        return new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location, new RegistryEntryClipboard(), readSnapshot: readSnapshot),
            NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings));
    }
}
