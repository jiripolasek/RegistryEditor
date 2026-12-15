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
    public string Name => (this.After ?? this.Before)?.DisplayName ?? CoreStrings.KeyPlaceholder;

    public string Change => this.Kind switch
    {
        RegistryChangeKind.KeyAdded => CoreStrings.KeyAdded,
        RegistryChangeKind.KeyRemoved => CoreStrings.KeyRemoved,
        RegistryChangeKind.ValueAdded => CoreStrings.ValueAdded,
        RegistryChangeKind.ValueRemoved => CoreStrings.ValueRemoved,
        _ => this.Before!.Type != this.After!.Type ? CoreStrings.TypeChanged : CoreStrings.DataChanged
    };

    public string Types => this.Before?.TypeName == this.After?.TypeName
        ? this.Before?.TypeName ?? CoreStrings.Key
        : $"{this.Before?.TypeName ?? CoreStrings.Absent} → {this.After?.TypeName ?? CoreStrings.Absent}";

    public string BeforeText => Describe(this.Before, this.Kind == RegistryChangeKind.KeyRemoved);

    public string AfterText => Describe(this.After, this.Kind == RegistryChangeKind.KeyAdded);

    public override string ToString()
    {
        return $"{this.Change}: {this.Name}, {this.Location.Address}, {this.Types}";
    }

    private static string Describe(RegistryValue? value, bool key)
    {
        return value is not null ? value.DisplayData : key ? CoreStrings.KeyExists : CoreStrings.Absent;
    }
}
