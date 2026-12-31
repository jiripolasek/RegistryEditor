// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Models.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Views.Tools;

public sealed partial class ToolView
{
    private MenuFlyout? CreateNoteMenu()
    {
        if (this.SelectedNoteRow is null)
        {
            return null;
        }

        var menu = new MenuFlyout();
        var notes = this.Notes!;
        ListContextMenu.Add(
            menu, AppStrings.NoteCommand_EditNote, () => this.SetDetailsExpanded(true), notes.HasNote, icon: Symbol.Edit,
            shortcut: "Enter");
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = notes.OpenLabel, Command = notes.OpenCommand, Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.OpenFile) }
            });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.RegistryCommand_CopyPath, Command = notes.CopyPathCommand, Icon = new PreparedIcon { Glyph = "\uE62F" }
            });
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.NoteCommand_CopyNote,
                Command = notes.CopyNoteCommand,
                Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.Copy) }
            });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.NoteCommand_DeleteNote,
                Command = notes.DeleteCommand,
                Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.Delete) },
                KeyboardAcceleratorTextOverride = "Del"
            });
        return menu;
    }

    private MenuFlyout CreateResultMenu()
    {
        this.RefreshCommands();
        var menu = new MenuFlyout();
        var selected = this.Selected;
        var location = selected.Length != 1
            ? null
            : selected[0].Source switch
            {
                WatchObservation observation => observation.Change.Location,
                JournalEntry entry => entry.Before.FirstOrDefault()?.Scope.Location ?? entry.ActivityLocation,
                _ => null
            };
        ListContextMenu.Add(
            menu, AppStrings.ToolPanel_ShowDetails, () => this.SetDetailsExpanded(true), selected.Length == 1, icon: Symbol.View,
            shortcut: "Enter / Alt+P");
        ListContextMenu.Add(
            menu, AppStrings.NoteCommand_OpenKey,
            async () => await this.RunAsync(() => this._window.ViewModel.NavigateFromToolsAsync(location!)), location is not null,
            icon: Symbol.OpenFile);
        ListContextMenu.Add(
            menu, AppStrings.Navigation_OpenInNewTab,
            async () => await this.RunAsync(() => this._window.ViewModel.NavigateFromToolsAsync(location!, true)), location is not null,
            iconSource: (IconSource)Application.Current.Resources["OpenInNewTabIcon"]);
        menu.Items.Add(new MenuFlyoutSeparator());
        var actions = this.ResultActions;
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.RegistryCommand_CopyPath, Command = actions.CopyPathsCommand, Icon = new PreparedIcon { Glyph = "\uE62F" }
            });
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.ResultCommand_CopyResults,
                Command = actions.CopyResultsCommand,
                Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.Copy) }
            });
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.ScriptCommand_CopyPowerShell,
                Command = actions.CopyPowerShellCommand,
                Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.Copy) }
            });
        ListContextMenu.Add(
            menu, AppStrings.ScriptCommand_ReviewPowerShellScriptEllipsis,
            async () => await this._window.ReviewPowerShellScriptAsync(actions.SelectedChanges),
            actions.CopyPowerShellCommand.CanExecute(null));
        menu.Items.Add(
            new MenuFlyoutItem
            {
                Text = AppStrings.ScriptCommand_CopyRegExeCommand,
                Command = actions.CopyRegExeCommand,
                Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(Symbol.Copy) }
            });
        if (this.JournalSurface is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var command in this._commands.Where(command => command.AutomationId is "JournalRevert" or "JournalArchive"))
            {
                menu.Items.Add(
                    new MenuFlyoutItem
                    {
                        Text = command.Label,
                        Command = command.Command,
                        CommandParameter = command.CommandParameter,
                        Icon = new PreparedIcon { Glyph = SymbolGlyphs.Get(command.Symbol) }
                    });
            }
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        ListContextMenu.Add(
            menu, AppStrings.Selection_SelectAll, () => this.Results.SelectAll(), this.Rows.Count > 0, icon: Symbol.SelectAll,
            shortcut: "Ctrl+A");
        return menu;
    }
}
