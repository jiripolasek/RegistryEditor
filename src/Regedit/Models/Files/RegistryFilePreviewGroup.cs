// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Models.Files;

public sealed partial class RegistryFilePreviewGroup(RegistryLocation key) : List<RegistryFilePreviewRow>
{
    public RegistryLocation Key { get; } = key;

    internal static List<RegistryFilePreviewGroup> GroupByKey(IReadOnlyList<RegistryFilePreviewRow> rows)
    {
        // A later return to a key starts a new group so the preview stays in apply order.
        List<RegistryFilePreviewGroup> groups = [];
        RegistryFilePreviewGroup? current = null;
        foreach (var row in rows)
        {
            if (current is null || !current.Key.IsSameLocation(row.TargetKey))
            {
                current = new(row.TargetKey!);
                groups.Add(current);
            }

            current.Add(row);
        }

        return groups;
    }

    public override string ToString() => this.Key.Address;
}
