// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace JPSoftworks.Regedit.Infrastructure.Input;

internal static class RegistryKeyboardShortcuts
{
    internal static bool IsWindowsDown => IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows);

    internal static bool IsAltGraphDown =>
        IsDown(VirtualKey.RightMenu) && IsDown(VirtualKey.LeftControl) && !IsDown(VirtualKey.RightControl);

    internal static ConsoleModifiers Modifiers =>
        (IsDown(VirtualKey.Control) ? ConsoleModifiers.Control : 0)
        | (IsDown(VirtualKey.Menu) ? ConsoleModifiers.Alt : 0)
        | (IsDown(VirtualKey.Shift) ? ConsoleModifiers.Shift : 0);

    internal static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    internal static bool IsPlainControl(XamlRoot root)
    {
        return Modifiers == ConsoleModifiers.Control && FocusManager.GetFocusedElement(root) is not (TextBox or RichEditBox or PasswordBox);
    }
}
