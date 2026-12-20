// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;


namespace JPSoftworks.Regedit.Models.Tools;

public sealed record ToolComparison(
    string Name,
    string Before,
    string After,
    string? BeforeLabel = null,
    string? AfterLabel = null,
    RegistryValue? BeforeValue = null,
    RegistryValue? AfterValue = null)
{
    public string BeforeLabel { get; init; } = BeforeLabel ?? AppStrings.SnapshotComparison_Before;

    public string AfterLabel { get; init; } = AfterLabel ?? AppStrings.SnapshotComparison_After;

    public string DescribeByteDifference()
    {
        if (this.BeforeValue is null && this.AfterValue is null)
        {
            return AppStrings.ValueComparison_NoValueData;
        }

        ReadOnlySpan<byte> before = this.BeforeValue?.Data;
        ReadOnlySpan<byte> after = this.AfterValue?.Data;
        var offset = before.CommonPrefixLength(after);
        if (this.BeforeValue is not null && this.AfterValue is not null && offset == before.Length && offset == after.Length)
        {
            return AppStrings.ValueComparison_RawByteDataIsIdentical;
        }

        if (offset == before.Length && offset == after.Length)
        {
            return this.BeforeValue is null ? AppStrings.ValueComparison_EmptyValueAdded : AppStrings.ValueComparison_EmptyValueRemoved;
        }

        static string BytesAt(RegistryValue? value, int index)
        {
            if (value is null)
            {
                return AppStrings.ToolComparison_ValueAbsent;
            }

            if (index == value.Data.Length)
            {
                return AppStrings.ValueComparison_EndOfValue;
            }

            return BitConverter.ToString(value.Data, index, Math.Min(16, value.Data.Length - index)).Replace('-', ' ');
        }

        return string.Format(
            AppStrings.ValueComparison_FirstByteDifference, offset, offset, BytesAt(this.BeforeValue, offset),
            BytesAt(this.AfterValue, offset));
    }
}
