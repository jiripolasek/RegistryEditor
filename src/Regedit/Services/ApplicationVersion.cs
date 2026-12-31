// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Reflection;

namespace JPSoftworks.Regedit.Services;

internal static class ApplicationVersion
{
    internal static string Number { get; } = ReadVersion();

    internal static string Label => string.Format(AppStrings.About_VersionFormat, Number);

    private static string ReadVersion()
    {
        var assembly = typeof(ApplicationVersion).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version?.Split('+')[0] ?? assembly.GetName().Version!.ToString(3);
    }
}
