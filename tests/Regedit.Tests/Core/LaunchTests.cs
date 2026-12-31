// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit;
using JPSoftworks.Regedit.Core;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Services;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Core;

internal static class LaunchTests
{
    public static void Run(Action<bool, string> check)
    {
        const string installedExecutable = @"C:\Program Files\Modern Registry Editor\regedit2.exe";
        check(
            RegistryLaunch.ProtocolCommandTargetsExecutable($"\"{installedExecutable}\" --open-link \"%1\"", installedExecutable),
            "Installer protocol registration targets the exact executable and passes the URI");
        check(
            RegistryLaunch.ProtocolCommandTargetsExecutable(
                $"  \"{installedExecutable.ToUpperInvariant()}\"  --open-link  \"%1\"  ", installedExecutable),
            "Installer protocol comparison ignores Windows path casing and command whitespace");
        const string userExecutable = @"C:\Users\Jiří Polášek\AppData\Local\Programs\Modern Registry Editor\regedit2.exe";
        check(
            RegistryLaunch.ProtocolCommandTargetsExecutable($"\"{userExecutable}\" --open-link \"%1\"", userExecutable),
            "Per-user installer registration preserves Unicode paths and spaces");
        foreach (var command in new string?[]
                 {
                     null, string.Empty, " ", $"\"{installedExecutable}.other.exe\" --open-link \"%1\"",
                     "\"C:\\Source\\regedit2.exe\" --open-link \"%1\"", $"\"{installedExecutable}\" \"%1\"",
                     $"\"{installedExecutable}\"", $"\"{installedExecutable}\" --open-link \"%1\" --32",
                     $"\"{installedExecutable}\" --open-link \"%2\"", $"\"{installedExecutable}\" --open-link \"%1\"\0"
                 })
        {
            check(
                !RegistryLaunch.ProtocolCommandTargetsExecutable(command, installedExecutable),
                "Missing, different or malformed protocol commands retain source-build registration: " + command);
        }

        check(
            !RegistryLaunch.ProtocolCommandTargetsExecutable($"\"{installedExecutable}\" --open-link \"%1\"", null),
            "An unavailable process path cannot match an installed protocol command");
        const string installedLink = "regedit2://HKCU/Environment?view=32&value=TEMP";
        check(RegistryLaunch.ParseArguments(["--open-link", installedLink], out var linkMode)
                .SequenceEqual([RegistryLaunch.ParseUri(installedLink)]) && linkMode == RegistryLaunchMode.Default,
            "Installed protocol activations use the same single-link parser as packaged activations");
        Reject(() => RegistryLaunch.ParseArguments(["--open-link"]), "Protocol activation requires a URI");
        Reject(() => RegistryLaunch.ParseArguments(["--open-link", "HKCU"]), "Protocol activation rejects ordinary paths");
        Reject(() => RegistryLaunch.ParseArguments(["--open-link", installedLink, "--32"]), "Protocol activation rejects extra options");
        Reject(() => RegistryLaunch.ParseArguments(["--new-tab", "--open-link", installedLink]), "The protocol marker must be first");

        var elevationTarget = RegistryLocation.Parse("HKCU\\Software\\Trailing key ", RegistryView.Registry32);
        var elevation = RegistryLaunch.CreateElevationStartInfo("regedit2.exe", elevationTarget);
        check(
            elevation.UseShellExecute
            && elevation.Verb == "runas"
            && elevation.FileName == "regedit2.exe"
            && elevation.ArgumentList.SequenceEqual([elevationTarget.Address, "--32"]),
            "Explicit elevation uses OS runas with only the exact captured path and 32-bit view");
        var elevation64 = RegistryLaunch.CreateElevationStartInfo("regedit2.exe", elevationTarget with { View = RegistryView.Registry64 });
        check(
            elevation64.ArgumentList.SequenceEqual([elevationTarget.Address]),
            "64-bit elevation adds no view switch or editor draft arguments");
        check(
            RegistryLaunch.StandardAccessCommandLine(@"C:\Program Files\Regedit\regedit2.exe", elevationTarget)
            == "\"C:\\Program Files\\Regedit\\regedit2.exe\" \"HKEY_CURRENT_USER\\Software\\Trailing key \" --32\0",
            "Standard access quotes the executable and exact path and preserves the 32-bit view");
        check(
            RegistryLaunch.StandardAccessCommandLine("regedit2.exe", RegistryLocation.Parse(@"\\SERVER\HKLM\Software"))
            == "\"regedit2.exe\" \"\\\\SERVER\\HKEY_LOCAL_MACHINE\\Software\"\0",
            "Standard access preserves remote paths without adding a 64-bit switch");
        check(
            RegistryLaunch.StandardAccessCommandLine("regedit2.exe", new RegistryLocation(RegistryHive.CurrentUser, "Quoted \"key\""))
            == "\"regedit2.exe\" \"HKEY_CURRENT_USER\\Quoted \\\"key\\\"\"\0", "Standard access escapes quotes in registry key names");
        check(
            RegistryLaunch.StandardAccessCommandLine("regedit2.exe", RegistryLocation.Parse(@"\\SERVER\"))
            == "\"regedit2.exe\" \"\\\\SERVER\"\0", "Standard access preserves a remote computer overview");
        try
        {
            RegistryLaunch.StandardAccessCommandLine(
                "regedit2.exe",
                new RegistryLocation(RegistryHive.CurrentUser, string.Join('\\', Enumerable.Repeat(new string('a', 200), 6))));
            check(false, "Standard access rejects command lines beyond the Windows API limit");
        }
        catch (ArgumentException)
        {
            check(true, "Standard access rejects command lines beyond the Windows API limit");
        }

        check(RegistryLaunch.ParseArguments([]).Length == 0, "No arguments leave startup to the user's settings");
        foreach (var path in new[]
                 {
                     @"HKCU\Software", @"HKEY_CURRENT_USER\Software", @"Computer\HKCU\Software", "\"HKCU\\Software\"",
                     @"HKCU:\Software", @"Registry::HKEY_CURRENT_USER\Software", @"[HKEY_CURRENT_USER\Software]", @"'HKCU:\Software'"
                 })
        {
            check(
                RegistryLaunch.ParseArguments([path, "--32"]).Single().Location
                == RegistryLocation.Parse(@"HKCU\Software", RegistryView.Registry32),
                "Launch accepts registry path formats and preserves the view: " + path);
        }

        check(
            RegistryLaunch.ParseArguments([@"HKCU\Software\My App", "--32"]).Single().Location
            == RegistryLocation.Parse(@"HKCU\Software\My App", RegistryView.Registry32), "Launch preserves spaces and 32-bit view");
        check(
            RegistryLaunch.ParseArguments(["--32", @"\\SERVER\HKLM\Software"]).Single().Location
            == RegistryLocation.Parse(@"\\SERVER\HKLM\Software", RegistryView.Registry32),
            "Launch preserves remote paths and leading view option");
        check(RegistryLaunch.ParseArguments(["Computer"]) is [{ Location.IsComputer: true }], "Launch accepts computer overview");
        check(
            RegistryLaunch.ParseArguments(["HKCU\\Tail ", "--32"]).Single().Location
            == new RegistryLocation(RegistryHive.CurrentUser, "Tail ", View: RegistryView.Registry32),
            "Command-line paths preserve trailing key spaces after shell quote removal");
        check(
            RegistryLaunch.ParseArguments(["\\\\SERVER\\HKLM\\ "]).Single().Location
            == new RegistryLocation(RegistryHive.LocalMachine, " ", "SERVER"),
            "Remote launch paths preserve whitespace-only key names");

        check(
            RegistryLaunch.ParseArguments(["--32", "HKCU", "--32"]) is [{ Location.View: RegistryView.Registry32 }],
            "Repeating the same view switch still opens one tab");
        check(
            RegistryLaunch.ParseArguments(["--64", "HKCU"]).Single().Location == RegistryLocation.Parse("HKCU")
            && RegistryLaunch.ParseArguments(["HKCU", "--64"]).Single().Location == RegistryLocation.Parse("HKCU"),
            "An explicit 64-bit view works before or after a path");
        foreach (var flag in new[] { "--help", "-h", "/?", "--version", "-v" })
        {
            var expected = flag is "--version" or "-v" ? RegistryLaunchMode.Version : RegistryLaunchMode.Help;
            check(
                RegistryLaunch.ParseArguments(RegistryLaunch.SplitArguments(flag), out var mode) is [] && mode == expected,
                $"{flag} is a standalone request with no registry targets");
        }

        check(
            RegistryLaunch.ParseArguments(["HKCU", "--value", "-h"]) is [{ ValueName: "-h" }]
            && RegistryLaunch.ParseArguments(["HKCU", "--inspect", "/?"]) is [{ ValueName: "/?" }]
            && RegistryLaunch.ParseArguments(["HKCU", "--value=--version"]) is [{ ValueName: "--version" }]
            && RegistryLaunch.ParseArguments(["--workspace", "-v"]) is [RegistryWorkspaceLaunch { Name: "-v" }],
            "Help and version spellings remain available as literal option values");
        var help = CommandLineInfo.FormatHelp();
        foreach (var flag in new[]
                 {
                     "--new-tab", "--new-window", "--tab", "--32", "--64", "--value", "--default", "--inspect", "--search",
                     "--watch", "--usage", "--anomalies", "--preview", "--workspace", "--help", "-h", "/?", "--version", "-v",
                     "--clipboard", "--find-dialog", CommandLineFind.Usage
                 })
        {
            check(help.Contains(flag, StringComparison.Ordinal), $"Command-line help includes {flag}");
        }

        foreach (var example in CommandLineInfo.Examples)
        {
            var tokens = RegistryLaunch.SplitArguments(example);
            if (tokens is ["regedit2", "find", ..])
            {
                check(CommandLineFind.Parse(tokens.AsSpan(2)).Format == "json" && help.Contains(example, StringComparison.Ordinal),
                    "The copyable find example parses as a console command");
                continue;
            }

            check(
                tokens[0] == "regedit2.exe" && RegistryLaunch.ParseArguments(tokens.AsSpan(1), out var mode).Length > 0
                && mode is RegistryLaunchMode.Default or RegistryLaunchMode.NewTab or RegistryLaunchMode.NewWindow
                && help.Contains(example, StringComparison.Ordinal),
                "The copyable example parses as a launch command: " + example);
        }

        check(
            !string.IsNullOrWhiteSpace(ApplicationVersion.Number) && !ApplicationVersion.Number.Contains('+')
            && ApplicationVersion.Label.Contains(ApplicationVersion.Number, StringComparison.Ordinal)
            && help.Contains(ApplicationVersion.Number, StringComparison.Ordinal),
            "Settings and help use the same release version without build metadata");
        check(
            RegistryLaunch.ParseArguments([], out var ordinary) is [] && ordinary == RegistryLaunchMode.Default
            && RegistryLaunch.ParseArguments(["HKCU"], out var pathMode) is [{ Location.Hive: RegistryHive.CurrentUser }]
            && pathMode == RegistryLaunchMode.Default,
            "Launch without routing flags retains the usual startup and path behavior");
        check(
            RegistryLaunch.ParseArguments(["--new-tab"], out var newTab) is [] && newTab == RegistryLaunchMode.NewTab
            && RegistryLaunch.ParseArguments(["--new-window"], out var newWindow) is [] && newWindow == RegistryLaunchMode.NewWindow,
            "A window choice without a location is distinct from ordinary startup");
        var routed = RegistryLaunch.ParseArguments(
            [@"HKLM\Software", "--32", "--tab", "--new-tab", "regedit2://HKCU/Environment?value=TEMP"], out var route);
        check(
            route == RegistryLaunchMode.NewTab
            && routed is [{ Location.View: RegistryView.Registry32 }, { Location.View: RegistryView.Registry64, ValueName: "TEMP" }],
            "A routing switch applies to the whole launch without changing tab views or link values");
        check(
            RegistryLaunch.ParseArguments(["HKCU", "--inspect=--new-window", "--new-tab"], out var inspectMode)
            is [{ Action: RegistryLaunchAction.Inspect, ValueName: "--new-window" }] && inspectMode == RegistryLaunchMode.NewTab
            && RegistryLaunch.ParseArguments(["--new-window", "HKCU", "--search=--new-tab"], out var searchMode)
            is [{ Action: RegistryLaunchAction.Search, Search.Name: "--new-tab" }] && searchMode == RegistryLaunchMode.NewWindow,
            "Inline option values that resemble a routing switch remain literal");
        check(
            RegistryLaunch.ParseArguments(["--new-window", "--workspace", "Work"]) is [RegistryWorkspaceLaunch { Name: "Work" }]
            && RegistryLaunch.ParseArguments(["--preview", "a.reg", "--new-window"]) is [RegistryFilePreviewLaunch],
            "Explicit new windows accept window-level commands");
        var tabs = RegistryLaunch.ParseArguments(
            [
                @"HKLM\Software", "--32", "--tab", @"HKLM\Software", "--tab", "--32", @"\\SERVER\HKLM\My App",
                "--tab", "regedit2://HKCU/Software?view=32", "--64"
            ]);
        check(
            tabs.Select(tab => tab.Location).SequenceEqual(
                [
                    RegistryLocation.Parse(@"HKLM\Software", RegistryView.Registry32),
                    RegistryLocation.Parse(@"HKLM\Software", RegistryView.Registry64),
                    RegistryLocation.Parse(@"\\SERVER\HKLM\My App", RegistryView.Registry32),
                    RegistryLocation.Parse(@"HKCU\Software", RegistryView.Registry32)
                ]),
            "Tabs preserve order, reset the view at each separator, and honor a link's explicit view over --64");
        var packaged = RegistryLaunch.SplitArguments("""--32 "HKCU\Key --tab Name" --tab "HKLM\My App" --64""");
        check(
            RegistryLaunch.ParseArguments(packaged).Select(tab => tab.Location).SequenceEqual(
                [RegistryLocation.Parse(@"HKCU\Key --tab Name", RegistryView.Registry32), RegistryLocation.Parse(@"HKLM\My App")]),
            "Packaged launch treats only a separate --tab argument as a separator");

        var selections = RegistryLaunch.ParseArguments(
            [
                "--value", @"A\B ", "--32", @"\\SERVER\HKLM\Software", "--tab", "HKCU", "--default",
                "--tab", "HKLM", "--tab", "regedit2://HKCU/Software?view=32", "--value=--tab"
            ]);
        check(
            selections.SequenceEqual(
                [
                    new(RegistryLocation.Parse(@"\\SERVER\HKLM\Software", RegistryView.Registry32), @"A\B "),
                    new(RegistryLocation.Parse("HKCU"), string.Empty),
                    new(RegistryLocation.Parse("HKLM")),
                    new(RegistryLocation.Parse(@"HKCU\Software", RegistryView.Registry32), "--tab")
                ]),
            "Each tab handles its own exact value name, unnamed value or key without changing the requested view");
        var quoted = RegistryLaunch.SplitArguments("""HKCU --value "čeština --tab Name " --tab HKLM --value "(Default)" """);
        check(
            RegistryLaunch.ParseArguments(quoted) is [{ ValueName: "čeština --tab Name " }, { ValueName: "(Default)" }],
            "Packaged launch preserves quoted names and distinguishes the literal (Default) name from the unnamed value");
        check(
            RegistryLaunch.ParseArguments(["HKCU", "--value", " "]) is [{ ValueName: " " }],
            "Whitespace-only value names remain distinct from the default value");

        var inspections = RegistryLaunch.ParseArguments(
            [
                @"HKCU\Environment", "--inspect", "User Path ", "--32", "--tab", "--inspect", "--default", @"HKCR\.txt",
                "--tab", "HKCU", "--value", "TEMP", "--tab", "--inspect=--tab", "regedit2://HKLM/Software?view=32"
            ]);
        check(
            inspections.SequenceEqual(
                [
                    new(RegistryLocation.Parse(@"HKCU\Environment", RegistryView.Registry32), "User Path ", RegistryLaunchAction.Inspect),
                    new(RegistryLocation.Parse(@"HKCR\.txt"), string.Empty, RegistryLaunchAction.Inspect),
                    new(RegistryLocation.Parse("HKCU"), "TEMP"),
                    new(RegistryLocation.Parse(@"HKLM\Software", RegistryView.Registry32), "--tab", RegistryLaunchAction.Inspect)
                ]),
            "Inspection targets named and default values independently from selection and registry view in other tabs");
        check(
            RegistryLaunch.ParseArguments(["HKCU", "--inspect=--default"])
            is [{ Action: RegistryLaunchAction.Inspect, ValueName: "--default" }],
            "An inline inspection name can literally be --default");

        check(
            RegistryLaunch.ParseArguments(RegistryLaunch.SplitArguments("--workspace \"Windows Explorer\""))
            is [RegistryWorkspaceLaunch { Name: "Windows Explorer" }],
            "A quoted workspace name opens a single workspace");
        check(
            RegistryLaunch.ParseArguments(["--workspace=--tab"]) is [RegistryWorkspaceLaunch { Name: "--tab" }]
            && RegistryLaunch.ParseArguments(["--workspace", " Work = 1 "]) is [RegistryWorkspaceLaunch { Name: "Work = 1" }],
            "Inline names can look like options and workspace names are trimmed as when saving");

        var previewPath = Path.Combine("My files", "Příliš žlutý.REG");
        var preview = RegistryLaunch.ParseArguments(RegistryLaunch.SplitArguments($"--32 --preview \"{previewPath}\""));
        check(
            preview is [RegistryFilePreviewLaunch { View: RegistryView.Registry32, Location.IsComputer: true } file]
            && file.File == Path.GetFullPath(previewPath),
            "A quoted Unicode .reg file opens in a separate preview with its absolute path and requested view");
        check(
            RegistryLaunch.ParseArguments([@"HKCR\.reg"]) is [{ Location: { Hive: RegistryHive.ClassesRoot, SubKey: ".reg" } }]
            && RegistryLaunch.ParseArguments(["regedit2://HKCU/Example.reg"]) is
                [{ Location: { Hive: RegistryHive.CurrentUser, SubKey: "Example.reg" } }],
            "Registry keys and links ending in .reg remain ordinary registry targets");
        check(
            RegistryLaunch.ParseArguments(["--preview=--tab.reg"]) is [RegistryFilePreviewLaunch { View: RegistryView.Registry64 }]
            && RegistryLaunch.ParseArguments(["--preview", "missing.reg", "--32"])
            is [RegistryFilePreviewLaunch { View: RegistryView.Registry32 }],
            "Preview accepts inline paths and trailing view switches and leaves file access to the editor");
        foreach (string[] arguments in new string[][]
                 {
                     ["--preview"], ["--preview", ""], ["--preview", "file.txt"], ["--preview", "a.reg", "b.reg"],
                     ["--preview", "--32"], ["regedit2://HKCU", "--preview", "a.reg"]
                 })
        {
            Reject(() => RegistryLaunch.ParseArguments(arguments),
                "Invalid preview arguments explain how to preview one file: " + string.Join(" ", arguments),
                CoreStrings.RegistryLaunch_InvalidPreview);
        }

        var investigations = RegistryLaunch.ParseArguments(
            [
                "--search", "proxy match:names", @"HKCU\Software", "--32", "--tab", "--usage", @"HKLM\Software",
                "--tab", "regedit2://HKCU/Environment?view=32&value=TEMP", "--watch", "--tab", "Computer", "--anomalies",
                "--tab", "HKCR", "--default", "--watch", "--tab", "HKCU"
            ]);
        check(
            investigations[0].Action == RegistryLaunchAction.Search
            && investigations[0].Search is { Roots: [var scope], Options: { Text: "proxy", Values: true, Keys: false, Data: false } }
            && scope == RegistryLocation.Parse(@"HKCU\Software", RegistryView.Registry32),
            "Search uses the GUI query language and the tab's resolved registry view");
        check(
            investigations[1] == new RegistryLaunchTarget(RegistryLocation.Parse(@"HKLM\Software"), Action: RegistryLaunchAction.Usage)
            && investigations[2] == new RegistryLaunchTarget(
                RegistryLocation.Parse(@"HKCU\Environment", RegistryView.Registry32), "TEMP", RegistryLaunchAction.Watch)
            && investigations[4] is { Action: RegistryLaunchAction.Watch, ValueName: "" }
            && investigations[5] == new RegistryLaunchTarget(RegistryLocation.Parse("HKCU")),
            "Usage and watch commands stay with their tabs and honor link and default value targets");
        check(
            investigations[3].Search is { Options.FindAnomalies: true, Roots: var roots }
            && roots.SequenceEqual([RegistryLocation.Parse("HKLM"), RegistryLocation.Parse("HKU")]),
            "Computer scans the same two non-overlapping roots as Find anomalies");
        check(
            RegistryLaunch.ParseArguments(["--watch", "HKCU"]) is [{ ValueName: null, Action: RegistryLaunchAction.Watch }]
            && RegistryLaunch.ParseArguments(["HKCU", "--search=--tab"]) is [{ Search.Options.Text: "--tab" }],
            "A branch watch needs no value and an inline query can start with two hyphens");
        check(
            RegistryLaunch.ParseArguments(["Computer", "--search", "modified:24h"]) is [{ Search.Options.KeyModified: not null }]
            && RegistryLaunch.ParseArguments([@"\\SERVER\HKLM\Software", "--anomalies"]) is [{ Search.Roots: [{ Machine: "SERVER" }] }],
            "Date filters and remote anomaly scopes are preserved");

        foreach (var uri in new[] { "regedit2://HKCU/Software", "REGEDIT2://hkey_current_user/Software/", @"regedit2://HKCU\Software" })
        {
            check(
                RegistryLaunch.ParseUri(uri) == new RegistryLaunchTarget(RegistryLocation.Parse(@"HKCU\Software")),
                "Key-only registry URI accepts aliases, case and separators without selecting a value: " + uri);
        }

        check(
            RegistryLaunch.ParseUri("regedit2://HKLM/Software?view=32").Location.View == RegistryView.Registry32,
            "URI selects 32-bit registry view");
        check(
            RegistryLaunch.ParseArguments(["--32", "regedit2://HKLM/Software?view=64"]).Single().Location.View == RegistryView.Registry64,
            "Explicit URI view overrides the command-line default");
        check(
            RegistryLaunch.ParseArguments(["regedit2://HKCU/Software", "--32"]).Single().Location.View == RegistryView.Registry32,
            "Command line accepts a URI and registry view");
        check(RegistryLaunch.ParseUri("regedit2://Computer").Location.IsComputer, "URI accepts local computer overview");
        check(
            RegistryLaunch.ParseUri("regedit2://HKCU/Software/My%20App/%C4%8Desk%C3%BD%20%F0%9F%90%88").Location.SubKey
            == "Software\\My App\\český 🐈", "URI decodes spaces and Unicode");
        check(
            RegistryLaunch.ParseUri("regedit2://HKCU/A%2FB%23C%3FD%25E+F%2520").Location.SubKey == "A/B#C?D%E+F%20",
            "URI preserves escaped separators, reserved characters and literal plus signs with one decoding pass");
        check(
            RegistryLaunch.ParseUri("regedit2://HKCU/./../Tail%20").Location.SubKey == ".\\..\\Tail ",
            "URI preserves dot keys and trailing spaces");
        check(
            RegistryLaunch.ParseUri("regedit2://HKCU/%20/Tail%20?view=32").Location
            == new RegistryLocation(RegistryHive.CurrentUser, " \\Tail ", View: RegistryView.Registry32),
            "URI preserves whitespace-only segments and trailing spaces in the selected view");

        var link = new Uri("regedit2://HKCU/A%2FB?value=%C4%8D%26view%3D32%23%3F%5C%2F+%2520%20&view=64");
        check(
            RegistryLaunch.ParseUri(link.OriginalString, RegistryView.Registry32)
            == new RegistryLaunchTarget(new RegistryLocation(RegistryHive.CurrentUser, "A/B"), "č&view=32#?\\/+%20 "),
            "URI splits options before decoding the exact value name once and honors the explicit view");
        check(
            RegistryLaunch.ParseUri("regedit2://HKCU?value=(Default)").ValueName == "(Default)"
            && RegistryLaunch.ParseUri("regedit2://HKCU?value=%20").ValueName == " ",
            "A literal (Default) name and whitespace remain distinct from the unnamed value");

        foreach (var root in RegistryLocation.Roots)
        {
            var hive = new RegistryLocation(root.Hive);
            check(
                RegistryLaunch.FormatUri(hive) == $"regedit2://{root.Alias}?view=64",
                "A copied hive link uses its alias and explicit default view: " + root.Name);
        }

        var linkKey = new RegistryLocation(RegistryHive.CurrentUser, @"My App\A/B#?%\č ", View: RegistryView.Registry32);
        const string keyUri = "regedit2://HKCU/My%20App/A%2FB%23%3F%25/%C4%8D%20?view=32";
        check(
            RegistryLaunch.FormatUri(linkKey) == keyUri
            && RegistryLaunch.FormatUri(linkKey, "") == keyUri + "&value="
            && RegistryLaunch.FormatUri(linkKey, @"A&B=+ \%20") == keyUri + "&value=A%26B%3D%2B%20%5C%2520",
            "Copied links escape each key and the value name separately and distinguish an empty name from no selection");
        foreach (var name in new string?[] { null, "", "(Default)", " ", "český 🐈\r\n", @"A&B=+ \%20", "--tab", "a#?/b" })
        {
            var uri = RegistryLaunch.FormatUri(linkKey, name);
            check(
                uri is not null && RegistryLaunch.ParseUri(new Uri(uri).OriginalString) == new RegistryLaunchTarget(linkKey, name),
                "A copied link reopens the exact key, view and value name: " + name);
        }

        check(
            RegistryLaunch.FormatUri(linkKey.GetComputer()) is null
            && RegistryLaunch.FormatUri(RegistryLocation.Parse(@"\\SERVER\HKLM\Software"), "Name") is null
            && RegistryLaunch.FormatUri(linkKey, "bad\0name") is null
            && RegistryLaunch.FormatUri(linkKey, new string('a', 16384)) is null,
            "Copy as link skips overviews, remote locations and unaddressable value names");

        var clipboardTargets = RegistryLaunch.ParseClipboardArguments(
            ["--new-tab", "--clipboard", "--32", "--tab", "--64", "--clipboard", "--value=--clipboard"],
            "  HKCU:\\Software\\My Key \r\n", out var clipboardMode, out var clipboardArgs);
        check(
            clipboardTargets is
            [
                { Location: { SubKey: "Software\\My Key ", View: RegistryView.Registry32 } },
                { Location.View: RegistryView.Registry64, ValueName: "--clipboard" }
            ] && clipboardMode == RegistryLaunchMode.NewTab && !clipboardArgs.Contains("--clipboard")
            && RegistryLaunch.ParseArguments(clipboardArgs).SequenceEqual(clipboardTargets),
            "One clipboard snapshot resolves before forwarding, preserving significant spaces and per-tab options");

        static RegistryLaunchTarget[] ParseClipboard(string[] arguments, string? text) =>
            RegistryLaunch.ParseClipboardArguments(arguments, text, out _, out _);

        check(
            ParseClipboard(["--clipboard", "--64"], "regedit2://HKCU/Environment?view=32&value=User%20Path") is
                [{ Location.View: RegistryView.Registry32, ValueName: "User Path" }],
            "Clipboard links preserve the embedded registry view and named value");
        check(
            ParseClipboard(["--clipboard"], "regedit2://HKCU?value=") is [{ ValueName: "" }],
            "A clipboard link can select the unnamed value");
        check(
            ParseClipboard(["--clipboard", "--inspect", "TEMP"], @"[HKEY_CURRENT_USER\Environment]") is
                [{ Action: RegistryLaunchAction.Inspect, Location.SubKey: "Environment", ValueName: "TEMP" }],
            "A clipboard registry file header can supply the inspection location");
        foreach (var text in new[] { null, "", "\r\n ", "HKCU\nHKLM", "HKCU\\A\0B", "--help", "--tab", "https://HKCU", "regedit2://bad" })
        {
            Reject(() => ParseClipboard(["--clipboard"], text),
                "Missing, multiline or invalid clipboard text cannot introduce a command or another tab");
        }

        foreach (var option in new[] { "--workspace", "--value", "--search", "--inspect", "--preview" })
        {
            Reject(() => ParseClipboard([option, "--clipboard"], "HKCU"),
                $"Clipboard text cannot supply an operand for {option}");
            Reject(() => RegistryLaunch.ParseArguments(["HKCU", option, "--new-window", "text"]),
                $"A window switch cannot substitute for a missing operand of {option}");
        }

        Reject(() => ParseClipboard(["HKCU", "--clipboard"], "HKLM"),
            "Clipboard and explicit paths conflict within a tab");
        Reject(() => ParseClipboard(["--clipboard", "--value=B"], "regedit2://HKCU?value=A"),
            "A clipboard link cannot be given two value selections");
        check(
            RegistryLaunch.ParseArguments(["--new-window", "--find-dialog", "--32"], out var findMode) is
                [{ Action: RegistryLaunchAction.FindDialog, Location: { IsComputer: true, View: RegistryView.Registry32 }, Search: null }]
            && findMode == RegistryLaunchMode.NewWindow,
            "Find without a path opens at Computer in the requested view without starting a search");
        check(
            RegistryLaunch.ParseArguments(["--find-dialog", @"\\SERVER\HKLM\Software", "--tab", "HKCU"]) is
                [{ Action: RegistryLaunchAction.FindDialog, Location.Machine: "SERVER" }, { Action: RegistryLaunchAction.Browse }],
            "Find is scoped to the requested tab and accepts remote keys");

        var linkedTabs = RegistryLaunch.ParseArguments(
            [
                "--32", "regedit2://HKCU/Environment?value=TEMP", "--tab", "regedit2://HKCR/exefile?view=32&value=",
                "--tab", "regedit2://HKLM?value=--tab", "--tab", "HKCU"
            ]);
        check(
            linkedTabs.SequenceEqual(
                [
                    new(RegistryLocation.Parse(@"HKCU\Environment", RegistryView.Registry32), "TEMP"),
                    new(RegistryLocation.Parse(@"HKCR\exefile", RegistryView.Registry32), string.Empty),
                    new(RegistryLocation.Parse("HKLM"), "--tab"),
                    new(RegistryLocation.Parse("HKCU"))
                ]),
            "Links select named or unnamed values per tab without inspecting them or leaking a view or selection");

        foreach (var arguments in new[]
                 {
                     new[] { "--unknown" }, ["--32"], ["--64"], [string.Empty], ["UNKNOWN\\Key"], ["https://HKCU/Software"],
                     ["--find-dialog", "--find-dialog"], ["HKCU", "--find-dialog", "--search", "text"],
                     ["HKCU", "--watch", "--find-dialog"], ["--find-dialog", "--anomalies"], ["--find-dialog", "--preview=a.reg"],
                     ["--find-dialog", "--workspace", "Name"], ["HKCU", "--find-dialog", "--value", "TEMP"],
                     ["regedit2://HKCU?value=", "--find-dialog"], ["--find-dialog=query"], ["--clipboard=HKCU"],
                     ["HKCU", "--help"], ["--help", "--version"], ["-h", "HKCU"], ["/?", "--32"], ["--version", "HKCU"],
                     ["--new-window", "--help"], ["--new-tab", "-v"], ["--version", "--tab", "HKCU"], ["--help=HKCU"],
                     ["--new-tab", "--new-window"], ["--new-window", "HKCU", "--tab", "HKU", "--new-tab"],
                     ["--new-tab", "HKCU", "--new-tab"], ["--new-window", "--new-window"], ["--new-tab", "--32"],
                     ["--new-tab", "--workspace", "Name"], ["--preview=a.reg", "--new-tab"], ["HKCU", "--tab", "--new-tab"],
                     ["HKCU", "--value", "--new-tab", "Name"], ["--new-window", "--tab", "HKCU"], ["--new-tab=HKCU"],
                     ["HKCU", "HKLM"], ["--tab"], ["--tab", "HKCU"], ["HKCU", "--tab"], ["HKCU", "--tab", "--tab", "HKLM"],
                     ["--32", "--tab", "HKCU"], ["HKCU", "--tab", "--64"], ["HKCU", "--tab", "HKLM", "HKU"],
                     ["--32", "HKCU", "--64"], ["HKCU", "--tab", "--64", "--32", "HKLM"], ["HKCU", "--tab", "UNKNOWN\\Key"],
                     ["--value", "Name"], ["--default"], ["HKCU", "--value"], ["HKCU", "--value", ""], ["HKCU", "--value="],
                     ["HKCU", "--value", "--32"], ["HKCU", "--value", "--tab", "HKLM"], ["HKCU", "--value", "A", "--value", "B"],
                     ["HKCU", "--default", "--value=B"], ["HKCU", "--value", "A", "--default"], ["HKCU", "--default", "--default"],
                     ["Computer", "--default"], [@"\\SERVER", "--value", "Name"], ["regedit2://Computer", "--value=X"],
                     ["HKCU", "--value", "bad\0name"], ["HKCU", "--inspect"], ["HKCU", "--inspect="], ["HKCU", "--inspect", ""],
                     ["--inspect", "Name"], ["HKCU", "--inspect", "--32"], ["Computer", "--inspect", "--default"],
                     ["HKCU", "--inspect", "--tab", "HKLM"], ["HKCU", "--inspect", "A", "--value", "B"],
                     ["HKCU", "--inspect", "A", "--default"], ["HKCU", "--value", "A", "--inspect=B"],
                     ["HKCU", "--inspect", "--default", "--inspect", "B"], ["HKCU", "--inspect", "bad\0name"],
                     ["regedit2://HKCU?value=A", "--value", "B"], ["--default", "regedit2://HKCU?value="],
                     ["regedit2://HKCU?value=A", "--inspect", "A"], ["--inspect", "--default", "regedit2://HKCU?value=A"],
                     ["--workspace"], ["--workspace="], ["--workspace", " "], ["--workspace", "bad\0name"],
                     ["--workspace", "--32"], ["--workspace", "Name", "--64"], ["--32", "--workspace=Name"],
                     ["--workspace", "A", "--workspace=B"], ["--workspace", "A", "B"], ["HKCU", "--workspace", "A"],
                     ["--workspace", "A", "--tab", "HKCU"], ["HKCU", "--tab", "--workspace=A"],
                     ["--preview=a.reg", "--workspace=A"], ["--workspace", "A", "--search", "needle"],
                     ["--preview="], ["--preview", "bad\0.reg"],
                     ["--preview", "a.reg", "HKCU"], ["--preview=a.reg", "--inspect", "X"], ["--watch", "--preview", "a.reg"],
                     ["--preview", "a.reg", "--preview=b.reg"], ["--preview", "a.reg", "--tab", "HKCU"],
                     ["HKCU", "--tab", "--preview", "a.reg"], ["--32", "--preview", "a.reg", "--64"],
                     ["--search", "proxy"], ["HKCU", "--search"], ["HKCU", "--search="], ["HKCU", "--search", " "],
                     ["HKCU", "--search", "--64"], ["HKCU", "--search", "match:unknown"], ["HKCU", "--search", "match:names"],
                     ["HKCU", "--usage", "--watch"], ["HKCU", "--anomalies", "--search", "query"], ["HKCU", "--watch", "--watch"],
                     ["HKCU", "--inspect", "A", "--watch"], ["HKCU", "--usage", "--default"], ["HKCU", "--value=B", "--anomalies"],
                     ["regedit2://HKCU?value=A", "--search=X"], ["Computer", "--usage"], ["Computer", "--watch"],
                     [@"\\SERVER\HKLM\Software", "--watch"], ["HKCU", "--tab", "HKLM", "--search", "within:1h"]
                 })
        {
            Reject(() => RegistryLaunch.ParseArguments(arguments), "Invalid launch arguments are rejected: " + string.Join(" ", arguments));
        }

        Reject(() => RegistryLaunch.ParseArguments(["HKCU", "--value", new string('a', 16384)]), "Launch rejects an oversized value name");
        Reject(() => RegistryLaunch.ParseUri("regedit2://HKCU?value=" + new string('a', 16384)), "URI rejects an oversized value name");

        foreach (var uri in new[]
                 {
                     "https://HKCU/Software", "regedit2:HKCU/Software", "regedit2://", "regedit2://UNKNOWN/Key",
                     "regedit2://Computer/Software", "regedit2://SERVER/HKLM/Software", "regedit2://HKCU:80/Software",
                     "regedit2://user@HKCU/Software", "regedit2://HKCU/Bad%", "regedit2://HKCU/Bad%2", "regedit2://HKCU/Bad%GG",
                     "regedit2://HKCU/Bad%00Key", "regedit2://HKCU/A%5CB", "regedit2://HKCU//Key", "regedit2://HKCU/Software#fragment",
                     "regedit2://HKCU:/Software", "regedit2://Registry::HKCU/Software", "regedit2://%5BHKCU%5D/Software",
                     "regedit2://HKCU/Software?view=16", "regedit2://HKCU/Software?view=32&view=64",
                     "regedit2://HKCU/Software?command=delete", "regedit2://HKCU/Software?inspect=Theme",
                     "regedit2://Computer?value=", "regedit2://HKCU?value", "regedit2://HKCU?value=A&value=B",
                     "regedit2://HKCU?value=&value=A", "regedit2://HKCU?view=64&value=A&view=64",
                     "regedit2://HKCU?value=A&", "regedit2://HKCU?value=A&inspect=B", "regedit2://HKCU?value=A#fragment",
                     "regedit2://HKCU?value=bad%", "regedit2://HKCU?value=%GG", "regedit2://HKCU?value=%00",
                     "regedit2://HKCU?search=needle", "regedit2://HKCU?watch", "regedit2://HKCU?usage", "regedit2://HKCU?anomalies",
                     "regedit2://HKCU?preview=changes.reg", "regedit2://HKCU?workspace=Name"
                 })
        {
            Reject(() => RegistryLaunch.ParseUri(uri), "Invalid registry URI is rejected: " + uri);
        }

        void Reject(Action action, string name, string? expectedError = null)
        {
            try
            {
                action();
            }
            catch (ArgumentException ex)
            {
                check(expectedError is null || ex.Message == expectedError, name);
                return;
            }

            check(false, name);
        }
    }
}
