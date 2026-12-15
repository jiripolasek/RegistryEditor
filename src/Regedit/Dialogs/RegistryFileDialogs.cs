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
        picker.FileTypeChoices.Add(AppStrings.RegistryFile, new List<string> { ".reg" });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public async Task<RegistryFileSaveChoice> ConfirmChangesAsync(string fileName)
    {
        var dialog = new AppDialog(
            AppStrings.UnsavedRegistryFile, string.Format(AppStrings.ConfirmSaveFile, fileName), AppStrings.Save,
            defaultButton: ContentDialogButton.Close) { SecondaryButtonText = AppStrings.Discard };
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
            AppStrings.ImportRegistryFileQuestion,
            string.Format(AppStrings.ConfirmImportFile, fileName, (view == RegistryView.Registry32 ? "32" : "64")), AppStrings.Import,
            defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmProposalAsync(RegistryProposal proposal)
    {
        var view = proposal.Target.View == RegistryView.Registry32 ? AppStrings.View32Bit : AppStrings.View64Bit;
        var count = proposal.Edits.Count;
        var usesSubkeys = proposal.Edits.Any(edit => !edit.Key.IsSameLocation(proposal.Target));
        var editCount = string.Format(count == 1 ? AppStrings.ValueEditCountSingular : AppStrings.ValueEditCountPlural, count);
        var scope = usesSubkeys ? AppStrings.WithinTheBranch : AppStrings.RegistryFileIn;
        var renameIntro = count == 0
            ? AppStrings.RenameThisKey
            : string.Format(AppStrings.ApplyEditsThenRename, editCount, proposal.Target.Name);
        var message = proposal.RenameDestination is { } destination
            ? string.Format(AppStrings.ConfirmProposalRename, renameIntro, view, proposal.Target.Address, destination.Address)
            : string.Format(AppStrings.ConfirmProposalApply, editCount, scope, proposal.Target.Address, view);
        var dialog = new AppDialog(
            AppStrings.ApplyRegistryProposalQuestion, message, AppStrings.Apply, defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> ShowAsync(AppDialog dialog)
    {
        dialog.XamlRoot = this._owner.XamlRoot;
        dialog.RequestedTheme = this._owner.ActualTheme;
        return await dialog.ShowAsync();
    }
}
