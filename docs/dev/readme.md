# Development

Requires Windows 10 version 2004 or later, the .NET 11 SDK, and Windows SDK 10.0.26100. Visual Studio 2026 (18.12 or later) with the WinUI workload is recommended for editing XAML. .NET 11 requires x86-64-v2 instructions on x64 and LSE on ARM64.

From the repository root:

```powershell
.\eng\Run.ps1
.\eng\Run.ps1 -RegistryPath 'HKCU\Software'
dotnet run --project tests/Regedit.Tests
```

Open `JPSoftworks.Regedit.slnx` in Visual Studio for the full solution.

See the [localization glossary and review guide](l10n-glossary.md) when changing app or Core resources.

The standalone hex editor accepts seekable streams and supports host theme overrides. [Hosting, keyboard and accessibility guide](../../src/Regedit/Controls/HexEditor/README.md)

Format C# and XAML with Roslyn, ReSharper cleanup (including Apply file layout), and XAML Styler:

```powershell
.\eng\Format.ps1
.\eng\Format-Modified.ps1
```

`Format-Modified.ps1` selects new untracked files, tracked working-tree changes and staged added, copied, modified or renamed files. New files respect Git ignore rules; deleted files and files under bin, obj, artifacts or TestResults are excluded. It formats working copies without updating the index; stage the resulting formatting afterward. ReSharper still analyzes the solution, but only selected files are rewritten.

Run formatter-selection regressions without installing the formatters:

```powershell
.\eng\tests\Format.Tests.ps1
```

GitHub Actions builds the solution in Release for x64 and runs the default unit test suite on pull requests and pushes to `master`. The suite uses a console runner (`dotnet run --project tests/Regedit.Tests`), not `dotnet test`. UI tests and opt-in registry/native integration tests are excluded from CI.

Development builds include the `regedit2.com` console launcher beside `regedit2.exe` when the MSVC C++ tools for the target architecture are installed. Publishing and the Windows Sandbox `Launch` suite require the launcher.

Build self-contained Native AOT releases for x64 and ARM64 with the MSVC Desktop development with C++ tools installed:

```powershell
.\Build-Release.ps1
```

The script clears `artifacts/release` and creates app and symbol ZIPs for each architecture there. Distribute `Regedit-win-<architecture>.zip`. Keep `Regedit-win-<architecture>-symbols.zip` for debugging. The app uses English as the fallback language.

For Inno Setup installers and production signing, see [Windows installers](../../installer/readme.md).

The default network-registry tests mock authentication and registry access. They do not display credential prompts, contact a server, or require an administrator account. Real Windows logon-token checks are opt-in because local security policies can restrict token creation:

```powershell
dotnet run --project tests/Regedit.Tests -- --suite network-registry-native
```

That native suite uses synthetic credentials without connecting to a server or requiring a configured test account.

## Localization

The neutral language is English (en-US). The build generates the C# class `AppStrings` from [Regedit/Resources/Strings.resx](../../src/Regedit/Resources/Strings.resx) and `CoreStrings` from [Regedit.Core/Resources/Strings.resx](../../src/Regedit.Core/Resources/Strings.resx).

Use `AppStrings.Settings_Title` in C#. In XAML, declare `xmlns:loc="using:JPSoftworks.Regedit.Resources"` and use `Text="{loc:Localize Key=Settings_Title}"`. Keep complete messages together and describe numbered placeholders in the resource comment so translators can reorder them.

Use stable identifiers for comparisons, automation, storage and command syntax. For example, an omnibox item has a `GroupId` for grouping and a `Group` for the displayed heading.

**Settings > General > Appearance > App language** defaults to **Use Windows language**. It uses the Windows display language when supported and falls back to English otherwise. The selector displays native names and saves the culture tag. Once the save succeeds, General and Settings search offer to restart the app. **Later** dismisses the prompt across windows until the next language change.

For each new language, add `Resources/Strings.<culture>.resx` to both projects. Keep the same keys, format placeholders and command syntax as the English catalogs. Register the culture in [AppLanguages.Supported](../../src/Regedit/Models/Settings/AppLanguages.cs) and `SatelliteResourceLanguages` in [Regedit.csproj](../../src/Regedit/Regedit.csproj). If the Windows App SDK uses a different locale for its MUI files, include that locale in [Directory.Build.targets](../../Directory.Build.targets). For example, French uses `fr` for the two catalogs and `fr-FR` for the SDK.

The default test run checks each catalog’s keys and placeholders, verifies fallback and resolves the XAML keys. Native AOT also needs the referenced project's satellites in `IlcSatelliteAssembly`. [Localization.targets](../../src/Localization.targets) adds them from `ReferenceSatellitePaths`.

To check both catalogs in a Native AOT release, extract the x64 Release ZIP and select Spanish in Settings. Verify that **Restart now** and **Later** appear below the language selector. Choose **Restart now** and check that the app reopens with the same registry tabs and the theme heading reads **Tema de la aplicación**. Preview a disposable `.reg` file with an invalid first line and check that the diagnostic in **Problemas** starts with **Se esperaba el encabezado**. This verifies that the native executable loads both the app and Core resources.
