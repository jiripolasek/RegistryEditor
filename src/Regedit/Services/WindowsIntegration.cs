// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed record WindowsIntegration(bool InstalledForAllUsers, Uri DefaultAppsUri)
{
    internal static WindowsIntegration Read() => ForExecutable(
        Environment.ProcessPath, ReadAppPath(Registry.CurrentUser), ReadAppPath(Registry.LocalMachine));

    internal static RegeditOverride? ReadRegeditOverride()
    {
#if REGEDIT_UI_TESTS
        var marker = Path.Combine(Persistence.AppSettings.Folder, "regedit-override");
        return File.Exists(marker)
            ? RegeditOverride.FromCommand(File.ReadAllText(marker), "", [@"C:\Test App\regedit2.exe"])
            : null;
#else
        return ReadRegeditOverride(
            Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\regedit.exe",
            [Environment.ProcessPath, ReadAppPath(Registry.CurrentUser), ReadAppPath(Registry.LocalMachine)]);
#endif
    }

    internal static RegeditOverride? ReadRegeditOverride(RegistryKey root, string subKey, string?[] editorPaths)
    {
        try
        {
            using var image = root.OpenSubKey(subKey);
            if (image is null)
            {
                return null;
            }

            var matches = new List<RegeditOverride>();
            AddMatch(image, "");
            if (image.GetValue("UseFilter") is 1)
            {
                var windowsEditor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe");
                var wowEditor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "regedit.exe");
                foreach (var name in image.GetSubKeyNames())
                {
                    using var filter = image.OpenSubKey(name);
                    if (filter?.GetValue("FilterFullPath") is string path
                        && (path.Equals(windowsEditor, StringComparison.OrdinalIgnoreCase)
                            || path.Equals(wowEditor, StringComparison.OrdinalIgnoreCase)))
                    {
                        AddMatch(filter, path);
                    }
                }
            }

            return RegeditOverride.Combine(matches);

            void AddMatch(RegistryKey key, string scope)
            {
                if (key.GetValue("Debugger", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command
                    && !string.IsNullOrWhiteSpace(command))
                {
                    matches.Add(RegeditOverride.FromCommand(command, scope, editorPaths));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    internal static WindowsIntegration ForExecutable(string? executable, string? userPath, string? machinePath)
    {
        const string page = "ms-settings:defaultapps";
        const string name = "Modern Registry Editor";

        // Both install modes can coexist. Only link to the registration for this executable.
        if (!string.IsNullOrEmpty(executable))
        {
            if (executable.Equals(machinePath, StringComparison.OrdinalIgnoreCase))
            {
                return new(true, new Uri($"{page}?registeredAppMachine={Uri.EscapeDataString(name)}"));
            }

            if (executable.Equals(userPath, StringComparison.OrdinalIgnoreCase))
            {
                return new(false, new Uri($"{page}?registeredAppUser={Uri.EscapeDataString(name)}"));
            }
        }

        return new(false, new Uri(page));
    }

    private static string? ReadAppPath(RegistryKey root)
    {
        try
        {
            using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\regedit2.exe");
            return key?.GetValue(null) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }
}
