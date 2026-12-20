// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Import;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Storage.Pickers;

namespace JPSoftworks.Regedit.Dialogs;

internal sealed class RegistryFileDialogs : IRegistryFileDialogs
{
    private readonly nint _handle;
    private readonly FrameworkElement _owner;

    internal RegistryFileDialogs(nint handle, FrameworkElement owner)
    {
        this._handle = handle;
        this._owner = owner;
    }

    public async Task<string?> PickOpenAsync()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, this._handle);
        picker.FileTypeFilter.Add(".reg");
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public async Task<string?> PickSaveAsync(string currentFile)
    {
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(currentFile) };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, this._handle);
        picker.FileTypeChoices.Add(AppStrings.FileType_RegistryFile, new List<string> { ".reg" });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public async Task<RegistryFileSaveChoice> ConfirmChangesAsync(string fileName)
    {
        var dialog = new AppDialog(
            AppStrings.Window_UnsavedRegistryFile, string.Format(AppStrings.RegistryFileDialog_ConfirmSaveFile, fileName),
            AppStrings.Dialog_Save, defaultButton: ContentDialogButton.Close)
        {
            SecondaryButtonText = AppStrings.RegistryFileDialog_Discard
        };
        return await this.ShowAsync(dialog) switch
        {
            ContentDialogResult.Primary => RegistryFileSaveChoice.Save,
            ContentDialogResult.Secondary => RegistryFileSaveChoice.Discard,
            _ => RegistryFileSaveChoice.Cancel
        };
    }

    public async Task<bool> ConfirmImportAsync(string fileName, RegistryView view)
    {
        var dialog = new AppDialog(
            AppStrings.RegistryFileImport_ImportRegistryFileQuestion,
            string.Format(AppStrings.RegistryFileImport_ConfirmImportFile, fileName, (view == RegistryView.Registry32 ? "32" : "64")),
            AppStrings.RegistryFileDialog_Import, defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmProposalAsync(RegistryProposal proposal)
    {
        var view = proposal.Target.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64;
        var count = proposal.Edits.Count;
        var usesSubkeys = proposal.Edits.Any(edit => !edit.Key.IsSameLocation(proposal.Target));
        var editCount = string.Format(
            count == 1 ? AppStrings.AgentProposal_ValueEditCountSingular : AppStrings.AgentProposal_ValueEditCountPlural, count);
        var scope = usesSubkeys ? AppStrings.RegistryFileDialog_WithinTheBranch : AppStrings.RegistryFileDialog_RegistryFileIn;
        var renameIntro = count == 0
            ? AppStrings.AgentProposal_RenameThisKey
            : string.Format(AppStrings.AgentProposal_ApplyEditsThenRename, editCount, proposal.Target.Name);
        var message = proposal.RenameDestination is { } destination
            ? string.Format(AppStrings.AgentProposal_ConfirmProposalRename, renameIntro, view, proposal.Target.Address, destination.Address)
            : string.Format(AppStrings.AgentProposal_ConfirmProposalApply, editCount, scope, proposal.Target.Address, view);
        var dialog = new AppDialog(
            AppStrings.AgentProposal_ApplyQuestion, message, AppStrings.RegistryFileDialog_Apply, defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> ShowAsync(AppDialog dialog)
    {
        dialog.XamlRoot = this._owner.XamlRoot;
        dialog.RequestedTheme = this._owner.ActualTheme;
        return await dialog.ShowAsync();
    }
}
