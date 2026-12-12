// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace JPSoftworks.Regedit.Core.Registry;

internal static partial class RegistryNative
{
    internal const int ErrorKeyDeleted = 1018;

    [LibraryImport("ntdll.dll")]
    internal static partial int NtQueryKey(
        SafeRegistryHandle key,
        int informationClass,
        [Out] byte[]? information,
        int length,
        out int required);

    internal static bool IsSymbolicLink(SafeRegistryHandle key)
    {
        const int keyFlagsInformation = 5;
        const uint linkFlag = 0x02;
        var information = new byte[3 * sizeof(uint)];
        var status = NtQueryKey(key, keyFlagsInformation, information, information.Length, out var length);
        if (status != 0 || length != information.Length)
        {
            throw new IOException($"Could not verify the registry key type (NTSTATUS 0x{status:X8}).");
        }

        // KEY_FLAGS_INFORMATION stores KeyFlags after UserFlags.
        return (BitConverter.ToUInt32(information, sizeof(uint)) & linkFlag) != 0;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtOpenKeyEx(out SafeRegistryHandle key, uint access, ObjectAttributes* attributes, uint options);

    internal static unsafe int OpenCountedKey(SafeRegistryHandle parent, string name, uint options, uint access, out SafeRegistryHandle key)
    {
        var retained = false;
        try
        {
            parent.DangerousAddRef(ref retained);
            fixed (char* buffer = name)
            {
                var bytes = checked((ushort)(name.Length * sizeof(char)));
                var counted = new UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = buffer };
                var attributes = new ObjectAttributes
                {
                    Length = (uint)sizeof(ObjectAttributes),
                    RootDirectory = parent.DangerousGetHandle(),
                    ObjectName = &counted,
                    Attributes = 0x40 // OBJ_CASE_INSENSITIVE
                };
                return NtOpenKeyEx(out key, access, &attributes, options);
            }
        }
        finally
        {
            if (retained)
            {
                parent.DangerousRelease();
            }
        }
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegNotifyChangeKeyValue")]
    internal static partial int NotifyChange(SafeRegistryHandle key, int subtree, uint filter, SafeWaitHandle signal, int asynchronous);

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int OpenKey(SafeRegistryHandle key, string name, uint options, uint access, out SafeRegistryHandle result);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryInfoKeyW")]
    internal static partial int QueryInfoKey(
        SafeRegistryHandle key,
        nint keyClass,
        nint classLength,
        nint reserved,
        out uint subKeys,
        nint maxSubKeyLength,
        nint maxClassLength,
        out uint values,
        nint maxValueNameLength,
        nint maxValueLength,
        nint securityDescriptorSize,
        out long lastWrite);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int QueryValue(
        SafeRegistryHandle key,
        string name,
        nint reserved,
        out uint type,
        [Out] byte[]? data,
        ref uint size);

    [LibraryImport("advapi32.dll", EntryPoint = "RegEnumKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int EnumKey(
        SafeRegistryHandle key,
        uint index,
        [Out] char[] name,
        ref uint length,
        nint reserved,
        nint keyClass,
        nint classLength,
        nint lastWrite);

    [LibraryImport("advapi32.dll", EntryPoint = "RegEnumValueW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int EnumValue(
        SafeRegistryHandle key,
        uint index,
        [Out] char[] name,
        ref uint length,
        nint reserved,
        nint type,
        nint data,
        nint dataLength);

    [LibraryImport("advapi32.dll", EntryPoint = "RegEnumValueW")]
    internal static partial int EnumValueSize(
        SafeRegistryHandle key,
        uint index,
        [Out] char[] name,
        ref uint length,
        nint reserved,
        nint type,
        nint data,
        out uint dataLength);

    [LibraryImport("advapi32.dll", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SetValue(SafeRegistryHandle key, string name, uint reserved, uint type, byte[] data, uint size);

    [LibraryImport("advapi32.dll", EntryPoint = "RegRenameKey", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int RenameKey(SafeRegistryHandle key, string? oldName, string newName);

    [LibraryImport("advapi32.dll", EntryPoint = "RegCreateKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int CreateKey(
        SafeRegistryHandle key,
        string name,
        uint reserved,
        nint keyClass,
        uint options,
        uint access,
        nint attributes,
        out SafeRegistryHandle result,
        out uint disposition);

    [LibraryImport("advapi32.dll", EntryPoint = "RegCopyTreeW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int CopyTree(SafeRegistryHandle source, string? subKey, SafeRegistryHandle destination);

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }
}
