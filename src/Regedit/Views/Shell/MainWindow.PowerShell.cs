// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Export;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Snapshots;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Views.Pages;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow
{
    private const string PowerShellGlyph = "\uE756";
    private static readonly RegistryLocation DefaultPowerShellLocation = new(RegistryHive.CurrentUser);

    private void InitializeTerminalMenu()
    {
        this.BottomPanelMenu.Items.Add(this.CreatePowerShellMenuItem());
    }

    private MenuFlyoutItem CreatePowerShellMenuItem()
    {
        var shell = new MenuFlyoutItem
        {
            Text = "PowerShell", Icon = new PreparedIcon { Glyph = PowerShellGlyph }, KeyboardAcceleratorTextOverride = "Ctrl+;"
        };
        shell.Click += async (_, _) => await this.OpenPowerShellAsync();
        return shell;
    }

    internal Task OpenPowerShellAsync(RegistryLocation? location = null)
    {
        location ??= this.ViewModel.VisibleBrowser?.Location;
        return this.OpenPowerShellAsync(location is { IsComputer: false, Machine: null } ? location : DefaultPowerShellLocation, null);
    }

    private async Task OpenPowerShellAsync(RegistryLocation location, PowerShellRun? run)
    {
        if (this.ViewModel.IsClosing || this.Dialogs.IsOpen)
        {
            return;
        }

        if (!this.Settings.ExperimentalTerminalEnabled)
        {
            if (!await this.ConfirmExperimentalTerminalAsync())
            {
                return;
            }

            this.Preferences.ExperimentalTerminalEnabled = true;
            if (!this.Settings.ExperimentalTerminalEnabled)
            {
                return;
            }
        }

        this.ViewModel.SelectBottomTab(new PowerShellTab(location, run));
    }

    private async Task<bool> ConfirmExperimentalTerminalAsync()
    {
        var dialog = new AppDialog(
            AppStrings.Terminal_EnableQuestion, AppStrings.Terminal_ExperimentalWarning, AppStrings.Terminal_EnableTerminal,
            AppStrings.Dialog_Cancel, ContentDialogButton.Close);
        return await this.Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private PowerShellView CreatePowerShellView(PowerShellTab tab)
    {
        var use32Bit = tab.Location.View == RegistryView.Registry32 || !Environment.Is64BitOperatingSystem;
        var shellName = tab.UseWindowsPowerShell ? "Windows PowerShell 5.1" : "PowerShell 7";
        string? version = null;
        var error = AppStrings.Terminal_WindowsPowerShellFailed;
        var executable = tab.UseWindowsPowerShell
            ? PowerShellDiscovery.FindWindowsPowerShell(use32Bit)
            : PowerShellDiscovery.FindPowerShell7(this.Settings.PowerShellPath, use32Bit, out error, out version);
        var shellDetails = executable ?? AppStrings.Terminal_NoExecutableSelected;
        if (version is { Length: > 0 })
        {
            shellDetails = string.Format(AppStrings.Terminal_ShellVersion, version, Environment.NewLine, shellDetails);
        }

        shellDetails += string.Format(
            AppStrings.Terminal_RequestedStartingKey, Environment.NewLine, Environment.NewLine, Environment.NewLine, tab.Location.Address);

        string? commandLine = null;
        PowerShellLocationFeed? locationFeed = null;
        if (executable is not null)
        {
            var openKey = RegistryScripts.PowerShellLocation(tab.Location);
            var openDefault = RegistryScripts.PowerShellLocation(DefaultPowerShellLocation);
            var command = $"try {{ {openKey} -ErrorAction Stop }} catch {{ Write-Warning $_.Exception.Message; {openDefault} }}";
            if (!tab.UseWindowsPowerShell)
            {
                locationFeed = new PowerShellLocationFeed(use32Bit ? RegistryView.Registry32 : RegistryView.Registry64);
                command += Environment.NewLine + locationFeed.StartupCommand;
            }

            if (tab.Run is { } run)
            {
                command += Environment.NewLine + run.StartupCommand;
            }

            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            commandLine = $"\"{executable}\" -NoLogo -NoProfile -NoExit -EncodedCommand {encoded}";
        }

        return new PowerShellView(
            shellName, shellDetails, commandLine, error, tab.Run, this.Settings.TerminalFontFamily, this.Settings.TerminalFontSize,
            locationFeed, this.NavigateFromPowerShellAsync, this.ShowKeyInPowerShellAsync, CreateRecoveryActions);

        FrameworkElement CreateRecoveryActions()
        {
            var actions = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal };
            actions.Children.Add(CreateButton(AppStrings.Dialog_Retry, () => Restart(false)));
            actions.Children.Add(
                CreateButton(AppStrings.Settings_TerminalSettings, () => { this.ViewModel.ShowSettings(SettingsTarget.PowerShellPath); }));
            if (!tab.UseWindowsPowerShell
                && this.Settings.OfferWindowsPowerShellFallback
                && PowerShellDiscovery.FindWindowsPowerShell(use32Bit) is not null)
            {
                actions.Children.Add(CreateButton(AppStrings.Settings_UseWindowsPowerShell51, () => Restart(true)));
            }

            return actions;
        }

        void Restart(bool useWindowsPowerShell)
        {
            if (this.ViewModel.ActiveBottomTab != tab || this.ViewModel.IsClosing || this.Dialogs.IsOpen)
            {
                return;
            }

            tab.UseWindowsPowerShell = useWindowsPowerShell && this.Settings.OfferWindowsPowerShellFallback;
            this.ReleaseView(tab);
            this.ShowBottomContent();
        }

        static Button CreateButton(string label, Action action)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => action();
            return button;
        }
    }

    internal bool CanShowKeyInPowerShell(RegistryLocation? location) =>
        this.BottomContent.Content is PowerShellView terminal && terminal.CanSetRegistryLocation(location);

    internal async Task ShowKeyInPowerShellAsync(RegistryLocation? location)
    {
        if (location is null
            || this.ViewModel.IsClosing
            || this.Dialogs.IsOpen
            || this.BottomContent.Content is not PowerShellView terminal
            || !terminal.CanSetRegistryLocation(location))
        {
            return;
        }

        try
        {
            var request = terminal.SetRegistryLocationAsync(location);
            this.ViewModel.IsBottomPaneOpen = true;
            if (await request is { } error && !this.ViewModel.IsClosing && ReferenceEquals(this.BottomContent.Content, terminal))
            {
                this.ShowApplicationNotice(AppStrings.Terminal_OpenKeyFailed, error, NoticeKind.Error);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (!this.ViewModel.IsClosing)
            {
                this.ShowApplicationNotice(AppStrings.Terminal_OpenKeyFailed, error.Message, NoticeKind.Error);
            }
        }
    }

    private async Task NavigateFromPowerShellAsync(PowerShellView terminal, RegistryLocation location, bool manual)
    {
        if (!ReferenceEquals(this.BottomContent.Content, terminal)
            || !this.ViewModel.IsBottomPaneOpen
            || this.ViewModel.IsClosing
            || this.Dialogs.IsOpen)
        {
            return;
        }

        try
        {
            if (this.ViewModel.VisibleBrowser is { Location.Machine: null } browser)
            {
                if (!browser.Location.IsSameLocation(location))
                {
                    await browser.NavigateAsync(location);
                }
            }
            else if (manual)
            {
                this.ViewModel.OpenBrowser(location);
            }
        }
        catch (Exception error)
        {
            this.Logger.LogFailure(LogLevel.Warning, "Navigate to PowerShell registry location", error);
            if (manual)
            {
                this.ShowApplicationNotice(AppStrings.Terminal_ShowKeyFailed, error.Message, NoticeKind.Error);
            }
        }
    }

    internal async Task ReviewPowerShellScriptAsync(Func<RegistryDifference[]> selection)
    {
        try
        {
            var changes = selection();
            var script = RegistryScripts.PowerShell(changes);
            var preview = new TextBox
            {
                Text = script,
                Header = AppStrings.ScriptPreview_GeneratedScript,
                FontFamily = new FontFamily("Consolas"),
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                Height = 290
            };
            AutomationProperties.SetAutomationId(preview, "PowerShellScriptPreview");
            ScrollViewer.SetHorizontalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
            var dialog = new AppDialog(
                AppStrings.ScriptPreview_ReviewPowerShellScript,
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = this.IsAdministrator
                                ? AppStrings.ScriptPreview_AdminWarning
                                : AppStrings.ScriptPreview_UserWarning,
                            TextWrapping = TextWrapping.Wrap
                        },
                        preview
                    }
                }, AppStrings.ScriptPreview_RunInPowerShell, AppStrings.Dialog_Cancel, ContentDialogButton.Close);
            if (await this.Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary)
            {
                var targets = changes.Select(change => change.Location).Distinct().ToArray();
                await this.OpenPowerShellAsync(DefaultPowerShellLocation, new PowerShellRun(script, targets));
            }
        }
        catch (Exception ex)
        {
            this.Logger.LogFailure(LogLevel.Warning, "Review PowerShell script", ex);
            this.ShowApplicationNotice(AppStrings.Terminal_OpenScriptFailed, ex.Message, NoticeKind.Error);
        }
    }

    private void SetTerminalShellButton(PowerShellView? terminal)
    {
        this.TerminalShellButton.Flyout?.Hide();
        this.TerminalShellButton.Visibility = terminal is null ? Visibility.Collapsed : Visibility.Visible;
        if (terminal is not null)
        {
            this.TerminalShellButton.Content = terminal.ShellName;
            AutomationProperties.SetName(
                this.TerminalShellButton, string.Format(AppStrings.Terminal_ShellDetailsFormat, terminal.ShellName));
            this.TerminalShellName.Text = terminal.ShellName;
            this.TerminalShellDetails.Text = terminal.ShellDetails;
        }
    }

    private void UpdateTerminalVisibility()
    {
        if (this.BottomContent.Content is PowerShellView view)
        {
            view.SetSurfaceVisible(this.ViewModel.IsBottomPaneOpen && !this.Dialogs.IsOpen);
        }
    }

    private sealed class PowerShellTab(RegistryLocation location, PowerShellRun? run) : WindowTab(
        run is null ? "PowerShell" : AppStrings.ScriptPreview_PowerShellScript, PowerShellGlyph)
    {
        public override string Tooltip => this.Location.Address;

        internal RegistryLocation Location { get; } = location;

        internal PowerShellRun? Run { get; } = run;

        internal bool UseWindowsPowerShell { get; set; }
    }
}
