// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Views.Files;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow
{
    private readonly List<RegistryFileWindow> _registryFileWindows = [];

    private async Task OpenRegistryFileAsync(string file, RegistryView view)
    {
        if (!this.ViewModel.CanOpenRegistryFile)
        {
            return;
        }

        await this.CreateRegistryFileWindow(view).OpenAsync(file);
    }

    internal async Task OpenRegistryProposalAsync(
        RegistryProposal proposal,
        Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>> apply)
    {
        if (!this.ViewModel.CanOpenRegistryFile)
        {
            return;
        }

        if (this._registryFileWindows.FirstOrDefault(window => window.ViewModel.IsForProposal(proposal)) is { } existing)
        {
            existing.Activate();
            return;
        }

        var preview = this.CreateRegistryFileWindow(proposal.Target.View, proposal, apply);
        preview.Activate();
        await preview.ViewModel.OpenProposalAsync();
    }

    private RegistryFileWindow CreateRegistryFileWindow(
        RegistryView view,
        RegistryProposal? proposal = null,
        Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>>? apply = null)
    {
        var preview = new RegistryFileWindow(
            this.AppWindow, this.Shell.RequestedTheme, this.Settings, this.Shell.XamlRoot.RasterizationScale,
            dialogs => this.RegistryMenu.CreateFilePreview(view, dialogs, proposal, apply));
        this.ViewModel.RegisterRegistryFile(preview.ViewModel);
        preview.ViewModel.OpenKeyRequested += this.ActivateForRegistryFileKey;
        preview.ViewModel.SettingsRequested += this.Activate;
        this._registryFileWindows.Add(preview);
        preview.Closed += (_, _) =>
        {
            this._registryFileWindows.Remove(preview);
            this.ViewModel.UnregisterRegistryFile(preview.ViewModel);
            preview.ViewModel.OpenKeyRequested -= this.ActivateForRegistryFileKey;
            preview.ViewModel.SettingsRequested -= this.Activate;
        };
        return preview;
    }

    private void RegistryFile_DragOver(object sender, DragEventArgs args)
    {
        this.HandleRegistryFileDrag(args, false);
    }

    private void RegistryFile_Drop(object sender, DragEventArgs args)
    {
        this.HandleRegistryFileDrag(args, true);
    }

    private async void HandleRegistryFileDrag(DragEventArgs args, bool openPreview)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            args.Handled = true;
            args.AcceptedOperation = DataPackageOperation.None;
            if (!this.ViewModel.CanOpenRegistryFile || this.ViewModel.IsDialogOpen || this.RegistryMenu.ImportCommand.IsRunning)
            {
                return;
            }

            var items = await args.DataView.GetStorageItemsAsync();
            if (items.Count != 1 || !items[0].IsOfType(StorageItemTypes.File))
            {
                return;
            }

            var file = items[0].Path;
            if (!string.Equals(Path.GetExtension(file), ".reg", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            args.AcceptedOperation = DataPackageOperation.Copy;
            if (openPreview)
            {
                await this.RegistryMenu.ImportCommand.ExecuteAsync(file);
            }
            else
            {
                args.DragUIOverride.Caption = AppStrings.RegistryFileMenu_OpenRegistryFilePreview;
                args.DragUIOverride.IsCaptionVisible = true;
            }
        }
        catch (Exception ex)
        {
            this.Logger.LogFailure(LogLevel.Warning, "Open dropped registry file", ex);
            if (openPreview)
            {
                this.ShowApplicationNotice(AppStrings.RegistryFile_OpenWindowFailed, ex.Message, NoticeKind.Error);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ActivateForRegistryFileKey(RegistryLocation location)
    {
        this.Activate();
    }
}
