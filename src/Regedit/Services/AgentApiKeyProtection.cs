// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace JPSoftworks.Regedit.Services;

internal static class AgentApiKeyProtection
{
    internal static string Protect(string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            return Transform(bytes, protect: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static string Unprotect(string protectedKey)
    {
        try
        {
            return Transform(Convert.FromBase64String(protectedKey), protect: false);
        }
        catch (Exception ex) when (ex is FormatException or Win32Exception)
        {
            throw new InvalidOperationException("The saved API key couldn't be read. Replace it in Settings → Agents.", ex);
        }
    }

    private static unsafe string Transform(ReadOnlySpan<byte> bytes, bool protect)
    {
        CRYPT_INTEGER_BLOB output = default;
        const uint flags = PInvoke.CRYPTPROTECT_UI_FORBIDDEN;
        fixed (byte* data = bytes)
        {
            var input = new CRYPT_INTEGER_BLOB { cbData = (uint)bytes.Length, pbData = data };
            if (!(protect
                    ? PInvoke.CryptProtectData(&input, default, null, null, null, flags, &output)
                    : PInvoke.CryptUnprotectData(&input, null, null, null, null, flags, &output)))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        try
        {
            var result = new Span<byte>(output.pbData, checked((int)output.cbData));
            if (protect)
            {
                return Convert.ToBase64String(result);
            }

            try
            {
                return Encoding.UTF8.GetString(result);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(result);
            }
        }
        finally
        {
            _ = PInvoke.LocalFree(new HLOCAL((nint)output.pbData));
        }
    }
}
