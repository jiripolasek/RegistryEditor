// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Core.Registry;

// A null name opens the key alone. An empty name selects its unnamed default value.
public sealed record RegistryLaunchTarget(RegistryLocation Location, string? ValueName = null, bool Inspect = false);
