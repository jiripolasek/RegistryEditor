// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text;
using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Services;

internal sealed record CommandLineOption(string Syntax, string Description);

internal static class CommandLineInfo
{
    internal static string Usage => "regedit2.exe [--new-tab | --new-window] <path> [options] [--tab ...]"
                                    + Environment.NewLine + CommandLineFind.Usage;

    internal static CommandLineOption[] Options =>
    [
        new("--new-tab", AppStrings.CommandLine_NewTab),
        new("--new-window", AppStrings.Navigation_OpenInNewWindow),
        new("--tab", AppStrings.CommandLine_Tab),
        new(RegistryLaunch.ClipboardOption, AppStrings.CommandLine_Clipboard),
        new("--32 | --64", AppStrings.CommandLine_View),
        new("--value <name>", AppStrings.CommandLine_Value),
        new("--default", AppStrings.CommandLine_Default),
        new("--inspect <name>", AppStrings.RegistryCommand_InspectValue),
        new("--inspect --default", AppStrings.CommandLine_InspectDefault),
        new("--search <query>", AppStrings.Shortcut_SearchTheRegistry),
        new("--find-dialog", AppStrings.CommandLine_FindDialog),
        new("--watch", AppStrings.CommandLine_Watch),
        new("--usage", AppStrings.Tool_RegistryUsage),
        new("--anomalies", AppStrings.SearchCommand_FindAnomalies),
        new("--preview <file.reg>", AppStrings.CommandLine_Preview),
        new("--workspace <name>", AppStrings.Workspace_OpenWorkspace),
        new("find <path> <query>", AppStrings.CommandLine_Find),
        new("--help, -h, /?", AppStrings.CommandLine_Title),
        new("--version, -v", AppStrings.CommandLine_Version)
    ];

    internal static string[] Examples =>
    [
        @"regedit2.exe --new-tab HKCU\Environment --value TEMP",
        @"regedit2.exe HKLM\Software --32 --tab HKLM\Software --64",
        "regedit2.exe HKCU\\Software --search \"proxy match:names\"",
        "regedit2.exe --preview changes.reg",
        "regedit2.exe --workspace \"Windows Explorer\"",
        "regedit2 find HKCU\\Environment \"TEMP match:names\" --format json"
    ];

    internal static string FormatHelp()
    {
        var text = new StringBuilder().AppendLine($"{AppStrings.AppTitle_ModernRegistryEditor} {ApplicationVersion.Number}")
            .AppendLine().AppendLine(Usage).AppendLine(AppStrings.CommandLine_Guidance)
            .AppendLine().AppendLine(AppStrings.CommandLine_Options);
        foreach (var option in Options)
        {
            text.Append("  ").Append(option.Syntax.PadRight(24)).AppendLine(option.Description);
        }

        text.AppendLine().AppendLine(AppStrings.CommandLine_Examples);
        foreach (var example in Examples)
        {
            text.Append("  ").AppendLine(example);
        }

        return text.ToString();
    }

    internal static bool TryWriteOutput(RegistryLaunchMode mode)
    {
        using var console = new CommandLineConsole();
        if (console.Output == TextWriter.Null)
        {
            return false;
        }

        console.Output.Write(mode == RegistryLaunchMode.Version ? ApplicationVersion.Number + Environment.NewLine : FormatHelp());
        return true;
    }
}
