// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;

namespace JPSoftworks.Regedit.Services;

/// <summary>Live preferences for all windows on the application's UI thread.</summary>
internal sealed class AppPreferences : INotifyPropertyChanged
{
    internal event Action<IReadOnlyList<string>>? Changed;

    private readonly PreferenceWriter _writer;
    private readonly Func<string?, bool?>? _readCloseConfirmation;
    private readonly string? _startupLanguage;
    private string? _savedLanguage;
    private bool _languageRestartDeferred;
    private PreferenceSnapshot _values;
    private bool _notifying;
    private long _confirmationVersion;

    internal PreferenceNotifications Notifications => this._writer.Notifications;

    public string Theme => this._values.Theme;

    public string? Language => this._values.Language;

    public bool ShowLanguageRestart =>
        !this._languageRestartDeferred && this.Language == this._savedLanguage && this.Language != this._startupLanguage;

    public string Backdrop => this._values.Backdrop;

    public IconColorMode IconColor => this._values.IconColor;

    public string WebSearchUrl => this._values.WebSearchUrl;

    public double FontSize => this._values.FontSize;

    public double ListRowPadding => this._values.ListRowPadding;

    public RegistryFont? DataFont => this._values.DataFont;

    public RegistryFont EditorFont => this._values.EditorFont;

    public RegistryFileLayout RegistryFileLayout => this._values.RegistryFileLayout;

    public string PowerShellPath => this._values.PowerShellPath;

    public bool OfferWindowsPowerShellFallback => this._values.OfferWindowsPowerShellFallback;

    public bool ExperimentalTerminalEnabled => this._values.ExperimentalTerminalEnabled;

    public string TerminalFontFamily => this._values.TerminalFontFamily;

    public int TerminalFontSize => this._values.TerminalFontSize;

    public bool ShowListToolbar => this._values.ShowListToolbar;

    public bool PanelTabsAtBottom => this._values.PanelTabsAtBottom;

    public StartupMode StartupMode => this._values.StartupMode;

    public string? StartupWorkspace => this._values.StartupWorkspace;

    public NewTabMode NewTabMode => this._values.NewTabMode;

    public bool ConfirmCloseMultipleTabs => this._values.ConfirmCloseMultipleTabs;

    public ImmutableArray<string> DismissedRegeditOverrides => this._values.DismissedRegeditOverrides;

    public bool AgentChatSendOnEnter => this._values.AgentChatSendOnEnter;

    public AgentChatShortcut? AgentChatShortcut => this._values.AgentChatShortcut;

    public bool ShowBackButton => this._values.ShowBackButton;

    public ForwardButtonMode ForwardButtonMode => this._values.ForwardButtonMode;

    public bool ShowUpButton => this._values.ShowUpButton;

    public bool ShowRefreshButton => this._values.ShowRefreshButton;

    public bool ShowSearchBox => this._values.ShowSearchBox;

    public ToolbarButtons ToolbarButtons => this._values.ToolbarButtons;

    public bool ShowFavoritesBar => this._values.ShowFavoritesBar;

    public bool OpenFavoritesMenu => this._values.OpenFavoritesMenu;

    public ReadOnlyCollection<RegistrySortColumn> ListColumns { get; private set; }

    public bool ShowStatusBar => this._values.ShowStatusBar;

    public bool AlwaysShowAddressAsText => this._values.AlwaysShowAddressAsText;

    public bool ShowKeysInList => this._values.ShowKeysInList;

    public bool ShowParentKeyInList => this._values.ShowParentKeyInList;

    public bool AutoSyncTree => this._values.AutoSyncTree;

    public bool CheckRemoteSubKeys => this._values.CheckRemoteSubKeys;

    public bool ShowValuePreview => this._values.ShowValuePreview;

    public AgentChatShortcut EffectiveAgentChatShortcut => this.AgentChatShortcut ?? AppSettings.DefaultAgentChatShortcut;

    internal AppPreferences(PreferenceWriter writer, Func<string?, bool?>? readCloseConfirmation = null)
    {
        this._writer = writer;
        this._readCloseConfirmation = readCloseConfirmation;
        this._values = writer.Saved;
        this._startupLanguage = this._savedLanguage = this.Language;
        this.ListColumns = Array.AsReadOnly(this._values.ListColumns.ToArray());
        writer.Reconciled += this.Apply;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name)
    {
        var args = new PropertyChangedEventArgs(name);
        this.Notifications.Invoke(this.PropertyChanged, handler => handler(this, args));
    }

    internal bool IsCurrent(PreferenceChange change) => change.IsCurrent(this._values);

    internal (Task<bool>? Save, bool Refresh) Update(PreferenceChange change, Action<Exception?> completed)
    {
        if (this._notifying || change.IsCurrent(this._values))
        {
            return default;
        }

        var next = change.ApplyTo(this._values).Validate();
        var normalized = change.Normalized(next);
        if (normalized.IsCurrent(this._values))
        {
            // The input changed, but trimming it produces the value the other windows already display.
            return (null, true);
        }

        var save = this._writer.Enqueue(normalized, completed);
        if (save is not null)
        {
            this.Apply(next);
        }

        return (save, false);
    }

    internal Task<bool> FlushAsync()
    {
        return this._writer.FlushAsync();
    }

    internal void DeferLanguageRestart()
    {
        this._languageRestartDeferred = true;
        this.OnPropertyChanged(nameof(this.ShowLanguageRestart));
    }

    internal async Task<bool> ShouldConfirmCloseAsync()
    {
        if (this._readCloseConfirmation is null || !this._writer.TryGetBaseline(nameof(this.ConfirmCloseMultipleTabs), out var known))
        {
            return this.ConfirmCloseMultipleTabs;
        }

        var version = this._confirmationVersion;
        var latest = await Task.Run(() => this._readCloseConfirmation(known));
        return version == this._confirmationVersion && latest.HasValue ? latest.Value : this.ConfirmCloseMultipleTabs;
    }

    private void Apply(PreferenceSnapshot saved)
    {
        // Selectors reflect pending edits. Offer a restart only once the writer has confirmed the language on disk.
        var wasVisible = this.ShowLanguageRestart;
        if (saved.Language != this._savedLanguage && this._writer.TryGetBaseline(nameof(this.Language), out _))
        {
            this._savedLanguage = saved.Language;
            this._languageRestartDeferred = false;
        }

        var changed = Preference.Changed(this._values, saved).ToList();
        if (saved.ConfirmCloseMultipleTabs != this.ConfirmCloseMultipleTabs)
        {
            this._confirmationVersion++;
        }

        if (changed.Contains(nameof(this.ListColumns)))
        {
            this.ListColumns = Array.AsReadOnly(saved.ListColumns.ToArray());
        }

        this._values = saved;
        if (wasVisible != this.ShowLanguageRestart)
        {
            this.OnPropertyChanged(nameof(this.ShowLanguageRestart));
        }

        if (changed.Count == 0)
        {
            return;
        }

        // Two-way bindings can call setters while the batch is being delivered.
        this._notifying = true;
        try
        {
            foreach (var name in changed)
            {
                this.OnPropertyChanged(name);
                if (name == nameof(this.AgentChatShortcut))
                {
                    this.OnPropertyChanged(nameof(this.EffectiveAgentChatShortcut));
                }
            }

            this.Notifications.Invoke(this.Changed, handler => handler(changed));
        }
        finally
        {
            this._notifying = false;
        }
    }
}
