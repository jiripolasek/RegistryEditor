// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Interop;
using JPSoftworks.Regedit.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Windows.Graphics;

namespace JPSoftworks.Regedit.Views.Shell;

internal sealed partial class CommandLineWindow : SecondaryWindow
{
    private readonly bool _help;

    internal CommandLineWindow(RegistryLaunchMode mode, AppPreferences settings, ILogger logger)
    {
        this._help = mode == RegistryLaunchMode.Help;
        this.InitializeComponent();
        this.Title = this._help ? AppStrings.CommandLine_Title : AppStrings.AppTitle_ModernRegistryEditor;
        this.Heading.Text = this._help ? AppStrings.CommandLine_Title : ApplicationVersion.Label;
        this.Subtitle.Text = this._help ? ApplicationVersion.Label : AppStrings.About_Copyright;
        AutomationProperties.SetAutomationId(this._help ? this.Subtitle : this.Heading, "CommandLineVersion");
        if (this._help)
        {
            this.Usage.Text = CommandLineInfo.Usage;
            this.Options.ItemsSource = CommandLineInfo.Options;
            this.Examples.ItemsSource = CommandLineInfo.Examples;
        }
        else
        {
            this.HelpContent.Visibility = Visibility.Collapsed;
        }

        var theme = Enum.TryParse<ElementTheme>(settings.Theme, out var selected) ? selected : ElementTheme.Default;
        var dpi = WindowPlacementNative.GetDpiForWindow(this.Handle);
        this.InitializeWindow(
            this.WindowTitleBar, null, theme, settings.Backdrop, dpi > 0 ? dpi / 96d : 1,
            this._help ? new SizeInt32(740, 760) : new SizeInt32(420, 210), new SizeInt32(360, 210),
            error => logger.LogFailure(LogLevel.Warning, "Close command-line window", error));
    }

    private void Copy_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var example = (sender as FrameworkElement)?.Tag as string;
            ClipboardText.Set(example ?? (this._help ? CommandLineInfo.FormatHelp() : ApplicationVersion.Number));
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            this.CopyError.Text = string.Empty;
        }
        catch (Exception)
        {
            this.CopyError.Text = AppStrings.Clipboard_CopyFailed;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs args) => this.RequestClose();
}
