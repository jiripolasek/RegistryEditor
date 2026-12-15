// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Settings;

internal readonly record struct AgentChatShortcut(ConsoleKey Key, ConsoleModifiers Modifiers)
{
    private const ConsoleModifiers AllModifiers = ConsoleModifiers.Control | ConsoleModifiers.Alt | ConsoleModifiers.Shift;

    internal string? ValidationError()
    {
        var functionKey = this.Key is >= ConsoleKey.F1 and <= ConsoleKey.F24;
        var textKey = this.Key is (>= ConsoleKey.A and <= ConsoleKey.Z) or (>= ConsoleKey.D0 and <= ConsoleKey.D9);
        if ((this.Modifiers & ~AllModifiers) != 0 || !functionKey && (!textKey || !this.Modifiers.HasFlag(ConsoleModifiers.Control)))
        {
            return AppStrings.AgentChatShortcutUseFunctionKeyHoldCtrl;
        }

        // Keep existing Registry Editor, text-editing, and Windows commands reachable.
        var reserved = this.Modifiers switch
        {
            0 => this.Key is ConsoleKey.F1 or ConsoleKey.F2 or ConsoleKey.F3 or ConsoleKey.F4 or ConsoleKey.F5 or ConsoleKey.F6
                or ConsoleKey.F9 or ConsoleKey.F10,
            ConsoleModifiers.Control => this.Key is ConsoleKey.A or ConsoleKey.C or ConsoleKey.D or ConsoleKey.F or ConsoleKey.G
                or ConsoleKey.I or ConsoleKey.J or ConsoleKey.L or ConsoleKey.N or ConsoleKey.O or ConsoleKey.S or ConsoleKey.T
                or ConsoleKey.V or ConsoleKey.W or ConsoleKey.X or ConsoleKey.Y or ConsoleKey.Z or ConsoleKey.F4,
            ConsoleModifiers.Control | ConsoleModifiers.Shift => this.Key is ConsoleKey.B or ConsoleKey.C or ConsoleKey.F or ConsoleKey.H
                or ConsoleKey.O or ConsoleKey.P or ConsoleKey.S or ConsoleKey.T or ConsoleKey.V or ConsoleKey.Z,
            ConsoleModifiers.Control | ConsoleModifiers.Alt => this.Key == ConsoleKey.F,
            ConsoleModifiers.Alt or (ConsoleModifiers.Alt | ConsoleModifiers.Shift) => this.Key is ConsoleKey.F4 or ConsoleKey.F6,
            ConsoleModifiers.Shift => this.Key is ConsoleKey.F6 or ConsoleKey.F10,
            _ => false
        };
        return reserved ? string.Format(AppStrings.AgentChatShortcutAlreadyUseTryDifferentShortcutFormat, this) : null;
    }

    public override string ToString()
    {
        var key = this.Key is >= ConsoleKey.D0 and <= ConsoleKey.D9 ? ((char)this.Key).ToString() : this.Key.ToString();
        return (this.Modifiers.HasFlag(ConsoleModifiers.Control) ? "Ctrl+" : string.Empty)
               + (this.Modifiers.HasFlag(ConsoleModifiers.Alt) ? "Alt+" : string.Empty)
               + (this.Modifiers.HasFlag(ConsoleModifiers.Shift) ? "Shift+" : string.Empty)
               + key;
    }
}
