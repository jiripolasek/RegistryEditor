// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Controls.Shared;

public sealed partial class CommandIcon : PreparedIcon
{
    public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
        nameof(Symbol), typeof(Symbol), typeof(CommandIcon),
        new PropertyMetadata(default(Symbol), (d, args) => ((CommandIcon)d).Glyph = SymbolGlyphs.Get((Symbol)args.NewValue)));

    public Symbol Symbol
    {
        get => (Symbol)this.GetValue(SymbolProperty);
        set => this.SetValue(SymbolProperty, value);
    }
}
