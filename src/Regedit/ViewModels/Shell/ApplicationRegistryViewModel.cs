// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Interop;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Files;
using JPSoftworks.Regedit.ViewModels.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.ViewModels.Shell;

/// <summary>Application-menu registry operations: import, full export, network connection and elevation.</summary>
internal sealed partial class ApplicationRegistryViewModel(
    MainWindowViewModel window,
    RegistryService registry,
    JournalViewModel journal,
    IRegistryBranchDialogs dialogs,
    RegistryBranchCommands branches,
    ILogger logger,
    bool isAdministrator,
    Action<ProcessStartInfo>? startProcess = null,
    Action<string, RegistryLocation>? startStandardAccess = null)
{
    internal event Action<string, string, NoticeKind>? Notice;

    private readonly Action<ProcessStartInfo> _startProcess = startProcess ?? (info => Process.Start(info));

    private readonly Action<string, RegistryLocation> _startStandardAccess = startStandardAccess ?? RegistryLaunch.StartStandardAccess;

    internal Func<string, RegistryView, Task>? OpenFilePreviewAsync { get; set; }

    private bool CanElevate => !isAdministrator;

    private bool CanOpenStandardAccess => isAdministrator;

    [RelayCommand]
    private async Task ImportAsync(string? file)
    {
        if (!window.CanOpenRegistryFile)
        {
            return;
        }

        var browser = window.ContextBrowser;
        var location = browser?.Location ?? new RegistryLocation();
        await this.GuardAsync(
            "Couldn't open the registry file", "Import canceled", async () =>
            {
                if (location.Machine is not null)
                {
                    throw new InvalidOperationException(
                        "Registry files are imported on this computer. Switch to a local registry tab first.");
                }

                file ??= await dialogs.PickOpenAsync(".reg");
                if (file is null)
                {
                    return;
                }

                if (!string.Equals(Path.GetExtension(file), ".reg", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Choose a .reg file to preview registry changes.");
                }

                if (this.OpenFilePreviewAsync is { } open)
                {
                    await open(file, location.View);
                }
            });
    }

    internal RegistryFilePreviewViewModel CreateFilePreview(
        RegistryView view,
        IRegistryFileDialogs fileDialogs,
        RegistryProposal? proposal = null,
        Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>>? applyProposal = null)
    {
        var model = new RegistryFilePreviewViewModel(
            view, window.RegistryFileLayout, fileDialogs, this.ImportPreviewAsync, logger, proposal, applyProposal);
        model.OpenKeyRequested += location => window.OpenBrowser(location);
        model.SettingsRequested += () => window.OpenRegistryFileEditorSettingsCommand.Execute(null);
        return model;
    }

    internal async Task<RegistryProposal.ApplyOutcome> ApplyProposalAsync(RegistryProposal proposal)
    {
        try
        {
            return await Task.Run(() => proposal.Apply(registry));
        }
        finally
        {
            await this.RefreshAfterImportAsync();
            journal.RegistryActivityCompleted();
        }
    }

    internal async Task ImportPreviewAsync(string snapshot, string source, RegistryView view)
    {
        var location = new RegistryLocation { View = view };
        try
        {
            await Task.Run(() => journal.Journal.RecordActivity(
                "Import registry file", location,
                source + "\nWindows imports may affect any branch. Previous values are not retained for automatic revert.",
                () => RegistryService.RunRegAsync("import", snapshot, view == RegistryView.Registry32 ? "/reg:32" : "/reg:64").GetAwaiter()
                    .GetResult()));
        }
        finally
        {
            await this.RefreshAfterImportAsync();
        }
    }

    internal async Task RefreshAfterImportAsync()
    {
        foreach (var tab in window.Tabs.OfType<BrowserTab>().ToArray())
        {
            try
            {
                if (tab.OpenBrowser is { Location.Machine: null } browser)
                {
                    await browser.RefreshAfterImportAsync();
                }
            }
            catch (Exception ex)
            {
                logger.LogFailure(LogLevel.Warning, "Refresh registry after import", ex);
            }
        }
    }

    [RelayCommand]
    private Task ExportAllAsync(CancellationToken token)
    {
        return branches.ExportLocationAsync(window.ContextLocation ?? new RegistryLocation(), true, token);
    }

    /// <summary>The HKEY_LOCAL_MACHINE root of a typed computer name, accepting a leading or trailing backslash.</summary>
    internal static RegistryLocation RemoteRoot(string computer, RegistryView view)
    {
        return RegistryLocation.Parse($"\\\\{computer.Trim().Trim('\\')}\\HKEY_LOCAL_MACHINE", view);
    }

    internal static void ProbeRemote(RegistryLocation target, Action<RegistryLocation> open)
    {
        try
        {
            open(target);
        }
        catch (Exception ex) when (NetworkRegistryConnection.NeedsCredentials(ex))
        {
            open(target with { Hive = RegistryHive.Users });
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        var view = window.ContextLocation?.View ?? RegistryView.Registry64;
        await this.GuardAsync(
            "Couldn't connect to the remote registry", "Connection canceled", async () =>
            {
                RegistryLocation? target = null;
                IDisposable? connection = null;
                try
                {
                    if (await dialogs.RequestComputerNameAsync(async computer =>
                        {
                            target = RemoteRoot(computer, view);
                            var pending = RemoteRegistryCredentials.Retain(target.Machine!);
                            connection?.Dispose();
                            connection = pending;
                            await Task.Run(() => ProbeRemote(
                                target, location =>
                                {
                                    using var key = registry.Open(location);
                                }));
                        })
                        && !window.IsClosing
                        && !window.CanCloseWindow)
                    {
                        window.OpenBrowser(target!.GetComputer());
                    }
                }
                finally
                {
                    connection?.Dispose();
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanOpenStandardAccess))]
    private Task OpenStandardAccessAsync()
    {
        if (!this.CanOpenStandardAccess)
        {
            return Task.CompletedTask;
        }

        var location = window.ContextLocation ?? new RegistryLocation();
        return this.GuardAsync(
            "Couldn't open a standard access window", "Window launch canceled", () =>
            {
                this._startStandardAccess(Environment.ProcessPath!, location);
                return Task.CompletedTask;
            });
    }

    [RelayCommand(CanExecute = nameof(CanElevate))]
    private Task ElevateAsync()
    {
        return this.ElevateLocationAsync(window.ContextLocation ?? new RegistryLocation());
    }

    internal Task ElevateLocationAsync(RegistryLocation location)
    {
        if (!this.CanElevate)
        {
            return Task.CompletedTask;
        }

        return this.GuardAsync(
            "Couldn't open an administrator window", "Elevation canceled", () =>
            {
                this._startProcess(RegistryLaunch.CreateElevationStartInfo(Environment.ProcessPath!, location));
                return Task.CompletedTask;
            });
    }

    private async Task GuardAsync(string failureTitle, string canceledTitle, Func<Task> action, [CallerMemberName] string operation = "")
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            this.Notice?.Invoke(canceledTitle, "The operation was canceled.", NoticeKind.Information);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            this.Notice?.Invoke(canceledTitle, "The operation was canceled.", NoticeKind.Information);
        }
        catch (Exception ex)
        {
            logger.LogFailure(LogLevel.Warning, operation, ex);
            this.Notice?.Invoke(failureTitle, ex.Message, NoticeKind.Error);
        }
        finally
        {
            journal.RegistryActivityCompleted();
        }
    }
}
