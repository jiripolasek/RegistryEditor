// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Text;
using JPSoftworks.Regedit.Core.Registry;
using Windows.Win32;
using Windows.Win32.System.Console;

namespace JPSoftworks.Regedit.Services;

internal sealed record CommandLineOption(string Syntax, string Description);

internal static class CommandLineInfo
{
    internal const string Usage = "regedit2.exe [--new-tab | --new-window] <path> [options] [--tab ...]";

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
        new("--help, -h, /?", AppStrings.CommandLine_Title),
        new("--version, -v", AppStrings.CommandLine_Version)
    ];

    internal static string[] Examples =>
    [
        @"regedit2.exe --new-tab HKCU\Environment --value TEMP",
        @"regedit2.exe HKLM\Software --32 --tab HKLM\Software --64",
        "regedit2.exe HKCU\\Software --search \"proxy match:names\"",
        "regedit2.exe --preview changes.reg",
        "regedit2.exe --workspace \"Windows Explorer\""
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

    internal static unsafe bool TryWriteOutput(RegistryLaunchMode mode)
    {
        var text = mode == RegistryLaunchMode.Version ? ApplicationVersion.Number + Environment.NewLine : FormatHelp();

        // Attaching can replace inherited handles. Honor a file or pipe first.
        if (Console.IsOutputRedirected)
        {
            using var output = Console.OpenStandardOutput();
            if (output != Stream.Null)
            {
                output.Write(Encoding.UTF8.GetBytes(text));
                return true;
            }
        }

        // A Windows GUI process does not automatically share its parent's console.
        var attached = PInvoke.AttachConsole(PInvoke.ATTACH_PARENT_PROCESS);
        try
        {
            var handle = PInvoke.GetStdHandle(STD_HANDLE.STD_OUTPUT_HANDLE);
            CONSOLE_MODE consoleMode;
            if (!PInvoke.GetConsoleMode(handle, &consoleMode))
            {
                return false;
            }

            fixed (char* buffer = text)
            {
                uint written;
                if (!PInvoke.WriteConsole(handle, buffer, (uint)text.Length, &written, null))
                {
                    throw new IOException(Marshal.GetLastPInvokeErrorMessage());
                }
            }

            return true;
        }
        finally
        {
            if (attached)
            {
                PInvoke.FreeConsole();
            }
        }
    }
}
