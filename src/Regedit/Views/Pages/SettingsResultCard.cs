// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

internal sealed partial class SettingsResultCard : SettingsCard
{
    public event EventHandler? Invoked;

    public SettingsResultCard()
    {
        this.IsClickEnabled = true;
        this.Click += (_, _) => this.Invoke();
        this.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                this.Invoke();
            }
        };
    }

    private void Invoke() => this.Invoked?.Invoke(this, EventArgs.Empty);

    // The toolkit reports clickable cards as buttons but doesn't expose the Invoke pattern.
    protected override AutomationPeer OnCreateAutomationPeer() => new ResultCardAutomationPeer(this);

    private sealed partial class ResultCardAutomationPeer(SettingsResultCard owner) : SettingsCardAutomationPeer(owner), IInvokeProvider
    {
        public void Invoke() => this.DispatcherQueue.TryEnqueue(((SettingsResultCard)this.Owner).Invoke);

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);
    }
}
