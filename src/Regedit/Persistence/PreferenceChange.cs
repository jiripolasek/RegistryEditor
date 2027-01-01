// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Immutable;
using JPSoftworks.Regedit.Models.Lists;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;

namespace JPSoftworks.Regedit.Persistence;

/// <summary>A shared preference defines how to read, compare and replace its value in a snapshot.</summary>
internal abstract class Preference(string name)
{
    private static readonly List<Preference> Fields = [];

    internal static readonly Preference<string> Theme = Define(
        nameof(PreferenceSnapshot.Theme), s => s.Theme, (s, v) => s with { Theme = v });

    internal static readonly Preference<string?> Language = Define(
        nameof(PreferenceSnapshot.Language), s => s.Language, (s, v) => s with { Language = v });

    internal static readonly Preference<string> Backdrop = Define(
        nameof(PreferenceSnapshot.Backdrop), s => s.Backdrop, (s, v) => s with { Backdrop = v });

    internal static readonly Preference<IconColorMode> IconColor = Define(
        nameof(PreferenceSnapshot.IconColor), s => s.IconColor, (s, v) => s with { IconColor = v });

    internal static readonly Preference<string> WebSearchUrl = Define(
        nameof(PreferenceSnapshot.WebSearchUrl), s => s.WebSearchUrl, (s, v) => s with { WebSearchUrl = v });

    // FontSize remains observable for automatic data fonts. FontFamily is only retained for profile compatibility.
    internal static readonly Preference<double> FontSize = Define(
        nameof(PreferenceSnapshot.FontSize), s => s.FontSize, (s, v) => s with { FontSize = v });

    internal static readonly Preference<double> ListRowPadding = Define(
        nameof(PreferenceSnapshot.ListRowPadding), s => s.ListRowPadding, (s, v) => s with { ListRowPadding = v });

    internal static readonly Preference<RegistryFont?> DataFont = Define(
        nameof(PreferenceSnapshot.DataFont), s => s.DataFont, (s, v) => s with { DataFont = v });

    internal static readonly Preference<RegistryFont> EditorFont = Define(
        nameof(PreferenceSnapshot.EditorFont), s => s.EditorFont, (s, v) => s with { EditorFont = v });

    internal static readonly Preference<RegistryFileLayout> RegistryFileLayout = Define(
        nameof(PreferenceSnapshot.RegistryFileLayout), s => s.RegistryFileLayout, (s, v) => s with { RegistryFileLayout = v });

    internal static readonly Preference<string> PowerShellPath = Define(
        nameof(PreferenceSnapshot.PowerShellPath), s => s.PowerShellPath, (s, v) => s with { PowerShellPath = v });

    internal static readonly Preference<bool> OfferWindowsPowerShellFallback = Define(
        nameof(PreferenceSnapshot.OfferWindowsPowerShellFallback), s => s.OfferWindowsPowerShellFallback,
        (s, v) => s with { OfferWindowsPowerShellFallback = v });

    internal static readonly Preference<bool> ExperimentalTerminalEnabled = Define(
        nameof(PreferenceSnapshot.ExperimentalTerminalEnabled), s => s.ExperimentalTerminalEnabled,
        (s, v) => s with { ExperimentalTerminalEnabled = v });

    internal static readonly Preference<string> TerminalFontFamily = Define(
        nameof(PreferenceSnapshot.TerminalFontFamily), s => s.TerminalFontFamily, (s, v) => s with { TerminalFontFamily = v });

    internal static readonly Preference<int> TerminalFontSize = Define(
        nameof(PreferenceSnapshot.TerminalFontSize), s => s.TerminalFontSize, (s, v) => s with { TerminalFontSize = v });

    internal static readonly Preference<bool> ShowListToolbar = Define(
        nameof(PreferenceSnapshot.ShowListToolbar), s => s.ShowListToolbar, (s, v) => s with { ShowListToolbar = v });

    internal static readonly Preference<bool> PanelTabsAtBottom = Define(
        nameof(PreferenceSnapshot.PanelTabsAtBottom), s => s.PanelTabsAtBottom, (s, v) => s with { PanelTabsAtBottom = v });

    internal static readonly Preference<StartupMode> StartupMode = Define(
        nameof(PreferenceSnapshot.StartupMode), s => s.StartupMode, (s, v) => s with { StartupMode = v });

    internal static readonly Preference<string?> StartupWorkspace = Define(
        nameof(PreferenceSnapshot.StartupWorkspace), s => s.StartupWorkspace, (s, v) => s with { StartupWorkspace = v });

    internal static readonly Preference<NewTabMode> NewTabMode = Define(
        nameof(PreferenceSnapshot.NewTabMode), s => s.NewTabMode, (s, v) => s with { NewTabMode = v });

    internal static readonly Preference<bool> ConfirmCloseMultipleTabs = Define(
        nameof(PreferenceSnapshot.ConfirmCloseMultipleTabs), s => s.ConfirmCloseMultipleTabs,
        (s, v) => s with { ConfirmCloseMultipleTabs = v });

    internal static readonly Preference<ImmutableArray<string>> DismissedRegeditOverrides = Define(
        nameof(PreferenceSnapshot.DismissedRegeditOverrides), s => s.DismissedRegeditOverrides,
        (s, v) => s with { DismissedRegeditOverrides = v },
        (left, right) => left.AsSpan().SequenceEqual(right.AsSpan()));

    internal static readonly Preference<bool> AgentChatSendOnEnter = Define(
        nameof(PreferenceSnapshot.AgentChatSendOnEnter), s => s.AgentChatSendOnEnter, (s, v) => s with { AgentChatSendOnEnter = v });

    internal static readonly Preference<AgentChatShortcut?> AgentChatShortcut = Define(
        nameof(PreferenceSnapshot.AgentChatShortcut), s => s.AgentChatShortcut, (s, v) => s with { AgentChatShortcut = v });

    internal static readonly Preference<bool> ShowBackButton = Define(
        nameof(PreferenceSnapshot.ShowBackButton), s => s.ShowBackButton, (s, v) => s with { ShowBackButton = v });

    internal static readonly Preference<ForwardButtonMode> ForwardButtonMode = Define(
        nameof(PreferenceSnapshot.ForwardButtonMode), s => s.ForwardButtonMode, (s, v) => s with { ForwardButtonMode = v });

    internal static readonly Preference<bool> ShowUpButton = Define(
        nameof(PreferenceSnapshot.ShowUpButton), s => s.ShowUpButton, (s, v) => s with { ShowUpButton = v });

    internal static readonly Preference<bool> ShowRefreshButton = Define(
        nameof(PreferenceSnapshot.ShowRefreshButton), s => s.ShowRefreshButton, (s, v) => s with { ShowRefreshButton = v });

    internal static readonly Preference<bool> ShowSearchBox = Define(
        nameof(PreferenceSnapshot.ShowSearchBox), s => s.ShowSearchBox, (s, v) => s with { ShowSearchBox = v });

    internal static readonly Preference<ToolbarButtons> ToolbarButtons = Define(
        nameof(PreferenceSnapshot.ToolbarButtons), s => s.ToolbarButtons, (s, v) => s with { ToolbarButtons = v });

    internal static readonly Preference<bool> ShowFavoritesBar = Define(
        nameof(PreferenceSnapshot.ShowFavoritesBar), s => s.ShowFavoritesBar, (s, v) => s with { ShowFavoritesBar = v });

    internal static readonly Preference<bool> OpenFavoritesMenu = Define(
        nameof(PreferenceSnapshot.OpenFavoritesMenu), s => s.OpenFavoritesMenu, (s, v) => s with { OpenFavoritesMenu = v });

    internal static readonly Preference<ImmutableArray<RegistrySortColumn>> ListColumns = Define(
        nameof(PreferenceSnapshot.ListColumns), s => s.ListColumns, (s, v) => s with { ListColumns = v },
        (left, right) => left.AsSpan().SequenceEqual(right.AsSpan()));

    internal static readonly Preference<bool> ShowStatusBar = Define(
        nameof(PreferenceSnapshot.ShowStatusBar), s => s.ShowStatusBar, (s, v) => s with { ShowStatusBar = v });

    internal static readonly Preference<bool> AlwaysShowAddressAsText = Define(
        nameof(PreferenceSnapshot.AlwaysShowAddressAsText), s => s.AlwaysShowAddressAsText,
        (s, v) => s with { AlwaysShowAddressAsText = v });

    internal static readonly Preference<bool> ShowKeysInList = Define(
        nameof(PreferenceSnapshot.ShowKeysInList), s => s.ShowKeysInList, (s, v) => s with { ShowKeysInList = v });

    internal static readonly Preference<bool> ShowParentKeyInList = Define(
        nameof(PreferenceSnapshot.ShowParentKeyInList), s => s.ShowParentKeyInList, (s, v) => s with { ShowParentKeyInList = v });

    internal static readonly Preference<bool> AutoSyncTree = Define(
        nameof(PreferenceSnapshot.AutoSyncTree), s => s.AutoSyncTree, (s, v) => s with { AutoSyncTree = v });

    internal static readonly Preference<bool> CheckRemoteSubKeys = Define(
        nameof(PreferenceSnapshot.CheckRemoteSubKeys), s => s.CheckRemoteSubKeys, (s, v) => s with { CheckRemoteSubKeys = v });

    internal static readonly Preference<bool> ShowValuePreview = Define(
        nameof(PreferenceSnapshot.ShowValuePreview), s => s.ShowValuePreview, (s, v) => s with { ShowValuePreview = v });

    internal string Name { get; } = name;

    internal static bool IsShared(string name)
    {
        return Fields.Exists(field => field.Name == name);
    }

    internal static IEnumerable<string> Changed(PreferenceSnapshot before, PreferenceSnapshot after)
    {
        foreach (var field in Fields)
        {
            if (field.Differs(before, after))
            {
                yield return field.Name;
            }
        }
    }

    private static Preference<T> Define<T>(
        string name,
        Func<PreferenceSnapshot, T> read,
        Func<PreferenceSnapshot, T, PreferenceSnapshot> write,
        Func<T, T, bool>? equal = null)
    {
        var field = new Preference<T>(name, read, write, equal ?? EqualityComparer<T>.Default.Equals);
        Fields.Add(field);
        return field;
    }

    internal abstract bool Differs(PreferenceSnapshot before, PreferenceSnapshot after);
}

internal sealed class Preference<T>(
    string name,
    Func<PreferenceSnapshot, T> read,
    Func<PreferenceSnapshot, T, PreferenceSnapshot> write,
    Func<T, T, bool> equal) : Preference(name)
{
    internal override bool Differs(PreferenceSnapshot before, PreferenceSnapshot after)
    {
        return !equal(read(before), read(after));
    }

    internal PreferenceChange Set(T value)
    {
        return new Change(this, value);
    }

    private T Read(PreferenceSnapshot snapshot) => read(snapshot);

    private bool Matches(PreferenceSnapshot current, T value) => equal(read(current), value);

    private PreferenceSnapshot Write(PreferenceSnapshot current, T value) => write(current, value);

    private sealed record Change(Preference<T> Field, T Value) : PreferenceChange(Field.Name)
    {
        internal override PreferenceSnapshot ApplyTo(PreferenceSnapshot current)
        {
            return this.Field.Write(current, this.Value);
        }

        internal override bool IsCurrent(PreferenceSnapshot current)
        {
            return this.Field.Matches(current, this.Value);
        }

        internal override PreferenceChange Normalized(PreferenceSnapshot validated)
        {
            return this.IsCurrent(validated) ? this : this.Field.Set(this.Field.Read(validated));
        }
    }
}

internal abstract record PreferenceChange(string Key)
{
    internal abstract PreferenceSnapshot ApplyTo(PreferenceSnapshot current);

    internal virtual bool IsCurrent(PreferenceSnapshot current) => false;

    internal virtual PreferenceChange Normalized(PreferenceSnapshot validated) => this;

    internal sealed record Layout(string WindowId, string ListId, ColumnLayout Value) : PreferenceChange(WindowId + ListId)
    {
        internal override PreferenceSnapshot ApplyTo(PreferenceSnapshot current)
        {
            return current with { ColumnLayouts = current.ColumnLayouts.SetItem(this.ListId, this.Value) };
        }
    }
}
