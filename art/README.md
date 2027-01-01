# Artwork

- [logo.svg](logo.svg): editable vector source for the teal registry cube pyramid, on a transparent 512 by 512 canvas.
- [logo.png](logo.png): transparent 1024 by 1024 bitmap exported from the SVG.
- [logo.ico](logo.ico): Windows icon with 16, 20, 24, 32, 40, 48, 64, 96, 128, and 256 pixel frames.
- [logo-compact.svg](logo-compact.svg) recreates the compact design used in the title bar and the 16 through 64 pixel frames of [AppIcon.ico](../src/Regedit/Assets/AppIcon.ico). The cubes align to the 96-pixel grid used in the README.
- [registry-file.svg](registry-file.svg) is the editable source for [RegistryFile.ico](../src/Regedit/Assets/RegistryFile.ico). Each frame aligns the cubes and paper outline to its pixel grid.
- [screenshot_03.png](screenshot_03.png): the landing-page hero composition with its headline and landscape, using a privacy-reviewed native capture of synthetic Contoso Orion settings and the BatchSize DWORD preview. The app window retains its original pixels and rounded corners.

The project README uses [logo-compact.svg](logo-compact.svg). Runtime and packaging assets live in `src/Regedit/Assets`.

Native AOT publishing embeds both icons in `regedit2.exe` using [Icons.rc](../src/Regedit/Assets/Icons.rc). Keep the app icon first (32512) and the registry file icon at ID 32513, which the installer references as `regedit2.exe,-32513`.
