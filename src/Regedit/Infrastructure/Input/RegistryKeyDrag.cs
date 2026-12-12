// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;
using Windows.ApplicationModel.DataTransfer;

namespace JPSoftworks.Regedit.Infrastructure.Input;

internal static class RegistryKeyDrag
{
    internal const string Format = "JPSoftworks.Regedit.RegistryKey";

    internal static void SetKey(DataPackage data, RegistryLocation? key)
    {
        if (key is not null && RegistryProposal.SupportsReadTarget(key))
        {
            data.SetData(Format, (key.View == RegistryView.Registry32 ? "32\n" : "64\n") + key.Path);
        }
    }

    internal static async Task<RegistryLocation?> ReadKeyAsync(DataPackageView data)
    {
        try
        {
            return await data.GetDataAsync(Format) is string { Length: > 3 } key
                ? key[..3] switch
                {
                    "32\n" => RegistryLocation.Parse(key[3..], RegistryView.Registry32),
                    "64\n" => RegistryLocation.Parse(key[3..], RegistryView.Registry64),
                    _ => null
                }
                : null;
        }
        catch (Exception)
        {
            // A drag source can advertise the format without supplying a valid key.
            return null;
        }
    }
}
