// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Search;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Core.Registry;

public enum RegistryLaunchMode
{
    Default,
    NewWindow,
    NewTab,
    Help,
    Version
}

public enum RegistryLaunchAction
{
    Browse,
    Inspect,
    Search,
    Watch,
    Usage,
    FindDialog
}

// A null name opens the key alone. An empty name selects its unnamed default value.
public record RegistryLaunchTarget(
    RegistryLocation Location,
    string? ValueName = null,
    RegistryLaunchAction Action = RegistryLaunchAction.Browse,
    SavedSearch? Search = null);

// The preview needs an owner window. Open it at Computer without restoring the previous session.
public sealed record RegistryFilePreviewLaunch(string File, RegistryView View)
    : RegistryLaunchTarget(new RegistryLocation(View: View));

public sealed record RegistryWorkspaceLaunch(string Name) : RegistryLaunchTarget(new RegistryLocation());
