// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Registry;

namespace JPSoftworks.Regedit.Models.Files;

public sealed partial record RegistryFilePreviewRow(
    string Operation,
    string Name,
    string Type,
    string Data,
    int Line,
    RegistryEntry Entry,
    RegistryLocation? TargetKey = null)
{
    public string? PreviousData { get; init; }

    public bool IsDeletion { get; init; }

    public string Glyph => this.IsDeletion && this.Entry.IsKey ? "\uE65B" : this.IsDeletion ? "\uE74D" : this.Entry.Glyph;

    public string DeletionFontFamily => this.IsDeletion && this.Entry.IsKey
        ? "/Assets/Fonts/FluentSystemIcons-Regular.ttf#FluentSystemIcons-Regular"
        : "Segoe Fluent Icons";

    public bool HasNavigationIcon => !this.IsDeletion && this.Entry.HasNavigationIcon;

    public bool HasStringIcon => !this.IsDeletion && this.Entry.HasStringIcon;

    public bool HasLinkIcon => !this.IsDeletion && this.Entry.HasLinkIcon;

    public bool HasBinaryIcon => !this.IsDeletion && this.Entry.HasBinaryIcon;

    public bool HasDataIcon => !this.IsDeletion && this.Entry.HasDataIcon;

    public string ChangeData => this.PreviousData is { } before ? $"{before} → {this.Data}" : this.Data;

    public string Summary => string.Join(" · ", new[] { this.Operation, this.Type, this.ChangeData }.Where(text => text.Length > 0));

    public string AccessibleName => this.Line > 0
        ?
        string.Format(
            AppStrings.RegistryFilePreview_FileRowAccessibleName, this.Operation, this.Name, this.Type, this.ChangeData, this.Line)
        + (this.TargetKey is { } target ? $", {target.Address}" : string.Empty)
        : this.TargetKey is { } key
            ? $"{this.Operation}, {this.Name}, {key.Address}, {this.ChangeData}"
            : $"{this.Operation}, {this.Name}, {this.ChangeData}";

    public override string ToString()
    {
        return this.AccessibleName;
    }
}
