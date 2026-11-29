// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Core.Search;

public sealed record RegistrySearchMatch(
    RegistryLocation Location,
    string? ValueName,
    RegistryValue? Value,
    string Fields,
    string MatchedText)
{
    public DateTimeOffset? KeyLastModifiedUtc { get; init; }

    public RegistrySearchValuePreview? ValuePreview { get; init; }

    public RegistryValueType? AnomalousValueType { get; init; }

    public EmbeddedNulKey? MalformedKey { get; init; }

    public bool IsAnomaly => this.AnomalousValueType is not null || this.MalformedKey is not null;

    internal static RegistrySearchMatch ForEmbeddedNulKey(RegistryLocation scope, EmbeddedNulKey key)
    {
        return new RegistrySearchMatch(scope, null, null, "Key anomaly", "Embedded NUL in key name.") { MalformedKey = key };
    }
}

public sealed class RegistrySearchValuePreview
{
    private const int RawPreviewLimit = 128;
    private readonly byte[] _prefix;
    private readonly int _displayByteCount;

    public RegistryValueType Type { get; }

    public int DataLength { get; }

    public string DisplayText => RegistryValue.FormatDisplayPreview(this.Type, this._prefix, this.DataLength, this._displayByteCount);

    public ReadOnlySpan<byte> RawBytes => this._prefix.AsSpan(0, Math.Min(this._prefix.Length, RawPreviewLimit));

    internal RegistrySearchValuePreview(RegistryValue value)
    {
        this.Type = value.Type;
        this.DataLength = value.Data.Length;
        this._displayByteCount = RegistryValue.GetDisplayPreviewByteCount(value.Type, value.Data);
        var byteCount = Math.Max(this._displayByteCount, Math.Min(this.DataLength, RawPreviewLimit));
        this._prefix = value.Data.AsSpan(0, byteCount).ToArray();
    }
}
