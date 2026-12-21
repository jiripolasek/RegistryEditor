// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Settings;

/// <summary>Stable destinations for opening Settings from the shell or a search result.</summary>
internal enum SettingsTarget
{
    General,
    AppTheme,
    AppLanguage,
    WindowBackdrop,
    ListSpacing,
    ConfirmCloseMultipleTabs,
    PanelTabsAtBottom,

    Toolbar,
    AddressText,
    SeparateSearchBox,
    FavoritesBar,
    FavoritesButton,
    FavoritesMenu,
    BackButton,
    ForwardButton,
    UpButton,
    RefreshButton,
    NotesButton,
    WatchesButton,
    ChangeJournalButton,
    SavedSearchesButton,
    WorkspacesButton,
    AgentChatButton,
    SidebarButton,
    BottomPanelButton,

    RegistryView,
    AutoSyncTree,
    CheckRemoteSubKeys,
    StatusBar,
    ListToolbar,
    ShowKeys,
    ShowParentKey,
    ValuePreview,
    RegistryListSpacing,
    CustomDataFont,
    DataFontFamily,
    DataFontSize,
    WebSearch,
    WebSearchUrl,

    FileEditor,
    EditorLayout,
    EditorFontFamily,
    EditorFontSize,

    Terminal,
    EnableTerminal,
    PowerShellPath,
    PowerShellFallback,
    TerminalFontFamily,
    TerminalFontSize,

    Agents,
    AgentEnterKey,
    RegistryAccess,
    AgentInstructions,
    Copilot,
    Codex,
    Claude,
    CustomAgents,

    Help,
    ShortcutsButton,
    KeyboardShortcuts,
    Logs,
    JournalRecovery,
    About,
    GitHub,
    Homepage,

    AppearanceHeading,
    WindowsAndTabsHeading,
    AddressAndSearchHeading,
    NavigationButtonsHeading,
    FavoritesHeading,
    ToolButtonsHeading,
    NavigationHeading,
    RegistryListHeading,
    DataColumnFontHeading,
    WebSearchHeading,
    RegistryFileEditorHeading,
    PowerShellHeading,
    TerminalAppearanceHeading,
    ChatHeading,
    ProvidersHeading,

    Search
}
