// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Import;

namespace JPSoftworks.Regedit.Models.Files;

public sealed partial record RegistryFilePreviewKey(string Name, RegistryFileKeyChange Change)
{
    public bool HasValueEdits { get; init; }

    public string? RenameTo { get; init; }

    public bool IsNormal => this.Change == RegistryFileKeyChange.None;

    public bool IsDeleted => this.Change == RegistryFileKeyChange.Delete;

    public bool IsRecreated => this.Change == RegistryFileKeyChange.Recreate;

    public string Label => this.Name
                           + (this.Change switch
                           {
                               RegistryFileKeyChange.Delete => AppStrings.RegistryFilePreview_DeleteSuffix,
                               RegistryFileKeyChange.Recreate => AppStrings.RegistryFilePreview_RecreateSuffix,
                               _ => ""
                           });

    public string ChangeSuffix => (this.HasValueEdits ? "  *" : string.Empty) + (this.RenameTo is { } name ? $"  → {name}" : string.Empty);

    public string AccessibleName => this.Label
                                    + (this.HasValueEdits ? AppStrings.RegistryFilePreview_ValueEdits : string.Empty)
                                    + (this.RenameTo is { } name
                                        ? string.Format(AppStrings.RegistryFilePreview_RenameTo, name)
                                        : string.Empty);

    public string Help => this.Change switch
    {
        RegistryFileKeyChange.Delete => AppStrings.RegistryFilePreview_DeleteSubtreeDescription,
        RegistryFileKeyChange.Recreate => AppStrings.RegistryFilePreview_RecreateDescription,
        _ => this.AccessibleName
    };

    public override string ToString()
    {
        return this.AccessibleName;
    }
}
