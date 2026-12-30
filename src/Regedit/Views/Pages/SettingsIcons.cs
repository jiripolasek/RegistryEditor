// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Resources;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace JPSoftworks.Regedit.Views.Pages;

internal static class SettingsIcons
{
    // Each host needs its own element, including when a result and its source card are both loaded.
    public static IconElement? Create(SettingsTarget target) => target switch
    {
        // Match the native Symbol.Setting glyph and size in the Customize toolbar menu.
        SettingsTarget.General => new FontIcon
        {
            Glyph = "\uE713",
            Width = 20,
            Height = 20,
            FontSize = 16,
            IsTextScaleFactorEnabled = false
        },
        SettingsTarget.Toolbar => Section("\uEE74"),
        SettingsTarget.RegistryView => Section("\uE43B"),
        SettingsTarget.FileEditor => Section("\uF386"),
        SettingsTarget.Terminal => Section("\uEE6F"),
        SettingsTarget.Agents => Section("\uF286"),
        SettingsTarget.Help => Section("\uF63D"),

        SettingsTarget.AppTheme => new FontIcon { Glyph = "\uE790" },
        SettingsTarget.AppLanguage or SettingsTarget.WebSearch => new FontIcon { Glyph = "\uE774" },
        SettingsTarget.WindowBackdrop => new SymbolIcon(Symbol.Pictures),
        SettingsTarget.ListSpacing => new FontIcon { Glyph = "\uE8FD" },
        SettingsTarget.StartupMode => new SymbolIcon(Symbol.Home),
        SettingsTarget.NewTabMode => new FontIcon
        {
            FontFamily = new FontFamily(ToolPresentation.FluentSystemIconsFontFamily), Glyph = "\uEBE9"
        },
        SettingsTarget.ConfirmCloseMultipleTabs => new SymbolIcon(Symbol.ClosePane),
        SettingsTarget.PanelTabsAtBottom or SettingsTarget.BottomPanelButton => new FontIcon { Glyph = "\uE90E" },
        SettingsTarget.AddressText => new FontIcon { Glyph = "\uE70F" },
        SettingsTarget.SeparateSearchBox => new SymbolIcon(Symbol.Find),
        SettingsTarget.BackButton => new FontIcon { Glyph = "\uE72B" },
        SettingsTarget.ForwardButton => new FontIcon { Glyph = "\uE72A" },
        SettingsTarget.UpButton => new FontIcon { Glyph = "\uE74A" },
        SettingsTarget.RefreshButton => new FontIcon { Glyph = "\uE72C" },
        SettingsTarget.FavoritesBar => new FontIcon { Glyph = "\uE734" },
        SettingsTarget.FavoritesButton => new FontIcon { Glyph = "\uE728" },
        SettingsTarget.FavoritesMenu => new FontIcon { Glyph = "\uE70D" },
        SettingsTarget.NotesButton => new FontIcon
        {
            FontFamily = new FontFamily(ToolPresentation.FluentSystemIconsFontFamily), Glyph = "\uF56B"
        },
        SettingsTarget.WatchesButton => new FontIcon { Glyph = "\uE7B3" },
        SettingsTarget.ChangeJournalButton or SettingsTarget.JournalRecovery => new FontIcon { Glyph = "\uE81C" },
        SettingsTarget.SavedSearchesButton => new FontIcon { Glyph = "\uE721" },
        SettingsTarget.WorkspacesButton or SettingsTarget.StartupWorkspace or SettingsTarget.AutoSyncTree => new FontIcon { Glyph = "\uE8B7" },
        SettingsTarget.CheckRemoteSubKeys => new FontIcon { Glyph = "\uE839" },
        SettingsTarget.AgentChatButton => new IconSourceElement { IconSource = ToolRowResources.AgentChatToolIcon },
        SettingsTarget.SidebarButton => new FontIcon { Glyph = "\uE90D" },
        SettingsTarget.StatusBar => new FontIcon { Glyph = "\uE9D9" },
        SettingsTarget.ShortcutsButton or SettingsTarget.KeyboardShortcuts => new SymbolIcon(Symbol.Keyboard),
        SettingsTarget.Logs => new SymbolIcon(Symbol.Folder),
        SettingsTarget.About => new ImageIcon { Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.scale-200.png")) },

        _ => null
    };

    // A square box keeps SettingsCard from shrinking the glyph to fit the font's line height.
    private static FontIcon Section(string glyph) => new()
    {
        Width = 20,
        Height = 20,
        FontSize = 20,
        IsTextScaleFactorEnabled = false,
        FontFamily = new FontFamily(ToolPresentation.FluentSystemIconsFontFamily),
        Glyph = glyph
    };
}
