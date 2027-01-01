// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Lists;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.ViewModels;

internal sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    internal event Action<IReadOnlyList<string>>? PreferencesChanged;

    internal event Action<Exception>? SaveFailed;

    private readonly AppSettings _windowSettings;
    private readonly InvestigationStore? _investigations;
    private readonly Dictionary<string, ColumnLayout> _pendingLayouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ColumnLayout> _layouts;
    private readonly string _layoutKey = Guid.NewGuid().ToString("N");
    private bool _disposed;
    private long _editVersion;
    private bool _saveFailurePending;
    private Task _lastSave = Task.CompletedTask;
    private bool _defaultDataFontRequested;

    internal AppPreferences Model { get; }

    internal string? LoadError => this._windowSettings.LoadError;

    [ObservableProperty]
    public partial string? SaveError { get; private set; }

    [ObservableProperty]
    public partial bool IsSaveErrorOpen { get; set; }

    [ObservableProperty]
    public partial string? LogsError { get; private set; }

    [ObservableProperty]
    public partial bool IsLogsErrorOpen { get; set; }

    [ObservableProperty]
    public partial string[]? FontFamilies { get; private set; }

    [ObservableProperty]
    public partial bool IsLoadingFontFamilies { get; private set; }

    [ObservableProperty]
    public partial string? FontFamiliesError { get; private set; }

    [ObservableProperty]
    public partial string DefaultDataFontFamily { get; private set; } = MonospaceFonts.FallbackFamily;

    public RegistryFont DataFont =>
        this.Model.DataFont ?? new RegistryFont(this.DefaultDataFontFamily, this.Model.FontSize);

    public int ThemeIndex
    {
        get => this.Model.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        set
        {
            if (value is >= 0 and <= 2)
            {
                var theme = value switch { 1 => "Light", 2 => "Dark", _ => "Default" };
                this.Update(Preference.Theme.Set(theme));
            }
        }
    }

    public string[] LanguageNames { get; } =
        [AppStrings.Settings_UseWindowsLanguage, .. AppLanguages.Supported.Select(culture => culture.NativeName)];

    public int LanguageIndex
    {
        get => Array.FindIndex(AppLanguages.Supported, culture => culture.Name == this.Model.Language) + 1;
        set
        {
            if (value >= 0 && value <= AppLanguages.Supported.Length)
            {
                this.Update(Preference.Language.Set(value == 0 ? null : AppLanguages.Supported[value - 1].Name));
            }
        }
    }

    public int BackdropIndex
    {
        get => this.Model.Backdrop == "Acrylic" ? 1 : 0;
        set
        {
            if (value is 0 or 1)
            {
                this.Update(Preference.Backdrop.Set(value == 1 ? "Acrylic" : "Mica"));
            }
        }
    }

    public int IconColorIndex
    {
        get => (int)this.Model.IconColor;
        set
        {
            var mode = (IconColorMode)value;
            if (Enum.IsDefined(mode))
            {
                this.Update(Preference.IconColor.Set(mode));
            }
        }
    }

    public bool UseCustomDataFont
    {
        get => this.Model.DataFont is not null;
        set
        {
            var font = value ? this.DataFont : null;
            this.Update(Preference.DataFont.Set(font));
        }
    }

    public string WebSearchUrl
    {
        get => this.Model.WebSearchUrl;
        set => this.Update(Preference.WebSearchUrl.Set(value));
    }

    public string DataFontFamily
    {
        get => this.DataFont.Family;
        set
        {
            if (this.Model.DataFont is { } font)
            {
                this.Update(Preference.DataFont.Set(font with { Family = value }));
            }
        }
    }

    public double DataFontSize
    {
        get => this.DataFont.Size;
        set
        {
            if (this.Model.DataFont is { } font)
            {
                this.Update(Preference.DataFont.Set(font with { Size = value }));
            }
        }
    }

    public string PowerShellPath
    {
        get => this.Model.PowerShellPath;
        set => this.Update(Preference.PowerShellPath.Set(value));
    }

    public bool OfferWindowsPowerShellFallback
    {
        get => this.Model.OfferWindowsPowerShellFallback;
        set => this.Update(Preference.OfferWindowsPowerShellFallback.Set(value));
    }

    public bool ExperimentalTerminalEnabled
    {
        get => this.Model.ExperimentalTerminalEnabled;
        set => this.Update(Preference.ExperimentalTerminalEnabled.Set(value));
    }

    public string TerminalFontFamily
    {
        get => this.Model.TerminalFontFamily;
        set => this.Update(Preference.TerminalFontFamily.Set(value));
    }

    public double TerminalFontSize
    {
        get => this.Model.TerminalFontSize;
        set
        {
            var points = value is >= 8 and <= 32 ? (int)Math.Round(value) : AppSettings.DefaultTerminalFontSize;
            if (points == this.Model.TerminalFontSize && value != points)
            {
                this.OnPropertyChanged(nameof(this.TerminalFontSize));
            }

            this.Update(Preference.TerminalFontSize.Set(points));
        }
    }

    public int EditorLayoutIndex
    {
        get => (int)this.Model.RegistryFileLayout;
        set
        {
            if (Enum.IsDefined((RegistryFileLayout)value))
            {
                this.Update(Preference.RegistryFileLayout.Set((RegistryFileLayout)value));
            }
        }
    }

    public string EditorFontFamily
    {
        get => this.Model.EditorFont.Family;
        set
        {
            var font = this.Model.EditorFont with { Family = value };
            this.Update(Preference.EditorFont.Set(font));
        }
    }

    public double EditorFontSize
    {
        get => this.Model.EditorFont.Size;
        set
        {
            var font = this.Model.EditorFont with { Size = value };
            this.Update(Preference.EditorFont.Set(font));
        }
    }

    public bool ShowListToolbar
    {
        get => this.Model.ShowListToolbar;
        set => this.Update(Preference.ShowListToolbar.Set(value));
    }

    public bool ShowBackButton
    {
        get => this.Model.ShowBackButton;
        set => this.Update(Preference.ShowBackButton.Set(value));
    }

    public int ForwardButtonModeIndex
    {
        get => (int)this.Model.ForwardButtonMode;
        set
        {
            var mode = (ForwardButtonMode)value;
            if (Enum.IsDefined(mode))
            {
                this.Update(Preference.ForwardButtonMode.Set(mode));
            }
        }
    }

    public bool ShowUpButton
    {
        get => this.Model.ShowUpButton;
        set => this.Update(Preference.ShowUpButton.Set(value));
    }

    public bool ShowRefreshButton
    {
        get => this.Model.ShowRefreshButton;
        set => this.Update(Preference.ShowRefreshButton.Set(value));
    }

    public bool ShowSearchBox
    {
        get => this.Model.ShowSearchBox;
        set => this.Update(Preference.ShowSearchBox.Set(value));
    }

    public ToolbarButtons ToolbarButtons => this.Model.ToolbarButtons;

    public bool ShowFavoritesBar
    {
        get => this.Model.ShowFavoritesBar;
        set => this.Update(Preference.ShowFavoritesBar.Set(value));
    }

    public bool OpenFavoritesMenu
    {
        get => this.Model.OpenFavoritesMenu;
        set => this.Update(Preference.OpenFavoritesMenu.Set(value));
    }

    public bool PanelTabsAtBottom
    {
        get => this.Model.PanelTabsAtBottom;
        set => this.Update(Preference.PanelTabsAtBottom.Set(value));
    }

    public int StartupModeIndex
    {
        get => (int)this.Model.StartupMode;
        set
        {
            var mode = (StartupMode)value;
            if (Enum.IsDefined(mode))
            {
                this.Update(Preference.StartupMode.Set(mode));
            }
        }
    }

    public bool UsesStartupWorkspace => this.Model.StartupMode == StartupMode.OpenWorkspace;

    public string[] WorkspaceNames { get; private set; }

    public bool CanChooseStartupWorkspace => this.UsesStartupWorkspace && this.WorkspaceNames.Length > 0;

    public string StartupWorkspaceHint => this.WorkspaceNames.Length == 0
        ? AppStrings.Settings_NoStartupWorkspaces
        : AppStrings.Settings_StartupWorkspaceDescription;

    public int StartupWorkspaceIndex
    {
        get => Array.FindIndex(this.WorkspaceNames, name => name.Equals(this.Model.StartupWorkspace, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value >= 0 && value < this.WorkspaceNames.Length)
            {
                this.Update(Preference.StartupWorkspace.Set(this.WorkspaceNames[value]));
            }
        }
    }

    public int NewTabModeIndex
    {
        get => (int)this.Model.NewTabMode;
        set
        {
            var mode = (NewTabMode)value;
            if (Enum.IsDefined(mode))
            {
                this.Update(Preference.NewTabMode.Set(mode));
            }
        }
    }

    public bool ConfirmCloseMultipleTabs
    {
        get => this.Model.ConfirmCloseMultipleTabs;
        set => this.Update(Preference.ConfirmCloseMultipleTabs.Set(value));
    }

    internal bool IsRegeditOverrideDismissed(string id) => this.Model.DismissedRegeditOverrides.Contains(id);

    internal void DismissRegeditOverride(string id)
    {
        if (!this.IsRegeditOverrideDismissed(id))
        {
            this.Update(Preference.DismissedRegeditOverrides.Set(this.Model.DismissedRegeditOverrides.Add(id)));
        }
    }

    public int AgentChatEnterBehaviorIndex
    {
        get => this.Model.AgentChatSendOnEnter ? 1 : 0;
        set
        {
            if (value is 0 or 1)
            {
                this.Update(Preference.AgentChatSendOnEnter.Set(value == 1));
            }
        }
    }

    internal AgentChatShortcut? AgentChatShortcut
    {
        get => this.Model.AgentChatShortcut;
        set => this.Update(Preference.AgentChatShortcut.Set(value), nameof(this.AgentChatShortcutLabel));
    }

    public string AgentChatShortcutLabel => this.Model.EffectiveAgentChatShortcut.ToString();

    public double ListRowPadding
    {
        get => this.Model.ListRowPadding;
        set
        {
            if (double.IsFinite(value))
            {
                var padding = Math.Clamp(Math.Round(value), 0, 10);
                this.Update(Preference.ListRowPadding.Set(padding));
            }
        }
    }

    public IReadOnlyList<RegistrySortColumn> ListColumns => this.Model.ListColumns;

    public bool ShowStatusBar
    {
        get => this.Model.ShowStatusBar;
        set => this.Update(Preference.ShowStatusBar.Set(value));
    }

    public bool AlwaysShowAddressAsText
    {
        get => this.Model.AlwaysShowAddressAsText;
        set => this.Update(Preference.AlwaysShowAddressAsText.Set(value));
    }

    public bool ShowKeysInList
    {
        get => this.Model.ShowKeysInList;
        set => this.Update(Preference.ShowKeysInList.Set(value));
    }

    public bool ShowParentKeyInList
    {
        get => this.Model.ShowParentKeyInList;
        set => this.Update(Preference.ShowParentKeyInList.Set(value));
    }

    public bool ShowValuePreview
    {
        get => this.Model.ShowValuePreview;
        set => this.Update(Preference.ShowValuePreview.Set(value));
    }

    public bool AutoSyncTree
    {
        get => this.Model.AutoSyncTree;
        set => this.Update(Preference.AutoSyncTree.Set(value));
    }

    public bool CheckRemoteSubKeys
    {
        get => this.Model.CheckRemoteSubKeys;
        set => this.Update(Preference.CheckRemoteSubKeys.Set(value));
    }

    internal SettingsViewModel(AppPreferences model, AppSettings windowSettings, InvestigationStore? investigations = null)
    {
        this.Model = model;
        this._windowSettings = windowSettings;
        this._investigations = investigations;
        this.WorkspaceNames = this.GetWorkspaceNames();
        if (investigations is not null)
        {
            investigations.WorkspacesChanged += this.RefreshWorkspaces;
        }

        this._layouts = new Dictionary<string, ColumnLayout>(windowSettings.ColumnLayouts, StringComparer.Ordinal);
        model.Changed += this.ApplyPreferences;
    }

    private string[] GetWorkspaceNames() =>
        (this._investigations?.Workspaces ?? this._windowSettings.Workspaces)
        .Select(workspace => workspace.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    private void RefreshWorkspaces()
    {
        this.WorkspaceNames = this.GetWorkspaceNames();
        this.OnPropertyChanged(nameof(this.WorkspaceNames));
        this.OnPropertyChanged(nameof(this.StartupWorkspaceIndex));
        this.OnPropertyChanged(nameof(this.CanChooseStartupWorkspace));
        this.OnPropertyChanged(nameof(this.StartupWorkspaceHint));
    }

    public void Dispose()
    {
        this._disposed = true;
        this.Model.Changed -= this.ApplyPreferences;
        if (this._investigations is not null)
        {
            this._investigations.WorkspacesChanged -= this.RefreshWorkspaces;
        }
    }

    internal async Task<bool> FlushForCloseAsync()
    {
        // A later save in another window cannot acknowledge an error in this one.
        Task pending;
        do
        {
            pending = this._lastSave;
            await pending;
        } while (pending != this._lastSave);

        var pause = this._saveFailurePending && this.IsSaveErrorOpen;
        this._saveFailurePending = false;
        return !pause;
    }

    partial void OnDefaultDataFontFamilyChanged(string value)
    {
        if (!this.UseCustomDataFont)
        {
            this.OnPropertyChanged(nameof(this.DataFont));
            this.OnPropertyChanged(nameof(this.DataFontFamily));
            var changed = new[] { nameof(this.DataFont) };
            this.Model.Notifications.Invoke(this.PreferencesChanged, handler => handler(changed));
        }
    }

    internal async Task LoadDefaultDataFontAsync(Func<string> load)
    {
        if (this._defaultDataFontRequested)
        {
            return;
        }

        this._defaultDataFontRequested = true;
        try
        {
            var family = await Task.Run(load);
            if (!string.IsNullOrWhiteSpace(family))
            {
                this.DefaultDataFontFamily = family;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Monospace font preference unavailable ({ex.GetType().Name}).");
        }
    }

    internal async Task LoadFontFamiliesAsync(Func<string[]> load)
    {
        if (this.IsLoadingFontFamilies || this.FontFamilies is not null)
        {
            return;
        }

        this.IsLoadingFontFamilies = true;
        this.FontFamiliesError = null;
        try
        {
            this.FontFamilies = await Task.Run(() => load().Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
        }
        catch (Exception)
        {
            this.FontFamiliesError = AppStrings.Settings_FontsUnavailable;
        }
        finally
        {
            this.IsLoadingFontFamilies = false;
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLogging.Folder);
            Process.Start(new ProcessStartInfo(AppLogging.Folder) { UseShellExecute = true });
            this.IsLogsErrorOpen = false;
            this.LogsError = null;
        }
        catch (Exception ex)
        {
            this.LogsError = ex.Message;
            this.IsLogsErrorOpen = true;
        }
    }

    [RelayCommand]
    private void SetWebSearchUrl(string url)
    {
        this.WebSearchUrl = url;
    }

    [RelayCommand]
    private void ToggleToolbarButton(ToolbarButtons button)
    {
        var buttons = this.ToolbarButtons ^ button;
        this.Update(Preference.ToolbarButtons.Set(buttons), nameof(this.ToolbarButtons));
    }

    [RelayCommand]
    private void HideToolbarButton(ToolbarButtons button)
    {
        var buttons = this.ToolbarButtons & ~button;
        this.Update(Preference.ToolbarButtons.Set(buttons), nameof(this.ToolbarButtons));
    }

    /// <summary>The saved column layout for a list, or null to use the list's defaults.</summary>
    internal ColumnLayout? ColumnLayout(string listId)
    {
        return this._pendingLayouts.GetValueOrDefault(listId) ?? this._layouts.GetValueOrDefault(listId);
    }

    internal void SaveColumnLayout(string listId, ColumnLayout layout)
    {
        var current = this.ColumnLayout(listId);
        if (current is not null && current.IsEquivalentTo(layout))
        {
            return;
        }

        var snapshot = layout with { Columns = layout.Columns.ToImmutableArray() };
        if (this.Update(
                new PreferenceChange.Layout(this._layoutKey, listId, snapshot), nameof(this.ColumnLayout), saved =>
                {
                    if (saved)
                    {
                        this._layouts[listId] = snapshot;
                    }

                    if (ReferenceEquals(this._pendingLayouts.GetValueOrDefault(listId), snapshot))
                    {
                        this._pendingLayouts.Remove(listId);
                    }
                }))
        {
            this._pendingLayouts[listId] = snapshot;
        }
    }

    /// <summary>Replaces the registry list's visible columns and their order.</summary>
    internal void SetListColumns(IReadOnlyList<RegistrySortColumn> columns)
    {
        if (columns.Count > 0 && !columns.SequenceEqual(this.Model.ListColumns))
        {
            this.SaveColumns(columns.Distinct().ToArray());
        }
    }

    [RelayCommand]
    private void ToggleColumn(RegistrySortColumn column)
    {
        var visible = this.ListColumns.ToList();
        if (visible.Contains(column))
        {
            if (visible.Count == 1)
            {
                return;
            }

            visible.Remove(column);
        }
        else
        {
            visible.Add(column);
        }

        this.SaveColumns(visible.ToArray());
    }

    [RelayCommand]
    private void MoveColumnLeft(RegistrySortColumn column)
    {
        this.MoveColumn(column, this.Model.ListColumns.IndexOf(column) - 1);
    }

    [RelayCommand]
    private void MoveColumnRight(RegistrySortColumn column)
    {
        this.MoveColumn(column, this.Model.ListColumns.IndexOf(column) + 1);
    }

    internal void MoveColumn(RegistrySortColumn column, int destination)
    {
        var visible = this.ListColumns.ToList();
        var index = visible.IndexOf(column);
        if (index < 0 || destination < 0 || destination >= visible.Count || index == destination)
        {
            return;
        }

        visible.RemoveAt(index);
        visible.Insert(destination, column);
        this.SaveColumns(visible.ToArray());
    }

    private void SaveColumns(RegistrySortColumn[] columns)
    {
        this.Update(Preference.ListColumns.Set(columns.ToImmutableArray()), nameof(this.ListColumns));
    }

    private bool Update(PreferenceChange change, [CallerMemberName] string property = "", Action<bool>? finish = null)
    {
        var version = this._editVersion + 1;
        try
        {
            var (save, refresh) = this.Model.Update(change, Completed);
            if (save is not null)
            {
                this._lastSave = save;
                this._editVersion = version;
                return true;
            }

            if (refresh)
            {
                this.OnPropertyChanged(property);
            }
        }
        catch (ArgumentException ex)
        {
            this._editVersion = version;
            this.ReportSaveFailure(ex, property);
        }

        return false;

        void Completed(Exception? failure)
        {
            if (this._disposed)
            {
                return;
            }

            finish?.Invoke(failure is null);
            if (failure is not null)
            {
                this._saveFailurePending = true;
                this.ReportSaveFailure(failure, property);
            }
            else if (version == this._editVersion)
            {
                this.ClearSaveError();
            }
        }
    }

    private void ReportSaveFailure(Exception error, string property)
    {
        this.SaveError = error.Message;
        this.IsSaveErrorOpen = true;
        this.OnPropertyChanged(property);
        this.Model.Notifications.Invoke(this.SaveFailed, handler => handler(error));
    }

    private void ClearSaveError()
    {
        this._saveFailurePending = false;
        this.IsSaveErrorOpen = false;
        this.SaveError = null;
    }

    private void ApplyPreferences(IReadOnlyList<string> properties)
    {
        foreach (var property in properties)
        {
            switch (property)
            {
                case nameof(AppPreferences.StartupMode):
                    this.OnPropertyChanged(nameof(this.StartupModeIndex));
                    this.OnPropertyChanged(nameof(this.UsesStartupWorkspace));
                    this.OnPropertyChanged(nameof(this.CanChooseStartupWorkspace));
                    break;
                case nameof(AppPreferences.DataFont):
                    this.OnPropertyChanged(nameof(this.UseCustomDataFont));
                    this.OnPropertyChanged(nameof(this.DataFontFamily));
                    this.OnPropertyChanged(nameof(this.DataFontSize));
                    break;
                case nameof(AppPreferences.FontSize):
                    if (!this.UseCustomDataFont && !properties.Contains(nameof(AppPreferences.DataFont)))
                    {
                        this.OnPropertyChanged(nameof(this.DataFontSize));
                    }

                    break;
                case nameof(AppPreferences.EditorFont):
                    this.OnPropertyChanged(nameof(this.EditorFontFamily));
                    this.OnPropertyChanged(nameof(this.EditorFontSize));
                    break;
                default:
                    this.OnPropertyChanged(
                        property switch
                        {
                            nameof(AppPreferences.Theme) => nameof(this.ThemeIndex),
                            nameof(AppPreferences.Language) => nameof(this.LanguageIndex),
                            nameof(AppPreferences.Backdrop) => nameof(this.BackdropIndex),
                            nameof(AppPreferences.StartupWorkspace) => nameof(this.StartupWorkspaceIndex),
                            nameof(AppPreferences.NewTabMode) => nameof(this.NewTabModeIndex),
                            nameof(AppPreferences.IconColor) => nameof(this.IconColorIndex),
                            nameof(AppPreferences.RegistryFileLayout) => nameof(this.EditorLayoutIndex),
                            nameof(AppPreferences.ForwardButtonMode) => nameof(this.ForwardButtonModeIndex),
                            nameof(AppPreferences.AgentChatSendOnEnter) => nameof(this.AgentChatEnterBehaviorIndex),
                            nameof(AppPreferences.AgentChatShortcut) => nameof(this.AgentChatShortcutLabel),
                            _ => property
                        });
                    break;
            }
        }

        this.Model.Notifications.Invoke(this.PreferencesChanged, handler => handler(properties));
    }
}
