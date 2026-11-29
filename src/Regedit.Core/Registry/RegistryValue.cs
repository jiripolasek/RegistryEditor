// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace JPSoftworks.Regedit.Core.Registry;

public sealed record RegistryValue(string Name, RegistryValueType Type, byte[] Data)
{
    private const int DisplayPreviewLimit = 256;

    public string DisplayName => this.Name.Length == 0 ? "(Default)" : this.Name;

    public string TypeName => FormatType(this.Type);

    public static string FormatType(RegistryValueType type) => type switch
    {
        RegistryValueType.None => "REG_NONE",
        RegistryValueType.String => "REG_SZ",
        RegistryValueType.ExpandString => "REG_EXPAND_SZ",
        RegistryValueType.Binary => "REG_BINARY",
        RegistryValueType.DWord => "REG_DWORD",
        RegistryValueType.DWordBigEndian => "REG_DWORD_BIG_ENDIAN",
        RegistryValueType.Link => "REG_LINK",
        RegistryValueType.MultiString => "REG_MULTI_SZ",
        RegistryValueType.ResourceList => "REG_RESOURCE_LIST",
        RegistryValueType.FullResourceDescriptor => "REG_FULL_RESOURCE_DESCRIPTOR",
        RegistryValueType.ResourceRequirementsList => "REG_RESOURCE_REQUIREMENTS_LIST",
        RegistryValueType.QWord => "REG_QWORD",
        _ => $"REG_TYPE_{(uint)type}"
    };

    public string? GetAnomaly()
    {
        var metadataWarning = GetMetadataAnomaly(this.Type, (uint)this.Data.Length);
        if (metadataWarning is not null || !RequiresStringTerminator(this.Type))
        {
            return metadataWarning;
        }

        ReadOnlySpan<char> text = MemoryMarshal.Cast<byte, char>(this.Data.AsSpan());
        if (this.Type != RegistryValueType.MultiString)
        {
            return text[^1] == '\0' ? null : $"{this.TypeName} is missing its terminating NUL.";
        }

        if (text is ['\0'])
        {
            return null;
        }

        if (!text.EndsWith("\0\0".AsSpan()))
        {
            return "REG_MULTI_SZ is missing its final double NUL.";
        }

        return text.Length > 2 && (text[0] == '\0' || text[..^1].IndexOf("\0\0".AsSpan()) >= 0)
            ? "REG_MULTI_SZ contains data after an empty item."
            : null;
    }

    internal static bool RequiresStringTerminator(RegistryValueType type)
    {
        return type is RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.MultiString;
    }

    internal static string? GetMetadataAnomaly(RegistryValueType type, uint size)
    {
        return type switch
        {
            RegistryValueType.DWord or RegistryValueType.DWordBigEndian when size != 4 =>
                $"{FormatType(type)} requires 4 bytes. Found {size:N0}.",
            RegistryValueType.QWord when size != 8 => $"REG_QWORD requires 8 bytes. Found {size:N0}.",
            _ when !Enum.IsDefined(type) => $"Unknown registry value type ({(uint)type}).",
            _ when RequiresStringTerminator(type) && size % 2 != 0 => $"{FormatType(type)} has an odd byte count ({size:N0}).",
            _ when RequiresStringTerminator(type) && size == 0 => $"{FormatType(type)} is missing its terminating NUL.",
            _ => null
        };
    }

    public string DisplayData => this.Type switch
    {
        RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.Link => Encoding.Unicode.GetString(this.Data)
            .TrimEnd('\0'),
        RegistryValueType.MultiString => string.Join(" · ", Encoding.Unicode.GetString(this.Data).TrimEnd('\0').Split('\0')),
        _ => FormatNonTextData(this.Type, this.Data, this.Data.Length)
    };

    public string DisplayPreview => FormatDisplayPreview(
        this.Type, this.Data, this.Data.Length, GetDisplayPreviewByteCount(this.Type, this.Data));

    internal static int GetDisplayPreviewByteCount(RegistryValueType type, ReadOnlySpan<byte> data)
    {
        // Match TrimEnd without decoding the full string, including malformed odd byte counts.
        return IsText(type)
            ? Math.Min(TrimUtf16Nulls(data).Length, (DisplayPreviewLimit + 1) * sizeof(char))
            : Math.Min(data.Length, DisplayPreviewLimit);
    }

    internal static string FormatDisplayPreview(RegistryValueType type, byte[] bytes, int dataLength, int previewByteCount)
    {
        if (!IsText(type))
        {
            return FormatNonTextData(type, bytes, dataLength);
        }

        var prefix = Encoding.Unicode.GetString(bytes.AsSpan(0, previewByteCount));
        if (type == RegistryValueType.MultiString)
        {
            prefix = prefix.Replace("\0", " · ");
        }

        if (prefix.Length > DisplayPreviewLimit)
        {
            var length = char.IsHighSurrogate(prefix[DisplayPreviewLimit - 1]) ? DisplayPreviewLimit - 1 : DisplayPreviewLimit;
            prefix = prefix[..length] + "…";
        }

        return prefix.ReplaceLineEndings(" ");
    }

    private static bool IsText(RegistryValueType type) =>
        type is RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.Link or RegistryValueType.MultiString;

    private static string FormatNonTextData(RegistryValueType type, byte[] bytes, int dataLength) => type switch
    {
        RegistryValueType.DWord when dataLength == 4 =>
            $"0x{BinaryPrimitives.ReadUInt32LittleEndian(bytes):x8} ({BinaryPrimitives.ReadUInt32LittleEndian(bytes)})",
        RegistryValueType.DWordBigEndian when dataLength == 4 =>
            $"0x{BinaryPrimitives.ReadUInt32BigEndian(bytes):x8} ({BinaryPrimitives.ReadUInt32BigEndian(bytes)})",
        RegistryValueType.QWord when dataLength == 8 =>
            $"0x{BinaryPrimitives.ReadUInt64LittleEndian(bytes):x16} ({BinaryPrimitives.ReadUInt64LittleEndian(bytes)})",
        _ => string.Join(" ", bytes.Take(DisplayPreviewLimit).Select(b => b.ToString("X2"))) +
            (dataLength > DisplayPreviewLimit ? " …" : string.Empty)
    };

    /// <summary>
    /// Removes trailing UTF-16 null characters. Data with an odd byte count is returned unchanged.
    /// </summary>
    public static ReadOnlySpan<byte> TrimUtf16Nulls(ReadOnlySpan<byte> data)
    {
        if (data.Length % 2 != 0)
        {
            return data;
        }

        while (data.Length >= 2 && data[^1] == 0 && data[^2] == 0)
        {
            data = data[..^2];
        }

        return data;
    }

    public bool SameData(RegistryValue? other)
    {
        return other is not null && this.Type == other.Type && this.Data.AsSpan().SequenceEqual(other.Data);
    }

    public string EditText(bool hex, bool binary = false)
    {
        if (binary
            || this.Type is not (RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.DWord
                or RegistryValueType.DWordBigEndian or RegistryValueType.MultiString or RegistryValueType.QWord))
        {
            return Convert.ToHexString(this.Data);
        }

        if (this.Type is RegistryValueType.String or RegistryValueType.ExpandString)
        {
            return Encoding.Unicode.GetString(this.Data).TrimEnd('\0');
        }

        if (this.Type == RegistryValueType.MultiString)
        {
            return Encoding.Unicode.GetString(this.Data).TrimEnd('\0').Replace("\0", "\r\n");
        }

        ulong number = this.Type switch
        {
            RegistryValueType.DWord when this.Data.Length == 4 => BinaryPrimitives.ReadUInt32LittleEndian(this.Data),
            RegistryValueType.DWordBigEndian when this.Data.Length == 4 => BinaryPrimitives.ReadUInt32BigEndian(this.Data),
            RegistryValueType.QWord when this.Data.Length == 8 => BinaryPrimitives.ReadUInt64LittleEndian(this.Data),
            _ => throw new FormatException("This value has a nonstandard size. Use Modify binary data to preserve it.")
        };
        return number.ToString(hex ? "X" : "D", CultureInfo.InvariantCulture);
    }

    public static byte[] ParseData(RegistryValueType type, string text, bool hex = true, bool binary = false)
    {
        if (binary
            || type is not (RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.DWord
                or RegistryValueType.DWordBigEndian or RegistryValueType.MultiString or RegistryValueType.QWord))
        {
            return Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
        }

        if (text.Contains('\0'))
        {
            throw new FormatException("Data cannot contain embedded null characters. Use the binary editor for raw data.");
        }

        if (type is RegistryValueType.String or RegistryValueType.ExpandString)
        {
            return Encoding.Unicode.GetBytes(text + '\0');
        }

        if (type == RegistryValueType.MultiString)
        {
            if (text.Length == 0)
            {
                return [0, 0, 0, 0];
            }

            var lines = text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
            if (lines.Any(line => line.Length == 0))
            {
                throw new FormatException("Multi-string data cannot contain empty lines.");
            }

            return Encoding.Unicode.GetBytes(string.Join('\0', lines) + "\0\0");
        }

        text = text.Trim();
        if (hex && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        var number = ulong.Parse(text, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture);
        var result = new byte[type == RegistryValueType.QWord ? 8 : 4];
        if (type == RegistryValueType.QWord)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(result, number);
        }
        else if (type == RegistryValueType.DWordBigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result, checked((uint)number));
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result, checked((uint)number));
        }

        return result;
    }
}
