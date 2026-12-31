// ------------------------------------------------------------
// Copyright (c) Jiří Polášek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using JPSoftworks.Regedit.Controls.Shared;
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
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace JPSoftworks.Regedit;

public partial class App : Application
{
    internal event EventHandler? BrowserTabsChanged;

    private readonly List<Window> _windows = [];
    private readonly ServiceProvider _services;
    private readonly ILogger<App> _logger;
    private readonly JumpListService _jumpList;
    private readonly FavoritesStore _favorites;
    private AgentWorkspace? _agentChats;
    private TabLaunchRouter? _tabLaunches;
    private int _servicesStopped;

    internal IEnumerable<MainWindow> MainWindows => this._windows.OfType<MainWindow>();

    internal AgentChatStore AgentStore => this._services.GetRequiredService<AgentChatStore>();

    internal AgentWorkspace AgentChats => this._agentChats ??= new AgentWorkspace(
        this.AgentStore, DispatcherQueue.GetForCurrentThread(), this._services.GetRequiredService<ILogger<AgentWorkspace>>());

    internal AgentSourceTabs? AgentSources { get; private set; }

    public App()
    {
        this._services = AppServices.Configure(new WindowsJumpListBackend()).BuildServiceProvider(true);
        var preferences = this._services.GetRequiredService<AppPreferences>();
        AppLanguages.ApplyOverride(preferences.Language);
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
        ApplyIconColor(preferences.IconColor);
        preferences.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AppPreferences.IconColor))
            {
                ApplyIconColor(preferences.IconColor);
            }
        };

#if DEBUG
        this.DebugSettings.BindingFailed += (_, args) =>
        {
            Debug.WriteLine(args.Message);
            this._logger.LogWarning("XAML binding failed");
        };
#endif
    }

    private static void ApplyIconColor(IconColorMode mode)
    {
        PreparedIcon.AccentStyleKey = mode switch
        {
            IconColorMode.FluentBlue => "FluentBlueIconAccentStyle",
            IconColorMode.Monochrome => null,
            _ => "CommandIconAccentStyle"
        };
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
#if DEBUG || REGEDIT_UI_TESTS
            var debugArguments = Environment.GetCommandLineArgs();
            if (debugArguments is [_, "--notification-prototype"])
            {
                this.OpenNotificationPrototype();
                return;
            }
#endif

            RegistryLaunchTarget[] targets;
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
                              ?? throw new InvalidOperationException(AppStrings.WindowAccess_OpenAdminFailed);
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
                        startupError = string.Format(AppStrings.WindowAccess_LaunchError, ex.Message);
                        targets = [new(new RegistryLocation())];
                    }
                }
                else if (activation.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs protocol)
                {
                    targets = [RegistryLaunch.ParseUri(protocol.Uri.OriginalString)];
                }
                else if (arguments is ["find", ..])
                {
                    var findArguments = arguments[1..];
                    if (await this.TryRunFindAsync(findArguments))
                    {
                        return;
                    }

                    if (findArguments is ["--help" or "-h" or "/?"])
                    {
                        this.ShowCommandLineInfo(RegistryLaunchMode.Help);
                        return;
                    }

                    targets = [(await ParseFindAsync(findArguments)).Target];
                }
                else
                {
                    targets = arguments is not [RegistryLaunch.ProtocolOption, ..] && arguments.Contains(RegistryLaunch.ClipboardOption)
                        ? RegistryLaunch.ParseClipboardArguments(arguments, await ReadClipboardTextAsync(), out var mode, out arguments)
                        : RegistryLaunch.ParseArguments(arguments, out mode);
                    if (mode is RegistryLaunchMode.Help or RegistryLaunchMode.Version)
                    {
                        this.ShowCommandLineInfo(mode);
                        return;
                    }

                    if (mode == RegistryLaunchMode.NewTab && await TabLaunchRouter.TryRedirectAsync(arguments))
                    {
                        this.StopServices();
                        this.Exit();
                        return;
                    }

                    if (mode != RegistryLaunchMode.Default && targets.Length == 0)
                    {
                        targets = [new(new RegistryLocation())];
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or Win32Exception)
            {
                this._logger.LogFailure(LogLevel.Warning, "Parse activation", ex);
                startupError = ex.Message;
                targets = [new(new RegistryLocation())];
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
                startupError = string.Format(AppStrings.WindowAccess_ProtocolRegistrationError, startupError, ex.Message).Trim();
            }
#endif

            this.CreateMainWindow(targets, startupError).Activate();
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            this._tabLaunches = new TabLaunchRouter(
                dispatcher, () => this.MainWindows.Where(window => !window.IsClosed && window.ViewModel.CanReceiveTab)
                    .MaxBy(window => window.LastActivated), this._logger);
            this._services.GetRequiredService<SharedSettingsMonitor>()
                .Start(reload => dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => reload()));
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

    private async Task<bool> TryRunFindAsync(string[] arguments)
    {
        try
        {
            using var console = new CommandLineConsole();
            if (console.Output == TextWriter.Null && console.Error == TextWriter.Null)
            {
                // A desktop shortcut has no output destination. Open the same search in the editor.
                return false;
            }

            Environment.ExitCode = (int)await console.RunAsync(token => this.FindAsync(arguments, console, token));
        }
        catch (IOException ex)
        {
            this._logger.LogFailure(LogLevel.Warning, "Write find output", ex);
            Environment.ExitCode = (int)CommandLineExitCode.Failure;
        }

        this.StopServices();
        this.Exit();
        return true;
    }

    private static async Task<CommandLineFind> ParseFindAsync(string[] arguments)
    {
        if (arguments is [RegistryLaunch.ClipboardOption, ..])
        {
            arguments[0] = RegistryLaunch.ParseClipboardAddress(await ReadClipboardTextAsync());
        }

        return CommandLineFind.Parse(arguments);
    }

    private async Task<CommandLineExitCode> FindAsync(string[] arguments, CommandLineConsole console, CancellationToken token)
    {
        if (arguments is ["--help" or "-h" or "/?"])
        {
            console.Output.WriteLine(CommandLineFind.Usage);
            console.Output.WriteLine(AppStrings.CommandLine_Find);
            return CommandLineExitCode.Success;
        }

        CommandLineFind command;
        try
        {
            command = await ParseFindAsync(arguments);
        }
        catch (ArgumentException ex)
        {
            console.Error.WriteLine(ex.Message);
            return CommandLineExitCode.InvalidArguments;
        }

        using var scope = this._services.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<RegistrySearchRunner>();
        return await Task.Run(() => command.RunAsync(runner, console.Output, console.Error, token), token);
    }

    private static async Task<string?> ReadClipboardTextAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
        }
        catch (Exception)
        {
            // An inaccessible clipboard follows the same startup notice path as missing text.
            return null;
        }
    }

    private void ShowCommandLineInfo(RegistryLaunchMode mode)
    {
        try
        {
            if (!CommandLineInfo.TryWriteOutput(mode))
            {
                var window = new CommandLineWindow(mode, this._services.GetRequiredService<AppPreferences>(), this._logger);
                this._windows.Add(window);
                window.Closed += (_, _) =>
                {
                    this._windows.Remove(window);
                    this.StopServices();
                };
                window.Activate();
                return;
            }
        }
        catch (IOException ex)
        {
            this._logger.LogFailure(LogLevel.Warning, "Write command-line output", ex);
            Environment.ExitCode = 1;
        }

        this.StopServices();
        this.Exit();
    }

    internal MainWindow CreateMainWindow(
        IReadOnlyList<RegistryLaunchTarget>? targets = null,
        string? startupError = null,
        bool empty = false,
        WindowPlacement? placement = null,
        PointInt32? position = null)
    {
        this.AgentSources ??= new AgentSourceTabs(
            AppSettings.Folder, DispatcherQueue.GetForCurrentThread(), this.CheckSourceTab,
            this._services.GetRequiredService<ILogger<AgentSourceTabs>>());
        var scope = this._services.CreateScope();
        MainWindow? window = null;
        try
        {
            var services = scope.ServiceProvider;
            window = new MainWindow(
                services.GetRequiredService<ILogger<MainWindow>>(), services.GetRequiredService<RegistryService>(),
                services.GetRequiredService<JournalViewModel>(), this._favorites, services.GetRequiredService<SettingsViewModel>(),
                services.GetRequiredService<MainWindowViewModel>(), services.GetRequiredService<Func<WatchSurfaceViewModel>>(), targets,
                startupError, empty, placement, position);
            this._windows.Add(window);
            window.ViewModel.Tabs.CollectionChanged += this.BrowserTabs_Changed;
            window.ViewModel.FlushAgentChats = () =>
            {
                if (this._windows.Count == 1)
                {
                    this._agentChats?.FlushChats();
                }
            };
            this.BrowserTabsChanged?.Invoke(this, EventArgs.Empty);
            this.ConfigureTaskbar(window);
            window.Closed += (_, _) =>
            {
                window.ViewModel.Tabs.CollectionChanged -= this.BrowserTabs_Changed;
                this._windows.Remove(window);
                this.BrowserTabsChanged?.Invoke(this, EventArgs.Empty);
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

    internal void Restart(string? language)
    {
        // A window can open or the shared preference can change while a close confirmation is on screen.
        var preferences = this._services.GetRequiredService<AppPreferences>();
        if (!preferences.ShowLanguageRestart || preferences.Language != language
            || this.MainWindows.Any(window => !window.ViewModel.IsClosing))
        {
            throw new InvalidOperationException(AppStrings.LanguageRestart_Failed);
        }

        if (this._windows.Count > 1)
        {
            this._agentChats?.FlushChats();
        }

        // Omit the original activation arguments so the normal startup preference applies.
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })
                            ?? throw new InvalidOperationException(AppStrings.LanguageRestart_Failed);
    }

    internal void ConfigureTaskbar(Window window)
    {
#if !REGEDIT_UI_TESTS
        try
        {
            if (JumpListNative.IsPackaged)
            {
                return;
            }

            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            JumpListNative.SetWindowIdentity(handle, Environment.ProcessPath!);
            window.Closed += (_, _) =>
            {
                try
                {
                    JumpListNative.SetWindowIdentity(handle, null);
                }
                catch (Exception ex)
                {
                    this._logger.LogFailure(LogLevel.Warning, "Clear taskbar identity", ex);
                }
            };
        }
        catch (Exception ex)
        {
            this._logger.LogFailure(LogLevel.Warning, "Set taskbar identity", ex);
        }
#endif
    }

    private void BrowserTabs_Changed(object? sender, NotifyCollectionChangedEventArgs args) =>
        this.BrowserTabsChanged?.Invoke(this, EventArgs.Empty);

    internal (MainWindow Window, BrowserTab Tab)? FindSourceTab(Guid id)
    {
        foreach (var window in this.MainWindows)
        {
            if (!window.ViewModel.IsClosing
                && window.ViewModel.Tabs.OfType<BrowserTab>()
                    .FirstOrDefault(candidate => candidate.Id == id && candidate.OpenBrowser is not null) is { } tab)
            {
                return (window, tab);
            }
        }

        return null;
    }

    internal bool CheckSourceTab(Guid id, bool activate)
    {
        if (this.FindSourceTab(id) is not { } source)
        {
            return false;
        }

        if (activate)
        {
            source.Window.ViewModel.SelectTab(source.Tab);
            source.Window.ActivateTabWindow();
            // A separately launched Regedit window can grant us foreground access for this jump.
            PInvoke.SetForegroundWindow(new HWND(source.Window.Handle));
        }

        return true;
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
        this._tabLaunches?.Dispose();
        this.AgentSources?.Dispose();
        this._agentChats?.Dispose();
#if !REGEDIT_UI_TESTS
        this._favorites.Changed -= this.UpdateJumpListFavorites;
#endif
        this._services.Dispose();
    }
}
