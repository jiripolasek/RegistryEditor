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
                                           AppStrings.RegistryEditDialog_ValueFormat,
                                           (this.ValueName.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : this.ValueName)))
                                   + (this.Location.View == RegistryView.Registry32
                                       ? AppStrings.RegistryView_EditTarget32Bit
                                       : AppStrings.RegistryView_EditTarget64Bit);
}
