// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Core.Journal;

// Numeric identifiers are persisted in journal files.
public enum JournalOperation
{
    Unknown = 0, CreateKey = 1, RenameKey = 2, DeleteKey = 3, CopyKey = 4,
    CreateValue = 5, EditValue = 6, RenameValue = 7, DeleteValue = 8, Revert = 9, Activity = 10
}

internal static class JournalOperations
{
    internal const string RevertPrefix = "Revert: ";

    internal static string DisplayLabel(this JournalOperation operation, string original)
    {
        // Preserve the text written to disk, including names used by older journal readers.
        if (operation == JournalOperation.Activity)
        {
            return original switch
            {
                "Change permissions" => CoreStrings.JournalOperation_ChangePermissions,
                "Import registry file" => CoreStrings.JournalOperation_ImportRegistryFile,
                "Load hive" => CoreStrings.JournalOperation_LoadHive,
                "Unload hive" => CoreStrings.JournalOperation_UnloadHive,
                _ => original
            };
        }

        if (operation == JournalOperation.Revert && original.StartsWith(RevertPrefix, StringComparison.Ordinal))
        {
            var target = original[RevertPrefix.Length..];
            return string.Format(CoreStrings.JournalOperation_RevertOperation, FromLegacy(target).DisplayLabel(target));
        }

        // A journal can carry a custom description alongside a standard operation kind.
        if (FromLegacy(original) == JournalOperation.Unknown)
        {
            return original;
        }

        return operation switch
        {
            JournalOperation.CreateKey => CoreStrings.JournalOperation_CreateKey,
            JournalOperation.RenameKey => CoreStrings.JournalOperation_RenameKey,
            JournalOperation.DeleteKey => CoreStrings.JournalOperation_DeleteKey,
            JournalOperation.CopyKey => CoreStrings.JournalOperation_CopyKey,
            JournalOperation.CreateValue => CoreStrings.JournalOperation_CreateValue,
            JournalOperation.EditValue => CoreStrings.JournalOperation_EditValue,
            JournalOperation.RenameValue => CoreStrings.JournalOperation_RenameValue,
            JournalOperation.DeleteValue => CoreStrings.JournalOperation_DeleteValue,
            _ => original
        };
    }

    // Keep operation names stable for older readers of the journal.
    internal static string Label(this JournalOperation operation)
    {
        return operation switch
        {
            JournalOperation.CreateKey => "Create key",
            JournalOperation.RenameKey => "Rename key",
            JournalOperation.DeleteKey => "Delete key",
            JournalOperation.CopyKey => "Copy key",
            JournalOperation.CreateValue => "Create value",
            JournalOperation.EditValue => "Edit value",
            JournalOperation.RenameValue => "Rename value",
            JournalOperation.DeleteValue => "Delete value",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    internal static JournalOperation FromLegacy(string operation)
    {
        return operation switch
        {
            "Create key" => JournalOperation.CreateKey,
            "Rename key" => JournalOperation.RenameKey,
            "Delete key" => JournalOperation.DeleteKey,
            "Copy key" => JournalOperation.CopyKey,
            "Create value" => JournalOperation.CreateValue,
            "Edit value" => JournalOperation.EditValue,
            "Rename value" => JournalOperation.RenameValue,
            "Delete value" => JournalOperation.DeleteValue,
            _ => JournalOperation.Unknown
        };
    }
}
