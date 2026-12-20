// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using JPSoftworks.Notifications;
using JPSoftworks.Regedit.Controls.Lists;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Models.Files;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Files;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Windows.UI.Core;
using WinUIEditor;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(RegistryFilePreviewGroup))]

namespace JPSoftworks.Regedit.Views.Files;

/// <summary>WinUIEdit integration and read-only tree/list presentation for a registry file view model.</summary>
public sealed partial class RegistryFilePreview : UserControl
{
    private readonly Dictionary<string, TreeViewNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TreeViewNode, string> _paths = [];
    private readonly ObservableCollection<object> _selectedValues = [];

    private readonly NotificationSession _notifications = new(
        TimeSpan.FromSeconds(new Windows.UI.ViewManagement.UISettings().MessageDuration));

    private RegistryFont? _editorFont;
    private bool _loadingSource, _synchronizingSource;
    private Control? _previousFocus;
    private GridLength _splitSourceWidth = new(1, GridUnitType.Star);
    private GridLength _previewKeysWidth = new(0.3, GridUnitType.Star);
    private GridLength _splitKeysHeight = new(1, GridUnitType.Star);
    private TreeViewNode? _synchronizedNode;

    internal RegistryFilePreviewViewModel ViewModel { get; private set; } = null!;

    // The XAML enum parser only accepts named keys, and VirtualKey does not name comma.
    private VirtualKey CommaKey => (VirtualKey)188;

    internal JPSoftworks.Notifications.WinUI.NotificationHost NotificationHost => this.NotificationOverlay;

    private int LayoutIndexOffset => this.ViewModel.IsKeyRename ? (int)RegistryFileLayout.Preview : 0;

    public RegistryFilePreview()
    {
        this.InitializeComponent();
        this.NotificationOverlay.Attach(this._notifications);
        this.NotificationOverlay.ActionFailed += error => this.ViewModel.ReportFailure(error);
        this.SourceEditor.Editor.Modified += this.Source_Modified;
        this.SourceEditor.Editor.UpdateUI += this.Source_UpdateUI;
        this.SourceEditor.Editor.ModEventMask = (ModificationFlags)3;
        this.SourceEditor.Editor.SetMarginWidthN(0, 48);
        this.InitializeHighlighting();
        this.InitializeDiagnostics();
        this.Values.ListView.IsSynchronizedWithCurrentItem = false;
        this.Values.ListView.GroupStyle.Add((GroupStyle)this.Resources["FileKeyGroups"]);
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "name",
                Header = AppStrings.RegistryColumn_Name,
                DefaultWidth = 140,
                MinWidth = 120,
                CellTemplate = (DataTemplate)this.Resources["FileNameCell"],
                CellText = row => (row as RegistryFilePreviewRow)?.Name
            });
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "key",
                Header = AppStrings.RegistryFilePreview_KeyColumn,
                DefaultVisible = false,
                DefaultWidth = 240,
                CellText = row => row is RegistryFilePreviewRow change ? this.ViewModel.KeyColumnText(change) : null
            });
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "operation",
                Header = AppStrings.RegistryFilePreview_Operation,
                DefaultWidth = 110,
                CellText = row => (row as RegistryFilePreviewRow)?.Operation
            });
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "type",
                Header = AppStrings.RegistryColumn_Type,
                DefaultWidth = 100,
                CellText = row => (row as RegistryFilePreviewRow)?.Type
            });
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "data",
                Header = AppStrings.RegistryColumn_Data,
                MinWidth = 120,
                CellText = row => (row as RegistryFilePreviewRow)?.Data
            });
        this.Values.Columns.Add(
            new ListColumn
            {
                Id = "line",
                Header = AppStrings.RegistryFilePreview_Line,
                DefaultWidth = 48,
                CellText = row => (row as RegistryFilePreviewRow)?.Line.ToString()
            });
        this.Loaded += (_, _) => this.DispatcherQueue.TryEnqueue(this.ApplyEditorSurface);
        this.SourceEditor.SyntaxHighlightingApplied += (_, _) => this.DispatcherQueue.TryEnqueue(this.ApplyEditorSurface);
        this.Workspace.SizeChanged += (_, _) => this.MetadataContent.MaxHeight = Math.Clamp(this.Workspace.ActualHeight - 336, 48, 180);
        this.Values.SelectedItems = this._selectedValues;
        this._selectedValues.CollectionChanged += (_, _) =>
        {
            if (this.ViewModel is { } model)
            {
                model.SelectedValue = this._selectedValues.FirstOrDefault() as RegistryFilePreviewRow;
            }
        };
    }

    internal void Initialize(RegistryFilePreviewViewModel model, RegistryFont font)
    {
        this.ViewModel = model;
        if (model.IsProposal && this.Values.FindColumn("data") is { } dataColumn)
        {
            AutomationProperties.SetName(this.Values, AppStrings.AgentProposal_Changes);
            dataColumn.Header = AppStrings.AgentProposal_NewValue;
            this.Values.Columns.Insert(
                this.Values.Columns.IndexOf(dataColumn),
                new ListColumn
                {
                    Id = "previousData",
                    Header = AppStrings.RegistryFilePreview_OldValue,
                    MinWidth = 120,
                    CellText = row => (row as RegistryFilePreviewRow)?.PreviousData
                });
        }

        if (model.IsKeyRename)
        {
            this.LayoutModes.Items.Remove(this.EditorOnlyMode);
            this.LayoutModes.Items.Remove(this.BothMode);
            this.LayoutModes.Width = double.NaN;
            this.PreviewOnlyMode.Content = AppStrings.RegistryFileGrouping_ByKey;
            this.PreviewOnlyMode.AccessKey = "1";
            AutomationProperties.SetName(this.PreviewOnlyMode, AppStrings.RegistryFileGrouping_ByKey);
            ToolTipService.SetToolTip(this.PreviewOnlyMode, AppStrings.RegistryFileGrouping_ShowChangesOnTheSelectedKey);
            this.AllChangesMode.Content = AppStrings.RegistryFileGrouping_AllChanges;
            this.AllChangesMode.AccessKey = "2";
            if (this.Values.FindColumn("line") is { } lineColumn)
            {
                this.Values.Columns.Remove(lineColumn);
            }

            AutomationProperties.SetName(this.Keys, AppStrings.AgentProposal_RegistryKeysInTheProposal);
        }

        model.PropertyChanged += this.Model_Changed;
        model.Notice += this.ShowNotice;
        model.SourceLoaded += this.LoadEditorSource;
        model.Saved += this.SetEditorSavePoint;
        model.EditHistoryRequested += this.EditHistory;
        model.SourceLineRequested += this.GoToSourceLine;
        // Segmented remembers its first selection when the template loads.
        this.LayoutModes.SelectedIndex = (int)model.Layout - this.LayoutIndexOffset;
        this.LayoutModes.SelectionChanged += this.Layout_SelectionChanged;
        this.Bindings.Update();
        this.ApplyLayout();
        this.ApplyEditorFont(font);
        this.LoadEditorSource();
        this.RenderDocument();
        this.UpdateDiagnosticMarkers();
        this.UpdateInteraction();
    }

    internal void Detach()
    {
        this.LayoutModes.SelectionChanged -= this.Layout_SelectionChanged;
        this.ViewModel.PropertyChanged -= this.Model_Changed;
        this.ViewModel.Notice -= this.ShowNotice;
        this.NotificationOverlay.Dispose();
        this._notifications.Dispose();
        this.ViewModel.SourceLoaded -= this.LoadEditorSource;
        this.ViewModel.Saved -= this.SetEditorSavePoint;
        this.ViewModel.EditHistoryRequested -= this.EditHistory;
        this.ViewModel.SourceLineRequested -= this.GoToSourceLine;
        this.SourceEditor.Editor.Modified -= this.Source_Modified;
        this.SourceEditor.Editor.UpdateUI -= this.Source_UpdateUI;
        this.SourceEditor.Editor.MarginClick -= this.Source_MarginClick;
    }

    private void Model_Changed(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(RegistryFilePreviewViewModel.Text) when !this._synchronizingSource:
                this.SetEditorText();
                break;
            case nameof(RegistryFilePreviewViewModel.Document):
                this.RenderDocument();
                this.UpdateInteraction();
                break;
            case nameof(RegistryFilePreviewViewModel.Rows):
                this._selectedValues.Clear();
                this.Values.ItemsSource = this.ViewModel.IsAllChanges
                    ? new CollectionViewSource { IsSourceGrouped = true, Source = RegistryFilePreviewGroup.GroupByKey(this.ViewModel.Rows) }
                        .View
                    : this.ViewModel.Rows;
                if (this.ViewModel.IsAllChanges && this.ViewModel.Rows.Count > 0)
                {
                    this.Values.ListView.SelectedIndex = 0;
                }

                break;
            case nameof(RegistryFilePreviewViewModel.SelectedKeyPath):
                this.SelectNode(this.ViewModel.SelectedKeyPath);
                break;
            case nameof(RegistryFilePreviewViewModel.Metadata):
                this.UpdateMetadata(this.ViewModel.Metadata);
                break;
            case nameof(RegistryFilePreviewViewModel.Layout):
                this.LayoutModes.SelectedIndex = (int)this.ViewModel.Layout - this.LayoutIndexOffset;
                this.ApplyLayout();
                break;
            case nameof(RegistryFilePreviewViewModel.IsBusy):
                if (this.ViewModel.IsBusy)
                {
                    AccessKeyManager.ExitDisplayMode();
                    this._previousFocus = this.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
                }

                this.UpdateInteraction();
                this.RestoreOperationFocus();
                break;
            case nameof(RegistryFilePreviewViewModel.IsClosePending):
                this.UpdateInteraction();
                this.RestoreOperationFocus();
                break;
            case nameof(RegistryFilePreviewViewModel.IsClosed):
                this.UpdateInteraction();
                break;
            case nameof(RegistryFilePreviewViewModel.Diagnostics):
                this.UpdateDiagnosticMarkers();
                break;
        }
    }

    private void ShowNotice(string title, string message, NoticeKind kind)
    {
        StatusNotifications.Show(this._notifications, title, message, kind, key: "file-operation");
    }

    private void RestoreOperationFocus()
    {
        if (this.ViewModel.CanInteract
            && (this._previousFocus is not { IsLoaded: true } || !this._previousFocus.Focus(FocusState.Programmatic)))
        {
            this.FileButton.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateInteraction()
    {
        this.Commands.IsEnabled = this.SourceEditor.IsEnabled = this.ViewModel.CanInteract;
        this.TargetView.IsEnabled = this.ViewModel.CanInteract && !this.ViewModel.IsProposal;
        this.SourceEditor.Editor.ReadOnly = !this.ViewModel.CanInteract || this.ViewModel.IsProposal;
        this.Keys.IsEnabled = this.Values.IsEnabled = this.ViewModel.CanPreview;
    }

    private void LoadEditorSource()
    {
        this.SetEditorText();
        this.SourceEditor.Editor.EmptyUndoBuffer();
        this.SourceEditor.Editor.SetSavePoint();
        this.SourceEditor.Editor.GotoLine(0);
        this.UpdateLineMargin();
        this.UpdateHistory();
    }

    private void SetEditorText()
    {
        if (this.SourceEditor.Editor.GetText(this.SourceEditor.Editor.Length + 1) == this.ViewModel.Text)
        {
            return;
        }

        this._loadingSource = true;
        try
        {
            this.SourceEditor.Editor.ReadOnly = false;
            this.SourceEditor.Editor.SetText(this.ViewModel.Text);
        }
        finally
        {
            this.SourceEditor.Editor.ReadOnly = !this.ViewModel.CanInteract || this.ViewModel.IsProposal;
            this._loadingSource = false;
        }
    }

    private void SetEditorSavePoint()
    {
        this.SourceEditor.Editor.SetSavePoint();
    }

    private void Source_Modified(Editor sender, ModifiedEventArgs args)
    {
        if (this._loadingSource || this.ViewModel is null || (args.ModificationType & 3) == 0)
        {
            return;
        }

        this.UpdateLineMargin();
        this._synchronizingSource = true;
        try
        {
            this.ViewModel.Text = sender.GetText(sender.Length + 1);
        }
        finally
        {
            this._synchronizingSource = false;
        }
    }

    private void Source_UpdateUI(Editor sender, UpdateUIEventArgs args)
    {
        if (this.ViewModel is null)
        {
            return;
        }

        this.UpdateHistory();
        var line = sender.LineFromPosition(sender.CurrentPos) + 1;
        this.ViewModel.SelectSourceLine((int)line);
        this.CaretStatus.Text = string.Format(
            AppStrings.RegistryFileEditor_EditorLineAndColumn, line, sender.GetColumn(sender.CurrentPos) + 1);
    }

    private void RenderDocument()
    {
        var document = this.ViewModel.Document;
        if (document is null && !this.ViewModel.IsKeyRename)
        {
            return;
        }

        var expandedPaths = this._nodes.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        this._synchronizedNode = this.Keys.SelectedNode;
        this.Keys.RootNodes.Clear();
        this._nodes.Clear();
        this._paths.Clear();
        var keyPaths = document?.Sections.Select(section => section.Path) ?? this.ViewModel.ProposalKeyPaths;
        foreach (var keyPath in keyPaths)
        {
            TreeViewNode? parent = null;
            var path = string.Empty;
            foreach (var part in keyPath.Split('\\'))
            {
                path = path.Length == 0 ? part : path + "\\" + part;
                if (!this._nodes.TryGetValue(path, out var node))
                {
                    node = new TreeViewNode
                    {
                        Content = this.ViewModel.CreatePreviewKey(path, part, document?.KeyChanges[path] ?? RegistryFileKeyChange.None),
                        IsExpanded = parent is null || this.ViewModel.IsKeyRename || expandedPaths.Contains(path)
                    };
                    this._nodes.Add(path, node);
                    this._paths.Add(node, path);
                    if (parent is null)
                    {
                        this.Keys.RootNodes.Add(node);
                    }
                    else
                    {
                        parent.Children.Add(node);
                    }
                }

                parent = node;
            }
        }

        this.SelectNode(this.ViewModel.SelectedKeyPath);
    }

    private void SelectNode(string? path)
    {
        var allChanges = this.ViewModel.IsAllChanges;
        this.EmptyPreview.Visibility = !allChanges && this.Keys.RootNodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        this.SelectedPath.Text = !allChanges ? path ?? AppStrings.RegistryFilePreview_NoKeyInstructionsInThisFile :
            this.ViewModel.IsKeyRename && this.ViewModel.Rows.Count > 1 ? AppStrings.RegistryFilePreview_RenameSequence :
            AppStrings.RegistryFileGrouping_AllKeys;
        ToolTipService.SetToolTip(this.SelectedPath, this.SelectedPath.Text);

        if (allChanges || path is null || !this._nodes.TryGetValue(path, out var node))
        {
            return;
        }

        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            parent.IsExpanded = true;
        }

        // WinUI can deliver SelectionChanged after this assignment has returned.
        this._synchronizedNode = node;
        this.Keys.SelectedNode = node;
    }

    private void Keys_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (sender.SelectedNode is not { } node
            || ReferenceEquals(node, this._synchronizedNode)
            || !this._paths.TryGetValue(node, out var path))
        {
            return;
        }

        this._synchronizedNode = node;
        this.ViewModel.SelectedKeyPath = path;
        this.ViewModel.GoToSelectedKeyCommand.Execute(null);
    }

    private void GoToSourceLine(int line, bool focus)
    {
        this.SourceEditor.Editor.EnsureVisible(line - 1);
        this.SourceEditor.Editor.GotoLine(line - 1);
        if (focus)
        {
            this.SourceEditor.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateHistory()
    {
        this.ViewModel.SetEditorHistory(this.SourceEditor.Editor.CanUndo(), this.SourceEditor.Editor.CanRedo());
    }

    private void EditHistory(bool redo)
    {
        if (redo)
        {
            this.SourceEditor.Editor.Redo();
        }
        else
        {
            this.SourceEditor.Editor.Undo();
        }

        this.UpdateHistory();
        this.SourceEditor.Focus(FocusState.Programmatic);
    }

    private void Command_Click(object sender, RoutedEventArgs args)
    {
        AccessKeyManager.ExitDisplayMode();
    }

    private void Preview_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (this.ViewModel?.CanInteract != true
            || (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == 0
            || (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0
            || args.Key is not (VirtualKey.S or VirtualKey.O or VirtualKey.Z or VirtualKey.Y or VirtualKey.W or (VirtualKey)188))
        {
            return;
        }

        args.Handled = true;
        this.InvokeShortcut(args.Key, (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0);
    }

    private void Shortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        this.InvokeShortcut(sender.Key, (sender.Modifiers & VirtualKeyModifiers.Shift) != 0);
    }

    private void InvokeShortcut(VirtualKey key, bool shift)
    {
        if (this.ViewModel is not { } model)
        {
            return;
        }

        ICommand command = key switch
        {
            (VirtualKey)188 => model.SettingsCommand,
            VirtualKey.W => model.CloseCommand,
            VirtualKey.O => model.OpenCommand,
            VirtualKey.S => shift ? model.SaveAsCommand : model.SaveCommand,
            VirtualKey.Y => model.RedoCommand,
            _ => shift ? model.RedoCommand : model.UndoCommand
        };
        if (command.CanExecute(null))
        {
            AccessKeyManager.ExitDisplayMode();
            command.Execute(null);
        }
    }

    private void Layout_AccessKeyInvoked(UIElement sender, AccessKeyInvokedEventArgs args)
    {
        this.LayoutModes.SelectedItem = sender;
        args.Handled = true;
    }

    private void LayoutItem_GotFocus(object sender, RoutedEventArgs args)
    {
        if (sender is ListViewItem { FocusState: FocusState.Keyboard } item)
        {
            this.LayoutModes.SelectedItem = item;
        }
    }

    private void Layout_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (this.ViewModel is null || this.LayoutModes.SelectedItem is null)
        {
            return;
        }

        this.ViewModel.Layout = (RegistryFileLayout)(this.LayoutModes.SelectedIndex + this.LayoutIndexOffset);
    }

    private void ApplyLayout()
    {
        if (this.EditorPane.Visibility == Visibility.Visible && this.PreviewPane.Visibility == Visibility.Visible)
        {
            this._splitSourceWidth = this.SourceColumn.Width;
        }

        var editor = this.ViewModel.Layout is RegistryFileLayout.Editor or RegistryFileLayout.Split;
        var preview = this.ViewModel.Layout != RegistryFileLayout.Editor;
        var both = editor && preview;
        this.EditorPane.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
        this.PreviewPane.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        this.SourceDivider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        this.SourceColumn.MinWidth = editor ? 320 : 0;
        this.PreviewColumn.MinWidth = preview ? 320 : 0;
        this.SourceColumn.Width = editor ? both ? this._splitSourceWidth : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        this.PreviewColumn.Width = preview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        this.SplitColumn.Width = new GridLength(both ? 8 : 0);
        this.ApplyPreviewLayout(this.ViewModel.Layout == RegistryFileLayout.Preview, this.ViewModel.IsAllChanges);
        this.SelectNode(this.ViewModel.SelectedKeyPath);
    }

    private void ApplyPreviewLayout(bool sideBySide, bool allChanges)
    {
        var listAtTop = sideBySide || allChanges;
        this.KeysHeading.Visibility
            = this.Keys.Visibility = this.KeysSplitter.Visibility = allChanges ? Visibility.Collapsed : Visibility.Visible;
        this.KeysColumn.MinWidth = sideBySide ? 168 : 0;
        this.KeysColumn.Width = sideBySide ? this._previewKeysWidth : new GridLength(0);
        this.KeysSplitColumn.Width = new GridLength(sideBySide ? 8 : 0);
        this.KeysRow.Height = listAtTop ? new GridLength(1, GridUnitType.Star) : this._splitKeysHeight;
        this.KeysSplitRow.Height = new GridLength(listAtTop ? 0 : 8);
        this.ValuesHeadingRow.Height = new GridLength(listAtTop ? 0 : 40);
        this.ValuesRow.MinHeight = listAtTop ? 0 : 80;
        this.ValuesRow.Height = listAtTop ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        var keysColumn = sideBySide ? 0 : 2;
        Grid.SetColumn(this.KeysHeading, keysColumn);
        Grid.SetColumn(this.Keys, keysColumn);
        Grid.SetColumn(this.EmptyPreview, keysColumn);
        Grid.SetRowSpan(this.Keys, sideBySide ? 5 : 1);
        Grid.SetRow(this.ValuesHeading, listAtTop ? 0 : 3);
        Grid.SetRow(this.Values, listAtTop ? 1 : 4);
        Grid.SetColumn(this.KeysSplitter, sideBySide ? 1 : 2);
        Grid.SetRow(this.KeysSplitter, sideBySide ? 0 : 2);
        Grid.SetRowSpan(this.KeysSplitter, sideBySide ? 6 : 1);
        this.ValuesDivider.ResizeDirection = sideBySide ? Orientation.Horizontal : Orientation.Vertical;
        this.KeysSplitterLine.Width = sideBySide ? 1 : double.NaN;
        this.KeysSplitterLine.Height = sideBySide ? double.NaN : 1;
        this.KeysSplitterLine.HorizontalAlignment = sideBySide ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        this.KeysSplitterLine.VerticalAlignment = sideBySide ? VerticalAlignment.Stretch : VerticalAlignment.Center;
    }

    private void SourceResize_DragDelta(object sender, DragDeltaEventArgs args)
    {
        this.ResizeSource(args.HorizontalChange);
    }

    private void ValuesResize_DragDelta(object sender, DragDeltaEventArgs args)
    {
        this.ResizeValues(this.ValuesDivider.ResizeDirection == Orientation.Horizontal ? args.HorizontalChange : args.VerticalChange);
    }

    private void SourceResize_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Left or VirtualKey.Right)
        {
            this.ResizeSource(args.Key == VirtualKey.Left ? -24 : 24);
            args.Handled = true;
        }
    }

    private void ValuesResize_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        var horizontal = this.ValuesDivider.ResizeDirection == Orientation.Horizontal;
        var decrease = horizontal ? VirtualKey.Left : VirtualKey.Up;
        var increase = horizontal ? VirtualKey.Right : VirtualKey.Down;
        if (args.Key == decrease || args.Key == increase)
        {
            this.ResizeValues(args.Key == decrease ? -24 : 24);
            args.Handled = true;
        }
    }

    private void ResizeSource(double delta)
    {
        var width = Math.Clamp(this.SourceColumn.ActualWidth + delta, 320, Math.Max(320, this.Workspace.ActualWidth - 328));
        this.SourceColumn.Width = new GridLength(width / (this.Workspace.ActualWidth - width - 8), GridUnitType.Star);
        this.PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
    }

    private void ResizeValues(double delta)
    {
        if (this.ValuesDivider.ResizeDirection == Orientation.Horizontal)
        {
            var available = this.KeysColumn.ActualWidth + this.ValuesColumn.ActualWidth;
            var minimum = this.KeysColumn.MinWidth;
            var maximum = Math.Min(this.KeysColumn.MaxWidth, Math.Max(minimum, available - 280));
            var width = Math.Clamp(this.KeysColumn.ActualWidth + delta, minimum, maximum);
            if (width < available)
            {
                this.KeysColumn.Width = this._previewKeysWidth = new GridLength(width / (available - width), GridUnitType.Star);
            }

            return;
        }

        this.KeysRow.Height = this._splitKeysHeight = new GridLength(
            Math.Clamp(this.KeysRow.ActualHeight + delta, 80, Math.Max(80, this.KeysRow.ActualHeight + this.ValuesRow.ActualHeight - 80)));
    }

    private void UpdateMetadata(RegistryFileMetadata metadata)
    {
        var wasHidden = this.MetadataPanel.Visibility != Visibility.Visible;
        this.MetadataPanel.Visibility = metadata.HasContent ? Visibility.Visible : Visibility.Collapsed;
        if (metadata.HasContent && wasHidden)
        {
            this.MetadataPanel.IsExpanded = true;
        }

        SetText(this.MetadataTitle, metadata.Title);
        SetText(this.MetadataDescription, metadata.Description);
        SetText(
            this.MetadataAuthor,
            metadata.Author.Length == 0 ? "" : string.Format(AppStrings.RegistryFilePreview_AuthorFormat, metadata.Author));
        SetText(
            this.MetadataFollowUp,
            metadata.FollowUp == RegistryFileFollowUp.None
                ? ""
                : string.Format(AppStrings.RegistryFilePreview_AfterImportFormat, metadata.FollowUpText));

        static void SetText(TextBlock block, string text)
        {
            block.Text = text;
            block.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
