// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace JPSoftworks.Regedit.Views.Pages;

// Each use of a template gets its own controls and automation IDs, backed by the same preferences.
internal sealed record SettingsEditor(SettingsViewModel ViewModel, string AutomationId, string[]? Options)
{
    public static bool ToolbarButtonChecked(ToolbarButtons selected, ToolbarButtons button) => (selected & button) != 0;
}

internal sealed class SettingsSearchRow(SettingsSearchItem item, SettingsCard? source, string[] terms, bool canRestore) : ObservableObject
{
    private string? _workspaceHint;

    public SettingsSearchItem Item { get; } = item;

    public DataTemplate? Template { get; } = (source?.Content as ContentPresenter)?.ContentTemplate;

    public SettingsEditor? Editor { get; } = source?.Content is ContentPresenter { Content: SettingsEditor editor }
        ? editor with { AutomationId = $"SettingsResult{item.Target}Editor" }
        : null;

    public bool IsLanguageEditor => this.Item.Target == SettingsTarget.AppLanguage;

    public AppPreferences? Preferences => this.Editor?.ViewModel.Model;

    public bool CanRestore { get; } = canRestore;

    public Visibility RestoreVisibility => this.CanRestore ? Visibility.Visible : Visibility.Collapsed;

    public string RestoreId => $"SettingsResult{this.Item.Target}Restore";

    public string RestoreLabel => string.Format(AppStrings.Settings_RestoreFormat, this.Item.AccessibleName);

    public object Header => this.Highlight(this.Item.Title);

    public object? Description
    {
        get
        {
            var text = this._workspaceHint ?? this.Item.Description ?? (this.Item.Group is null ? this.Item.Location : null);
            if (this.Item.MatchingOption(terms) is { } option)
            {
                var match = string.Format(AppStrings.SettingsSearch_MatchingOptionFormat, option);
                text = text is null ? match : $"{text}\n{match}";
            }

            return text is null ? null : this.Highlight(text, caption: true);
        }
    }

    public string? Preview
    {
        get;
        private set => this.SetProperty(ref field, value);
    }

    private object Highlight(string text, bool caption = false)
    {
        TextBlock? block = null;
        var offset = 0;
        foreach (var (start, length) in SettingsSearchItem.Highlights(text, terms))
        {
            block ??= new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = caption ? 12 : 14 };
            if (offset < start)
            {
                block.Inlines.Add(new Run { Text = text[offset..start] });
            }

            offset = start + length;
            block.Inlines.Add(new Run { Text = text[start..offset], FontWeight = FontWeights.Bold });
        }

        if (block is null)
        {
            return text;
        }

        if (offset < text.Length)
        {
            block.Inlines.Add(new Run { Text = text[offset..] });
        }

        return block;
    }

    // Keep live values out of the search index, including any user-supplied paths.
    public void UpdatePreview(SettingsViewModel settings)
    {
        if (this.Item.Target == SettingsTarget.StartupWorkspace)
        {
            this.SetProperty(ref this._workspaceHint, settings.StartupWorkspaceHint, nameof(this.Description));
            return;
        }

        this.Preview = this.Item.Target switch
        {
            SettingsTarget.EnableTerminal => settings.ExperimentalTerminalEnabled
                ? AppStrings.Settings_TerminalOn
                : AppStrings.Settings_TerminalOff,
            SettingsTarget.PowerShellPath => string.IsNullOrEmpty(settings.PowerShellPath)
                ? AppStrings.Settings_AutomaticPowerShellPath
                : settings.PowerShellPath,
            SettingsTarget.DataFontFamily => settings.DataFontFamily,
            SettingsTarget.DataFontSize => settings.DataFontSize.ToString(CultureInfo.CurrentCulture),
            SettingsTarget.EditorFontFamily => settings.EditorFontFamily,
            SettingsTarget.EditorFontSize => settings.EditorFontSize.ToString(CultureInfo.CurrentCulture),
            SettingsTarget.TerminalFontFamily => settings.TerminalFontFamily,
            SettingsTarget.TerminalFontSize => settings.TerminalFontSize.ToString(CultureInfo.CurrentCulture),
            _ => null
        };
    }
}

internal sealed partial class SettingsSearchTemplates : DataTemplateSelector
{
    public DataTemplate Heading { get; set; } = null!;

    public DataTemplate Editable { get; set; } = null!;

    public DataTemplate Link { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item) => item switch
    {
        SettingsSearchRow { Item.IsHeading: true } => this.Heading,
        SettingsSearchRow { Editor: not null } => this.Editable,
        _ => this.Link
    };

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => this.SelectTemplateCore(item);
}
