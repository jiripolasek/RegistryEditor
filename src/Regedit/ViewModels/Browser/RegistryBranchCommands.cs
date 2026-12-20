// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Export;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Tools;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.ViewModels.Browser;

internal sealed partial class RegistryBranchCommands(RegistryService registry)
{
    internal event Func<RegistryLocation?, Task>? TreeChanged;

    internal event Action<string, string, NoticeKind>? Notice;

    internal event Action<string, string, NoticeKind>? ExportNotice;

    internal event Action<string, string>? OperationStarted;

    internal event Action<Exception>? Failed;

    internal event Action<string>? ExportCompleted;

    internal event Action<string>? HiveSaved;

    internal event Action? RegistryActivityCompleted;

    private bool _closed;

    internal IRegistryBranchDialogs? Dialogs { get; set; }

    internal bool HasRunningCommands => this.ExportCommand.IsRunning
                                        || this.SaveHiveCommand.IsRunning
                                        || this.LoadHiveCommand.IsRunning
                                        || this.UnloadHiveCommand.IsRunning
                                        || this.PermissionsCommand.IsRunning
                                        || this.PrintCommand.IsRunning;

    private static bool HasTarget(RegistryLocation? location)
    {
        return location is not null;
    }

    private static bool IsKey(RegistryLocation? location)
    {
        return location is { IsComputer: false };
    }

    private static bool CanLoad(RegistryLocation? parent)
    {
        return parent is { Hive: RegistryHive.LocalMachine or RegistryHive.Users, SubKey.Length: 0 };
    }

    private static bool CanUnload(RegistryLocation? location)
    {
        return CanLoad(location?.Parent);
    }

    [RelayCommand(CanExecute = nameof(HasTarget))]
    private Task ExportAsync(RegistryLocation? location, CancellationToken token)
    {
        return this.ExportLocationAsync(location, location?.IsComputer == true, token);
    }

    internal Task ExportLocationAsync(RegistryLocation? location, bool all, CancellationToken token)
    {
        return this.WithDialogsAsync(
            location, AppStrings.RegistryExport_Failed, AppStrings.RegistryExport_ExportCanceled, async (target, dialogs) =>
            {
                var roots = target.GetScopeRoots(all);
                if (await dialogs.PickSaveAsync(
                        all ? AppStrings.RegistryExport_FileName : target.Name, ".reg", AppStrings.FileType_RegistryFile) is not { } file)
                {
                    return;
                }

                token.ThrowIfCancellationRequested();
                this.OperationStarted?.Invoke(AppStrings.RegistryExport_Exporting, AppStrings.RegistryExport_DestinationUnchanged);
                var skipped = await Task.Run(() => RegistryExport.ExportAsync(registry, roots, file, token, all), token);
                this.ExportNotice?.Invoke(
                    skipped == 0 ? AppStrings.RegistryExport_ExportComplete : AppStrings.RegistryExport_ExportFinishedWithWarnings,
                    file + (skipped == 0 ? string.Empty : string.Format(AppStrings.RegistryExport_SkippedExportBranches, skipped)),
                    skipped == 0 ? NoticeKind.Success : NoticeKind.Warning);
                this.ExportCompleted?.Invoke(file);
            }, isExport: true);
    }

    [RelayCommand(CanExecute = nameof(IsKey))]
    private Task SaveHiveAsync(RegistryLocation? location)
    {
        return this.WithDialogsAsync(
            location, AppStrings.RegistryHive_SaveFailed, AppStrings.RegistryHive_SaveCanceled, async (target, dialogs) =>
            {
                if (IsKey(target)
                    && await dialogs.PickSaveAsync(target.Name, ".hiv", AppStrings.FileType_RegistryHive) is { } file
                    && !this._closed)
                {
                    await RegistryService.SaveHiveAsync(target, file);
                    this.Notice?.Invoke(AppStrings.RegistryHive_Saved, file, NoticeKind.Success);
                    this.HiveSaved?.Invoke(file);
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private Task LoadHiveAsync(RegistryLocation? location)
    {
        return this.WithDialogsAsync(
            location, AppStrings.RegistryHive_LoadFailed, AppStrings.RegistryHive_LoadCanceled, async (parent, dialogs) =>
            {
                if (!CanLoad(parent) || await dialogs.PickOpenAsync("*") is not { } file)
                {
                    return;
                }

                string? error = null;
                var previous = string.Empty;
                while (!this._closed && await dialogs.RequestMountNameAsync(file, previous, error) is { } name && !this._closed)
                {
                    previous = name;
                    RegistryLocation target;
                    try
                    {
                        target = parent.Child(name);
                        if ((await Task.Run(() => registry.SubKeys(parent))).Contains(name, StringComparer.OrdinalIgnoreCase))
                        {
                            throw new IOException(AppStrings.RegistryHive_MountNameConflict);
                        }

                        if (this._closed)
                        {
                            return;
                        }

                        await Task.Run(() => this.RecordHiveActivity(
                            "Load hive", target, string.Format(AppStrings.RegistryHive_LoadWarning, file), "load", target.Address, file));
                    }
                    catch (Exception ex)
                    {
                        this.Failed?.Invoke(ex);
                        error = ex.Message;
                        continue;
                    }

                    await this.NotifyTreeChangedAsync(target);
                    return;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanUnload))]
    private Task UnloadHiveAsync(RegistryLocation? location)
    {
        return this.WithDialogsAsync(
            location, AppStrings.RegistryHive_UnloadFailed, AppStrings.RegistryHive_UnloadCanceled, async (target, dialogs) =>
            {
                if (!CanUnload(target)
                    || !await dialogs.ConfirmAsync(
                        AppStrings.RegistryHive_UnloadHiveQuestion,
                        string.Format(AppStrings.RegistryHive_ConfirmUnloadHive, target.Address), AppStrings.RegistryHive_Unload)
                    || this._closed)
                {
                    return;
                }

                await Task.Run(() => this.RecordHiveActivity(
                    "Unload hive", target, AppStrings.RegistryHive_UnloadWarning, "unload", target.Address));
                await this.NotifyTreeChangedAsync(target.Parent!);
            });
    }

    private void RecordHiveActivity(string operation, RegistryLocation target, string details, params string[] arguments)
    {
        var journal = registry.Journal ?? throw new InvalidOperationException(AppStrings.RegistryHive_JournalUnavailable);
        journal.RecordActivity(operation, target, details, () => RegistryService.RunRegAsync(arguments).GetAwaiter().GetResult());
    }

    private Task NotifyTreeChangedAsync(RegistryLocation? navigateTo = null)
    {
        return !this._closed && this.TreeChanged is { } changed ? changed(navigateTo) : Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(IsKey))]
    private Task PermissionsAsync(RegistryLocation? location)
    {
        return this.WithDialogsAsync(
            location, AppStrings.PermissionEditor_OpenFailed, AppStrings.PermissionEditor_PermissionsDialogCanceled, (target, dialogs) =>
            {
                if (IsKey(target))
                {
                    dialogs.ShowPermissions(target);
                    return this.NotifyTreeChangedAsync();
                }

                return Task.CompletedTask;
            });
    }

    [RelayCommand(CanExecute = nameof(HasTarget))]
    private Task PrintAsync(RegistryLocation? location, CancellationToken token)
    {
        return this.WithDialogsAsync(
            location, AppStrings.RegistryReport_PrintFailed, AppStrings.PrintDialog_PrintingCanceled, async (target, dialogs) =>
            {
                if (await dialogs.ChoosePrintRangeAsync(target) is not { } range)
                {
                    return;
                }

                var roots = target.GetScopeRoots(range == ReportRange.AllHives);
                var report = await Task.Run(() => RegistryReport.Create(registry, roots, range != ReportRange.CurrentKey, token), token);
                token.ThrowIfCancellationRequested();
                await dialogs.PreviewReportAsync(target.Address, report, token);
            });
    }

    private async Task WithDialogsAsync(
        RegistryLocation? location,
        string failureTitle,
        string canceledTitle,
        Func<RegistryLocation, IRegistryBranchDialogs, Task> action,
        bool isExport = false)
    {
        if (this._closed || location is null || this.Dialogs is not { } dialogs)
        {
            return;
        }

        using var connection = RemoteRegistryCredentials.Retain((string?[])[location.Machine]);
        try
        {
            await action(location, dialogs);
        }
        catch (OperationCanceledException)
        {
            if (!this._closed)
            {
                (isExport ? this.ExportNotice : this.Notice)?.Invoke(canceledTitle, AppStrings.Operation_Canceled, NoticeKind.Information);
            }
        }
        catch (Exception ex)
        {
            this.Failed?.Invoke(ex);
            if (!this._closed)
            {
                (isExport ? this.ExportNotice : this.Notice)?.Invoke(failureTitle, ex.Message, NoticeKind.Error);
            }
        }
        finally
        {
            this.RegistryActivityCompleted?.Invoke();
        }
    }

    internal void Close()
    {
        this._closed = true;
        this.ExportCommand.Cancel();
        this.PrintCommand.Cancel();
    }
}
