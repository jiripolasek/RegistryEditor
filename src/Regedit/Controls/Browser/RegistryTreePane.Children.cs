// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.ViewModels.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Controls.Browser;

public sealed partial class RegistryTreePane
{
    private readonly HashSet<RegistryLocation> _checkedKeys = [];
    private readonly DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private RegistryTreeProbe _probe = null!;
    private ListView? _list;
    private ScrollViewer? _scroll;
    private CancellationTokenSource? _probeCancellation;
    private bool _paneVisible = true;

    internal void SetRemoteSubKeyChecks(bool enabled)
    {
        if (this._probe.CheckRemoteSubKeys == enabled)
        {
            return;
        }

        this._probe.CheckRemoteSubKeys = enabled;
        if (this._treeMachine is not null)
        {
            this.ScheduleProbe();
        }
    }

    internal void SetPaneVisible(bool visible)
    {
        if (this._paneVisible != visible)
        {
            this._paneVisible = visible;
            this.ScheduleProbe();
        }
    }

    private void ApplySnapshot(TreeViewNode node)
    {
        if (node.Content is not RegistryLocation { IsComputer: false } key
            || !this.ViewModel.HasSnapshot
            || !this.ViewModel.Location.IsSameLocation(key)
            || this._treeLoads.ContainsKey(node))
        {
            return;
        }

        var hasChildren = this.ViewModel.HasSubKeys;
        if (!hasChildren && node.Children.Count != 0)
        {
            node.IsExpanded = false;
            node.Children.Clear();
        }

        node.HasUnrealizedChildren = hasChildren && node.Children.Count == 0;
    }

    private void TreeLoaded(object sender, RoutedEventArgs args)
    {
        // A tab restored with its tree hidden gets a scroll viewer only after the pane is shown.
        this.RegistryTree.SizeChanged += this.AttachViewport;
        this.AttachViewport(sender, args);
    }

    private void AttachViewport(object sender, RoutedEventArgs args)
    {
        if (FindDescendant<ListView>(this.RegistryTree) is not { } list || FindDescendant<ScrollViewer>(list) is not { } scroll)
        {
            return;
        }

        this.RegistryTree.SizeChanged -= this.AttachViewport;
        this._list = list;
        this._scroll = scroll;
        scroll.ViewChanged += this.TreeViewChanged;
        scroll.SizeChanged += this.TreeSizeChanged;
        this.ScheduleProbe();
    }

    private void TreeUnloaded(object sender, RoutedEventArgs args)
    {
        this.DetachViewport();
    }

    private void DetachViewport()
    {
        this.CancelProbe();
        this.RegistryTree.SizeChanged -= this.AttachViewport;
        if (this._scroll is { } scroll)
        {
            scroll.ViewChanged -= this.TreeViewChanged;
            scroll.SizeChanged -= this.TreeSizeChanged;
            this._scroll = null;
            this._list = null;
        }
    }

    private void Tree_Collapsed(TreeView sender, TreeViewCollapsedEventArgs args)
    {
        this.ScheduleProbe();
    }

    private void TreeSizeChanged(object sender, SizeChangedEventArgs args)
    {
        this.ScheduleProbe();
    }

    private void TreeViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (args.IsIntermediate)
        {
            this.CancelProbe();
            return;
        }

        this.ScheduleProbe();
    }

    private void CancelProbe()
    {
        this._probeTimer.Stop();
        this._probeCancellation?.Cancel();
    }

    private void ScheduleProbe()
    {
        this.CancelProbe();
        if (this._probe.IsEnabledFor(this._treeMachine)
            && this._paneVisible
            && this._scroll is not null
            && this._treeLoads.Count == 0
            && !this.ViewModel.IsLoading
            && this.ViewModel.CanPrompt)
        {
            this._probeTimer.Start();
        }
    }

    private IEnumerable<TreeViewNode> VisibleKeyNodes()
    {
        if (!this._paneVisible
            || this._scroll is not { ViewportHeight: > 0, ViewportWidth: > 0 } scroll
            || this._list is not { ItemsPanelRoot: { } panel } list)
        {
            yield break;
        }

        // The virtualizing panel also realizes rows outside the viewport.
        var height = scroll.ViewportHeight;
        foreach (var row in panel.Children)
        {
            var top = row.TransformToVisual(scroll).TransformPoint(default).Y;
            if (top < height
                && top + row.RenderSize.Height > 0
                && list.ItemFromContainer(row) is TreeViewNode { Content: RegistryLocation { IsComputer: false } } node)
            {
                yield return node;
            }
        }
    }

    private async void ProbeVisibleNodes(object? sender, object args)
    {
        this._probeTimer.Stop();
        using var request = new CancellationTokenSource();
        this._probeCancellation = request;
        try
        {
            await this.ResolveVisibleNodesAsync(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                this.LoadFailed?.Invoke(ex);
            }
        }
        finally
        {
            if (this._probeCancellation == request)
            {
                this._probeCancellation = null;
            }
        }
    }

    private async Task ResolveVisibleNodesAsync(CancellationToken token)
    {
        var visible = new Dictionary<RegistryLocation, TreeViewNode>();
        foreach (var node in this.VisibleKeyNodes())
        {
            if (!node.IsExpanded && node.Children.Count == 0 && !this._treeLoads.ContainsKey(node))
            {
                visible[(RegistryLocation)node.Content] = node;
            }
        }

        // Remember only the overlapping part of successive viewports, including failed attempts.
        this._checkedKeys.IntersectWith(visible.Keys);
        var pending = new List<RegistryLocation>();
        foreach (var (key, node) in visible)
        {
            if (this.ViewModel.KnownHasSubKeys(key) is { } hasChildren)
            {
                if (node.HasUnrealizedChildren != hasChildren)
                {
                    node.HasUnrealizedChildren = hasChildren;
                }
            }
            else if (node.HasUnrealizedChildren && !this._checkedKeys.Contains(key))
            {
                pending.Add(key);
            }
        }

        if (pending.Count != 0)
        {
            await this._probe.ReadAsync(pending, Apply, token);
        }

        void Apply(RegistryLocation key, bool? hasChildren)
        {
            var node = visible[key];
            if (token.IsCancellationRequested
                || !ReferenceEquals(node.Content, key)
                || node.IsExpanded
                || !node.HasUnrealizedChildren
                || this._treeLoads.ContainsKey(node)
                || !this.IsAttached(node))
            {
                return;
            }

            this._checkedKeys.Add(key);
            if (hasChildren == false)
            {
                node.HasUnrealizedChildren = false;
            }
        }
    }
}
