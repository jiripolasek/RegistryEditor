// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Xaml.Markup;

namespace JPSoftworks.Regedit.Resources;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class LocalizeExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    protected override object ProvideValue()
    {
        return AppStrings.ResourceManager.GetString(this.Key)
               ?? throw new InvalidOperationException($"Missing application string '{this.Key}'.");
    }
}
