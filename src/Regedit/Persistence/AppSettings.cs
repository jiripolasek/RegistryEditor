// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.ObjectModel;
using System.Text.Json;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Lists;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Persistence;

public sealed partial class AppSettings
{
    internal static readonly string Folder =
#if REGEDIT_UI_TESTS
        GetTestFolder();
#else
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RegeditModern");
#endif
    internal static readonly string FilePath = Path.Combine(Folder, "settings.json");

#if REGEDIT_UI_TESTS
    private static string GetTestFolder()
    {
        var path = Environment.GetEnvironmentVariable("REGEDIT_UI_TEST_DATA");
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException("Set REGEDIT_UI_TEST_DATA to an absolute disposable profile path.");
        }

        var folder = new DirectoryInfo(path);
        var normal =
 Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RegeditModern");
        var elevatedJournal =
 Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RegeditModern.AdministratorJournal");
        for (var directory = folder; directory is not null; directory = directory.Parent)
        {
            var name = Path.TrimEndingDirectorySeparator(directory.FullName);
            if (name.Equals(normal, StringComparison.OrdinalIgnoreCase) || name.Equals(elevatedJournal, StringComparison.OrdinalIgnoreCase) ||
                (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                throw new InvalidOperationException("UI tests require a disposable profile outside application data folders and directory links.");
            }
        }

        return folder.FullName;
    }
#endif

    public ObservableCollection<Favorite> Favorites { get; } = [];

    public List<SavedTab> Tabs { get; set; } = [];

    internal WindowLayout? RestoredLayout { get; private set; }

    public List<SavedSearch> Searches { get; set; } = [];

    internal IReadOnlyList<string> RecentSearches { get; private set; } = [];

    public List<KeyNote> Notes { get; set; } = [];

    public List<RegistryWorkspace> Workspaces { get; set; } = [];

    public string Theme { get; set; } = "Default";

    internal string? Language { get; set; }

    public string Backdrop { get; set; } = "Mica";

    private const IconColorMode DefaultIconColor = IconColorMode.SystemAccent;

    public IconColorMode IconColor { get; set; } = DefaultIconColor;

    public string WebSearchUrl { get; set; } = RegistryWebSearch.Bing;

    // Retained for existing profiles.
    public string FontFamily { get; set; } = "Segoe UI Variable";

    public double FontSize { get; set; } = 14;

    public double ListRowPadding { get; set; } = 3;

    public RegistryFont? DataFont { get; set; }

    internal static RegistryFont DefaultEditorFont { get; } = new(
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Cascadia Code" : "Consolas", 11);

    public RegistryFont EditorFont { get; set; } = DefaultEditorFont;

    public RegistryFileLayout RegistryFileLayout { get; set; } = RegistryFileLayout.Split;

    public string PowerShellPath { get; set; } = string.Empty;

    public bool OfferWindowsPowerShellFallback { get; set; } = true;

    public bool ExperimentalTerminalEnabled { get; set; }

    internal const string DefaultTerminalFontFamily = "Consolas";
    internal const int DefaultTerminalFontSize = 14;

    public string TerminalFontFamily { get; set; } = DefaultTerminalFontFamily;

    public int TerminalFontSize { get; set; } = DefaultTerminalFontSize;

    public bool ShowListToolbar { get; set; } = true;

    /// <summary>Places the bottom panel tab strip below its content instead of above it.</summary>
    public bool PanelTabsAtBottom { get; set; }

    public StartupMode StartupMode { get; set; } = StartupMode.RestorePreviousTabs;

    public string? StartupWorkspace { get; set; }

    public NewTabMode NewTabMode { get; set; } = NewTabMode.CurrentLocation;

    public bool ConfirmCloseMultipleTabs { get; set; }

    internal string[] DismissedRegeditOverrides { get; set; } = [];

    internal bool AgentChatSendOnEnter { get; set; }

    internal AgentChatShortcut? AgentChatShortcut { get; set; }

    internal static AgentChatShortcut DefaultAgentChatShortcut { get; } = new(
        ConsoleKey.J, ConsoleModifiers.Control | ConsoleModifiers.Shift);

    internal AgentChatShortcut EffectiveAgentChatShortcut => this.AgentChatShortcut ?? DefaultAgentChatShortcut;

    public bool ShowBackButton { get; set; } = true;

    private const ForwardButtonMode DefaultForwardButtonMode = ForwardButtonMode.WhenAvailable;

    public ForwardButtonMode ForwardButtonMode { get; set; } = DefaultForwardButtonMode;

    public bool ShowUpButton { get; set; } = true;

    public bool ShowRefreshButton { get; set; } = true;

    public bool ShowSearchBox { get; set; } = true;

    public ToolbarButtons ToolbarButtons { get; set; }

    public bool ShowFavoritesBar { get; set; }

    public bool OpenFavoritesMenu { get; set; }

    internal RegistrySortColumn[] ListColumns { get; set; } = RegistryColumns.Defaults();

    /// <summary>Saved column layouts keyed by list id.</summary>
    internal IReadOnlyDictionary<string, ColumnLayout> ColumnLayouts { get; set; }
        = new Dictionary<string, ColumnLayout>(StringComparer.Ordinal);


    public bool ShowStatusBar { get; set; } = true;

    public bool AlwaysShowAddressAsText { get; set; }

    public bool ShowKeysInList { get; set; }

    public bool ShowParentKeyInList { get; set; }

    public bool AutoSyncTree { get; set; } = true;

    public bool CheckRemoteSubKeys { get; set; } = true;

    public bool ShowValuePreview { get; set; }

    public bool ToolPanePinned { get; set; }

    public double ToolPaneWidth { get; set; } = 360;

    public string SelectedTool { get; set; } = "Favorites";

    public string? LoadError => this._failure is { IsResolved: false } failure ? failure.Message : null;

    private LoadFailure? _failure;

    private sealed record LoadFailure(string Message, ProfileLoader? Loader, long Number)
    {
        internal bool IsResolved => this.Loader?.HasRecovered(this.Number) == true;
    }

    // A read can recover only failures already recorded when it started. Reads may finish
    // out of order, so the last recovered failure can only move forward.
    internal sealed class ProfileLoader(string filePath)
    {
        private readonly Lock _gate = new();
        private long _lastFailure;
        private long _recoveredThrough;

        internal AppSettings Load()
        {
            return this.LoadIfChanged(null) ?? new AppSettings();
        }

        internal AppSettings? LoadIfChanged(string? knownContent)
        {
            return AppSettings.LoadIfChanged(filePath, knownContent, this);
        }

        internal long BeginRead()
        {
            lock (this._gate)
            {
                return this._lastFailure;
            }
        }

        internal long RecordFailure()
        {
            lock (this._gate)
            {
                return ++this._lastFailure;
            }
        }

        internal void Resolve(long through)
        {
            lock (this._gate)
            {
                this._recoveredThrough = Math.Max(this._recoveredThrough, through);
            }
        }

        internal bool HasRecovered(long failure)
        {
            lock (this._gate)
            {
                return failure <= this._recoveredThrough;
            }
        }
    }

    public AppSettings()
    {
        this._baseline = this.Capture();
    }

    public static AppSettings Load()
    {
        return Load(FilePath);
    }

    internal static AppSettings Load(string filePath)
    {
        return LoadIfChanged(filePath, null) ?? new AppSettings();
    }

    internal static AppSettings? LoadIfChanged(string filePath, string? knownContent)
    {
        return LoadIfChanged(filePath, knownContent, null);
    }

    private static AppSettings? LoadIfChanged(string filePath, string? knownContent, ProfileLoader? loader)
    {
        var failuresAtStart = loader?.BeginRead() ?? 0;
        if (!File.Exists(filePath))
        {
            return null;
        }

        AppSettings? settings = null;
        try
        {
            var content = ReadSettingsFile(filePath);
            if (content == knownContent)
            {
                // The caller already validated these exact bytes.
                loader?.Resolve(failuresAtStart);
                return null;
            }

            settings = new AppSettings { _loadedContent = content };
            var saved = ReadSavedSettings(content);
            if (saved is null)
            {
                loader?.Resolve(failuresAtStart);
                return settings;
            }

            ValidateFavorites(saved.Favorites ?? [], saved.FavoriteFolders ?? []);
            foreach (var folder in saved.FavoriteFolders ?? [])
            {
                settings.FavoriteFolders.Add(folder);
            }

            foreach (var favorite in saved.Favorites ?? [])
            {
                settings.Favorites.Add(favorite);
            }

            settings.Tabs = (saved.Tabs ?? []).Where(tab => tab is not null && !string.IsNullOrWhiteSpace(tab.Address)).ToList();
            settings._sessions = saved.WindowSessions
                                 ?? (settings.Tabs.Count == 0 ? [] : [new SavedWindowSession("legacy", settings.Tabs.ToArray())]);
            ValidateSessions(settings._sessions);
            settings.RestoredLayout = settings._sessions.FirstOrDefault()?.Layout?.Normalize();
            settings.Tabs = settings._sessions.SelectMany(session => session.Tabs)
                .Select(tab => tab with { Layout = tab.Layout?.Normalize() }).ToList();
            settings._restoredSessionIds = settings._sessions.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
            settings.ApplySavedPreferences(saved);
            settings.HiddenJumpListFavorites = (saved.HiddenJumpListFavorites ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.Ordinal);
            settings.ToolPanePinned = saved.ToolPanePinned;
            settings.ToolPaneWidth = double.IsFinite(saved.ToolPaneWidth) ? Math.Clamp(saved.ToolPaneWidth, 300, 680) : 360;
            settings.SelectedTool = WindowLayout.NormalizeSelectedTool(saved.SelectedTool);
            settings.RecentSearches = NormalizeRecentSearches(saved.RecentSearches ?? []);
            settings.Searches = saved.Searches ?? [];
            foreach (var search in settings.Searches)
            {
                RegistrySearch.Validate(search);
            }

            settings.Notes = saved.Notes ?? [];
            foreach (var note in settings.Notes)
            {
                if (note is null || note.Text is null)
                {
                    throw new JsonException(AppStrings.Preferences_EmptyNote);
                }

                note.Validate();
            }

            settings.Workspaces = saved.Workspaces ?? [];
            foreach (var workspace in settings.Workspaces)
            {
                if (workspace is null)
                {
                    throw new JsonException(AppStrings.Preferences_MissingWorkspace);
                }

                workspace.Validate();
            }

            settings._baseline = settings.Capture();
            loader?.Resolve(failuresAtStart);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // A validation failure can leave partially populated collections that cannot be saved.
            var content = settings?._loadedContent;
            settings = new AppSettings
            {
                _loadedContent = content,
                _failure = new LoadFailure(
                    string.Format(AppStrings.Preferences_ReadError, ex.Message), loader, loader?.RecordFailure() ?? 0)
            };
        }

        return settings;
    }

    public void Save()
    {
        this.Save(FilePath);
    }

    internal PreferenceSnapshot CapturePreferences()
    {
        return new PreferenceSnapshot(this);
    }

    // Favorites retain the loaded profile. The writer owns only the preference baseline and its own mutable collections.
    internal AppSettings CreatePreferenceProfile(PreferenceSnapshot snapshot)
    {
        var profile = new AppSettings { _loadedContent = this._loadedContent, _failure = this._failure };
        snapshot.CopyTo(profile);
        profile._baseline = profile.Capture();
        return profile;
    }

    private void ApplySavedPreferences(SavedSettings saved)
    {
        this.Theme = saved.Theme is "Light" or "Dark" ? saved.Theme : "Default";
        this.Language = AppLanguages.Find(saved.Language)?.Name;
        this.Backdrop = saved.Backdrop == "Acrylic" ? "Acrylic" : "Mica";
        this.IconColor = Enum.IsDefined(saved.IconColor) ? saved.IconColor : DefaultIconColor;
        this.WebSearchUrl = RegistryWebSearch.IsValidTemplate(saved.WebSearchUrl) ? saved.WebSearchUrl!.Trim() : RegistryWebSearch.Bing;
        this.FontFamily = string.IsNullOrWhiteSpace(saved.FontFamily) ? "Segoe UI Variable" : saved.FontFamily;
        this.FontSize = double.IsFinite(saved.FontSize) ? Math.Clamp(saved.FontSize, 8, 32) : 14;
        this.ListRowPadding = double.IsFinite(saved.ListRowPadding) ? Math.Clamp(saved.ListRowPadding, 0, 10) : 3;
        this.DataFont = saved.DataFont is { Family: { Length: > 0 }, Size: >= 8 and <= 32 } font && !string.IsNullOrWhiteSpace(font.Family)
            ? font with { Family = font.Family.Trim() }
            : null;
        this.EditorFont
            = saved.EditorFont is { Family: { Length: > 0 }, Size: >= 8 and <= 32 } editorFont
              && !string.IsNullOrWhiteSpace(editorFont.Family)
                ? editorFont with { Family = editorFont.Family.Trim() }
                : DefaultEditorFont;
        this.RegistryFileLayout = Enum.IsDefined(saved.RegistryFileLayout) ? saved.RegistryFileLayout : RegistryFileLayout.Split;
        this.PowerShellPath = saved.PowerShellPath?.Trim() ?? string.Empty;
        this.OfferWindowsPowerShellFallback = saved.OfferWindowsPowerShellFallback;
        this.ExperimentalTerminalEnabled = saved.ExperimentalTerminalEnabled;
        this.TerminalFontFamily = string.IsNullOrWhiteSpace(saved.TerminalFontFamily)
            ? DefaultTerminalFontFamily
            : saved.TerminalFontFamily.Trim();
        this.TerminalFontSize = Math.Clamp(saved.TerminalFontSize, 8, 32);
        this.ShowListToolbar = saved.ShowListToolbar;
        this.PanelTabsAtBottom = saved.PanelTabsAtBottom;
        this.StartupMode = Enum.IsDefined(saved.StartupMode) ? saved.StartupMode : StartupMode.RestorePreviousTabs;
        this.StartupWorkspace = saved.StartupWorkspace;
        this.NewTabMode = Enum.IsDefined(saved.NewTabMode) ? saved.NewTabMode : NewTabMode.CurrentLocation;
        this.ConfirmCloseMultipleTabs = saved.ConfirmCloseMultipleTabs;
        this.DismissedRegeditOverrides = saved.DismissedRegeditOverrides ?? [];
        this.AgentChatSendOnEnter = saved.AgentChatSendOnEnter;
        this.AgentChatShortcut = saved.AgentChatShortcut is { } shortcut && shortcut.ValidationError() is null ? shortcut : null;
        this.ToolbarButtons = saved.ToolbarButtons & ToolbarButtons.All;
        this.ShowFavoritesBar = saved.ShowFavoritesBar;
        this.OpenFavoritesMenu = saved.OpenFavoritesMenu;
        this.ShowBackButton = saved.ShowBackButton;
        this.ForwardButtonMode = Enum.IsDefined(saved.ForwardButtonMode) ? saved.ForwardButtonMode : DefaultForwardButtonMode;
        this.ShowUpButton = saved.ShowUpButton;
        this.ShowRefreshButton = saved.ShowRefreshButton;
        this.ShowSearchBox = saved.ShowSearchBox;
        this.ListColumns = RegistryColumns.FromNames(saved.ListColumns);
        this.ColumnLayouts = (saved.ColumnLayouts ?? []).Where(pair => !string.IsNullOrEmpty(pair.Key) && pair.Value?.Columns is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        this.ShowStatusBar = saved.ShowStatusBar;
        this.AlwaysShowAddressAsText = saved.AlwaysShowAddressAsText;
        this.ShowKeysInList = saved.ShowKeysInList;
        this.ShowParentKeyInList = saved.ShowParentKeyInList;
        this.AutoSyncTree = saved.AutoSyncTree;
        this.CheckRemoteSubKeys = saved.CheckRemoteSubKeys;
        this.ShowValuePreview = saved.ShowValuePreview;
    }

    internal PreferenceSaveResult SavePreferences(PreferenceSnapshot values, string filePath)
    {
        var validated = values.Validate();
        var previous = this.CapturePreferences();
        Dictionary<string, Exception> conflicts = new(StringComparer.Ordinal);
        try
        {
            validated.CopyTo(this);
            var (committed, unchanged) = this.SaveCore(filePath, preferenceConflicts: conflicts);
            this.ApplySavedPreferences(committed);
            this._baseline = this.Capture();
            return new PreferenceSaveResult(this.CapturePreferences(), conflicts, unchanged);
        }
        catch
        {
            previous.CopyTo(this);
            throw;
        }
    }

    internal void Save(string filePath, NoteScopeMove? noteMove = null)
    {
        this.SaveCore(filePath, noteMove: noteMove);
    }

    private sealed record SavedSettings(
        Favorite[]? Favorites,
        List<SavedTab>? Tabs,
        string? Theme,
        string FontFamily = "Segoe UI Variable",
        double FontSize = 14,
        bool ShowStatusBar = true,
        List<SavedSearch>? Searches = null,
        List<KeyNote>? Notes = null,
        List<RegistryWorkspace>? Workspaces = null,
        bool ShowKeysInList = false,
        bool ShowValuePreview = false,
        bool ToolPanePinned = false,
        double ToolPaneWidth = 360,
        string SelectedTool = "Favorites",
        FavoriteFolder[]? FavoriteFolders = null,
        bool ShowParentKeyInList = false,
        bool AutoSyncTree = true,
        SavedWindowSession[]? WindowSessions = null,
        RegistryFont? DataFont = null,
        bool ShowListToolbar = true,
        string[]? ListColumns = null,
        double ListRowPadding = 3,
        ToolbarButtons ToolbarButtons = ToolbarButtons.None,
        bool PanelTabsAtBottom = false,
        Dictionary<string, ColumnLayout>? ColumnLayouts = null,
        bool ShowBackButton = true,
        ForwardButtonMode ForwardButtonMode = DefaultForwardButtonMode,
        bool ShowUpButton = true,
        bool ShowRefreshButton = true,
        bool AlwaysShowAddressAsText = false,
        string Backdrop = "Mica",
        string[]? HiddenJumpListFavorites = null,
        string? WebSearchUrl = null,
        RegistryFileLayout RegistryFileLayout = RegistryFileLayout.Split,
        RegistryFont? EditorFont = null,
        string[]? RecentSearches = null,
        bool ShowSearchBox = true,
        bool ShowFavoritesBar = false,
        bool OpenFavoritesMenu = false,
        string? PowerShellPath = null,
        bool OfferWindowsPowerShellFallback = true,
        string? TerminalFontFamily = null,
        int TerminalFontSize = DefaultTerminalFontSize,
        bool ExperimentalTerminalEnabled = false,
        bool ConfirmCloseMultipleTabs = false,
        bool AgentChatSendOnEnter = false,
        AgentChatShortcut? AgentChatShortcut = null,
        string? Language = null,
        bool CheckRemoteSubKeys = true,
        StartupMode StartupMode = StartupMode.RestorePreviousTabs,
        string? StartupWorkspace = null,
        NewTabMode NewTabMode = NewTabMode.CurrentLocation,
        IconColorMode IconColor = DefaultIconColor,
        string[]? DismissedRegeditOverrides = null);
}
