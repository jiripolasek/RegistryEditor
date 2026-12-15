// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit;
using System.Globalization;
using Microsoft.UI.Xaml;

namespace JPSoftworks.Notifications.WinUI;

internal static class NotificationText
{
    private static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Dismiss"] = AppStrings.NotificationDismiss,
        ["DismissNotification"] = AppStrings.NotificationDismissNotification,
        ["DefaultAction"] = AppStrings.NotificationDefaultAction,
        ["Progress"] = AppStrings.NotificationProgress,
        ["Busy"] = AppStrings.NotificationBusy,
        ["ExpandStack"] = AppStrings.NotificationExpandStack,
        ["ExpandStackFormat"] = AppStrings.NotificationExpandStackFormat,
        ["CollapseStackFormat"] = AppStrings.NotificationCollapseStackFormat,
        ["ExpandedStackHelp"] = AppStrings.NotificationExpandedStackHelp,
        ["CollapsedStackHelp"] = AppStrings.NotificationCollapsedStackHelp,
        ["DismissAll"] = AppStrings.NotificationDismissAll,
        ["HistoryTitleFormat"] = AppStrings.NotificationHistoryTitleFormat,
        ["HistoryOmittedFormat"] = AppStrings.NotificationHistoryOmittedFormat,
        ["HistoryActive"] = AppStrings.NotificationHistoryActive,
        ["HistoryClosed"] = AppStrings.NotificationHistoryClosed,
        ["HistoryItemFormat"] = AppStrings.NotificationHistoryItemFormat,
        ["NotificationNameFormat"] = AppStrings.NotificationNameFormat,
        ["ProgressFormat"] = AppStrings.NotificationProgressFormat,
        ["ProgressWithMessageFormat"] = AppStrings.NotificationProgressWithMessageFormat,
        ["SeverityNeutral"] = "",
        ["SeverityInformation"] = AppStrings.NotificationSeverityInformation,
        ["SeveritySuccess"] = AppStrings.NotificationSeveritySuccess,
        ["SeverityWarning"] = AppStrings.NotificationSeverityWarning,
        ["SeverityError"] = AppStrings.NotificationSeverityError,
    };

    internal static string Get(ResourceDictionary? strings, string key)
    {
        return strings is not null && strings.TryGetValue(key, out var value) && value is string text ? text : Defaults[key];
    }

    internal static string Format(ResourceDictionary? strings, string key, params object[] arguments)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, Get(strings, key), arguments);
        }
        catch (FormatException)
        {
            return string.Format(CultureInfo.CurrentCulture, Defaults[key], arguments);
        }
    }

    internal static string Name(ResourceDictionary? strings, Notification content)
    {
        var key = content.Severity switch
        {
            NotificationSeverity.Neutral => "SeverityNeutral",
            NotificationSeverity.Information => "SeverityInformation",
            NotificationSeverity.Success => "SeveritySuccess",
            NotificationSeverity.Warning => "SeverityWarning",
            NotificationSeverity.Error => "SeverityError",
            _ => throw new ArgumentOutOfRangeException(nameof(content))
        };
        var severity = Get(strings, key);
        return severity.Length == 0 ? content.Title : Format(strings, "NotificationNameFormat", severity, content.Title);
    }
}
