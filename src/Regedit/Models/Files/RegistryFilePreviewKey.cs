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
                               RegistryFileKeyChange.Delete => " (Delete)",
                               RegistryFileKeyChange.Recreate => " (Delete, then recreate)",
                               _ => ""
                           });

    public string ChangeSuffix => (this.HasValueEdits ? "  *" : string.Empty) + (this.RenameTo is { } name ? $"  → {name}" : string.Empty);

    public string AccessibleName => this.Label
                                    + (this.HasValueEdits ? ", value edits" : string.Empty)
                                    + (this.RenameTo is { } name ? $", rename to {name}" : string.Empty);

    public string Help => this.Change switch
    {
        RegistryFileKeyChange.Delete => "This file deletes the key, directly or through an ancestor, without recreating it.",
        RegistryFileKeyChange.Recreate =>
            "This file deletes the existing subtree, then recreates this key. Only later instructions restore its contents.",
        _ => this.AccessibleName
    };

    public override string ToString()
    {
        return this.AccessibleName;
    }
}
