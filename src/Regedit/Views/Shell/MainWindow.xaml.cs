// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using JPSoftworks.DesktopToolkit.Controls;
using JPSoftworks.Notifications;
using JPSoftworks.Regedit.Controls.Omnibox;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Watching;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Input;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Shell;
using JPSoftworks.Regedit.ViewModels.Tools;
using JPSoftworks.Regedit.Views.Pages;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI.ViewManagement;

namespace JPSoftworks.Regedit.Views.Shell;

public sealed partial class MainWindow : Window
{
    private const double TitleBarDragWidth = 48;
    private readonly Dictionary<WindowTab, FrameworkElement> _views = [];
    private readonly OperationNotification _exportNotification;
    private readonly WindowPlacementController _windowPlacement;

    private string? _startupError;
    private RegistryFilePreviewLaunch? _startupPreview;
    private NotificationHandle? _preferenceNotice;

    internal AppPreferences Settings => this.Preferences.Model;

    // Reuse the windowed popup's native composition target across browser tabs.
    internal Popup AddressEditorPopup { get; } = new()
    {
        DesiredPlacement = PopupPlacementMode.BottomEdgeAlignedLeft, ShouldConstrainToRootBounds = false
    };

    internal Lazy<SearchableItemsFlyout> BreadcrumbFlyout { get; } = new(Omnibox.CreateBreadcrumbFlyout);

    public RegistryService Registry { get; }

    public RegistryJournal Journal => this.JournalHistory.Journal;

    internal JournalViewModel JournalHistory { get; }

    internal FavoritesStore Favorites { get; }

    internal SettingsViewModel Preferences { get; }

    internal ColumnLayoutPersistence ColumnLayouts { get; }

    internal Func<WatchSurfaceViewModel> CreateWatchSurface { get; }

    public bool IsAdministrator => this.Journal.AdministratorOnly;

    internal ILogger<MainWindow> Logger { get; }

    public nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public FrameworkElement Root => this.Shell;

    internal WindowDialogPresenter Dialogs { get; }

    internal MainWindowViewModel ViewModel { get; }

    internal ApplicationRegistryViewModel RegistryMenu { get; }

    internal NotificationSession Notifications { get; } = new(TimeSpan.FromSeconds(new UISettings().MessageDuration));

    internal bool IsClosed { get; private set; }

    internal long LastActivated { get; private set; }

    internal MainWindow(
        ILogger<MainWindow> logger,
        RegistryService registry,
        JournalViewModel journal,
        FavoritesStore favorites,
        SettingsViewModel preferences,
        MainWindowViewModel viewModel,
        Func<WatchSurfaceViewModel> createWatchSurface,
        IReadOnlyList<RegistryLaunchTarget>? initialTargets,
        string? startupError,
        bool empty,
        WindowPlacement? initialPlacement,
        PointInt32? initialPosition)
    {
        this.Logger = logger;
        this.Registry = registry;
        this.JournalHistory = journal;
        this.Favorites = favorites;
        this.Preferences = preferences;
        this.ViewModel = viewModel;
        this.CreateWatchSurface = createWatchSurface;
        viewModel.DispatchWatchUpdate = CreateWatchDispatcher(this.DispatcherQueue);
        viewModel.WatchProposed += this.ShowWatchProposal;
        viewModel.WatchOpened += session =>
        {
            if ((this.BottomContent?.Content ?? this.ActiveTabContent.Content) is ToolView view)
            {
                view.SelectWatch(session);
                view.RequestFocus(true);
            }
        };
        viewModel.WatchFailed += session =>
        {
            this.ShowApplicationNotice(
                AppStrings.WatchStatus_WatchStoppedUnexpectedly, session.Target + "\n" + session.Error!.Message, NoticeKind.Error,
                (NotificationAction[])
                [
                    new NotificationAction(
                        AppStrings.WatchCommand_OpenWatch, _ =>
                        {
                            viewModel.RevealWatchCommand.Execute(session);
                            return Task.CompletedTask;
                        })
                ]);
        };
        var dialogs = new RegistryDialogs(this);
        journal.ConfirmRevert = entry => dialogs.ConfirmAsync(
            AppStrings.JournalRevert_RevertThisEditQuestion,
            string.Format(AppStrings.JournalRevert_ConfirmRevertEdit, entry.Summary, entry.Path), AppStrings.JournalRevert_CheckAndRevert);
        journal.RefreshBrowser = () => viewModel.ContextBrowser?.RefreshCommand.ExecuteAsync(null) ?? Task.CompletedTask;
        journal.Notice += (title, message, kind) => this.ShowApplicationNotice(title, message, kind);
        var branches = new RegistryBranchCommands(registry) { Dialogs = dialogs };
        branches.Notice += this.ShowBranchNotice;
        this._exportNotification = new OperationNotification(this.Notifications, "application-branch:export", this.CancelApplicationExport);
        branches.OperationStarted += this._exportNotification.Start;
        branches.ExportNotice += this._exportNotification.ShowResult;
        branches.ExportCompleted += this._exportNotification.AddOpenFolderAction;
        branches.Failed += ex => logger.LogFailure(LogLevel.Warning, "Application registry export", ex);
        this.RegistryMenu = new ApplicationRegistryViewModel(
            viewModel, registry, journal, dialogs, branches, logger, journal.Journal.AdministratorOnly);
        this.RegistryMenu.Notice += (title, message, kind) => this.ShowApplicationNotice(title, message, kind);
        this.RegistryMenu.OpenFilePreviewAsync = this.OpenRegistryFileAsync;
        this.RegistryMenu.ExportAllCommand.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(this.RegistryMenu.ExportAllCommand.IsRunning) && !this.RegistryMenu.ExportAllCommand.IsRunning)
            {
                this._exportNotification.Complete();
            }
        };
        this._startupError = startupError;
        if (preferences.LoadError is not null)
        {
            this.Logger.LogWarning("Could not load saved settings");
        }

        this.InitializeComponent();
        _ = new WindowToolTip(this, this.Shell);
        this.Shell.Children.Add(this.AddressEditorPopup);
        this.AddressEditorPopup.Opened += (_, _) => this.ViewModel.CancelStartupWorkspace();
        this.RegisterTabDragInput();
        this.NotificationOverlay.Attach(this.Notifications);
        this.NotificationOverlay.ShadowReceiver = this.Shell;
        this.NotificationOverlay.ActionFailed += error => this.Logger.LogFailure(LogLevel.Warning, "Notification action", error);
        this.Activated += (_, args) =>
        {
            var active = args.WindowActivationState != WindowActivationState.Deactivated;
            this.NotificationOverlay.IsWindowActive = active;
            if (active)
            {
                this.LastActivated = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        };
        this.ColumnLayouts = new ColumnLayoutPersistence(this.DispatcherQueue, preferences.ColumnLayout, preferences.SaveColumnLayout);
        this.ApplyListDensity();
        this.SuppressMenuChime();
        // VK_OEM_COMMA has no named VirtualKey member.
        var settingsShortcut = new KeyboardAccelerator { Key = (VirtualKey)0xBC, Modifiers = VirtualKeyModifiers.Control };
        settingsShortcut.Invoked += this.Settings_Invoked;
        this.Shell.KeyboardAccelerators.Add(settingsShortcut);
        this.Shell.PreviewKeyDown += this.Shortcuts_KeyDown;
        this.Dialogs = new WindowDialogPresenter(
            this, this.Shell, this.ViewModel,
            () => this.ShowApplicationNotice(
                viewModel.IsDialogOpen ? AppStrings.Window_FinishTheOpenDialogFirst : AppStrings.Window_Closing,
                viewModel.IsDialogOpen ? AppStrings.Window_CloseDialogFirst : AppStrings.Window_DialogUnavailable, NoticeKind.Warning));
        this.Shell.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(this.Shell_PointerReleased), true);
        this.Shell.AddHandler(UIElement.DragOverEvent, new DragEventHandler(this.RegistryFile_DragOver), true);
        this.Shell.AddHandler(UIElement.DropEvent, new DragEventHandler(this.RegistryFile_Drop), true);
        if (!empty)
        {
            this._startupPreview = initialTargets is [RegistryFilePreviewLaunch preview] ? preview : null;
            this.ViewModel.Initialize(initialTargets);
        }

        this.InitializeTools();
        this.AdministratorShield.Visibility = this.IsAdministrator ? Visibility.Visible : Visibility.Collapsed;
        this.ExtendsContentIntoTitleBar = true;
        var titleBarInput = InputNonClientPointerSource.GetForWindowId(this.AppWindow.Id);
        this.WindowIconArea.LayoutUpdated += this.UpdateTitleBarRegions;
        this.Activated += this.UpdateTitleBarRegions;
        titleBarInput.WindowRectChanged += this.UpdateTitleBarRegions;
        this._windowPlacement = new WindowPlacementController(
            this.AppWindow, this.Handle, initialPlacement ?? viewModel.Placement, initialPosition);
        viewModel.CapturePlacement = this._windowPlacement.Capture;
        this.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        this.ApplyTheme(this.Settings.Theme);
        this.ApplyBackdrop();
        preferences.PreferencesChanged += this.ApplyPreferences;
        preferences.SaveFailed += ex =>
        {
            logger.LogFailure(LogLevel.Warning, "Save preference", ex);
            if (this.ActiveTabContent.Content is not SettingsPage)
            {
                this.ShowApplicationNotice(AppStrings.Preferences_SaveError, ex.Message, NoticeKind.Error);
            }
        };
        this.ViewModel.PropertyChanged += this.ShellStateChanged;
        this.ViewModel.Tabs.CollectionChanged += this.TabRowChanged;
        this.ViewModel.BottomTabs.CollectionChanged += this.TabRowChanged;
        this.ViewModel.SettingsRequested += target => ((SettingsPage)this.ActiveTabContent.Content).NavigateTo(target);
        this.ViewModel.TabClosed += this.ReleaseView;
        this.ViewModel.SearchFocusRequested += () => (this.SelectedTabContent as BrowserPage)?.FocusSearch();
        this.ViewModel.CloseRequested += this.RequestClose;
        this.InitializeTerminalMenu();
        this.ApplyPanelTabPosition();
        this.ShellStateChanged(this.ViewModel, new PropertyChangedEventArgs(nameof(MainWindowViewModel.ActiveTab)));
        this.ShowBottomContent();
        this.Closed += (_, _) =>
        {
            this.IsClosed = true;
            this.ViewModel.Tabs.CollectionChanged -= this.TabRowChanged;
            this.ViewModel.BottomTabs.CollectionChanged -= this.TabRowChanged;
            this.CancelTabDrag();
            foreach (var browser in this._views.Values.OfType<BrowserPage>())
            {
                browser.CancelWork();
            }

            foreach (var settings in this._views.Values.OfType<SettingsPage>())
            {
                settings.StopTrackingBindings();
            }

            this.ColumnLayouts.Flush();
            if (this.Shell.XamlRoot is { } root)
            {
                root.Changed -= this.TitleBarRoot_Changed;
            }

            this.WindowIconArea.LayoutUpdated -= this.UpdateTitleBarRegions;
            this.Activated -= this.UpdateTitleBarRegions;
            titleBarInput.WindowRectChanged -= this.UpdateTitleBarRegions;
            this.ViewModel.CapturePlacement = null;
            this.JournalHistory.RevertCommand.Cancel();
            this.ViewModel.WindowClosed();
            this.RegistryMenu.ExportAllCommand.Cancel();
            this._exportNotification.Dispose();
            this.NotificationOverlay.Dispose();
            this.Notifications.Dispose();
        };
    }

    internal void CancelApplicationExport()
    {
        this.RegistryMenu.ExportAllCommand.Cancel();
    }

    private void ApplicationEscape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (this.CancelTabDrag())
        {
            args.Handled = true;
        }
        else if (this.RegistryMenu.ExportAllCommand.IsRunning)
        {
            this.CancelApplicationExport();
            args.Handled = true;
        }
    }

    private void ShowWatchProposal(WatchDefinition proposal)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        flyout.Content = new WatchProposalView(proposal, this.ViewModel.StartProposedWatchCommand, flyout.Hide);
        flyout.ShowAt(this.ApplicationMenuButton ?? (FrameworkElement)this.Shell);
    }

    public Visibility RunningWatchVisibility(int count)
    {
        return count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowApplicationNotice(string title, string message, NoticeKind kind, IReadOnlyList<NotificationAction>? actions = null)
    {
        if (!this.IsClosed)
        {
            StatusNotifications.Show(this.Notifications, title, message, kind, actions);
        }
    }

    private void ShowBranchNotice(string title, string message, NoticeKind kind)
    {
        if (this.IsClosed)
        {
            return;
        }

        StatusNotifications.Show(this.Notifications, title, message, kind, key: "application-branch");
    }

    private void NotificationHistory_Click(object sender, RoutedEventArgs args)
    {
        this.DispatcherQueue.TryEnqueue(() =>
            this.NotificationOverlay.ShowHistory(this.ApplicationMenuButton ?? (FrameworkElement)this.Shell));
    }

    private async void Shell_Loaded(object sender, RoutedEventArgs args)
    {
        WindowToolTip.UseButtonTip(this.Tabs, "AddButton");
        this.EnableWindowIconGestures();
        this.SetTitleBar(this.TitleBarDragRegion);
        this.Shell.XamlRoot.Changed += this.TitleBarRoot_Changed;
        this.UpdateCaptionInsets();
        _ = this.Preferences.LoadDefaultDataFontAsync(SystemFonts.GetDefaultMonospaceFontFamily);
        if (this._startupError is { } error)
        {
            this._startupError = null;
            await this.Dialogs.ShowAsync(
                new AppDialog(AppStrings.Window_StartupNotice, error, close: AppStrings.Dialog_OK, defaultButton: ContentDialogButton.Close));
        }

        if (this._startupPreview is { } preview)
        {
            this._startupPreview = null;
            try
            {
                await this.OpenRegistryFileAsync(preview.File, preview.View);
            }
            catch (Exception ex)
            {
                this.ShowApplicationNotice(AppStrings.RegistryFile_OpenFailed, ex.Message, NoticeKind.Error);
            }

            return;
        }

        try
        {
            var result = await this.ViewModel.OpenStartupWorkspaceAsync(this.Dialogs.ConfirmWorkspaceConnectionsAsync);
            if (result is { Errors.Length: > 0 })
            {
                this.ShowApplicationNotice(
                    result.Tabs > 0 ? AppStrings.Workspace_PartialOpen : AppStrings.Workspace_OpenFailed,
                    string.Join("\n", result.Errors), NoticeKind.Warning);
            }
        }
        catch (Exception ex)
        {
            if (!this.ViewModel.CanCloseWindow)
            {
                this.ShowApplicationNotice(AppStrings.Workspace_OpenFailed, ex.Message, NoticeKind.Error);
            }
        }
    }

    private void TitleBarRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        this.UpdateCaptionInsets();
    }

    private void UpdateCaptionInsets()
    {
        if (this.Shell.XamlRoot is not { } root)
        {
            return;
        }

        var scale = root.RasterizationScale;
        var titleBar = this.AppWindow.TitleBar;
        var rightInset = CaptionLayout.InsetWidth(titleBar.RightInset, scale);
        // Reserve caption and drag space before TabView measures its tabs.
        this.Tabs.Margin = new Thickness(CaptionLayout.InsetWidth(titleBar.LeftInset, scale), 0, rightInset + TitleBarDragWidth, 0);
        this.TitleBarDragRegion.Margin = new Thickness(0, 0, rightInset, 0);
    }

    private void UpdateTitleBarRegions(object? sender, object args)
    {
        if (this.WindowIconArea.XamlRoot is not { } root || this.WindowIconArea.ActualWidth == 0)
        {
            return;
        }

        if (this.TabStripEnd.XamlRoot is not null)
        {
            var tabStripEnd = this.TabStripEnd.TransformToVisual(this.Shell).TransformPoint(default).X;
            var dragRight = this.Shell.ActualWidth - this.TitleBarDragRegion.Margin.Right;
            var dragWidth = Math.Max(TitleBarDragWidth, dragRight - tabStripEnd);
            if (this.TitleBarDragRegion.Width != dragWidth)
            {
                this.TitleBarDragRegion.Width = dragWidth;
            }
        }

        var origin = this.WindowIconArea.TransformToVisual(null).TransformPoint(default);
        var scale = root.RasterizationScale;
        var left = (int)Math.Floor(origin.X * scale);
        var top = (int)Math.Floor(origin.Y * scale);
        var right = (int)Math.Ceiling((origin.X + this.WindowIconArea.ActualWidth) * scale);
        var bottom = (int)Math.Ceiling((origin.Y + this.WindowIconArea.ActualHeight) * scale);
        var bounds = new RectInt32(left, top, right - left, bottom - top);
        var input = InputNonClientPointerSource.GetForWindowId(this.AppWindow.Id);
        // WinUI can clear the icon region when the title bar is activated or rearranged.
        if (input.GetRegionRects(NonClientRegionKind.Icon) is not [var current] || !current.Equals(bounds))
        {
            input.SetRegionRects(NonClientRegionKind.Icon, [bounds]);
        }
    }

    private void ApplyBackdrop()
    {
        this.SystemBackdrop = this.Settings.Backdrop == "Acrylic"
            ? new DesktopAcrylicBackdrop()
            : new MicaBackdrop { Kind = MicaKind.BaseAlt };
        foreach (var preview in this._registryFileWindows)
        {
            preview.ApplyBackdrop(this.Settings.Backdrop);
        }
    }

    public void ApplyTheme(string theme)
    {
        this.Shell.RequestedTheme = Enum.TryParse<ElementTheme>(theme, out var selected) ? selected : ElementTheme.Default;
        this.AppWindow.TitleBar.PreferredTheme = this.Shell.RequestedTheme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode
        };
        foreach (var preview in this._registryFileWindows)
        {
            preview.ApplyTheme(this.Shell.RequestedTheme);
        }
    }

    private void ApplyPreferences(IReadOnlyList<string> properties)
    {
        var refreshBrowsers = false;
        var refreshEditorFont = false;
        foreach (var property in properties)
        {
            switch (property)
            {
                case nameof(AppPreferences.Theme):
                    this.ApplyTheme(this.Settings.Theme);
                    break;
                case nameof(AppPreferences.Backdrop):
                    this.ApplyBackdrop();
                    break;
                case nameof(AppPreferences.EditorFont):
                    refreshEditorFont = true;
                    break;
                case nameof(AppPreferences.OfferWindowsPowerShellFallback):
                    foreach (var terminal in this._views.Values.OfType<PowerShellView>())
                    {
                        terminal.RefreshRecoveryActions();
                    }

                    break;
                case nameof(AppPreferences.AgentChatSendOnEnter):
                    (this._toolPanels.GetValueOrDefault(ToolKind.Agent) as AgentChatView)?.ApplyComposerSettings();
                    break;
                case nameof(AppPreferences.AgentChatShortcut):
                    this.UpdateToolbarCommands();
                    break;
                case nameof(AppPreferences.PanelTabsAtBottom):
                    this.ApplyPanelTabPosition();
                    break;
                case nameof(AppPreferences.ListRowPadding):
                    this.ApplyListDensity();
                    refreshBrowsers = true;
                    break;
                case nameof(AppPreferences.Language) or nameof(AppPreferences.RegistryFileLayout)
                    or nameof(AppPreferences.StartupMode) or nameof(AppPreferences.StartupWorkspace) or nameof(AppPreferences.NewTabMode)
                    or nameof(AppPreferences.ConfirmCloseMultipleTabs) or nameof(AppPreferences.WebSearchUrl)
                    or nameof(AppPreferences.DismissedRegeditOverrides)
                    or nameof(AppPreferences.PowerShellPath) or nameof(AppPreferences.ExperimentalTerminalEnabled)
                    or nameof(AppPreferences.TerminalFontFamily) or nameof(AppPreferences.TerminalFontSize):
                    break;
                default:
                    refreshBrowsers = true;
                    break;
            }
        }

        if (refreshEditorFont)
        {
            foreach (var preview in this._registryFileWindows)
            {
                preview.ApplyEditorFont(this.Settings.EditorFont);
            }
        }

        if (refreshBrowsers)
        {
            foreach (var page in this._views.Values.OfType<BrowserPage>())
            {
                page.ApplyViewSettings();
            }
        }
    }

    private void ApplyPanelTabPosition()
    {
        var atBottom = this.Settings.PanelTabsAtBottom;
        this.BottomUpperRow.Height = atBottom ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        this.BottomLowerRow.Height = atBottom ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(this.BottomContentSurface, atBottom ? 0 : 1);
        Grid.SetRow(this.BottomTabs, atBottom ? 1 : 0);
    }

    private void ApplyListDensity()
    {
        Application.Current.Resources["ListRowPadding"] = new Thickness(0, this.Settings.ListRowPadding, 0, this.Settings.ListRowPadding);
        Application.Current.Resources["ListRowMinHeight"] = 22d + 2 * this.Settings.ListRowPadding;
        foreach (var view in this._views.Values.Concat(this._toolPanels.Values.OfType<FrameworkElement>()))
        {
            switch (view)
            {
                case InvestigationPage page: page.ApplyListSpacing(this.Settings.ListRowPadding); break;
                case ToolView tool: tool.ApplyListSpacing(this.Settings.ListRowPadding); break;
                case FavoritesView favorites: favorites.ApplyListSpacing(this.Settings.ListRowPadding); break;
            }
        }
    }

    private FrameworkElement GetView(WindowTab tab)
    {
        if (this._views.TryGetValue(tab, out var view))
        {
            return view;
        }

        view = tab switch
        {
            BrowserTab browser => new BrowserPage(this, browser.Browser, browser.InitialValue),
            SettingsTab => new SettingsPage(
                this.Preferences, this.ConfirmExperimentalTerminalAsync,
                this.IsAdministrator ? null : ((App)Application.Current).AgentStore, this.Dialogs),
            ToolTab tool => (FrameworkElement)this.CreateTool(tool.Tool),
            PowerShellTab shell => this.CreatePowerShellView(shell),
            RegistryUsageTab usage => new RegistryUsagePage(this, usage),
            InvestigationViewModel investigation => new InvestigationPage(
                investigation, this.Dialogs, this.Notifications, this.Settings.ListRowPadding, this.ColumnLayouts),
            _ => throw new InvalidOperationException("Unknown tab type.")
        };
        if (view is InvestigationPage page)
        {
            if (tab is WorkspacesViewModel workspaces)
            {
                workspaces.OpenInNewWindowRequested += this.OpenWorkspaceInNewWindowAsync;
            }

            if (tab is SearchResultsViewModel)
            {
                page.SetDockAction(() => this.DockTab(tab), () => this.GetDockWindow(tab) is not null);
            }
            else
            {
                page.SetToolsAction(button => this.ToggleTools(button));
            }

            page.MenuButton.Click += this.ApplicationMenu_Click;
        }

        if (view is RegistryUsagePage usagePage)
        {
            usagePage.MenuButton.Click += this.ApplicationMenu_Click;
        }

        if (view is SettingsPage settingsPage)
        {
            settingsPage.MenuButton.Click += this.ApplicationMenu_Click;
            settingsPage.RestartRequested += this.RequestRestart;
        }

        this._views.Add(tab, view);
        return view;
    }

    private void ReleaseView(WindowTab tab)
    {
        if (!this._views.Remove(tab, out var view))
        {
            return;
        }

        switch (view)
        {
            case BrowserPage browser:
                browser.CancelWork();
                break;
            case SettingsPage settings:
                settings.StopTrackingBindings();
                break;
            case RegistryUsagePage usage:
                usage.StopTrackingBindings();
                break;
            case InvestigationPage investigation:
                investigation.Close();
                break;
            case PowerShellView terminal:
                terminal.Dispose();
                break;
        }
    }

    private void ShellStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.IsPaneOpen) or nameof(MainWindowViewModel.IsBottomPaneOpen))
        {
            this.UpdateToolbarCommands();
            foreach (var page in this._views.Values.OfType<BrowserPage>())
            {
                page.UpdateToolbar();
            }
        }

        if (args.PropertyName == nameof(this.ViewModel.ActiveTab))
        {
            var tab = this.ViewModel.ActiveTab;
            this.Tabs.SelectedItem = tab;
            this.ActiveTabContent.Content = tab is null ? null : this.GetView(tab);
            (this.SelectedTabContent as BrowserPage)?.RefreshFavoritesBar();
            this.ConfigureDockedView(this.ActiveTabContent.Content, false);
            this.UpdateToolContext();
        }
        else if (args.PropertyName == nameof(this.ViewModel.ContextLocation))
        {
            this.UpdateToolContext();
        }
        else if (args.PropertyName == nameof(this.ViewModel.IsPaneOpen) && this.ViewModel.IsPaneOpen)
        {
            this.ShowTools(this.ViewModel.SelectedTool);
        }
        else if (args.PropertyName is nameof(MainWindowViewModel.ActiveBottomTab) or nameof(MainWindowViewModel.IsBottomPaneOpen))
        {
            this.ShowBottomContent();
        }
        else if (args.PropertyName == nameof(MainWindowViewModel.IsDialogOpen))
        {
            this.UpdateTerminalVisibility();
        }
        else if (args.PropertyName == nameof(MainWindowViewModel.IsStoppingWatches))
        {
            Windows.Win32.PInvoke.EnableWindow(new(this.Handle), !this.ViewModel.IsStoppingWatches);
        }
    }

    private void UpdateTitle()
    {
        var prefix = this.IsAdministrator && this.ViewModel.VisibleBrowser is not null ? AppStrings.Window_AdminSuffix : string.Empty;
        this.Title = string.Format(AppStrings.Window_Title, prefix, this.ViewModel.ActiveTab?.Title);
    }

    private void Shell_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (this.ViewModel.IsClosing || this.SelectedTabContent is not BrowserPage browser)
        {
            return;
        }

        var kind = args.GetCurrentPoint(this.Shell).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Released or PointerUpdateKind.XButton2Released))
        {
            return;
        }

        if (browser.TryNavigateHistory(kind == PointerUpdateKind.XButton2Released))
        {
            args.Handled = true;
        }
    }

    private void AddTab_Click(TabView sender, object args)
    {
        this.ViewModel.NewTabCommand.Execute(null);
    }

    private void Tab_CloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Item is WindowTab tab)
        {
            this.ViewModel.CloseTab(tab);
        }
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (this.Tabs.SelectedItem is WindowTab tab)
        {
            this.ViewModel.ActiveTab = tab;
        }
    }

    private void Settings_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (this.SelectedTabContent is not SettingsPage settings || !settings.TryFocusSearch())
        {
            this.ViewModel.OpenSettingsCommand.Execute(null);
        }

        args.Handled = true;
    }

    private async void Shortcuts_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && this.CancelTabDrag())
        {
            args.Handled = true;
            return;
        }

        if (args.Handled || this.Dialogs.IsOpen || RegistryKeyboardShortcuts.IsWindowsDown)
        {
            return;
        }

        var modifiers = RegistryKeyboardShortcuts.Modifiers;
        var binding = this.Settings.EffectiveAgentChatShortcut;
        if (binding.Key == (ConsoleKey)args.Key
            && binding.Modifiers == modifiers
            && !this.IsAdministrator
            && !this.ViewModel.IsClosing
            && !RegistryKeyboardShortcuts.IsAltGraphDown)
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown)
            {
                this.FocusAgentChat();
            }

            return;
        }

        if (!modifiers.HasFlag(ConsoleModifiers.Control))
        {
            return;
        }

        bool Matches(short key) =>
            key != -1
            && args.Key == (VirtualKey)(key & 0xFF)
            && modifiers.HasFlag(ConsoleModifiers.Shift) == ((key & 0x100) != 0)
            && modifiers.HasFlag(ConsoleModifiers.Alt) == ((key & 0x400) != 0);

        // Resolve punctuation against the current keyboard layout.
        var slash = args.Key == VirtualKey.Divide ? (short)VirtualKey.Divide : VkKeyScan('/');
        if (Matches(slash))
        {
            this.ViewModel.OpenShortcutsCommand.Execute(null);
            args.Handled = true;
            return;
        }

        var semicolon = VkKeyScan(';');
        // AltGr can synthesize left Ctrl. Require right Ctrl when typing a semicolon needs AltGr.
        if (Matches(semicolon) && ((semicolon & 0x600) != 0x600 || RegistryKeyboardShortcuts.IsDown(VirtualKey.RightControl)))
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown)
            {
                await this.OpenPowerShellAsync();
            }
        }
    }

    private void NewTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        this.ViewModel.NewTabCommand.Execute(null);
        args.Handled = true;
    }

    private void FindNextResult_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (this.ViewModel.FindNextResultCommand.CanExecute(null))
        {
            this.ViewModel.FindNextResultCommand.Execute(null);
        }
    }

    private void CloseTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (this.IsBottomFocused() && this.ViewModel.ActiveBottomTab is { } tab)
        {
            this.ViewModel.CloseBottomTab(tab);
        }
        else
        {
            this.ViewModel.CloseCurrentTabCommand.Execute(null);
        }

        args.Handled = true;
    }

    private void NextTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!this.CycleBottomTab(1))
        {
            this.ViewModel.NextTabCommand.Execute(null);
        }

        args.Handled = true;
    }

    private void PreviousTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!this.CycleBottomTab(-1))
        {
            this.ViewModel.PreviousTabCommand.Execute(null);
        }

        args.Handled = true;
    }

    private bool IsBottomFocused()
    {
        var focused = FocusManager.GetFocusedElement(this.Shell.XamlRoot) as DependencyObject;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, this.BottomPane))
            {
                return true;
            }

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
    }

    private bool CycleBottomTab(int offset)
    {
        if (!this.IsBottomFocused() || this.ViewModel.BottomTabs.Count == 0)
        {
            return false;
        }

        var tabs = this.ViewModel.BottomTabs;
        this.ViewModel.ActiveBottomTab = tabs[(tabs.IndexOf(this.ViewModel.ActiveBottomTab!) + offset + tabs.Count) % tabs.Count];
        return true;
    }
}
