// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Files;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.ViewModels.Files;

/// <summary>Registry file document state and commands, independent of its editor and window.</summary>
internal sealed partial class RegistryFilePreviewViewModel : ObservableObject
{
    internal event Action? SourceLoaded;

    internal event Action? Saved;

    internal event Action<bool>? EditHistoryRequested;

    internal event Action<int, bool>? SourceLineRequested;

    internal event Action<RegistryLocation>? OpenKeyRequested;

    internal event Action? SettingsRequested;

    internal event Action? CloseRequested;

    internal event Action? ActivationRequested;

    internal event Action<string, string, NoticeKind>? Notice;

    private readonly IRegistryFileDialogs _dialogs;
    private readonly Func<string, string, RegistryView, Task> _import;
    private readonly RegistryProposal? _proposal;
    private readonly Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>>? _applyProposal;
    private readonly ILogger _logger;
    private long _approvedCloseRevision;
    private RegistryFileBuffer? _buffer;
    private bool _editorCanUndo, _editorCanRedo;
    private CancellationTokenSource? _parseCancellation;
    private long _revision;

    [ObservableProperty]
    public partial RegistryFileDocument? Document { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasDiagnostics), nameof(HasNoDiagnostics), nameof(DiagnosticsSummary), nameof(DiagnosticLine),
        nameof(CanNavigateDiagnostics))]
    public partial IReadOnlyList<RegistryFileDiagnostic> Diagnostics { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsProblemsExpanded { get; set; }

    [ObservableProperty]
    public partial RegistryFileMetadata Metadata { get; private set; } = RegistryFileMetadata.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeDetails), nameof(ChangeDetailsHeading), nameof(HasChangeDetails))]
    public partial IReadOnlyList<RegistryFilePreviewRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string? SelectedKeyPath { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenKeyCommand))]
    [NotifyPropertyChangedFor(nameof(ChangeDetails), nameof(ChangeDetailsHeading), nameof(HasChangeDetails))]
    public partial RegistryFilePreviewRow? SelectedValue { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewRowsHeading))]
    public partial RegistryFileLayout Layout { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetViewLabel), nameof(TargetViewHelp), nameof(IsRegistry32), nameof(IsRegistry64))]
    public partial RegistryView TargetRegistryView { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract), nameof(CanPreview), nameof(CanNavigateDiagnostics))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(CanNavigateDiagnostics))]
    public partial bool IsParsing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract), nameof(CanPreview), nameof(CanNavigateDiagnostics))]
    public partial bool IsClosed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract), nameof(CanPreview), nameof(CanNavigateDiagnostics))]
    public partial bool IsClosePending { get; private set; }

    public string Text
    {
        get => this._proposal?.Source ?? this._buffer?.Text ?? string.Empty;
        set
        {
            if (this._buffer is null || this.IsClosed || this._buffer.Text == value)
            {
                return;
            }

            this._buffer.Text = value;
            this.OnPropertyChanged();
            this.NotifyFileChanged();
            _ = this.ScheduleParse(true);
        }
    }

    public string FilePath => this._proposal?.Target.Address ?? this._buffer?.FilePath ?? AppStrings.RegistryFileDialog_OpenARegistryFile;

    public string Title => this.IsProposal ? RegistryProposal.DisplayTitle :
        this._buffer is null ? AppStrings.RegistryFilePreview_OpenARegFile :
        Path.GetFileName(this._buffer.FilePath) + (this.IsDirty ? " *" : string.Empty);

    public bool IsProposal => this._proposal is not null;

    public bool IsKeyRename => this._proposal?.Rename is not null;

    public bool HasFileLayout => !this.IsKeyRename;

    internal bool IsAllChanges => this.Layout == RegistryFileLayout.AllChanges;

    public string PreviewRowsHeading => this.IsKeyRename || this.IsAllChanges
        ? AppStrings.RegistryFilePreview_Changes
        : AppStrings.RegistryFilePreview_Values;

    internal bool ShowsEditKeys => this._proposal is { } proposal && proposal.Edits.Any(edit => !edit.Key.IsSameLocation(proposal.Target));

    internal string[] ProposalKeyPaths => this._proposal is { } proposal
        ? proposal.Edits.Select(edit => edit.Key.Path).Prepend(proposal.Target.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        : [];

    private RegistryFilePreviewRow? DetailRow => this.IsKeyRename ? this.SelectedValue ?? this.Rows.LastOrDefault() : null;

    public bool HasChangeDetails => this.DetailRow is not null;

    public string ChangeDetailsHeading => this.DetailRow is { } row ? row.Entry.Key is not null ? row.Operation : row.Name : string.Empty;

    public string ChangeDetails => this.DetailRow switch
    {
        { Entry.Key: { } source } row => $"{source.Address}\n→ {row.Data}",
        { TargetKey: { } key } row when this.ShowsEditKeys => $"{key.Address}\n{row.ChangeData}",
        { } row => row.ChangeData,
        _ => string.Empty
    };

    public string ImportLabel =>
        this.IsProposal ? AppStrings.AgentProposal_ApplyProposalEllipsis : AppStrings.RegistryCommand_ImportEllipsis;

    public string EncodingName => this._buffer?.EncodingName ?? string.Empty;

    public bool IsDirty => this._buffer?.IsDirty == true;

    public bool CanInteract => !this.IsBusy && !this.IsClosed && !this.IsClosePending;

    public bool CanPreview => this.CanInteract && (this.IsKeyRename || this.Document is not null);

    public string TargetViewLabel => this.IsRegistry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64;

    public string TargetViewHelp =>
        (this.IsProposal ? AppStrings.AgentProposal_RegistryView : AppStrings.RegistryFileImport_ImportRegistryView) + this.TargetViewLabel;

    public bool IsRegistry32 => this.TargetRegistryView == RegistryView.Registry32;

    public bool IsRegistry64 => this.TargetRegistryView == RegistryView.Registry64;

    public string Status
    {
        get
        {
            if (this._proposal is { Rename: not null } proposal)
            {
                return proposal.ChangeCount == 1
                    ? AppStrings.RegistryFileOperation_RenameKey
                    : string.Format(AppStrings.AgentProposal_ChangeCount, proposal.ChangeCount);
            }

            if (this.IsParsing)
            {
                return AppStrings.RegistryFilePreview_UpdatingFilePreviewEllipsis;
            }

            var keys = this.Document?.Sections.Count ?? 0;
            var values = this.Document?.Sections.Sum(section => section.Values.Count) ?? 0;
            var errors = this.Document?.Diagnostics.Count ?? 0;
            return errors > 0
                ? string.Format(AppStrings.RegistryFilePreview_FileErrorCount, errors)
                : string.Format(
                    AppStrings.RegistryFilePreview_FileSummary, keys,
                    AppLanguages.UseSingular(keys)
                        ? AppStrings.RegistryFilePreview_SectionSingular
                        : AppStrings.RegistryFilePreview_SectionPlural, values,
                    AppLanguages.UseSingular(values)
                        ? AppStrings.RegistryFilePreview_ValueSingular
                        : AppStrings.RegistryFilePreview_ValuePlural);
        }
    }

    public bool HasDiagnostics => this.Diagnostics.Count > 0;

    public bool HasNoDiagnostics => !this.HasDiagnostics;

    public string DiagnosticsSummary =>
        string.Format(
            AppLanguages.UseSingular(this.Diagnostics.Count)
                ? AppStrings.RegistryFilePreview_ErrorCountSingular
                : AppStrings.RegistryFilePreview_ErrorCountPlural, this.Diagnostics.Count);

    public bool CanNavigateDiagnostics => this.CanInteract && !this.IsParsing && this.HasDiagnostics;

    public int? DiagnosticLine => this.Diagnostics.FirstOrDefault()?.Line;

    internal int SourceLine { get; private set; } = 1;

    private bool HasFile => this.CanInteract && this._buffer is not null;

    private bool CanOpenFile => this.CanInteract && !this.IsProposal;

    private bool CanApplyProposal => this._proposal is { Outcome: null }
                                     && this._applyProposal is not null
                                     && (this.IsKeyRename || this.Document?.CanImport == true);

    private bool CanImport => this.CanInteract && (this.CanApplyProposal || this.HasFile && this.Document?.CanImport == true);

    private string? KeyPathToOpen => this.IsAllChanges ? this.SelectedValue?.TargetKey?.Address : this.SelectedKeyPath;

    private bool CanOpenKey => this.CanPreview && this.KeyPathToOpen is not null;

    private bool CanGoToSelectedKey => !this.IsAllChanges
                                       && this.CanOpenKey
                                       && this.Document?.Sections.Any(section =>
                                           StringComparer.OrdinalIgnoreCase.Equals(section.Path, this.SelectedKeyPath))
                                       == true;

    private bool CanGoToError => this.CanNavigateDiagnostics;

    private bool CanUndo => this.HasFile && this._editorCanUndo;

    private bool CanRedo => this.HasFile && this._editorCanRedo;

    internal bool CanCompleteClose => this.IsClosed || this.IsClosePending && this._approvedCloseRevision == this._revision;

    internal RegistryFilePreviewViewModel(
        RegistryView view,
        RegistryFileLayout layout,
        IRegistryFileDialogs dialogs,
        Func<string, string, RegistryView, Task> import,
        ILogger logger,
        RegistryProposal? proposal = null,
        Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>>? applyProposal = null)
    {
        this.TargetRegistryView = proposal?.Target.View ?? view;
        this.Layout = proposal?.Rename is not null ? RegistryFileLayout.Preview : layout;
        this._dialogs = dialogs;
        this._import = import;
        this._logger = logger;
        this._proposal = proposal;
        this._applyProposal = applyProposal;
        if (proposal is not null)
        {
            proposal.OutcomeChanged += this.ProposalOutcome_Changed;
        }
    }

    internal string? KeyColumnText(RegistryFilePreviewRow row)
    {
        var path = row.TargetKey?.Address ?? this.SelectedKeyPath;
        if (path is null || this._proposal is not { } proposal)
        {
            return path;
        }

        var root = proposal.Target.Address;
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ? proposal.Target.Name :
            path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? path[(root.Length + 1)..] : path;
    }

    internal RegistryFilePreviewKey CreatePreviewKey(string path, string name, RegistryFileKeyChange change)
    {
        var proposal = this._proposal;
        return new(name, change)
        {
            HasValueEdits = proposal?.Edits.Any(edit => StringComparer.OrdinalIgnoreCase.Equals(edit.Key.Path, path)) == true,
            RenameTo = proposal is { Rename: { } rename } && StringComparer.OrdinalIgnoreCase.Equals(proposal.Target.Path, path)
                ? rename.NewName
                : null
        };
    }

    internal bool IsForProposal(RegistryProposal proposal) => ReferenceEquals(this._proposal, proposal);

    internal Task OpenProposalAsync() => this.RunAsync(
        AppStrings.AgentProposal_OpenFailed, async () =>
        {
            if (this.HasFileLayout)
            {
                await this.ScheduleParse(false);
            }
            else
            {
                this.SelectedKeyPath = this.FilePath;
            }

            this.ShowProposalOutcome();
        });

    internal Task OpenAsync(string file)
    {
        return this.RunAsync(
            AppStrings.RegistryFile_OpenFailed, async () =>
            {
                if (await this.ConfirmChangesAsync())
                {
                    await this.LoadAsync(file);
                }
            });
    }

    private async Task LoadAsync(string file)
    {
        var buffer = await RegistryFileBuffer.OpenAsync(file);
        this._buffer = buffer;
        this.SourceLine = 1;
        this.Metadata = RegistryFileMetadata.Empty;
        this.Diagnostics = [];
        this.IsProblemsExpanded = false;
        this.SetEditorHistory(false, false);
        this.SourceLoaded?.Invoke();
        this.OnPropertyChanged(nameof(this.Text));
        this.NotifyFileChanged();
        await this.ScheduleParse(false);
    }

    private Task ScheduleParse(bool debounce)
    {
        this._parseCancellation?.Cancel();
        this._parseCancellation?.Dispose();
        this._parseCancellation = new CancellationTokenSource();
        var revision = ++this._revision;
        this.Document = null;
        this.IsParsing = true;
        return this.ParseAsync(this.Text, revision, debounce, this._parseCancellation.Token);
    }

    private async Task ParseAsync(string text, long revision, bool debounce, CancellationToken token)
    {
        try
        {
            if (debounce)
            {
                await Task.Delay(250, token);
            }

            var document = await Task.Run(() => RegistryFileDocument.Parse(text), token);
            if (revision != this._revision || this.IsClosed)
            {
                return;
            }

            this.Document = document;
            this.Metadata = this.IsProposal ? document.Metadata with { Title = RegistryProposal.DisplayTitle } : document.Metadata;
            var sourceSection = document.Sections.LastOrDefault(section => section.Line <= this.SourceLine);
            var path = sourceSection?.Path ?? this.SelectedKeyPath;
            this.SelectedKeyPath = path is not null && document.KeyChanges.ContainsKey(path)
                ? path
                : document.Sections.FirstOrDefault()?.Path;
            this.UpdateRows();
            this.Diagnostics = document.Diagnostics;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (revision == this._revision && !this.IsClosed)
            {
                this.ReportFailure(ex, AppStrings.RegistryFile_ReadFailed);
            }
        }
        finally
        {
            if (revision == this._revision)
            {
                this.IsParsing = false;
                this.OnPropertyChanged(nameof(this.DiagnosticLine));
                this.GoToErrorCommand.NotifyCanExecuteChanged();
            }
        }
    }

    internal void SelectSourceLine(int line)
    {
        if (this.SourceLine == line)
        {
            return;
        }

        this.SourceLine = line;
        if (this.Document?.Sections.LastOrDefault(section => section.Line <= line) is { } section)
        {
            this.SelectedKeyPath = section.Path;
        }
    }

    partial void OnLayoutChanged(RegistryFileLayout oldValue, RegistryFileLayout newValue)
    {
        if (oldValue == RegistryFileLayout.AllChanges || newValue == RegistryFileLayout.AllChanges)
        {
            this.UpdateRows();
        }
    }

    partial void OnSelectedKeyPathChanged(string? value)
    {
        if (!this.IsAllChanges)
        {
            this.UpdateRows();
        }
    }

    partial void OnSelectedValueChanged(RegistryFilePreviewRow? value)
    {
        if (value is { Line: > 0 } && !this.IsAllChanges)
        {
            this.SourceLineRequested?.Invoke(value.Line, false);
        }
    }

    private void UpdateRows()
    {
        List<RegistryFilePreviewRow> rows = [];
        var allChanges = this.IsAllChanges;
        var selectedPath = this.SelectedKeyPath;
        bool ShowsPath(string path) => allChanges || StringComparer.OrdinalIgnoreCase.Equals(path, selectedPath);

        if (this._proposal is { RenameDestination: { } destination } proposal)
        {
            rows.AddRange(
                proposal.Edits.Where(edit => ShowsPath(edit.Key.Path)).Select(edit =>
                    new RegistryFilePreviewRow(
                        AppStrings.RegistryFileOperation_UpdateValue, edit.After.DisplayName, edit.After.TypeName,
                        DescribeProposalValue(edit.After), 0, new RegistryEntry(null, edit.After), edit.Key)
                    {
                        PreviousData = DescribeProposalValue(edit.Before)
                    }));
            if (ShowsPath(proposal.Target.Path))
            {
                rows.Add(
                    new(
                        AppStrings.RegistryFileOperation_RenameKey, proposal.Target.Name, string.Empty, destination.Address, 0,
                        new RegistryEntry(proposal.Target, null), proposal.Target) { PreviousData = proposal.Target.Address });
            }
        }
        else if (this.Document is { } document)
        {
            foreach (var section in document.Sections.Where(section => ShowsPath(section.Path)))
            {
                var key = RegistryLocation.Parse(section.Path, this.TargetRegistryView);
                var target = allChanges ? key : null;
                rows.Add(
                    new(
                        this.IsProposal ? AppStrings.RegistryFileOperation_ExistingKey :
                        section.IsDeletion ? AppStrings.RegistryFileOperation_DeleteKey : AppStrings.RegistryFileOperation_CreateOpenKey,
                        AppStrings.RegistryFilePreview_KeyPlaceholder, string.Empty,
                        section.IsDeletion ? AppStrings.RegistryFilePreview_DeleteSubtreeWarning : string.Empty, section.Line,
                        new RegistryEntry(key, null), target) { IsDeletion = section.IsDeletion });
                rows.AddRange(
                    section.Values.Select(value => new RegistryFilePreviewRow(
                        value.Operation, value.DisplayName, value.Value?.TypeName ?? string.Empty,
                        value.Value?.DisplayPreview ?? string.Empty, value.Line, new RegistryEntry(null, value.Value), target)
                    {
                        IsDeletion = value.Value is null, PreviousData = this.FindPreviousData(section.Path, value)
                    }));
            }
        }

        this.SelectedValue = null;
        // Sort only the proposal preview. A .reg file can delete and recreate the same key in source order.
        this.Rows = allChanges && this.IsProposal
            ? rows.OrderBy(row => row.TargetKey!.Path, StringComparer.OrdinalIgnoreCase).ToArray()
            : rows;
        this.OpenKeyCommand.NotifyCanExecuteChanged();
        this.GoToSelectedKeyCommand.NotifyCanExecuteChanged();
    }

    private string? FindPreviousData(string path, RegistryFileValue value) =>
        this._proposal?.Edits.FirstOrDefault(edit => StringComparer.OrdinalIgnoreCase.Equals(edit.Key.Path, path)
                                                     && StringComparer.OrdinalIgnoreCase.Equals(edit.Before.Name, value.Name))?.Before
            .DisplayPreview;

    private static string DescribeProposalValue(RegistryValue value)
    {
        if (value.Type is not (RegistryValueType.String or RegistryValueType.ExpandString))
        {
            return value.DisplayData;
        }

        var text = Encoding.Unicode.GetString(value.Data.AsSpan(0, value.Data.Length - sizeof(char)));
        return $"\"{JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
    }

    partial void OnDocumentChanged(RegistryFileDocument? value)
    {
        this.OnPropertyChanged(nameof(this.CanPreview));
        this.OnPropertyChanged(nameof(this.Status));
        this.OnPropertyChanged(nameof(this.DiagnosticLine));
        this.RefreshCommands();
    }

    partial void OnDiagnosticsChanged(IReadOnlyList<RegistryFileDiagnostic> oldValue, IReadOnlyList<RegistryFileDiagnostic> newValue)
    {
        if (oldValue.Count == 0 && newValue.Count > 0)
        {
            this.IsProblemsExpanded = true;
        }

        this.RefreshCommands();
    }

    partial void OnIsParsingChanged(bool value) => this.RefreshCommands();

    partial void OnIsBusyChanged(bool value) => this.RefreshCommands();

    partial void OnIsClosedChanged(bool value) => this.RefreshCommands();

    partial void OnIsClosePendingChanged(bool value) => this.RefreshCommands();

    private bool CanGoToDiagnostic(RegistryFileDiagnostic? diagnostic)
    {
        return this.CanNavigateDiagnostics && diagnostic is not null && this.Diagnostics.Contains(diagnostic);
    }

    internal void SetEditorHistory(bool canUndo, bool canRedo)
    {
        this._editorCanUndo = canUndo;
        this._editorCanRedo = canRedo;
        this.UndoCommand.NotifyCanExecuteChanged();
        this.RedoCommand.NotifyCanExecuteChanged();
    }

    private void RefreshCommands()
    {
        this.OpenCommand.NotifyCanExecuteChanged();
        this.ReloadCommand.NotifyCanExecuteChanged();
        this.SaveCommand.NotifyCanExecuteChanged();
        this.SaveAsCommand.NotifyCanExecuteChanged();
        this.ImportCommand.NotifyCanExecuteChanged();
        this.CloseCommand.NotifyCanExecuteChanged();
        this.SettingsCommand.NotifyCanExecuteChanged();
        this.OpenKeyCommand.NotifyCanExecuteChanged();
        this.GoToSelectedKeyCommand.NotifyCanExecuteChanged();
        this.GoToErrorCommand.NotifyCanExecuteChanged();
        this.GoToDiagnosticCommand.NotifyCanExecuteChanged();
        this.ShowProblemsCommand.NotifyCanExecuteChanged();
        this.UndoCommand.NotifyCanExecuteChanged();
        this.RedoCommand.NotifyCanExecuteChanged();
        this.SelectRegistry32Command.NotifyCanExecuteChanged();
        this.SelectRegistry64Command.NotifyCanExecuteChanged();
    }

    private void NotifyFileChanged()
    {
        this.OnPropertyChanged(nameof(this.FilePath));
        this.OnPropertyChanged(nameof(this.Title));
        this.OnPropertyChanged(nameof(this.EncodingName));
        this.OnPropertyChanged(nameof(this.IsDirty));
        this.RefreshCommands();
    }

    private async Task RunAsync(string failureTitle, Func<Task> action)
    {
        if (!this.CanInteract)
        {
            return;
        }

        this.IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            this.ReportFailure(ex, failureTitle);
        }
        finally
        {
            this.IsBusy = false;
        }
    }

    private async Task<bool> SaveFileAsync(bool saveAs)
    {
        if (this._buffer is null)
        {
            return false;
        }

        var file = this._buffer.FilePath;
        if (saveAs)
        {
            file = await this._dialogs.PickSaveAsync(file);
            if (file is null)
            {
                return false;
            }
        }

        await this._buffer.SaveAsync(file);
        if (!this.IsDirty)
        {
            this.Saved?.Invoke();
        }

        this.NotifyFileChanged();
        this.ShowNotice(AppStrings.RegistryFileEditor_FileSaved, this.FilePath, NoticeKind.Success);
        return true;
    }

    private async Task<bool> ConfirmChangesAsync()
    {
        if (!this.IsDirty)
        {
            return true;
        }

        return await this._dialogs.ConfirmChangesAsync(Path.GetFileName(this.FilePath)) switch
        {
            RegistryFileSaveChoice.Save => await this.SaveFileAsync(false),
            RegistryFileSaveChoice.Discard => true,
            _ => false
        };
    }

    internal async Task<bool> PrepareCloseAsync()
    {
        if (this.IsClosed || this.IsClosePending)
        {
            return this.CanCompleteClose;
        }

        if (!this.CanInteract)
        {
            this.ShowCloseBlocked();
            return false;
        }

        var approved = false;
        await this.RunAsync(
            AppStrings.RegistryFile_CloseFailed, async () =>
            {
                if (await this.ConfirmChangesAsync())
                {
                    this._approvedCloseRevision = this._revision;
                    this.IsClosePending = true;
                    approved = true;
                }
            });
        return approved;
    }

    internal void CancelPendingClose()
    {
        this.IsClosePending = false;
    }

    internal void CompleteClose()
    {
        if (this.IsClosed)
        {
            return;
        }

        if (!this.CanCompleteClose)
        {
            throw new InvalidOperationException(AppStrings.RegistryFilePreview_ChangedWhileClosing);
        }

        this.IsClosed = true;
        if (this._proposal is { } proposal)
        {
            proposal.OutcomeChanged -= this.ProposalOutcome_Changed;
        }

        this.IsClosePending = false;
        this._revision++;
        this._parseCancellation?.Cancel();
        this._parseCancellation?.Dispose();
        this._parseCancellation = null;
        this.IsParsing = false;
        this.CloseRequested?.Invoke();
    }

    internal async Task<bool> TryCloseAsync()
    {
        if (this.IsClosed)
        {
            return true;
        }

        if (!this.CanInteract)
        {
            this.ShowCloseBlocked();
            return false;
        }

        if (!await this.PrepareCloseAsync())
        {
            return false;
        }

        if (!this.CanCompleteClose)
        {
            this.CancelPendingClose();
            this.ShowNotice(
                AppStrings.RegistryFilePreview_CantCloseYet, AppStrings.RegistryFilePreview_ChangedWhileClosing, NoticeKind.Warning);
            return false;
        }

        this.CompleteClose();
        return true;
    }

    private void ShowCloseBlocked()
    {
        this.ShowNotice(AppStrings.RegistryFilePreview_CantCloseYet, AppStrings.RegistryFilePreview_BusyClosing, NoticeKind.Information);
        this.ActivationRequested?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private Task CloseAsync()
    {
        return this.TryCloseAsync();
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private Task OpenAsync()
    {
        return this.RunAsync(
            AppStrings.RegistryFile_OpenFailed, async () =>
            {
                if (!this.IsProposal && await this.ConfirmChangesAsync() && await this._dialogs.PickOpenAsync() is { } file)
                {
                    await this.LoadAsync(file);
                }
            });
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task ReloadAsync()
    {
        return this.RunAsync(
            AppStrings.RegistryFile_ReloadFailed, async () =>
            {
                if (this._buffer is not null && await this.ConfirmChangesAsync())
                {
                    await this.LoadAsync(this._buffer.FilePath);
                }
            });
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task SaveAsync()
    {
        return this.RunAsync(AppStrings.RegistryFile_SaveFailed, async () => await this.SaveFileAsync(false));
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task SaveAsAsync()
    {
        return this.RunAsync(AppStrings.RegistryFile_SaveFailed, async () => await this.SaveFileAsync(true));
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task ImportAsync()
    {
        return this.RunAsync(
            this.IsProposal ? AppStrings.AgentProposal_ApplyFailed : AppStrings.RegistryFile_ImportFailed, async () =>
            {
                if (this._proposal is { } proposal && this._applyProposal is { } apply)
                {
                    if (this.CanApplyProposal && await this._dialogs.ConfirmProposalAsync(proposal) && proposal.Outcome is null)
                    {
                        proposal.RecordOutcome(await apply(proposal));
                    }

                    return;
                }

                if (this._buffer is null)
                {
                    return;
                }

                var bytes = this._buffer.ImportBytes(out var metadata);
                var view = this.TargetRegistryView;
                var source = this.FilePath;
                if (!await this._dialogs.ConfirmImportAsync(Path.GetFileName(source), view))
                {
                    return;
                }

                var folder = Directory.CreateTempSubdirectory("Regedit.Import.");
                try
                {
                    var snapshot = Path.Combine(folder.FullName, "preview.reg");
                    await File.WriteAllBytesAsync(snapshot, bytes);
                    await this._import(snapshot, source, view);
                    var message = Path.GetFileName(source);
                    if (metadata.FollowUp != RegistryFileFollowUp.None)
                    {
                        message += string.Format(AppStrings.RegistryFilePreview_FileRecommendsFormat, metadata.FollowUpText);
                    }

                    this.ShowNotice(AppStrings.RegistryFileImport_ImportComplete, message, NoticeKind.Success);
                }
                finally
                {
                    folder.Delete(true);
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private void Settings()
    {
        if (this.CanInteract)
        {
            this.SettingsRequested?.Invoke();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenKey))]
    private void OpenKey()
    {
        if (this.CanOpenKey)
        {
            this.OpenKeyRequested?.Invoke(RegistryLocation.Parse(this.KeyPathToOpen!, this.TargetRegistryView));
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoToSelectedKey))]
    private void GoToSelectedKey()
    {
        if (this.CanGoToSelectedKey)
        {
            this.SourceLineRequested?.Invoke(
                this.Document!.Sections.First(section => StringComparer.OrdinalIgnoreCase.Equals(section.Path, this.SelectedKeyPath)).Line,
                false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoToError))]
    private void ShowProblems()
    {
        if (this.CanNavigateDiagnostics)
        {
            if (this.Layout is RegistryFileLayout.Preview or RegistryFileLayout.AllChanges)
            {
                this.Layout = RegistryFileLayout.Split;
            }

            this.IsProblemsExpanded = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoToError))]
    private void GoToError()
    {
        this.GoToDiagnostic(this.Diagnostics.FirstOrDefault());
    }

    [RelayCommand(CanExecute = nameof(CanGoToDiagnostic))]
    private void GoToDiagnostic(RegistryFileDiagnostic? diagnostic)
    {
        if (this.CanGoToDiagnostic(diagnostic))
        {
            this.ShowProblems();
            this.SourceLineRequested?.Invoke(diagnostic!.Line, true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (this.CanUndo)
        {
            this.EditHistoryRequested?.Invoke(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (this.CanRedo)
        {
            this.EditHistoryRequested?.Invoke(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void SelectRegistry32()
    {
        if (this.CanOpenFile)
        {
            this.TargetRegistryView = RegistryView.Registry32;
            this.OnPropertyChanged(nameof(this.IsRegistry32));
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void SelectRegistry64()
    {
        if (this.CanOpenFile)
        {
            this.TargetRegistryView = RegistryView.Registry64;
            this.OnPropertyChanged(nameof(this.IsRegistry64));
        }
    }

    internal void ReportFailure(Exception ex, string? title = null)
    {
        this._logger.LogFailure(LogLevel.Warning, "Registry file preview", ex);
        this.ShowNotice(title ?? AppStrings.RegistryFilePreview_UpdateFailed, ex.Message, NoticeKind.Error);
    }

    private void ProposalOutcome_Changed(object? sender, EventArgs args)
    {
        this.ImportCommand.NotifyCanExecuteChanged();
        this.ShowProposalOutcome();
    }

    private void ShowProposalOutcome()
    {
        if (this._proposal is not { Outcome: { } outcome } proposal)
        {
            return;
        }

        var (title, message, kind) = outcome.Status switch
        {
            RegistryProposal.ApplyStatus.Applied => (AppStrings.AgentProposal_ProposalApplied, AppStrings.AgentProposal_ReviewJournalHint,
                NoticeKind.Success),
            RegistryProposal.ApplyStatus.OutOfDate => (AppStrings.AgentProposal_ProposalOutOfDate,
                string.Format(AppStrings.AgentProposal_RefreshRequest, outcome.Detail), NoticeKind.Warning),
            RegistryProposal.ApplyStatus.LinkedTarget => (AppStrings.AgentProposal_PathContainsLink, outcome.Detail ?? string.Empty,
                NoticeKind.Warning),
            _ => (AppStrings.AgentProposal_ProposalApplyIncomplete,
                string.Format(AppStrings.AgentProposal_ConfirmedEdits, outcome.AppliedCount, proposal.ChangeCount, outcome.Detail),
                NoticeKind.Warning)
        };
        this.ShowNotice(title, message, kind);
    }

    private void ShowNotice(string title, string message, NoticeKind kind)
    {
        this.Notice?.Invoke(title, message, kind);
        this.OnPropertyChanged(nameof(this.DiagnosticLine));
        this.GoToErrorCommand.NotifyCanExecuteChanged();
    }
}
