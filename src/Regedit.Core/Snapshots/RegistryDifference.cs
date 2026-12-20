// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Core.Snapshots;

public sealed record RegistryDifference(
    RegistryLocation Location,
    RegistryChangeKind Kind,
    RegistryValue? Before = null,
    RegistryValue? After = null)
{
    public string Name => (this.After ?? this.Before)?.DisplayName ?? CoreStrings.SnapshotChange_KeyPlaceholder;

    public string Change => this.Kind switch
    {
        RegistryChangeKind.KeyAdded => CoreStrings.SnapshotChange_KeyAdded,
        RegistryChangeKind.KeyRemoved => CoreStrings.SnapshotChange_KeyRemoved,
        RegistryChangeKind.ValueAdded => CoreStrings.SnapshotChange_ValueAdded,
        RegistryChangeKind.ValueRemoved => CoreStrings.SnapshotChange_ValueRemoved,
        _ => this.Before!.Type != this.After!.Type ? CoreStrings.SnapshotChange_TypeChanged : CoreStrings.SnapshotChange_DataChanged
    };

    public string Types => this.Before?.TypeName == this.After?.TypeName
        ? this.Before?.TypeName ?? CoreStrings.SnapshotChange_Key
        : $"{this.Before?.TypeName ?? CoreStrings.SnapshotChange_Absent} → {this.After?.TypeName ?? CoreStrings.SnapshotChange_Absent}";

    public string BeforeText => Describe(this.Before, this.Kind == RegistryChangeKind.KeyRemoved);

    public string AfterText => Describe(this.After, this.Kind == RegistryChangeKind.KeyAdded);

    public override string ToString()
    {
        return $"{this.Change}: {this.Name}, {this.Location.Address}, {this.Types}";
    }

    private static string Describe(RegistryValue? value, bool key)
    {
        return value is not null ? value.DisplayData : key ? CoreStrings.SnapshotChange_KeyExists : CoreStrings.SnapshotChange_Absent;
    }
}
