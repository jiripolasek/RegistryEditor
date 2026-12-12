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
        picker.FileTypeChoices.Add("Registry file", new List<string> { ".reg" });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public async Task<RegistryFileSaveChoice> ConfirmChangesAsync(string fileName)
    {
        var dialog = new AppDialog(
            "Unsaved registry file", $"Save changes to {fileName}?", "Save", defaultButton: ContentDialogButton.Close)
        {
            SecondaryButtonText = "Discard"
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
            "Import registry file?",
            $"Import the current editor contents of {fileName} into this computer's {(view == RegistryView.Registry32 ? "32" : "64")}-bit registry?\n\n"
            + "This can add, replace, or delete keys and values anywhere on this computer. Import can partially succeed before an error and cannot be automatically undone. The original file is not changed.",
            "Import", defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmProposalAsync(RegistryProposal proposal)
    {
        var view = proposal.Target.View == RegistryView.Registry32 ? "32-bit" : "64-bit";
        var count = proposal.Edits.Count;
        var usesSubkeys = proposal.Edits.Any(edit => !edit.Key.IsSameLocation(proposal.Target));
        var editCount = $"{count} value {(count == 1 ? "edit" : "edits")}";
        var scope = usesSubkeys ? "within the branch" : "in";
        var renameIntro = count == 0 ? "Rename this key" : $"Apply {editCount}, then rename {proposal.Target.Name}";
        var message = proposal.RenameDestination is { } destination
            ? $"{renameIntro} in the {view} registry view?\n\n{proposal.Target.Address}\n→ {destination.Address}\n\nThe change journal records each change."
            : $"Apply {editCount} {scope} {proposal.Target.Address} ({view})? The change journal records each edit.";
        var dialog = new AppDialog("Apply registry proposal?", message, "Apply", defaultButton: ContentDialogButton.Close);
        return await this.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> ShowAsync(AppDialog dialog)
    {
        dialog.XamlRoot = this._owner.XamlRoot;
        dialog.RequestedTheme = this._owner.ActualTheme;
        return await dialog.ShowAsync();
    }
}
