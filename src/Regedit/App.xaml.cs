// ------------------------------------------------------------
// Copyright (c) Jiří Polášek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Interop;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using JPSoftworks.Regedit.Views.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Graphics;

namespace JPSoftworks.Regedit;

public partial class App : Application
{
    private readonly List<Window> _windows = [];

    internal IEnumerable<MainWindow> MainWindows => this._windows.OfType<MainWindow>();
    private readonly ServiceProvider _services;
    private readonly ILogger<App> _logger;
    private readonly JumpListService _jumpList;
    private readonly FavoritesStore _favorites;
    private FileSystemWatcher? _settingsWatcher;
    private int _settingsReloadPending;
    private int _servicesStopped;

    public App()
    {
        this._services = AppServices.Configure(new WindowsJumpListBackend()).BuildServiceProvider(true);
        this._logger = this._services.GetRequiredService<ILogger<App>>();
        this._jumpList = this._services.GetRequiredService<JumpListService>();
        this._favorites = this._services.GetRequiredService<FavoritesStore>();
#if !REGEDIT_UI_TESTS
        this._favorites.Changed += this.UpdateJumpListFavorites;
#endif
        AppDomain.CurrentDomain.ProcessExit += (_, _) => this.StopServices();
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                this._logger.LogFailure(LogLevel.Critical, "Unhandled process exception", ex);
            }
        };
        this.UnhandledException += (_, args) => this._logger.LogFailure(LogLevel.Critical, "Unhandled UI exception", args.Exception);
        this._logger.LogInformation("Registry Editor started");
        this.InitializeComponent();
#if DEBUG
        this.DebugSettings.BindingFailed += (_, args) =>
        {
            Debug.WriteLine(args.Message);
            this._logger.LogWarning("XAML binding failed");
        };
#endif
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
#if DEBUG || REGEDIT_UI_TESTS
            if (Environment.GetCommandLineArgs().Contains("--notification-prototype", StringComparer.Ordinal))
            {
                this.OpenNotificationPrototype();
                return;
            }
#endif

            RegistryLocation? location = null;
            string? startupError = null;
            try
            {
                var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
                var arguments
                    = JumpListNative.IsPackaged
                      && activation.Kind == ExtendedActivationKind.Launch
                      && activation.Data is ILaunchActivatedEventArgs launch
                        ? RegistryLaunch.SplitArguments(launch.Arguments)
                        : Environment.GetCommandLineArgs().Skip(1).ToArray();
                if (JumpListEntries.IsAdministratorTask(arguments))
                {
                    try
                    {
                        using var process
                            = Process.Start(
                                  RegistryLaunch.CreateElevationStartInfo(Environment.ProcessPath!, RegistryLocation.Parse("Computer")))
                              ?? throw new InvalidOperationException("Couldn't open an administrator window.");
                        this.StopServices();
                        this.Exit();
                        return;
                    }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                    {
                        this.StopServices();
                        this.Exit();
                        return;
                    }
                    catch (Exception ex)
                    {
                        this._logger.LogFailure(LogLevel.Warning, "Launch administrator task", ex);
                        startupError = $"Couldn't open an administrator window: {ex.Message}";
                        location = RegistryLocation.Parse("Computer");
                    }
                }
                else
                {
                    location = activation.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs protocol
                        ? RegistryLaunch.ParseUri(protocol.Uri.OriginalString)
                        : RegistryLaunch.ParseArguments(arguments);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or Win32Exception)
            {
                this._logger.LogFailure(LogLevel.Warning, "Parse activation", ex);
                startupError = ex.Message;
                location = RegistryLocation.Parse("Computer");
            }

#if !REGEDIT_UI_TESTS
            try
            {
                if (!JumpListNative.IsPackaged && !RegistryLaunch.IsProtocolRegisteredForExecutable(Environment.ProcessPath))
                {
                    ActivationRegistrationManager.RegisterForProtocolActivation(
                        RegistryLaunch.Scheme, Environment.ProcessPath + ",0", "Modern Registry Editor", string.Empty);
                }
            }
            catch (Exception ex)
            {
                this._logger.LogFailure(LogLevel.Warning, "Register protocol", ex);
                startupError = $"{startupError}\n\nCouldn't register regedit2:// links: {ex.Message}".Trim();
            }
#endif

            this.CreateMainWindow(location, startupError).Activate();
            this.WatchSharedSettings();
#if !REGEDIT_UI_TESTS
            _ = this._jumpList.UpdateAsync();
#endif
        }
        catch (Exception ex)
        {
            this._logger.LogFailure(LogLevel.Critical, "Launch main window", ex);
            throw;
        }
    }

    internal MainWindow CreateMainWindow(
        RegistryLocation? location = null, string? startupError = null, bool empty = false,
        WindowPlacement? placement = null, PointInt32? position = null)
    {
        var scope = this._services.CreateScope();
        MainWindow? window = null;
        try
        {
            var services = scope.ServiceProvider;
            window = new MainWindow(
                services.GetRequiredService<ILogger<MainWindow>>(), services.GetRequiredService<AppSettings>(),
                services.GetRequiredService<RegistryService>(), services.GetRequiredService<JournalViewModel>(), this._favorites,
                services.GetRequiredService<SettingsViewModel>(), services.GetRequiredService<MainWindowViewModel>(),
                services.GetRequiredService<Func<WatchSurfaceViewModel>>(), location, startupError, empty, placement, position);
            this._windows.Add(window);
#if !REGEDIT_UI_TESTS
            try
            {
                if (!JumpListNative.IsPackaged)
                {
                    JumpListNative.SetWindowIdentity(window.Handle, Environment.ProcessPath!);

                    window.Closed += (_, _) =>
                    {
                        try
                        {
                            JumpListNative.SetWindowIdentity(window.Handle, null);
                        }
                        catch (Exception ex)
                        {
                            this._logger.LogFailure(LogLevel.Warning, "Clear taskbar identity", ex);
                        }
                    };
                }
            }
            catch (Exception ex)
            {
                this._logger.LogFailure(LogLevel.Warning, "Set taskbar identity", ex);
            }
#endif
            window.Closed += (_, _) =>
            {
                this._windows.Remove(window);
                scope.Dispose();
                if (this._windows.Count == 0)
                {
                    this.StopServices();
                }
            };
            return window;
        }
        catch
        {
            if (window is not null)
            {
                this._windows.Remove(window);
            }

            scope.Dispose();
            throw;
        }
    }

    private void WatchSharedSettings()
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        try
        {
            this._settingsWatcher = new FileSystemWatcher(AppSettings.Folder, Path.GetFileName(AppSettings.FilePath))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            this._settingsWatcher.Changed += QueueReload;
            this._settingsWatcher.Created += QueueReload;
            this._settingsWatcher.Renamed += QueueReload;
            this._settingsWatcher.Error += QueueReload;
            this._settingsWatcher.EnableRaisingEvents = true;
            this.ReloadSharedSettings();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            this._settingsWatcher?.Dispose();
            this._settingsWatcher = null;
            this._logger.LogFailure(LogLevel.Warning, "Watch shared settings", ex);
        }

        void QueueReload(object? sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref this._settingsReloadPending, 1) == 0)
            {
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    Interlocked.Exchange(ref this._settingsReloadPending, 0);
                    this.ReloadSharedSettings();
                });
            }
        }
    }

    private void ReloadSharedSettings()
    {
        if (Volatile.Read(ref this._servicesStopped) == 0 && File.Exists(AppSettings.FilePath))
        {
            var settings = AppSettings.Load();
            this._favorites.Reload(settings);
            foreach (var window in this.MainWindows)
            {
                window.Preferences.ReloadCloseConfirmation(settings);
            }
        }
    }

#if !REGEDIT_UI_TESTS
    private void UpdateJumpListFavorites(object? sender, EventArgs args) => _ = this._jumpList.UpdateAsync();
#endif

    private void StopServices()
    {
        if (Interlocked.Exchange(ref this._servicesStopped, 1) != 0)
        {
            return;
        }

        this._logger.LogInformation("Registry Editor stopped");
        this._settingsWatcher?.Dispose();
#if !REGEDIT_UI_TESTS
        this._favorites.Changed -= this.UpdateJumpListFavorites;
#endif
        this._services.Dispose();
    }
}
