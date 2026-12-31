// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace JPSoftworks.Regedit.Controls.Shared;

/// <summary>Size-specific FluentIconsTool artwork. Glyph identifies the original app icon, not a font to render.</summary>
public partial class PreparedIcon : PathIcon
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(PreparedIcon), new PropertyMetadata(null, ArtworkChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(int), typeof(PreparedIcon), new PropertyMetadata(16, ArtworkChanged));

    private static readonly SolidColorBrush LightToolbarForeground = new(Windows.UI.Color.FromArgb(255, 0x55, 0x55, 0x55));
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly UISettings Colors = new();
    private static event Action? AccentStyleChanged;

    internal static string? AccentStyleKey
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                AccentStyleChanged?.Invoke();
            }
        }
    } = "CommandIconAccentStyle";

    private PathIcon? _accentLayer;
    private Control? _owner;
    private Control? _host;
    private string? _renderedGlyph;
    private int _renderedSize;
    private double _renderedScale;
    private XamlRoot? _scaleRoot;
    private readonly PreparedIconData? _customArtwork;
    private bool _subscribed;
    private bool _allowAccent = true;

    public string? Glyph
    {
        get => (string?)this.GetValue(GlyphProperty);
        set => this.SetValue(GlyphProperty, value);
    }

    public int Size
    {
        get => (int)this.GetValue(SizeProperty);
        set => this.SetValue(SizeProperty, value);
    }

    public bool UseAccent
    {
        get => this._allowAccent;
        set
        {
            this._allowAccent = value;
            this.UpdateColors();
        }
    }

    internal PathIcon? AccentLayer => this._accentLayer;

    public PreparedIcon()
    {
        this.Loaded += this.IconLoaded;
        this.Unloaded += this.IconUnloaded;
    }

    internal PreparedIcon(PreparedIconData artwork) : this()
    {
        this._customArtwork = artwork;
    }

    // WinUI remaps legacy Symbol values before rendering a SymbolIcon.
    internal static IconElement ForSymbol(Symbol symbol, int size = 16, bool fullAccent = false)
    {
        var glyph = symbol switch
        {
            Symbol.Add => "\uE710",
            Symbol.AlignLeft => "\uE8E4",
            Symbol.Back => "\uE72B",
            Symbol.Camera => "\uE722",
            Symbol.Cancel => "\uE711",
            Symbol.Clock => "\uE823",
            Symbol.ClosePane => "\uE89F",
            Symbol.Copy => "\uE8C8",
            Symbol.Delete => "\uE74D",
            Symbol.DisconnectDrive => "\uE8CD",
            Symbol.DockBottom => "\uE90E",
            Symbol.DockRight => "\uE90D",
            Symbol.Document => "\uE8A5",
            Symbol.Edit => "\uE70F",
            Symbol.Favorite => "\uE734",
            Symbol.Find => "\uE721",
            Symbol.Folder => "\uE8B7",
            Symbol.Forward => "\uE72A",
            Symbol.Help => "\uE897",
            Symbol.Important => "\uE8C9",
            Symbol.Keyboard => "\uE765",
            Symbol.Link => "\uE71B",
            Symbol.Message => "\uE8BD",
            Symbol.MoveToFolder => "\uE8DE",
            Symbol.NewFolder => "\uE8F4",
            Symbol.NewWindow => "\uE78B",
            Symbol.OpenFile => "\uE8E5",
            Symbol.Paste => "\uE77F",
            Symbol.Permissions => "\uE8D7",
            Symbol.Pictures => "\uE8B9",
            Symbol.Preview => "\uE8FF",
            Symbol.Redo => "\uE7A6",
            Symbol.Refresh => "\uE72C",
            Symbol.Rename => "\uE8AC",
            Symbol.Save => "\uE74E",
            Symbol.Setting => "\uE713",
            Symbol.Switch => "\uE8AB",
            Symbol.Sync => "\uE895",
            Symbol.TwoPage => "\uE89A",
            Symbol.Undo => "\uE7A7",
            Symbol.Up => "\uE74A",
            Symbol.View => "\uE890",
            Symbol.World => "\uE909",
            _ => null
        };
        return glyph is null ? new SymbolIcon(symbol) : ForGlyph(glyph, size, fullAccent);
    }

    internal static PreparedIcon ForGlyph(string glyph, int size, bool fullAccent)
    {
        if (fullAccent && PreparedIconData.Find(glyph, size) is { } artwork)
        {
            return new PreparedIcon(new PreparedIconData("", artwork.Foreground + artwork.Accent)) { Size = size };
        }

        return new PreparedIcon { Size = size, Glyph = glyph };
    }

    internal static IconElement FromSource(IconSource source, int size = 16)
    {
        if (source is not FontIconSource font || PreparedIconData.Find(font.Glyph, size) is null)
        {
            return new IconSourceElement { IconSource = source };
        }

        var icon = new PreparedIcon { Size = size };
        icon.BindGlyph(font);
        return icon;
    }

    internal void BindGlyph(FontIconSource source)
    {
        this.SetBinding(GlyphProperty, new Binding { Source = source, Path = new PropertyPath(nameof(FontIconSource.Glyph)) });
    }

    private static void ArtworkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var icon = (PreparedIcon)sender;
        if (icon.IsLoaded)
        {
            icon.UpdateArtwork();
        }
    }

    private void IconLoaded(object sender, RoutedEventArgs args) => this.UpdateArtwork();

    private void IconUnloaded(object sender, RoutedEventArgs args)
    {
        if (!this.IsLoaded)
        {
            this.Detach();
        }
    }

    internal void SetHost(Control host)
    {
        if (!ReferenceEquals(this._host, host))
        {
            this._host = host;
            if (this.IsLoaded)
            {
                this.UpdateArtwork();
            }
        }
    }

    internal static PreparedIconData NewItemArtwork(double scale)
    {
        // Keep the 16 DIP slot. A plus with an odd pixel width needs a half-pixel center.
        var pixels = Math.Max(1, Math.Round(scale, MidpointRounding.AwayFromZero));
        var centerPixels = pixels % 2 == 0 ? Math.Round(8 * scale) : Math.Ceiling(8 * scale) - 0.5;
        var center = centerPixels / scale;
        var stroke = pixels / scale;
        var cap = stroke / 2;
        var start = center - cap;
        var end = center + cap;
        var low = center - 3.5 + cap;
        var high = center + 3.5 - cap;

        // Wind the inner circle in reverse to leave a hole under the nonzero fill rule.
        var ring = FormattableString.Invariant($"""
            M{center - 7.5} {center}a7.5 7.5 0 1 1 15 0a7.5 7.5 0 1 1 -15 0Z
            M{center - 6.5} {center}a6.5 6.5 0 1 0 13 0a6.5 6.5 0 1 0 -13 0Z
            """);
        var plus = FormattableString.Invariant($"""
            M{start} {low}a{cap} {cap} 0 0 1 {stroke} 0V{start}
            H{high}a{cap} {cap} 0 0 1 0 {stroke}H{end}
            V{high}a{cap} {cap} 0 0 1 {-stroke} 0V{end}
            H{low}a{cap} {cap} 0 0 1 0 {-stroke}H{start}Z
            """);
        return new PreparedIconData(ring, plus);
    }

    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != this._renderedScale)
        {
            this.UpdateArtwork();
        }
    }

    private void UpdateArtwork()
    {
        this.Detach();
        if (this.Glyph == "\uE005" && this.Size == 16 && this.XamlRoot is { } root)
        {
            this._scaleRoot = root;
            root.Changed += this.RootChanged;
        }

        var scale = this._scaleRoot?.RasterizationScale ?? 0;
        if (this._renderedGlyph == this.Glyph && this._renderedSize == this.Size && this._renderedScale == scale)
        {
            this.Attach();
            return;
        }

        this._renderedGlyph = this.Glyph;
        this._renderedSize = this.Size;
        this._renderedScale = scale;
        var data = this._customArtwork ?? (this.Glyph switch
        {
            null => null,
            _ when scale > 0 => NewItemArtwork(scale),
            var glyph => PreparedIconData.Find(glyph, this.Size)
        });
        if (this._accentLayer is not null)
        {
            this._accentLayer.Visibility = Visibility.Collapsed;
        }

        if (data is not { } artwork)
        {
            this.Data = null;
            return;
        }

        // MenuFlyoutItem can load the icon once before PathIcon has a grid, then again
        // in the open flyout. Never cache that first, monochrome rendering.
        if (VisualTreeHelper.GetChildrenCount(this) == 0
            || VisualTreeHelper.GetChild(this, 0) is not Grid grid)
        {
            this._renderedSize = 0;
            this.Data = this.Geometry(artwork.Foreground + artwork.Accent);
            return;
        }

        // PathIcon draws at the origin of its slot. Center the viewport shared by both layers
        // when a row, style or template allocates more space than the artwork needs.
        grid.HorizontalAlignment = HorizontalAlignment.Center;
        grid.VerticalAlignment = VerticalAlignment.Center;
        this.Data = this.Geometry(artwork.Foreground);
        if (artwork.Accent is null)
        {
            this.Attach();
            return;
        }

        if (this._accentLayer is null)
        {
            this._accentLayer = new PathIcon { IsHitTestVisible = false };
            grid.Children.Add(this._accentLayer);
        }

        this._accentLayer.Data = this.Geometry(artwork.Accent);
        this._accentLayer.Visibility = Visibility.Visible;
        this.Attach();
    }

    private void Attach()
    {
        if (this._host is null && this._accentLayer is not { Visibility: Visibility.Visible })
        {
            return;
        }

        this._owner = this._host ?? this.FindOwner();
        if (this._owner is not null)
        {
            this._owner.IsEnabledChanged += this.OwnerChanged;
            if (this._owner is ToggleButton toggle)
            {
                toggle.Checked += this.ToggleChanged;
                toggle.Unchecked += this.ToggleChanged;
            }
        }

        this._subscribed = true;
        if (this._host is not null)
        {
            this.ActualThemeChanged += this.ToolbarThemeChanged;
        }

        AccentStyleChanged += this.UpdateColors;
        Colors.ColorValuesChanged += this.ColorsChanged;
        this.UpdateColors();
    }

    private Geometry Geometry(string path)
    {
        // Degenerate segments retain the exported viewport, including bearings, in both layers.
        return (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), $"F1 M0 0L0 0 M{this.Size} {this.Size}L{this.Size} {this.Size} {path}");
    }

    private Control? FindOwner()
    {
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Control control)
            {
                return control;
            }
        }

        return null;
    }

    private void Detach()
    {
        if (this._scaleRoot is { } root)
        {
            root.Changed -= this.RootChanged;
            this._scaleRoot = null;
        }

        if (!this._subscribed)
        {
            return;
        }

        this._subscribed = false;
        if (this._host is not null)
        {
            this.ActualThemeChanged -= this.ToolbarThemeChanged;
        }

        AccentStyleChanged -= this.UpdateColors;
        Colors.ColorValuesChanged -= this.ColorsChanged;
        if (this._owner is not null)
        {
            this._owner.IsEnabledChanged -= this.OwnerChanged;
            if (this._owner is ToggleButton toggle)
            {
                toggle.Checked -= this.ToggleChanged;
                toggle.Unchecked -= this.ToggleChanged;
            }

            this._owner = null;
        }
    }

    private void ToolbarThemeChanged(FrameworkElement sender, object args) => this.UpdateColors();

    private void OwnerChanged(object sender, DependencyPropertyChangedEventArgs args) => this.UpdateColors();

    private void ToggleChanged(object sender, RoutedEventArgs args) => this.UpdateColors();

    private void ColorsChanged(UISettings sender, object args) => this.DispatcherQueue.TryEnqueue(this.UpdateColors);

    private void UpdateColors()
    {
        var useColor = this._owner is not { IsEnabled: false } and not ToggleButton { IsChecked: true }
            && !Accessibility.HighContrast;

        // Only command-bar hosts opt in. Navigation, menus and labels inherit their own brushes.
        if (this._host is not null && useColor && this.ActualTheme == ElementTheme.Light)
        {
            this.Foreground = LightToolbarForeground;
        }
        else if (ReferenceEquals(this.Foreground, LightToolbarForeground))
        {
            this.ClearValue(ForegroundProperty);
        }

        if (this._accentLayer is not null)
        {
            this._accentLayer.Style = useColor && this.UseAccent && AccentStyleKey is { } key
                ? (Style)Application.Current.Resources[key]
                : null;
        }
    }
}

[MarkupExtensionReturnType(ReturnType = typeof(IconElement))]
public sealed partial class MenuIconExtension : MarkupExtension
{
    public Symbol Symbol { get; set; }

    public int Size { get; set; } = 16;

    public string? Glyph { get; set; }

    public bool FullAccent { get; set; }

    protected override object ProvideValue() => this.Glyph is { } glyph
        ? PreparedIcon.ForGlyph(glyph, this.Size, this.FullAccent)
        : PreparedIcon.ForSymbol(this.Symbol, this.Size, this.FullAccent);
}
