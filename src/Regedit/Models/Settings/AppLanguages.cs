// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;

namespace JPSoftworks.Regedit.Models.Settings;

internal static class AppLanguages
{
    internal static readonly CultureInfo[] Supported = [CultureInfo.GetCultureInfo("en-US")];

    internal static CultureInfo? Find(string? name) =>
        Supported.FirstOrDefault(culture => string.Equals(culture.Name, name, StringComparison.OrdinalIgnoreCase));

    internal static void ApplyOverride(string? name)
    {
        if (Find(name) is { } culture)
        {
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
    }
}
