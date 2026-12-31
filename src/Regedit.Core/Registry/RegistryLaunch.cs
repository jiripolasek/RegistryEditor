// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Diagnostics;
using System.Text;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Workspaces;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Core.Registry;

public static partial class RegistryLaunch
{
    public const string Scheme = "regedit2";
    public const string ClipboardOption = "--clipboard";
    public const string ProtocolOption = "--open-link";

    public static ProcessStartInfo CreateElevationStartInfo(string executable, RegistryLocation location)
    {
        RegistryWorkspace.ValidateLocation(location, true);
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(location.Address);
        if (location.View == RegistryView.Registry32)
        {
            start.ArgumentList.Add("--32");
        }

        return start;
    }

    public static RegistryLaunchTarget[] ParseArguments(ReadOnlySpan<string> arguments) => ParseArguments(arguments, out _);

    public static string ParseClipboardAddress(string? text)
    {
        var address = text?.TrimStart().TrimEnd('\r', '\n');
        if (string.IsNullOrEmpty(address) || address.AsSpan().ContainsAny('\r', '\n', '\0'))
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidClipboard);
        }

        // Validate the clipboard as a single address. It must never supply a command or option.
        try
        {
            ParseAddress(address, RegistryView.Registry64);
            return address;
        }
        catch (ArgumentException)
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidClipboard);
        }
    }

    // Resolve once in the launching process, before any handoff to an existing window.
    public static RegistryLaunchTarget[] ParseClipboardArguments(
        string[] arguments, string? text, out RegistryLaunchMode mode, out string[] resolved)
    {
        var address = ParseClipboardAddress(text);
        var targets = ParseArguments(arguments, out mode, address);
        // Only address tokens can be --clipboard after the parser has validated all option operands.
        resolved = (string[])arguments.Clone();
        resolved.AsSpan().Replace(ClipboardOption, address);
        return targets;
    }

    public static RegistryLaunchTarget[] ParseArguments(ReadOnlySpan<string> arguments, out RegistryLaunchMode mode) =>
        ParseArguments(arguments, out mode, null);

    private static RegistryLaunchTarget[] ParseArguments(
        ReadOnlySpan<string> arguments, out RegistryLaunchMode mode, string? clipboardAddress)
    {
        mode = arguments switch
        {
            ["--help" or "-h" or "/?"] => RegistryLaunchMode.Help,
            ["--version" or "-v"] => RegistryLaunchMode.Version,
            ["--new-tab"] => RegistryLaunchMode.NewTab,
            ["--new-window"] => RegistryLaunchMode.NewWindow,
            _ => RegistryLaunchMode.Default
        };
        if (mode != RegistryLaunchMode.Default || arguments.IsEmpty)
        {
            return [];
        }

        if (arguments is [ProtocolOption, ..])
        {
            return arguments is [_, var uri] ? [ParseUri(uri)] : throw new ArgumentException(CoreStrings.RegistryLink_InvalidSyntax);
        }

        const string separator = "--tab";
        var targets = new RegistryLaunchTarget[arguments.Count(separator) + 1];
        var tabIndex = 0;
        foreach (var range in arguments.Split(separator))
        {
            targets[tabIndex++] = ParseTab(arguments[range], targets.Length == 1, ref mode, clipboardAddress);
        }

        if (mode == RegistryLaunchMode.NewTab && targets is [RegistryFilePreviewLaunch or RegistryWorkspaceLaunch])
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidWindowMode);
        }

        return targets;
    }

    private static RegistryLaunchTarget ParseTab(
        ReadOnlySpan<string> arguments, bool standalone, ref RegistryLaunchMode mode, string? clipboardAddress)
    {
        string? address = null;
        string? valueName = null;
        var action = RegistryLaunchAction.Browse;
        string? query = null;
        string? previewFile = null;
        string? workspace = null;
        RegistryView? view = null;
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (argument is "--new-tab" or "--new-window")
            {
                if (mode != RegistryLaunchMode.Default)
                {
                    throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidWindowMode);
                }

                mode = argument == "--new-tab" ? RegistryLaunchMode.NewTab : RegistryLaunchMode.NewWindow;
            }
            else if (argument is "--32" or "--64")
            {
                var requested = argument == "--32" ? RegistryView.Registry32 : RegistryView.Registry64;
                if (view is not null && view != requested)
                {
                    throw new ArgumentException(CoreStrings.RegistryLaunch_ConflictingViews);
                }

                view = requested;
            }
            else if (argument is "--value" or "--default" or "--inspect"
                     || argument.StartsWith("--value=", StringComparison.Ordinal)
                     || argument.StartsWith("--inspect=", StringComparison.Ordinal))
            {
                if (valueName is not null)
                {
                    throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidValueSelection);
                }

                if (argument.StartsWith("--inspect", StringComparison.Ordinal))
                {
                    SetAction(RegistryLaunchAction.Inspect);
                }

                valueName = ParseValueName(arguments, ref index);
            }
            else if (argument == "--workspace" || argument.StartsWith("--workspace=", StringComparison.Ordinal))
            {
                if (!standalone || workspace is not null)
                {
                    throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidWorkspace);
                }

                workspace = ReadOptionValue(arguments, ref index, CoreStrings.RegistryLaunch_InvalidWorkspace).Trim();
            }
            else if (argument == "--preview" || argument.StartsWith("--preview=", StringComparison.Ordinal))
            {
                if (!standalone || previewFile is not null)
                {
                    throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidPreview);
                }

                previewFile = ReadOptionValue(arguments, ref index, CoreStrings.RegistryLaunch_InvalidPreview);
            }
            else if (argument == "--search" || argument.StartsWith("--search=", StringComparison.Ordinal))
            {
                SetAction(RegistryLaunchAction.Search);
                query = ReadOptionValue(arguments, ref index, CoreStrings.SearchValidation_MissingCriteria);
            }
            else if (argument == "--find-dialog")
            {
                SetAction(RegistryLaunchAction.FindDialog);
            }
            else if (argument == "--anomalies")
            {
                SetAction(RegistryLaunchAction.Search);
                query = SearchQueryText.AnomaliesQuery;
            }
            else if (argument == "--watch")
            {
                SetAction(RegistryLaunchAction.Watch);
            }
            else if (argument == "--usage")
            {
                SetAction(RegistryLaunchAction.Usage);
            }
            else if (argument is "--help" or "-h" or "/?" or "--version" or "-v")
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_StandaloneInfo);
            }
            else if (argument.StartsWith("--", StringComparison.Ordinal) && argument != ClipboardOption)
            {
                throw new ArgumentException(string.Format(CoreStrings.RegistryLaunch_UnknownOption, argument));
            }
            else if (address is not null)
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_TabPathRequired);
            }
            else
            {
                address = argument == ClipboardOption
                    ? clipboardAddress ?? throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidClipboard)
                    : argument;
            }
        }

        if (workspace is not null)
        {
            if (view is not null || address is not null || valueName is not null || previewFile is not null
                || action != RegistryLaunchAction.Browse)
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidWorkspace);
            }

            return new RegistryWorkspaceLaunch(workspace);
        }

        var defaultView = view ?? RegistryView.Registry64;
        if (previewFile is not null)
        {
            if (address is not null || valueName is not null || action != RegistryLaunchAction.Browse
                || !string.Equals(Path.GetExtension(previewFile), ".reg", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidPreview);
            }

            try
            {
                return new RegistryFilePreviewLaunch(Path.GetFullPath(previewFile), defaultView);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException)
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidPreview, ex);
            }
        }

        if (address is null && action == RegistryLaunchAction.FindDialog)
        {
            address = "Computer";
        }

        if (address is null)
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_TabPathRequired);
        }

        var target = ParseAddress(address, defaultView);
        if (valueName is not null && target.ValueName is not null)
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidValueSelection);
        }

        valueName ??= target.ValueName;
        if (valueName is not null && action is RegistryLaunchAction.Search or RegistryLaunchAction.FindDialog or RegistryLaunchAction.Usage)
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_ConflictingActions);
        }

        if (target.Location.IsComputer && (valueName is not null || action is RegistryLaunchAction.Watch or RegistryLaunchAction.Usage))
        {
            throw new ArgumentException(CoreStrings.RegistryLocation_HiveOrKeyRequired);
        }

        if (action == RegistryLaunchAction.Watch && target.Location.Machine is not null)
        {
            throw new ArgumentException(CoreStrings.RegistryWatch_LocalOnly);
        }

        SavedSearch? search = null;
        if (query is not null)
        {
            search = SavedSearch.FromQuery(target.Location, query);
            RegistrySearch.Validate(search);
        }

        return new RegistryLaunchTarget(target.Location, valueName, action, search);

        void SetAction(RegistryLaunchAction requested)
        {
            if (action != RegistryLaunchAction.Browse)
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_ConflictingActions);
            }

            action = requested;
        }
    }

    private static RegistryLaunchTarget ParseAddress(string address, RegistryView view) =>
        address.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)
            ? ParseUri(address, view)
            : new RegistryLaunchTarget(RegistryLocation.Parse(address, view));

    private static string ReadOptionValue(ReadOnlySpan<string> arguments, ref int index, string error)
    {
        var option = arguments[index];
        var equals = option.IndexOf('=');
        if (equals < 0 && (++index == arguments.Length || arguments[index].StartsWith("--", StringComparison.Ordinal)))
        {
            throw new ArgumentException(error);
        }

        var value = equals < 0 ? arguments[index] : option[(equals + 1)..];
        return string.IsNullOrWhiteSpace(value) || value.Contains('\0') ? throw new ArgumentException(error) : value;
    }

    private static string ParseValueName(ReadOnlySpan<string> arguments, ref int index)
    {
        var option = arguments[index];
        if (option == "--default")
        {
            return string.Empty;
        }

        string name;
        if (option is "--value" or "--inspect")
        {
            index++;
            if (option == "--inspect" && index < arguments.Length && arguments[index] == "--default")
            {
                return string.Empty;
            }

            if (index == arguments.Length || arguments[index].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidValueSelection);
            }

            name = arguments[index];
        }
        else
        {
            name = option[(option.IndexOf('=') + 1)..];
        }

        if (name.Length == 0)
        {
            throw new ArgumentException(CoreStrings.RegistryLaunch_InvalidValueSelection);
        }

        RegistryService.ValidateValueName(name);
        return name;
    }

    public static bool CanFormatUri(RegistryLocation? location, string? valueName = null)
    {
        return location is { Machine: null, IsComputer: false }
               && (valueName is null || RegistryService.IsValidValueName(valueName));
    }

    public static string? FormatUri(RegistryLocation location, string? valueName = null)
    {
        if (!CanFormatUri(location, valueName))
        {
            return null;
        }

        RegistryWorkspace.ValidateLocation(location);
        var root = RegistryLocation.Roots.First(root => root.Hive == location.Hive);
        var link = new StringBuilder(Scheme + "://").Append(root.Alias);
        if (location.SubKey.Length > 0)
        {
            foreach (var name in location.SubKey.Split('\\'))
            {
                link.Append('/').Append(Uri.EscapeDataString(name));
            }
        }

        link.Append(location.View == RegistryView.Registry32 ? "?view=32" : "?view=64");
        if (valueName is not null)
        {
            link.Append("&value=").Append(Uri.EscapeDataString(valueName));
        }

        return link.ToString();
    }

    public static RegistryLaunchTarget ParseUri(string uri, RegistryView view = RegistryView.Registry64)
    {
        const string prefix = Scheme + "://";
        if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(CoreStrings.RegistryLink_InvalidSyntax);
        }

        var path = uri[prefix.Length..];
        if (path.Contains('#'))
        {
            throw new ArgumentException(CoreStrings.RegistryLink_EncodeHash);
        }

        string? valueName = null;
        var query = path.IndexOf('?');
        if (query >= 0)
        {
            RegistryView? linkView = null;
            foreach (var option in path[(query + 1)..].Split('&'))
            {
                if (linkView is null && option is "view=32" or "view=64")
                {
                    linkView = option == "view=32" ? RegistryView.Registry32 : RegistryView.Registry64;
                }
                else if (valueName is null && option.StartsWith("value=", StringComparison.Ordinal))
                {
                    // An empty value selects the unnamed row. Decode only after splitting the options.
                    valueName = DecodeSegment(option["value=".Length..]);
                    RegistryService.ValidateValueName(valueName);
                }
                else
                {
                    throw new ArgumentException(CoreStrings.RegistryLink_UnsupportedOptions);
                }
            }

            view = linkView ?? view;
            path = path[..query];
        }

        // Decode each key after splitting so escaped slashes remain part of its name.
        var parts = path.Replace('\\', '/').TrimEnd('/').Split('/');
        var root = DecodeSegment(parts[0]);
        if (!root.Equals("Computer", StringComparison.OrdinalIgnoreCase)
            && !RegistryLocation.Roots.Any(hive =>
                hive.Name.Equals(root, StringComparison.OrdinalIgnoreCase) || hive.Alias.Equals(root, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(CoreStrings.RegistryLink_InvalidRoot);
        }

        var location = RegistryLocation.Parse(root, view);
        foreach (var part in parts.Skip(1))
        {
            if (location.IsComputer)
            {
                throw new ArgumentException(CoreStrings.RegistryLink_InvalidSyntax);
            }

            location = location.Child(DecodeSegment(part));
        }

        if (location.IsComputer && valueName is not null)
        {
            throw new ArgumentException(CoreStrings.RegistryLocation_HiveOrKeyRequired);
        }

        return new RegistryLaunchTarget(location, valueName);
    }

    private static string DecodeSegment(string segment)
    {
        for (var index = 0; index < segment.Length; index++)
        {
            if (segment[index] != '%')
            {
                continue;
            }

            if (index + 2 >= segment.Length || !Uri.IsHexDigit(segment[index + 1]) || !Uri.IsHexDigit(segment[index + 2]))
            {
                throw new ArgumentException(CoreStrings.RegistryLink_InvalidPercentEncoding);
            }

            index += 2;
        }

        return Uri.UnescapeDataString(segment);
    }
}
