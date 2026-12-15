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
    public string BeforeLabel { get; init; } = BeforeLabel ?? AppStrings.Before;

    public string AfterLabel { get; init; } = AfterLabel ?? AppStrings.After;

    public string DescribeByteDifference()
    {
        if (this.BeforeValue is null && this.AfterValue is null)
        {
            return AppStrings.NoValueData;
        }

        ReadOnlySpan<byte> before = this.BeforeValue?.Data;
        ReadOnlySpan<byte> after = this.AfterValue?.Data;
        var offset = before.CommonPrefixLength(after);
        if (this.BeforeValue is not null && this.AfterValue is not null && offset == before.Length && offset == after.Length)
        {
            return AppStrings.RawByteDataIsIdentical;
        }

        if (offset == before.Length && offset == after.Length)
        {
            return this.BeforeValue is null ? AppStrings.AnEmptyValueWasAdded : AppStrings.AnEmptyValueWasRemoved;
        }

        static string BytesAt(RegistryValue? value, int index)
        {
            if (value is null)
            {
                return AppStrings.ValueAbsent;
            }

            if (index == value.Data.Length)
            {
                return AppStrings.EndOfValue;
            }

            return BitConverter.ToString(value.Data, index, Math.Min(16, value.Data.Length - index)).Replace('-', ' ');
        }

        return string.Format(
            AppStrings.FirstByteDifference, offset, offset, BytesAt(this.BeforeValue, offset), BytesAt(this.AfterValue, offset));
    }
}
