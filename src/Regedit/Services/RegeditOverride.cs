// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;

namespace JPSoftworks.Regedit.Services;

internal enum RegeditOverrideTarget
{
    OtherApp,
    Unknown,
    ModernRegistryEditor
}

internal sealed record RegeditOverride(RegeditOverrideTarget Target, string Id)
{
    internal static RegeditOverride FromCommand(string command, string scope, string?[] editorPaths)
    {
        var target = IdentifyTarget(command.Trim(), editorPaths);
        // Keep command lines and their arguments out of the user's settings.
        return new(target, Fingerprint($"{target}\0{scope.ToUpperInvariant()}\0{command.Trim()}"));
    }

    internal static RegeditOverride? Combine(List<RegeditOverride> matches)
    {
        if (matches.Count <= 1)
        {
            return matches.FirstOrDefault();
        }

        // A single notice covers both Windows editor paths. Give compatibility warnings priority.
        var target = matches.Max(match => match.Target);
        var ids = matches.Select(match => match.Id).Order(StringComparer.Ordinal);
        return new(target, Fingerprint(string.Concat(ids)));
    }

    private static string Fingerprint(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static RegeditOverrideTarget IdentifyTarget(string command, string?[] editorPaths)
    {
        // Inspect only the executable token. Never launch the command or probe a path from the registry.
        string executable;
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end < 0 || (end + 1 < command.Length && !char.IsWhiteSpace(command[end + 1])))
            {
                return RegeditOverrideTarget.Unknown;
            }

            executable = command[1..end];
        }
        else
        {
            var end = command.IndexOfAny([' ', '\t']);
            executable = end < 0 ? command : command[..end];
        }

        if (!Path.IsPathFullyQualified(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || executable.IndexOfAny(['"', '%', '*', '?', '<', '>', '|']) >= 0)
        {
            return RegeditOverrideTarget.Unknown;
        }

        if (editorPaths.Contains(executable, StringComparer.OrdinalIgnoreCase))
        {
            return RegeditOverrideTarget.ModernRegistryEditor;
        }

        return Path.GetFileName(executable).Equals("regedit2.exe", StringComparison.OrdinalIgnoreCase)
            ? RegeditOverrideTarget.Unknown
            : RegeditOverrideTarget.OtherApp;
    }
}
