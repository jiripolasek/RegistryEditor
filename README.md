# Modern Registry Editor website

An Astro static site with a Fluent-inspired design, responsive layout, and system-aware light/dark appearance with a persistent theme toggle. This `pages` branch has independent history from the desktop app.

## Develop

Requires Node.js 22.23.4 or a newer supported LTS version and npm.

```powershell
npm ci
npm run dev
```

Open the local URL printed by Astro, including `/RegistryEditor/`.

```powershell
npm run check
npm test
npm run preview
```

The static output is in `dist/`. Local builds default to `https://jiripolasek.github.io/RegistryEditor/`. Set `SITE_URL` and `BASE_PATH` to override the site origin and base path together; asset and navigation URLs follow the configured path.

## Content and design

- Edit the landing page in `src/pages/index.astro` and styles in `src/styles/global.css`.
- The palette builds on the original #347886 teal, using stronger teal for primary actions, watches, and workspace tools. Clear blue groups search and inspection; richer violet groups editing and comparisons. Feature previews and the download panel use stronger supporting tints with light and dark variants. Muted body text uses stronger contrast in both themes. Cool off-white backgrounds and a subtle landscape hero add contrast without yellow or cream.
- The hero uses the reviewed `capture-browser-inspector.png` at its native 1600 by 1000 aspect ratio, with a selected DWORD and numeric preview. The centered preview stays within the source resolution. Full windows retain proportionate native corner rounding. Select a product screenshot to open its original image in the lightbox. It fits the viewport initially, and Actual size allows scrolling at native resolution. Escape, Close, and the backdrop dismiss the lightbox and restore focus. Open original and modified clicks retain direct image access.
- The header blends into the hero with a minimum height of 88px on desktop and 76px at 600px and below. Compact Sora navigation keeps GitHub as a regular link before the gradient Download action. A divider separates the action cluster, including the bordered theme button. Main navigation hides at 900px and below without a replacement menu. At 600px and below, the full brand remains and Download becomes a 44px icon button with the accessible label Download for Windows.
- The feature navigation is an opaque sticky surface after the hero. Its nine links form three workflow groups and stack within three columns at 760px and below. The current link uses a tinted fill, workflow accent color, and underline. Section anchor offsets keep headings below the bar. `src/scripts/feature-navigation.js` marks the active linked feature with `aria-current="location"`. The links retain their normal anchor behavior without JavaScript.
- Features remain in normal scrolling order under three headings. Find and understand covers Search, Omnibox, and Inspector. Edit and verify covers the change journal, `.reg` preview, snapshots, and the PowerShell terminal. Observe and organize covers watches, Registry Usage, and workspace customization. On desktop, copy sits to the left of the media. At 800px and below, the media stacks under the copy.
- Reviewed captures use `src/components/ScreenshotCapture.astro`. Feature images include full windows and exact pixel crops. Use synthetic demo data, review each final export for private information, and keep raw captures, registry backups, settings, and capture notes outside the repository.
- The journal screenshot and its HTML example show the Compression change from `gzip` to `zstd`. Snapshot comparison uses a placeholder pending a reviewed capture. The embedded PowerShell 7 screenshot uses the same Contoso Telemetry key as the registry browser and is labeled Experimental. The watch image uses a continuous crop with the real window bottom retained.
- Density belongs to workspace customization alongside columns, data fonts, and toolbar buttons. The compact workspace introduction includes a thumbnail and lightbox link to the full original workspace capture. Its always-visible Customizable row spacing figure spans the section and presents the existing Compact and Comfortable PNGs together at matched scale, side by side on desktop and stacked at 800px and below. The native crops use the same window size and location, with unchanged UI and data fonts. Keep both separate image assets grouped within the workspace section, without a collapsed disclosure or composite bitmap.
- Describe Undo/Redo as supported per-tab edits with conflict checks, not universal recovery. Keep remote registry connections labeled as a preview.
- Headings use self-hosted Sora variable fonts; body text and small labels use the Segoe UI font stack. Sora is licensed under the SIL Open Font License, included in `public/notices/Sora-OFL.txt`.
- UI icons are individual SVG imports from [Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons), using the Regular style. The files in `src/assets/icons/` replace the upstream fixed fill with `currentColor`. No icon font is required; the MIT license is included in `public/notices/Fluent-System-Icons-LICENSE.txt`. Button icons stay stationary within hovered buttons; text-link arrows retain their hover motion.
- The logo comes from the desktop app's `art/logo.svg`.
- The design follows [Fluent typography](https://fluent2.microsoft.design/typography/) and [semantic color tokens](https://fluent2.microsoft.design/design-tokens/), using CSS without a UI framework.
- The creator section, local creator mark, theme switching, and two-row footer follow https://mediacontrols.jiripolasek.com/. The creator mark uses the site accent through a CSS mask, and its GitHub link points to Registry Editor. The toggle remembers the choice in `registry-editor-theme`, follows the system until a choice is made, and respects reduced motion.
- The hero is one static, centered introduction with its title, description, download links, and app preview visible in normal reading order. The preview has no generic caption. The header blends into it without a divider. Its background is an optimized local copy of the [user-selected WallpaperHub landscape](https://cdn.wallpaperhub.app/cloudcache/f/7/6/b/8/9/f76b8904797759d72d93810eb6b29b8f84e03ce3.jpg), softened with a theme-aware overlay. There is no pinned stage or second layout; the sticky feature navigation follows the hero directly. Feature previews follow their lead or supporting role and retain hover feedback.
- Product and documentation links point to the desktop app's `master` branch.
- Open Graph and Twitter/X large-image cards share `public/social-preview.png` (1280 by 640). Canonical and image URLs follow the configured site origin and base path. Keep this image synchronized with the app artwork when updating the social preview.

## Deployment

The workflow in `.github/workflows/pages.yml` follows the [Media Controls website workflow](https://github.com/jiripolasek/MediaControlsExtension/blob/pages/.github/workflows/pages.yml). Pushes to `pages` check, build, and test the site using Node.js 24, upload the static artifact, and deploy it to the `github-pages` environment. The site origin and base path come from GitHub Pages configuration, including root paths for custom domains.

Before the first deployment, select **GitHub Actions** under **Settings > Pages > Build and deployment > Source**. If the `github-pages` environment restricts deployment branches, allow `pages`. See the [Astro GitHub Pages guide](https://docs.astro.build/en/guides/deploy/github/).

The hero and Get the latest release card use Download from GitHub to link to the latest GitHub release without pinning a version; the compact header keeps Download. The footer retains Releases, and the card has no duplicate Release notes action. The download card lists Windows 10 and 11, x64 and ARM64, installer or portable ZIP packages, and the current unsigned-installer status. Build from source remains a lower-priority link.

Licensed under Apache 2.0; see `LICENSE.txt`.
