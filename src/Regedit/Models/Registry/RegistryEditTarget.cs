// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Models.Registry;

internal sealed record RegistryEditTarget(RegistryLocation Location, string? ValueName = null)
{
    internal string Description => this.Location.Address
                                   + (this.ValueName is null
                                       ? string.Empty
                                       : string.Format(
                                           AppStrings.ValueFormat,
                                           (this.ValueName.Length == 0 ? AppStrings.DefaultValueName : this.ValueName)))
                                   + (this.Location.View == RegistryView.Registry32
                                       ? AppStrings.RegistryEditTarget32BitRegistryView
                                       : AppStrings.RegistryEditTarget64BitRegistryView);
}
