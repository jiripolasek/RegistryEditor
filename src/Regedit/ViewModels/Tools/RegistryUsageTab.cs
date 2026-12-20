// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.ViewModels.Shell;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.ViewModels.Tools;

internal sealed partial class RegistryUsageTab(RegistryService registry, RegistryLocation scope)
    : WindowTab(AppStrings.Tool_RegistryUsage, "\uEB05")
{
    internal event Action<RegistryLocation>? SelectionRequested;

    private NavigationHistory _history = new(scope);
    private RegistryUsageEntry[] _subkeys = [];

    private bool _scanning;
    private IDisposable? _connection = scope.Machine is { } computer ? RemoteRegistryCredentials.Retain(computer) : null;

    public RegistryLocation Scope { get; } = scope;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description), nameof(Parent), nameof(UpTarget), nameof(CurrentTarget))]
    public partial RegistryLocation Location { get; private set; } = scope;

    [ObservableProperty]
    public partial RegistryUsageEntry[] Rows { get; private set; } = [];

    [ObservableProperty]
    public partial bool ShowParentKeyInList { get; set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CoverageWarning { get; private set; } = string.Empty;

    public override bool IsBusy => this._scanning;

    public override string Tooltip => this.Scope.Address;

    public RegistryLocation? Parent => this.Location.IsSameLocation(this.Scope) ? null : this.Location.Parent;

    public string Description => string.Format(
        AppStrings.RegistryUsage_Target, this.Location.Address, (this.Location.View == RegistryView.Registry32 ? 32 : 64));

    public ScanTarget? BackTarget => this._history.CanGoBack ? new(this._history.BackTarget, ScanKind.Back) : null;

    public ScanTarget? ForwardTarget => this._history.CanGoForward ? new(this._history.ForwardTarget, ScanKind.Forward) : null;

    public ScanTarget? UpTarget => this.Parent is { } parent ? new(parent) : null;

    public ScanTarget CurrentTarget => new(this.Location);

    internal RegistryLocation? SelectedSubkey { get; set; }

    internal bool IsParentRow(RegistryUsageEntry row) => row.Location.IsSameLocation(this.Parent);

    partial void OnShowParentKeyInListChanged(bool value)
    {
        if (!this.IsBusy)
        {
            this.PublishRows(this.SelectedSubkey);
        }
    }

    internal RegistryUsageTab CopyForWindow(RegistryService destination) => new(destination, this.Scope)
    {
        _history = this._history.Copy(),
        _subkeys = this._subkeys,
        Location = this.Location,
        ShowParentKeyInList = this.ShowParentKeyInList,
        Rows = this.Rows,
        SelectedSubkey = this.SelectedSubkey,
        Summary = this.Summary,
        EmptyMessage = this.EmptyMessage,
        CoverageWarning = this.CoverageWarning
    };

    internal void Close()
    {
        this.ScanCommand.Cancel();
        Interlocked.Exchange(ref this._connection, null)?.Dispose();
    }

    internal static string FormatKeys(long count) =>
        string.Format(
            AppLanguages.UseSingular(count) ? AppStrings.RegistryUsage_KeyCountSingular : AppStrings.RegistryUsage_KeyCountPlural, count);

    internal static string FormatValues(long count) =>
        string.Format(
            AppLanguages.UseSingular(count) ? AppStrings.RegistryUsage_ValueCountSingular : AppStrings.RegistryUsage_ValueCountPlural,
            count);

    internal static string FormatBytes(long count) =>
        string.Format(
            AppLanguages.UseSingular(count) ? AppStrings.RegistryUsage_ByteCountSingular : AppStrings.RegistryUsage_ByteCountPlural, count);

    internal static string DescribePartialResults(long skippedBranches)
    {
        var incomplete = skippedBranches == 1
            ? AppStrings.RegistryUsage_IncompleteBranchSingular
            : string.Format(AppStrings.RegistryUsage_IncompleteBranchPlural, skippedBranches);
        return string.Format(AppStrings.RegistryUsage_PartialTotalsHint, incomplete);
    }

    private bool CanScan(ScanTarget? target)
    {
        return target is { Location.IsComputer: false }
               && (target.Kind switch
               {
                   ScanKind.Back => target == this.BackTarget,
                   ScanKind.Forward => target == this.ForwardTarget,
                   _ => true
               });
    }

    [RelayCommand(CanExecute = nameof(CanScan), IncludeCancelCommand = true)]
    private async Task ScanAsync(ScanTarget? target, CancellationToken token)
    {
        if (target is null || !this.CanScan(target))
        {
            return;
        }

        var location = target.Location;
        var selection = location.IsSameLocation(this.Location) ? this.SelectedSubkey :
            location.IsSameLocation(this.Parent) ? this.Location : null;
        this._history.CurrentSelection = this.SelectedSubkey is { } selected ? (selected, null) : null;
        switch (target.Kind)
        {
            case ScanKind.Back:
                this._history.Back();
                selection = this._history.CurrentSelection?.Location;
                break;
            case ScanKind.Forward:
                this._history.Forward();
                selection = this._history.CurrentSelection?.Location;
                break;
            default:
                this._history.Navigate(location);
                break;
        }

        this.Location = location;
        this.OnPropertyChanged(nameof(this.BackTarget));
        this.OnPropertyChanged(nameof(this.ForwardTarget));
        this.SelectedSubkey = null;
        this._subkeys = [];
        this.Rows = [];
        this.Summary = string.Empty;
        this.EmptyMessage = string.Empty;
        this.CoverageWarning = string.Empty;
        this._scanning = true;
        this.OnPropertyChanged(nameof(this.IsBusy));
        try
        {
            var report = await Task.Run(() => registry.MeasureUsage(location, token), token);
            token.ThrowIfCancellationRequested();
            var total = report.Total;
            this.Summary = string.Format(
                AppStrings.RegistryUsage_UsageSummary, FormatKeys(total.KeyCount), FormatValues(total.ValueCount),
                FormatBytes(total.ValueDataBytes));
            this._subkeys = report.Subkeys;
            if (total.SkippedBranches > 0)
            {
                this.CoverageWarning = DescribePartialResults(total.SkippedBranches);
            }

            if (this._subkeys.Length == 0)
            {
                this.EmptyMessage = total.SkippedBranches > 0
                    ? AppStrings.RegistryUsage_NoSubkeysCouldBeListed
                    : AppStrings.RegistryUsage_NoSubkeys;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            this.EmptyMessage = AppStrings.RegistryUsage_ScanCanceled;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
        {
            this.EmptyMessage = string.Format(AppStrings.RegistryUsage_ScanFailed, ex.Message);
        }
        finally
        {
            this._scanning = false;
            this.PublishRows(selection);
            this.OnPropertyChanged(nameof(this.IsBusy));
        }
    }

    private void PublishRows(RegistryLocation? selection)
    {
        this.Rows = this.ShowParentKeyInList && this.Parent is { } parent
            ? [new RegistryUsageEntry(parent, 0, 0, 0, 0), .. this._subkeys]
            : this._subkeys;
        if (selection is not null)
        {
            this.SelectionRequested?.Invoke(selection);
        }
    }

    internal enum ScanKind
    {
        Navigate,
        Back,
        Forward
    }

    internal sealed record ScanTarget(RegistryLocation Location, ScanKind Kind = ScanKind.Navigate);
}
