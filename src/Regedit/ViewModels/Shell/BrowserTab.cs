// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.ViewModels.Browser;

namespace JPSoftworks.Regedit.ViewModels.Shell;

internal sealed class BrowserTab : WindowTab
{
    private readonly Dictionary<string, IDisposable> _connections = new(StringComparer.OrdinalIgnoreCase);
    private (string Title, string Tooltip) _header;

    internal BrowserViewModel? OpenBrowser { get; private set; }

    internal MainWindowViewModel? Owner { get; set; }

    internal BrowserViewModel Browser => this.OpenBrowser ?? throw new ObjectDisposedException(nameof(BrowserTab));

    internal string? InitialValue { get; }

    internal Guid Id { get; }

    public override string Title => this._header.Title;

    public override string Tooltip => this._header.Tooltip;

    internal BrowserTab(BrowserViewModel browser, string? selectedValue, Guid? id = null)
        : base(string.Empty, "\uE8B7")
    {
        this.Id = id is { } savedId && savedId != Guid.Empty ? savedId : Guid.NewGuid();
        this.InitialValue = selectedValue;
        this.ReplaceBrowser(browser);
    }

    private void BrowserNavigated(object? sender, EventArgs args)
    {
        var browser = this.Browser;
        this._header = (browser.Title, browser.Location.Address + (browser.Is32Bit ? AppStrings.RegistryView_Suffix32Bit : string.Empty));
        var computer = browser.Location.Machine;
        if (computer is not null && !this._connections.ContainsKey(computer))
        {
            this._connections.Add(computer, RemoteRegistryCredentials.Retain(computer));
        }

        this.OnPropertyChanged(nameof(this.Title));
        this.OnPropertyChanged(nameof(this.Tooltip));
    }

    internal void ReplaceBrowser(BrowserViewModel browser)
    {
        this.OpenBrowser?.Navigated -= this.BrowserNavigated;
        this.OpenBrowser = browser;
        browser.Navigated += this.BrowserNavigated;
        this.BrowserNavigated(browser, EventArgs.Empty);
    }

    internal void Close()
    {
        if (this.OpenBrowser is not { } browser)
        {
            return;
        }

        browser.Navigated -= this.BrowserNavigated;
        browser.CancelPending();

        // WinUI can keep a removed tab header alive for reuse.
        this.Owner = null;
        this.OpenBrowser = null;
        foreach (var connection in this._connections.Values)
        {
            connection.Dispose();
        }

        this._connections.Clear();
    }
}
