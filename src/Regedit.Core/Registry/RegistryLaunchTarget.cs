// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Search;

namespace JPSoftworks.Regedit.Core.Registry;

public enum RegistryLaunchAction
{
    Browse,
    Inspect,
    Search,
    Watch,
    Usage
}

// A null name opens the key alone. An empty name selects its unnamed default value.
public sealed record RegistryLaunchTarget(
    RegistryLocation Location,
    string? ValueName = null,
    RegistryLaunchAction Action = RegistryLaunchAction.Browse,
    SavedSearch? Search = null);
