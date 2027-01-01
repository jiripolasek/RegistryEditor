// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Resources;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace JPSoftworks.Regedit.Views.Pages;

internal static class SettingsIcons
{
    // Each host needs its own element, including when a result and its source card are both loaded.
    public static IconElement? Create(SettingsTarget target) => target switch
    {
        SettingsTarget.General => new PreparedIcon { Glyph = "\uE713" },
        SettingsTarget.Toolbar => Section("\uEE74"),
        SettingsTarget.RegistryView => Section("\uE43B"),
        SettingsTarget.FileEditor => Section("\uF386"),
        SettingsTarget.Terminal => Section("\uEE6F"),
        SettingsTarget.Agents => AgentsSection(),
        SettingsTarget.Help => Section("\uF63D"),

        SettingsTarget.AppTheme => Section("\uE790"),
        SettingsTarget.AppLanguage or SettingsTarget.WebSearch => Section("\uE774"),
        SettingsTarget.WindowBackdrop => PreparedIcon.ForSymbol(Symbol.Pictures, 20),
        SettingsTarget.IconColor => Section("\uE43B"),
        SettingsTarget.ListSpacing => Section("\uE8FD"),
        SettingsTarget.StartupMode => new SymbolIcon(Symbol.Home),
        SettingsTarget.NewTabMode => new PreparedIcon { Glyph = "\uEBE9", Size = 16, Width = 20, Height = 20 },
        SettingsTarget.ConfirmCloseMultipleTabs => PreparedIcon.ForSymbol(Symbol.ClosePane, 20),
        SettingsTarget.PanelTabsAtBottom or SettingsTarget.BottomPanelButton => Section("\uE90E"),
        SettingsTarget.RegistryFileDefault => PreparedIcon.ForSymbol(Symbol.Document, 20),
        SettingsTarget.Installation => PreparedIcon.ForSymbol(Symbol.People, 20),
        SettingsTarget.UserGuide => PreparedIcon.ForSymbol(Symbol.Help, 20),
        SettingsTarget.AddressText => Section("\uE70F"),
        SettingsTarget.SeparateSearchBox => PreparedIcon.ForSymbol(Symbol.Find, 20),
        SettingsTarget.BackButton => Section("\uE72B"),
        SettingsTarget.ForwardButton => Section("\uE72A"),
        SettingsTarget.UpButton => Section("\uE74A"),
        SettingsTarget.RefreshButton => Section("\uE72C"),
        SettingsTarget.FavoritesBar => Section("\uE734"),
        SettingsTarget.FavoritesButton => Section("\uE728"),
        SettingsTarget.FavoritesMenu => Section("\uE70D"),
        SettingsTarget.NotesButton => Section("\uF56B"),
        SettingsTarget.WatchesButton => Section("\uE7B3"),
        SettingsTarget.ChangeJournalButton or SettingsTarget.JournalRecovery => Section("\uE81C"),
        SettingsTarget.SavedSearchesButton => Section("\uE721"),
        SettingsTarget.WorkspacesButton or SettingsTarget.StartupWorkspace or SettingsTarget.AutoSyncTree => Section("\uE8B7"),
        SettingsTarget.CheckRemoteSubKeys => Section("\uE839"),
        SettingsTarget.AgentChatButton => new PreparedIcon(AgentChatArtwork) { Size = 20 },
        SettingsTarget.SidebarButton => Section("\uE90D"),
        SettingsTarget.StatusBar => Section("\uE9D9"),
        SettingsTarget.ShortcutsButton or SettingsTarget.KeyboardShortcuts => PreparedIcon.ForSymbol(Symbol.Keyboard, 20),
        SettingsTarget.Logs => PreparedIcon.ForSymbol(Symbol.Folder, 20),
        SettingsTarget.About => new ImageIcon { Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.scale-200.png")) },

        _ => null
    };

    // The Settings card needs a lighter 20 DIP outline than the scaled toolbar mark.
    private static readonly PreparedIconData AgentChatArtwork = new(
        """
        M18.33 6H17.24A8.5 8.5 0 1 0 2.4 14.18Q2.55 14.39 2.46 14.68L1.28 18.18
        L4.34 17.16L4.68 18.1L.67 19.44A.5 .5 0 0 1 .04 18.8L1.45 14.5A9.5 9.5 0 1 1 18.33 6Z
        """,
        """
        M9.5 7a.5 .5 0 0 1 0 1H8.2L5.2 13L7.85 17.43Q8.2 18 8.76 18Q9.36 18 9.55 17.36
        L12.14 8.36Q12.52 7 13.86 7Q15.02 7 15.62 8L18.62 13L15.02 19H13.5a.5 .5 0 0 1 0 -1
        H14.45L17.45 13L14.8 8.57Q14.45 8 13.86 8Q13.25 8 13.08 8.64L10.5 17.64Q10.1 19 8.76 19
        Q7.6 19 7 18L4 13L7.6 7Z
        """);

    private static IconElement AgentsSection()
    {
        // Center the native 16 DIP toolbar artwork in the sidebar's 20 DIP slot.
        var icon = ToolRowResources.AgentChatToolIcon;
        icon.Width = icon.Height = 20;
        return icon;
    }

    private static PreparedIcon Section(string glyph) => new() { Size = 20, Glyph = glyph };
}
