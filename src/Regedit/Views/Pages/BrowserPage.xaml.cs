// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.CompilerServices;
using System.Windows.Input;
using JPSoftworks.Notifications;
using JPSoftworks.Regedit.Controls.Browser;
using JPSoftworks.Regedit.Controls.Omnibox;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Input;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Tools;
using JPSoftworks.Regedit.Views.Shell;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.System;
using Windows.UI.ViewManagement;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class BrowserPage : Page
{
    private const double TreeCollapseWidth = 32;
    private const double NarrowPageWidth = 520;

    private readonly UISettings _animationSettings = new();
    private readonly MainWindow _window;
    private readonly RegistryDialogs _dialogs;
    private readonly string _notificationKey = "browser-" + Guid.NewGuid().ToString("N");
    private readonly OperationNotification _exportNotification;
    private readonly OperationNotification _snapshotNotification;
    private bool _initialized;
    private bool _showTreeWhileNarrow;
    private RegistryLocation? _treeContextLocation;
    private bool _keepRenameRejectionNotice;
    private bool _closed;
    private NotificationHandle? _notification;
    private Notification? _notificationContent;
    private IReadOnlyList<RegistryEntry>? _initialSelection;

    public BrowserViewModel ViewModel { get; }

    internal AppPreferences Settings => this._window.Settings;

    internal SettingsViewModel Preferences => this._window.Preferences;

    internal Button MenuButton => this.GlobalMenuButton;

    private bool IsTreeVisible => this.NavigationPane.Visibility == Visibility.Visible;

    public BrowserPage(MainWindow window, BrowserViewModel viewModel, string? selectedValue = null, bool restoreSelection = false)
    {
        this._window = window;
        this._dialogs = new RegistryDialogs(window);
        this.ViewModel = viewModel;
        this._initialSelection = restoreSelection && viewModel.HasSnapshot ? viewModel.SelectedEntries : null;
        viewModel.AddFavoriteRequested = this.AddFavoriteAsync;
        this.InitializeComponent();
        this.ShowNavigationPane.Content = CreateNavigationPaneIcon(hide: false);
        this.HideNavigationPane.Content = CreateNavigationPaneIcon(hide: true);
        ToolTipService.SetToolTip(this.ShowNavigationPane, AppStrings.Browser_ShowNavigationPane + " (Alt+L)");
        ToolTipService.SetToolTip(this.HideNavigationPane, AppStrings.Browser_HideNavigationPane + " (Alt+L)");
        this.InitializeTreeOverlay();
        this.AddressBar.UseWindowPopups(window.AddressEditorPopup, window.BreadcrumbFlyout);
        this.InitializeToolbar();
        this.SearchSplitter.DragDelta += (_, args) => this.ResizeSearch(args.HorizontalChange);
        this.PaneSplitter.DragDelta += (_, args) => this.ResizeTree(args.HorizontalChange, TreeCollapseWidth);
        this.PaneSplitter.DragCompleted += (_, args) => this.CompleteTreeResize(args.Canceled);
        this.GlobalMenuButton.Click += this._window.ApplicationMenu_Click;
        this.TreePane.Initialize(viewModel, (MenuFlyout)this.Resources["RegistryTreeMenu"]);
        this.UpdateNavigationPane();
        this.EntryList.Initialize(
            viewModel, this.Preferences, (MenuFlyout)this.Resources["RegistryEntryMenu"], (MenuFlyout)this.Resources["RegistryListMenu"]);
        this.EntryList.NoteRequested += this.OpenNoteMarker;
        this.EntryList.RenameRejected += error =>
        {
            this.ShowError(error, AppStrings.Browser_RenameFailed);
            this._keepRenameRejectionNotice = true;
        };
        this.TreePane.OpenInBackground += this._window.ViewModel.OpenInBackground;
        this.EntryList.OpenInBackground += entry =>
        {
            if (!entry.HasEmbeddedNul)
            {
                this._window.ViewModel.OpenBrowser(this.EntryLocation(entry), entry.Value?.Name, false);
            }
        };
        viewModel.Search.FindRequested += this.ShowFindDialogAsync;
        viewModel.Search.AnomalyScopeRequested += this.ShowAnomalyScopeDialogAsync;
        viewModel.Search.Notice += this.ShowNotice;
        viewModel.Search.StatusChanged += message =>
        {
            var peer = FrameworkElementAutomationPeer.FromElement(this) ?? FrameworkElementAutomationPeer.CreatePeerForElement(this);
            peer?.RaiseNotificationEvent(
                AutomationNotificationKind.Other, AutomationNotificationProcessing.CurrentThenMostRecent, message, "RegistrySearchStatus");
        };
        viewModel.Branches.Dialogs = this._dialogs;
        viewModel.Branches.Notice += this.ShowNotice;
        this._exportNotification = new OperationNotification(
            window.Notifications, this._notificationKey + ":export", viewModel.Branches.ExportCommand.Cancel);
        viewModel.Branches.OperationStarted += this._exportNotification.Start;
        viewModel.Branches.ExportNotice += this._exportNotification.ShowResult;
        viewModel.Branches.ExportCompleted += this._exportNotification.AddOpenFolderAction;
        viewModel.Branches.HiveSaved += file =>
        {
            if (!this._closed && this._notificationContent is not null)
            {
                this._notificationContent = StatusNotifications.WithOpenFolderAction(this._notificationContent, file);
                this._notification?.Update(this._notificationContent);
            }
        };
        viewModel.Branches.ExportCommand.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.Branches.ExportCommand.IsRunning) && !viewModel.Branches.ExportCommand.IsRunning)
            {
                this._exportNotification.Complete();
            }
        };
        viewModel.Branches.Failed += ex => this._window.Logger.LogFailure(LogLevel.Warning, "Registry branch operation", ex);
        viewModel.Snapshots.SaveFileRequested += () => this._dialogs.PickSaveAsync(
            string.Format(AppStrings.SnapshotCapture_Name, DateTime.Now.ToString("yyyy-MM-dd HHmmss")), ".regsnap",
            AppStrings.SnapshotCapture_FileType);
        viewModel.Snapshots.OpenFileRequested += () => this._dialogs.PickOpenAsync(".regsnap");
        viewModel.Snapshots.RemoteConfirmationRequested += root => this.ConfirmAsync(
            AppStrings.SnapshotComparison_CompareRemoteSnapshotQuestion,
            string.Format(AppStrings.SnapshotComparison_CompareRemoteSnapshotPrompt, root.Machine, root.Path),
            AppStrings.SnapshotComparison_ConnectAndCompare);
        viewModel.Snapshots.ComparisonRequested += comparison => this.GuardAsync(
            AppStrings.SnapshotComparison_OpenFailed, AppStrings.SnapshotComparison_OpenCanceled, async () =>
            {
                var content = new SnapshotComparisonView(
                    new SnapshotComparisonViewModel(
                        comparison,
                        () => this._dialogs.PickSaveAsync(
                            AppStrings.SnapshotComparison_RegistryDifferences, ".reg", AppStrings.SnapshotComparison_RegistryDifferences),
                        ClipboardText.Set));
                await content.ShowAsync(this._window.Root, this._window.Dialogs);
            });
        this._snapshotNotification = new OperationNotification(
            window.Notifications, this._notificationKey + ":snapshot", () => viewModel.Snapshots.CancelCommand.Execute(null));
        viewModel.Snapshots.Notice += this._snapshotNotification.ShowResult;
        viewModel.Snapshots.OperationStarted += this._snapshotNotification.Start;
        viewModel.Snapshots.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.Snapshots.IsBusy) && !viewModel.Snapshots.IsBusy)
            {
                this._snapshotNotification.Complete();
            }
        };
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(viewModel.Inspector) or nameof(viewModel.IsInspectorOpen)
                || args.PropertyName == nameof(viewModel.SelectedEntries) && viewModel.IsInspectorOpen && viewModel.Inspector is null)
            {
                this.UpdateValueInspector();
            }
        };
        viewModel.InspectorRequested += this.ShowValueInspectorAsync;
        this.UpdateValueInspector();
        viewModel.NotesRequested += () => this._window.ShowNotesForKey(viewModel.Location);
        viewModel.ValueSelectionRequested += this.SelectValue;
        viewModel.IsAdministrator = window.IsAdministrator;
        viewModel.ElevationRequested += window.RegistryMenu.ElevateLocationAsync;
        viewModel.EditPromptRequested += this.ShowEditPromptAsync;
        viewModel.ConfirmHistoryChange = (title, message) => this.ConfirmAsync(title, message, AppStrings.AgentProposal_CheckAndApply);
        viewModel.HistoryJournalRequested += id => this.GuardAsync(
            AppStrings.Journal_OpenFailed, AppStrings.Journal_OpenCanceled, () => this._window.ShowHistoryJournalAsync(id));
        viewModel.HistoryNotice += (title, message, needsReview) =>
        {
            this.ShowMessage(
                title, message, needsReview ? NoticeKind.Warning : NoticeKind.Success, (NotificationAction[])
                [
                    new NotificationAction(
                        needsReview ? AppStrings.JournalCommand_ShowInJournal : AppStrings.JournalCommand_GoToChange, _ =>
                        {
                            (needsReview ? viewModel.ShowHistoryJournalCommand : viewModel.GoToHistoryChangeCommand).Execute(null);
                            return Task.CompletedTask;
                        })
                ]);
        };
        viewModel.CopyTextRequested += this.CopyText;
        viewModel.EditFailed += ex => this._window.Logger.LogFailure(LogLevel.Warning, "Registry edit", ex);
        viewModel.DetailsLoadFailed += ex => this._window.Logger.LogFailure(LogLevel.Warning, "Load registry list details", ex);
        viewModel.FileRevealFailed += ex => this._window.Logger.LogFailure(LogLevel.Warning, "Reveal registry file", ex);
        viewModel.WebSearchFailed += ex => this._window.Logger.LogFailure(LogLevel.Warning, "Web search", ex);
        this.TreePane.LoadFailed += ex =>
        {
            this._window.Logger.LogFailure(LogLevel.Warning, "Load registry tree", ex);
            this.ShowError(ex.Message, AppStrings.RegistryTree_LoadFailed);
        };
        this.EntryList.FilterTyped += character =>
        {
            this.FilterArea.Visibility = Visibility.Visible;
            this.FilterBox.Focus(FocusState.Keyboard);
            this.ViewModel.Filter += character;
            this.FilterBox.SelectionStart = this.FilterBox.Text.Length;
        };
        viewModel.RegistryChanged += (_, _) => this._window.JournalHistory.RegistryActivityCompleted();
        this.AddressBar.SuggestionProvider = (text, token) => viewModel.Addresses.SuggestAsync(text, viewModel.Location, token);
        this.AddressBar.ShowSuggestionsOnOpen = true;
        this.AddressBar.ChildrenProvider = (address, token) => viewModel.Addresses.ChildrenAsync(address, viewModel.Location, token);
        this.InitializeOmniboxScopes();
        this.ApplyViewSettings();
        this.ViewModel.Navigated += this.ViewModel_Navigated;
        if (selectedValue is { } name)
        {
            var initialLocation = this.ViewModel.Location;
            var initialNavigation = this.ViewModel.NavigationVersion;
            this.ViewModel.Navigated += SelectInitialValue;

            void SelectInitialValue(object? sender, EventArgs args)
            {
                this.ViewModel.Navigated -= SelectInitialValue;
                if (initialLocation.IsSameLocation(this.ViewModel.Location) && initialNavigation == this.ViewModel.NavigationVersion)
                {
                    this.SelectValue(name);
                }
            }
        }

        this.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(this.ViewModel.Error) && this.ViewModel.Error is { } error)
            {
                this.ShowError(error);
            }

            if (args.PropertyName == nameof(this.ViewModel.VisibleEntryCount))
            {
                this.FilterCount.Text = string.Format(AppStrings.RegistryFilter_ShownCount, this.ViewModel.VisibleEntryCount);
            }

            if (args.PropertyName is nameof(BrowserViewModel.Filter) or nameof(BrowserViewModel.Location))
            {
                var empty = this.ViewModel.Filter.Length == 0;
                var focused = this.XamlRoot is { } root
                              && IsInside(FocusManager.GetFocusedElement(root) as DependencyObject, this.FilterArea);
                var keepEditing = focused && args.PropertyName == nameof(BrowserViewModel.Filter);
                if (empty && focused && !keepEditing)
                {
                    this.EntryList.FocusList(FocusState.Keyboard);
                }

                this.FilterArea.Visibility = empty && !keepEditing ? Visibility.Collapsed : Visibility.Visible;
            }
        };
        this.AddShortcut(VirtualKey.L, VirtualKeyModifiers.Control, this.AddressBar.BeginEdit);
        this.AddShortcut(VirtualKey.D, VirtualKeyModifiers.Menu, this.AddressBar.BeginEdit);
        this.AddShortcut(
            VirtualKey.L, VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, () => this.SyncTree_Click(this, new RoutedEventArgs()));
        this.AddShortcut(
            VirtualKey.H, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
            {
                if (!this._window.Dialogs.IsOpen && viewModel.SwitchHiveCommand.CanExecute(null))
                {
                    viewModel.SwitchHiveCommand.Execute(null);
                }
            });
        this.AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, this.FocusSearch);
        this.AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, viewModel.Search.FindCommand);
        this.AddShortcut(
            VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => this.Filter_Click(this, new RoutedEventArgs()));
        var favoriteShortcut = new KeyboardAccelerator { Key = VirtualKey.D, Modifiers = VirtualKeyModifiers.Control };
        favoriteShortcut.Invoked += this.Favorite_Invoked;
        this.LayoutRoot.KeyboardAccelerators.Add(favoriteShortcut);
        this.AddShortcut(
            VirtualKey.P, VirtualKeyModifiers.Menu, () =>
            {
                if (!this._window.Dialogs.IsOpen)
                {
                    this.ViewModel.IsInspectorOpen = !this.ViewModel.IsInspectorOpen;
                    this.EntryList.FocusList(FocusState.Keyboard);
                }
            });
        this.AddShortcut(VirtualKey.F5, VirtualKeyModifiers.None, viewModel.RefreshCommand);
        this.LayoutRoot.KeyDown += this.Browser_KeyDown;
        this.AccessStatus.Content
            = this._window.IsAdministrator ? AppStrings.WindowAccess_Administrator : AppStrings.WindowAccess_StandardAccess;
        this.AccessModePrompt.Text = this._window.IsAdministrator
            ? AppStrings.WindowAccess_OpenStandardTooltip
            : AppStrings.WindowAccess_OpenAsAdministratorTooltip;
        this.AccessModeLaunchButton.Content = this._window.IsAdministrator
            ? AppStrings.WindowAccess_OpenWithStandardAccess
            : AppStrings.WindowAccess_OpenAsAdministrator;
        this.AccessModeLaunchButton.Command = this._window.IsAdministrator
            ? this._window.RegistryMenu.OpenStandardAccessCommand
            : this._window.RegistryMenu.ElevateCommand;
    }

    public void SelectValue(string name)
    {
        this.EntryList.SelectEntry(
            this.ViewModel.Entries.FirstOrDefault(entry =>
                name.Length == 0 ? entry.IsDefaultValue : string.Equals(entry.Value?.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    private void RegistryViewMenu_Opening(object sender, object args)
    {
        this.StatusRegistry32Menu.IsChecked = this.ViewModel.Is32Bit;
        this.StatusRegistry64Menu.IsChecked = !this.ViewModel.Is32Bit;
    }

    public string RegistryViewLabel(bool is32Bit)
    {
        return is32Bit ? AppStrings.RegistryView_Label32Bit : AppStrings.RegistryView_Label64Bit;
    }

    private void AccessModeLaunch_Click(object sender, RoutedEventArgs args)
    {
        this.AccessModeFlyout.Hide();
    }

    private async void Favorite_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var focused = FocusManager.GetFocusedElement(this.XamlRoot) as DependencyObject;
        if (this._window.Dialogs.IsOpen || focused is TextBox or RichEditBox or PasswordBox)
        {
            return;
        }

        var treeMenuOpen = ((MenuFlyout)this.Resources["RegistryTreeMenu"]).IsOpen;
        var treeLocation = treeMenuOpen ? this._treeContextLocation : this.TreePane.SelectedKey;
        var target = IsInside(focused, this.EntryList) || ((MenuFlyout)this.Resources["RegistryEntryMenu"]).IsOpen
            ?
            this.ViewModel.SelectedFavoriteLocation
            : IsInside(focused, this.TreePane) || treeMenuOpen
                ? treeLocation ?? this.ViewModel.Location
                : this.ViewModel.Location;
        if (this.ViewModel.ToggleFavoriteCommand.CanExecute(target))
        {
            args.Handled = true;
            await this.ViewModel.ToggleFavoriteCommand.ExecuteAsync(target);
        }
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, ICommand command)
    {
        this.AddShortcut(
            key, modifiers, () =>
            {
                if (command.CanExecute(null))
                {
                    command.Execute(null);
                }
            });
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        this.LayoutRoot.KeyboardAccelerators.Add(accelerator);
    }

    public void ApplyViewSettings()
    {
        this.UpdateStatusBar();
        this.UpdateToolbar();
        this.AddressBar.IsTextMode = this.Settings.AlwaysShowAddressAsText;
        this.ViewModel.ShowKeysInList = this.Settings.ShowKeysInList;
        this.ViewModel.ShowParentKeyInList = this.Settings.ShowParentKeyInList;
        this.Commands.Visibility = this.Settings.ShowListToolbar ? Visibility.Visible : Visibility.Collapsed;
        this.CommandRow.Padding = this.Settings.ShowListToolbar ? new Thickness(6, 4, 6, 4) : new Thickness(0);
        this.EntryList.ApplySettings(this.Preferences.DataFont, this.Settings.ShowValuePreview);
        this.TreePane.SetRemoteSubKeyChecks(this.Settings.CheckRemoteSubKeys);
        this.TreePane.SetTracking(this.Settings.AutoSyncTree);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs args)
    {
        if (this._initialized)
        {
            await this.ShowInitialDialogAsync();
            return;
        }

        this._initialized = true;
        this.UpdateAddressBar();
        if (this._initialSelection is { } selection)
        {
            this._initialSelection = null;
            this.ViewModel.SetSelection(selection.Intersect(this.ViewModel.Entries));
            this.FilterArea.Visibility = this.ViewModel.Filter.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            this.FilterCount.Text = string.Format(AppStrings.RegistryFilter_ShownCount, this.ViewModel.VisibleEntryCount);
        }

        var navigation = this.ViewModel.NavigationVersion;
        if (!await this.TreePane.InitializeNodesAsync() || navigation != this.ViewModel.NavigationVersion)
        {
            return;
        }

        if (this.ViewModel.HasSnapshot)
        {
            this.TreePane.SynchronizeLocation();
        }
        else
        {
            await this.ViewModel.NavigateAsync(this.ViewModel.Location, false);
        }

        if (this.Preferences.LoadError is { } error)
        {
            this.ShowError(error, AppStrings.Preferences_LoadFailed);
        }

        await this.ShowInitialDialogAsync();
    }

    private async Task ShowInitialDialogAsync()
    {
        // A tab can finish loading after the user has switched to another one.
        if (!this.IsLoaded || this._closed || (!this.ViewModel.PendingFindDialog && this.ViewModel.PendingInspection is null))
        {
            return;
        }

        try
        {
            await this.ViewModel.ShowInitialDialogAsync();
        }
        catch (Exception ex)
        {
            this.ShowError(ex.Message, AppStrings.SearchResults_InspectFailed);
        }
    }

    private void ViewModel_Navigated(object? sender, EventArgs args)
    {
        // The click that dismisses a rejected rename can also navigate away from its key.
        if (!this._keepRenameRejectionNotice && this._notificationContent?.Actions.Count is not > 0)
        {
            this._notification?.Dismiss();
        }

        this.UpdateNavigationButtons();
        this.UpdateAddressBar();
    }

    private async void RegistryTreeMenu_Opening(object sender, object args)
    {
        this._treeContextLocation = this.TreePane.SelectContextNode(((MenuFlyout)sender).Target);
        UpdateHiveSwitchMenu(this.TreeSwitchHiveMenu, this._treeContextLocation);
        this.TreeWebSearchMenu.IsEnabled = this._treeContextLocation is { IsComputer: false };
        this.TreeUsageMenu.IsEnabled = this.TreeWebSearchMenu.IsEnabled;
        this.TreePowerShellMenu.Visibility = Visibility.Visible;
        this.TreePowerShellMenu.IsEnabled = this._treeContextLocation is { IsComputer: false, Machine: null };
        this.TreeUseKeyInPowerShellMenu.Visibility = Visibility.Visible;
        this.TreeUseKeyInPowerShellMenu.IsEnabled = this._window.CanShowKeyInPowerShell(this._treeContextLocation);
        this.TreeExportMenu.CommandParameter = this.TreePermissionsMenu.CommandParameter = this._treeContextLocation;
        this.TreeRenameMenu.CommandParameter = this.TreeDeleteMenu.CommandParameter = this._treeContextLocation;
        this.TreeFindAnomaliesMenu.CommandParameter = this._treeContextLocation;
        this.TreeCopyLinkMenu.CommandParameter = this._treeContextLocation;
        if (this._treeContextLocation is not { } location)
        {
            ((MenuFlyout)sender).Hide();
            return;
        }

        this.PopulateCopyPathMenu(this.TreeCopyPathAsMenu.Items, location);
        this.TreeFavoriteMenu.Text = this._window.Favorites.Contains(location)
            ? AppStrings.Favorites_RemoveFromFavorites
            : AppStrings.Favorites_AddToFavoritesEllipsis;
        await this.ViewModel.NavigateAsync(location);
    }

    private static bool IsInside(DependencyObject? element, DependencyObject parent)
    {
        while (element is not null)
        {
            if (element == parent)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private void UpdateAddressBar()
    {
        var location = this.ViewModel.Location;
        var breadcrumbs = new List<OmniboxItem>();
        for (RegistryLocation? ancestor = location; ancestor is not null; ancestor = ancestor.GetNavigationParent())
        {
            breadcrumbs.Insert(0, new OmniboxItem(ancestor.GetDisplayName(), ancestor.Address));
        }

        breadcrumbs[^1] = breadcrumbs[^1] with { HasChildren = this.ViewModel.HasSubKeys };
        var glyph = RegistryTreePane.TreeGlyph(location);
        if (this.AddressBar.LocationIconSource is not FontIconSource icon || icon.Glyph != glyph)
        {
            this.AddressBar.LocationIconSource = new FontIconSource { Glyph = glyph, FontSize = 16 };
        }

        this.AddressBar.SetLocation(location.Address, breadcrumbs);
        this.QuickSearch.PlaceholderText = location.IsComputer
            ? AppStrings.SearchCommand_SearchAllHives
            : string.Format(AppStrings.SearchScope_SearchAndSubkeysFormat, location.Name);
        ToolTipService.SetToolTip(this.QuickSearch, $"{location.Address} · {this.ViewModel.Connection}");
    }

    private async void Address_NavigationRequested(object? sender, OmniboxNavigationRequestedEventArgs args)
    {
        await this.GuardAsync(
            AppStrings.Browser_OpenKeyFailed, AppStrings.Navigation_Canceled, async () =>
            {
                var target = RegistryLocation.Parse(args.Address, this.ViewModel.Location.View);
                var navigation = this.ViewModel.NavigateAsync(target);
                var version = this.ViewModel.NavigationVersion;
                await navigation;
                if (!this._closed
                    && version == this.ViewModel.NavigationVersion
                    && !this.ViewModel.IsLoading
                    && this.ViewModel.Error is null
                    && this.ViewModel.Location.IsSameLocation(target))
                {
                    this.EntryList.FocusList(FocusState.Keyboard);
                }
            });
    }


    private void Page_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        this.UpdateToolbar();
        this.UpdateNavigationPane(args.NewSize.Width);
    }

    private void InitializeTreeOverlay()
    {
        var button = this.HideNavigationPane;
        var pointerOver = false;

        void Reveal(bool over)
        {
            pointerOver = over;
            var show = over || button.FocusState != FocusState.Unfocused;
            button.IsHitTestVisible = show;
            this.FadePaneButton(button, show);
        }

        this.NavigationPane.PointerEntered += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch)
            {
                Reveal(true);
            }
        };
        this.NavigationPane.PointerExited += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch)
            {
                Reveal(false);
            }
        };
        // A touch has no hover. Leave the action available after a tap in the pane.
        this.LayoutRoot.AddHandler(
            PointerPressedEvent, new PointerEventHandler((_, args) =>
            {
                if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch)
                {
                    Reveal(IsInside(args.OriginalSource as DependencyObject, this.NavigationPane));
                }
            }), true);
        button.GotFocus += (_, _) => Reveal(pointerOver);
        button.LostFocus += (_, _) => Reveal(pointerOver);
        this.NavigationPane.Unloaded += (_, _) => Reveal(false);
        this.TreePane.AttachOverlay(button);
    }

    private void FadePaneButton(Button button, bool show)
    {
        var opacity = show ? 1d : 0d;
        if (button.Opacity == opacity)
        {
            return;
        }

        button.OpacityTransition = this.IsLoaded && this._animationSettings.AnimationsEnabled
            ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(show ? 120 : 80) }
            : null;
        button.Opacity = opacity;
    }

    private void UpdateNavigationPane(double width = double.PositiveInfinity)
    {
        if (width >= NarrowPageWidth)
        {
            this._showTreeWhileNarrow = false;
        }

        var showTree = !this.ViewModel.Layout.TreeHidden && (width >= NarrowPageWidth || this._showTreeWhileNarrow);
        var treeWidth = Math.Min(this.ViewModel.Layout.TreeWidth, BrowserLayout.TreeWidthLimit(width));
        this.TreeColumn.Width = new GridLength(showTree ? treeWidth : 0);
        if (showTree != this.IsTreeVisible)
        {
            this.ApplyNavigationPaneVisibility(showTree);
        }
    }

    private void ApplyNavigationPaneVisibility(bool showTree)
    {
        var moveFocus = this.XamlRoot is { } root
                        && FocusManager.GetFocusedElement(root) is DependencyObject focused
                        && (IsInside(focused, this.NavigationPane)
                            || IsInside(focused, this.PaneSplitter)
                            || IsInside(focused, this.ShowNavigationPane));
        this.NavigationPane.Visibility = this.PaneSplitter.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;
        this.TreePane.SetPaneVisible(showTree);
        this.ShowNavigationPane.Visibility = showTree ? Visibility.Collapsed : Visibility.Visible;
        this.UpdateNavigationButtons();
        this.FadePaneButton(this.ShowNavigationPane, !showTree);
        this.Workspace.CornerRadius = showTree ? new CornerRadius(8, 0, 0, 0) : new CornerRadius(0);
        if (moveFocus && showTree)
        {
            // A tab restored with the tree hidden has no focusable tree items until its first layout.
            this.TreePane.UpdateLayout();
            this.TreePane.FocusTree();
        }
        else if (moveFocus)
        {
            this.ShowNavigationPane.Focus(FocusState.Programmatic);
        }
    }

    private void SetNavigationPaneVisible(bool visible)
    {
        this._showTreeWhileNarrow = visible && this.LayoutRoot.ActualWidth < NarrowPageWidth;
        this.ViewModel.SetTreeLayout(this.ViewModel.Layout.TreeWidth, !visible);
        this.UpdateNavigationPane(this.LayoutRoot.ActualWidth);
    }

    private void ResizeSearch(double delta)
    {
        var total = this.AddressColumn.ActualWidth + this.SearchColumn.ActualWidth;
        if (total < 360)
        {
            return;
        }

        var width = total * this.AddressColumn.Width.Value / (this.AddressColumn.Width.Value + this.SearchColumn.Width.Value);
        width = PaneResize.Apply(width, delta, 180, total - 180);
        this.AddressColumn.Width = new GridLength(width, GridUnitType.Star);
        this.SearchColumn.Width = new GridLength(total - width, GridUnitType.Star);
    }

    private void ResizeTree(double delta, double minimum)
    {
        var maximum = BrowserLayout.TreeWidthLimit(this.ContentGrid.ActualWidth);
        this.TreeColumn.Width = new GridLength(PaneResize.Apply(this.TreeColumn.Width.Value, delta, minimum, maximum));
    }

    private void CompleteTreeResize(bool canceled)
    {
        if (!canceled && this.IsTreeVisible)
        {
            // Commit only on release so reversing the drag or collapsing keeps the previous expanded width.
            if (this.TreeColumn.Width.Value <= TreeCollapseWidth)
            {
                this.SetNavigationPaneVisible(false);
                return;
            }

            this.ViewModel.SetTreeLayout(this.TreeColumn.Width.Value, false);
        }

        this.UpdateNavigationPane(this.LayoutRoot.ActualWidth);
    }

    private void Splitter_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        var delta = args.Key switch { VirtualKey.Left => -24, VirtualKey.Right => 24, _ => 0 };
        if (delta == 0)
        {
            return;
        }

        args.Handled = true;
        if (ReferenceEquals(sender, this.PaneSplitter))
        {
            this.ResizeTree(delta, BrowserLayout.MinimumTreeWidth);
            this.ViewModel.SetTreeLayout(this.TreeColumn.Width.Value, false);
        }
        else
        {
            this.ResizeSearch(delta);
        }
    }

    private void TogglePane_Click(object sender, RoutedEventArgs args)
    {
        this.SetNavigationPaneVisible(!this.IsTreeVisible);
    }

    private void RegistryEntryMenu_Opening(object sender, object args)
    {
        this.EntryList.SelectContextItem(((MenuFlyout)sender).Target);
        UpdateHiveSwitchMenu(
            this.EntrySwitchHiveMenu, this.ViewModel.SelectedEntries.Count == 1 ? this.ViewModel.SelectedEntry?.Key : null);
        if (this.ViewModel.SelectedEntry is not { } entry)
        {
            return;
        }

        var single = this.ViewModel.SelectedEntries.Count == 1;
        var itemActions = single && !entry.IsParent && !entry.HasEmbeddedNul;
        var valueActions = itemActions && !entry.IsKey;
        var keyActions = single && entry.Key is not null;

        static Visibility Visible(bool value)
        {
            return value ? Visibility.Visible : Visibility.Collapsed;
        }

        this.EntryOpenMenu.Visibility = this.EntryNewTabMenu.Visibility = this.EntryCopyPathAsMenu.Visibility
            = this.EntryWebSearchMenu.Visibility = Visible(single && !entry.HasEmbeddedNul);
        this.EntryCopyPathMenu.Visibility = this.EntryOpenSeparator.Visibility = Visible(single);
        this.EntryCopyLinkMenu.Visibility = Visible(itemActions);
        this.EntryCopyPathMenu.Text
            = entry.HasEmbeddedNul ? AppStrings.RegistryCommand_CopyDisplayedPath : AppStrings.RegistryCommand_CopyKeyPath;
        this.EntryWebSearchMenu.IsEnabled = single && !this.EntryLocation(entry).IsComputer;
        if (single)
        {
            this.PopulateCopyPathMenu(this.EntryCopyPathAsMenu.Items, this.EntryLocation(entry));
        }

        this.EntryCopyMenu.Visibility = this.EntryRenameMenu.Visibility = this.EntryCopySeparator.Visibility
            = this.EntryToolsSeparator.Visibility = Visible(itemActions);
        this.EntryDeleteMenu.Visibility = Visible(!single || !entry.IsParent && !entry.HasEmbeddedNul);
        this.EntryBinaryMenu.Visibility = this.EntryInspectMenu.Visibility = this.EntryWatchMenu.Visibility = Visible(valueActions);
        var noteTarget = valueActions && this.ValueNoteTarget(entry) is { } target ? target : null;
        this.EntryValueNoteMenu.Visibility = Visible(noteTarget is not null);
        this.EntryValueNoteMenu.Text = noteTarget is not null && this._window.ViewModel.NoteStore.Find(noteTarget)?.HasContent == true
            ? AppStrings.NoteCommand_EditNote
            : AppStrings.RegistryCommand_AddNoteEllipsis;
        this.EntryRevealMenu.Visibility = Visible(valueActions && this.ViewModel.RevealFileCommand.CanExecute(null));
        this.EntryDuplicateMenu.Visibility = Visible(valueActions && entry.Value is not null);
        this.EntryOpenTargetMenu.Visibility = Visible(valueActions && entry.IsLink);
        this.EntryFavoriteMenu.Visibility = this.EntryExportMenu.Visibility = this.EntryPermissionsMenu.Visibility
            = this.EntryUsageMenu.Visibility = Visible(keyActions);
        this.EntryFindAnomaliesMenu.Visibility = Visible(keyActions || single && entry.HasEmbeddedNul);
        this.EntryFindAnomaliesMenu.CommandParameter = entry.HasEmbeddedNul ? this.ViewModel.Location : entry.Key;
        this.EntryFavoriteMenu.Text = entry.Key is { } key && this._window.Favorites.Contains(key)
            ? AppStrings.Favorites_RemoveFromFavorites
            : AppStrings.Favorites_AddToFavoritesEllipsis;
        this.EntryOpenMenu.Text = entry.IsParent ? AppStrings.Navigation_OpenParentKey :
            entry.IsKey ? AppStrings.RegistryCommand_Open : AppStrings.RegistryCommand_ModifyEllipsis;
        this.EntryOpenMenu.Icon = new PreparedIcon
        {
            Glyph = SymbolGlyphs.Get(entry.IsParent ? Symbol.Up : entry.IsKey ? Symbol.OpenFile : Symbol.Edit)
        };
        this.EntryNewTabMenu.Text = entry.IsKey || entry.IsParent
            ? AppStrings.Navigation_OpenInNewTab
            : AppStrings.RegistryCommand_OpenKeyInNewTab;
        this.EntryNewTabMenu.IsEnabled = this.EntryCopyPathMenu.IsEnabled = single;
    }

    private void RegistryListMenu_Opening(object sender, object args)
    {
        this.UpdateViewMenu(this.ListNavigationPaneMenu);
        this.PopulateCopyPathMenu(this.ListCopyPathAsMenu.Items, this.ViewModel.Location);
        UpdateHiveSwitchMenu(this.ListSwitchHiveMenu, this.ViewModel.Location);
    }

    private static void UpdateHiveSwitchMenu(MenuFlyoutItem item, RegistryLocation? source)
    {
        var target = source?.GetAlternateHiveLocation();
        item.CommandParameter = source;
        item.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        item.Text = target?.Hive == RegistryHive.CurrentUser ? AppStrings.Navigation_GoToHKCU : AppStrings.Navigation_GoToHKLM;
    }

    private void ShowError(string message, string? title = null)
    {
        this.ShowMessage(title ?? AppStrings.Browser_OperationFailed, message, NoticeKind.Error);
    }

    private void ShowNotice(string title, string message, NoticeKind kind)
    {
        this.ShowMessage(title, message, kind);
    }

    private void ShowMessage(
        string title,
        string message,
        NoticeKind severity = NoticeKind.Information,
        IReadOnlyList<NotificationAction>? actions = null)
    {
        if (this._closed)
        {
            return;
        }

        this._keepRenameRejectionNotice = false;
        this._notificationContent = StatusNotifications.Create(title, message, severity, actions, this._notificationKey);
        this._notification = this._window.Notifications.Show(this._notificationContent);
    }

    private async Task GuardAsync(string failureTitle, string canceledTitle, Func<Task> action, [CallerMemberName] string operation = "")
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            this.ShowMessage(canceledTitle, AppStrings.Operation_Canceled);
        }
        catch (Exception ex)
        {
            this._window.Logger.LogFailure(LogLevel.Warning, operation, ex);
            this.ShowError(ex.Message, failureTitle);
        }
        finally
        {
            this._window.JournalHistory.RegistryActivityCompleted();
        }
    }

    internal void CancelWork()
    {
        if (this._closed)
        {
            return;
        }

        this._closed = true;
        this.Bindings.StopTracking();
        this.ViewModel.InspectorRequested -= this.ShowValueInspectorAsync;
        this.ViewModel.Search.FindRequested -= this.ShowFindDialogAsync;
        this.ViewModel.Search.AnomalyScopeRequested -= this.ShowAnomalyScopeDialogAsync;
        this._notification?.Dismiss();
        this._exportNotification.Dispose();
        this._snapshotNotification.Dispose();
        this.AccessModeLaunchButton.Command = null;
        this.ConnectionStatus.Command = null;
        this.FindNextResultItem.Command = null;
        this.ToolbarShortcuts.SetCommands(null);
        this.AddressBar.ReleaseEditor();
        this.AddressBar.NavigationRequested -= this.Address_NavigationRequested;
        this.AddressBar.SuggestionProvider = null;
        this.AddressBar.SuggestionActionProvider = null;
        this.AddressBar.ChildrenProvider = null;
        this.AddressBar.Scopes = [];
        this.AddressBar.TrailingContent = null;
        this.EntryList.Close();
        this.TreePane.Cancel();
        this.Content = null;
    }

    private async Task<SavedSearch?> ShowFindDialogAsync(FindOptionsViewModel options)
    {
        SavedSearch? search = null;
        var form = new RegistryFindOptions(options);
        var layout = new DialogLayout(AppStrings.SearchCommand_FindInRegistry, form, AppStrings.SearchCommand_Find)
        {
            OnOpened = form.FocusInput,
            Accept = () =>
            {
                try
                {
                    search = options.CreateSearch();
                    return true;
                }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException)
                    {
                        this._window.Logger.LogFailure(LogLevel.Warning, nameof(this.ShowFindDialogAsync), ex);
                    }

                    form.ShowError(ex.Message);
                    return false;
                }
            }
        };

        return await this.ShowSearchDialogAsync(layout) == ContentDialogResult.Primary ? search : null;
    }

    private async Task<bool?> ShowAnomalyScopeDialogAsync(RegistryLocation location)
    {
        var scope = new ComboBox
        {
            Header = AppStrings.RegistryUsage_ScanIn,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { AppStrings.SearchScope_CurrentKeyAndSubkeys, FindOptionsViewModel.FormatAllHivesLabel(location) },
            SelectedIndex = location.IsComputer ? 1 : 0,
            IsEnabled = !location.IsComputer
        };
        AutomationProperties.SetAutomationId(scope, "AnomalySearchScope");
        var branch = new TextBlock
        {
            Text = ToolPresentation.Address(location),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = scope.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed
        };
        ToolTipService.SetToolTip(branch, branch.Text);
        scope.SelectionChanged += (_, _) => branch.Visibility = scope.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        var body = new StackPanel { Spacing = 8, MinWidth = 320, MaxWidth = 412 };
        body.Children.Add(scope);
        body.Children.Add(branch);
        body.Children.Add(
            new TextBlock
            {
                Text = location.Machine is null
                    ? ToolPresentation.AnomalyScanDescription
                    : ToolPresentation.AnomalyScanDescription + " " + ToolPresentation.RemoteKeyNameScanCoverage,
                TextWrapping = TextWrapping.Wrap
            });
        var layout = new DialogLayout(AppStrings.SearchCommand_FindAnomalies, body, AppStrings.RegistryUsage_Scan)
        {
            OnOpened = scope.IsEnabled ? () => scope.Focus(FocusState.Keyboard) : null
        };
        return await this.ShowSearchDialogAsync(layout) == ContentDialogResult.Primary ? scope.SelectedIndex == 1 : null;
    }

    private async Task<ContentDialogResult> ShowSearchDialogAsync(DialogLayout layout)
    {
        // Keep browser access keys from taking focus while the dialog is open.
        var wasAccessKeyScope = this.IsAccessKeyScope;
        this.IsAccessKeyScope = true;
        try
        {
            return await this._window.Dialogs.ShowAsync(layout);
        }
        finally
        {
            this.IsAccessKeyScope = wasAccessKeyScope;
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string accept)
    {
        return this._dialogs.ConfirmAsync(title, message, accept);
    }

    private Task<bool> ShowEditPromptAsync(RegistryEditPrompt prompt)
    {
        return RegistryEditDialog.ShowAsync(this._window.Dialogs, prompt);
    }

    private void CopyFocusedKeyPath()
    {
        var focused = FocusManager.GetFocusedElement(this.XamlRoot) as DependencyObject;
        if (IsInside(focused, this.TreePane) && this.TreePane.SelectedKey is { } location)
        {
            this.CopyText(location.Address);
        }
        else if (IsInside(focused, this.EntryList))
        {
            this.CopyPath_Click(this, new RoutedEventArgs());
        }
        else
        {
            this.CopyCurrentPath_Click(this, new RoutedEventArgs());
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs args)
    {
        this.CopyText(
            this.ViewModel.SelectedEntry?.MalformedKey?.DisplayPath
            ?? (this.ViewModel.SelectedEntry?.ParentLocation ?? this.ViewModel.SelectedEntry?.Key ?? this.ViewModel.Location).Address);
    }

    private void CopyCurrentPath_Click(object sender, RoutedEventArgs args)
    {
        this.CopyText(this.ViewModel.Location.Address);
    }

    private void EntryUsage_Click(object sender, RoutedEventArgs args)
    {
        if (this.ViewModel.SelectedEntry?.Key is { } location)
        {
            this._window.RunAfterMenuCloses(
                (MenuFlyout)this.Resources["RegistryEntryMenu"], () => this._window.ViewModel.OpenRegistryUsage(location));
        }
    }

    private void TreeUsage_Click(object sender, RoutedEventArgs args)
    {
        if (this._treeContextLocation is { } location)
        {
            this._window.RunAfterMenuCloses(
                (MenuFlyout)this.Resources["RegistryTreeMenu"], () => this._window.ViewModel.OpenRegistryUsage(location));
        }
    }

    private void EntryWebSearch_Click(object sender, RoutedEventArgs args)
    {
        if (this.ViewModel.SelectedEntries.Count == 1 && this.ViewModel.SelectedEntry is { HasEmbeddedNul: false } entry)
        {
            this.ViewModel.SearchWebCommand.Execute((this.EntryLocation(entry), entry.IsDefaultValue ? string.Empty : entry.Value?.Name));
        }
    }

    private void TreeWebSearch_Click(object sender, RoutedEventArgs args)
    {
        this.ViewModel.SearchWebCommand.Execute((this._treeContextLocation, null));
    }

    private async void TreeOpenPowerShell_Click(object sender, RoutedEventArgs args)
    {
        if (this._treeContextLocation is { } location)
        {
            await this._window.OpenPowerShellAsync(location);
        }
    }

    private void TreeUseKeyInPowerShell_Click(object sender, RoutedEventArgs args)
    {
        _ = this._window.ShowKeyInPowerShellAsync(this._treeContextLocation);
    }

    private void CurrentWebSearch_Click(object sender, RoutedEventArgs args)
    {
        this.ViewModel.SearchWebCommand.Execute((this.ViewModel.Location, null));
    }

    private void CurrentCopyPathMenu_Opening(object sender, object args)
    {
        this.PopulateCopyPathMenu(((MenuFlyout)sender).Items, this.ViewModel.Location);
    }

    private void PopulateCopyPathMenu(IList<MenuFlyoutItemBase> items, RegistryLocation location)
    {
        items.Clear();
        foreach (var (label, format) in new[]
                 {
                     (AppStrings.RegistryPathFormat_PowerShellDrivePath, RegistryPathFormat.PowerShellDrive),
                     (AppStrings.RegistryPathFormat_PowerShellProviderPath, RegistryPathFormat.PowerShellProvider),
                     (AppStrings.RegistryPathFormat_RegistryFileHeader, RegistryPathFormat.RegFileHeader)
                 })
        {
            var path = location.FormatPath(format);
            var item = new MenuFlyoutItem { Text = label, IsEnabled = path is not null, Icon = new PreparedIcon { Glyph = "\uE62F" } };
            item.Click += (_, _) =>
            {
                if (path is not null)
                {
                    this.CopyText(path);
                }
            };
            items.Add(item);
        }
    }

    private void CopyText(string text)
    {
        try
        {
            ClipboardText.Set(text);
        }
        catch (Exception ex)
        {
            this.ShowError(ex.Message, AppStrings.Clipboard_CopyFailed);
        }
    }

    private RegistryLocation EntryLocation(RegistryEntry entry)
    {
        return entry.ParentLocation ?? entry.Key ?? this.ViewModel.Location;
    }

    private void EntryNewTab_Click(object sender, RoutedEventArgs args)
    {
        if (this.ViewModel.SelectedEntry is { HasEmbeddedNul: false } entry)
        {
            this.OpenTabAfterMenuCloses((MenuFlyout)this.Resources["RegistryEntryMenu"], this.EntryLocation(entry), entry.Value?.Name);
        }
    }

    private void TreeNewTab_Click(object sender, RoutedEventArgs args)
    {
        if (this._treeContextLocation is { } location)
        {
            this.OpenTabAfterMenuCloses((MenuFlyout)this.Resources["RegistryTreeMenu"], location);
        }
    }

    private void OpenTabAfterMenuCloses(MenuFlyout menu, RegistryLocation location, string? value = null)
    {
        this._window.RunAfterMenuCloses(menu, () => this._window.ViewModel.OpenBrowser(location, value));
    }

    private void TreeCopyPath_Click(object sender, RoutedEventArgs args)
    {
        if (this._treeContextLocation is { } location)
        {
            this.CopyText(location.Address);
        }
    }

    private Task AddFavoriteAsync(RegistryLocation location)
    {
        return FavoritesViewModel.AddFavoriteAsync(this._window.Favorites, new FavoriteDialogs(this._window.Dialogs), location, null, true);
    }

    private async void EntryFavorite_Click(object sender, RoutedEventArgs args)
    {
        await this.GuardAsync(
            AppStrings.Favorites_UpdateFailed, AppStrings.Favorites_FavoriteUpdateCanceled,
            () => this.ViewModel.SelectedEntry?.Key is { } location
                ? this.ViewModel.ToggleFavoriteCommand.ExecuteAsync(location)
                : Task.CompletedTask);
    }

    private async void TreeFavorite_Click(object sender, RoutedEventArgs args)
    {
        await this.GuardAsync(
            AppStrings.Favorites_UpdateFailed, AppStrings.Favorites_FavoriteUpdateCanceled,
            () => this._treeContextLocation is { } location
                ? this.ViewModel.ToggleFavoriteCommand.ExecuteAsync(location)
                : Task.CompletedTask);
    }
}
