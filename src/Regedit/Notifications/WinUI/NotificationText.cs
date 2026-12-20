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
        ["Dismiss"] = AppStrings.Notification_Dismiss,
        ["DismissNotification"] = AppStrings.Notification_DismissNotification,
        ["DefaultAction"] = AppStrings.Notification_DefaultAction,
        ["Progress"] = AppStrings.Notification_Progress,
        ["Busy"] = AppStrings.Notification_Busy,
        ["ExpandStack"] = AppStrings.Notification_ExpandStack,
        ["ExpandStackFormat"] = AppStrings.Notification_ExpandStackFormat,
        ["CollapseStackFormat"] = AppStrings.Notification_CollapseStackFormat,
        ["ExpandedStackHelp"] = AppStrings.Notification_ExpandedStackHelp,
        ["CollapsedStackHelp"] = AppStrings.Notification_CollapsedStackHelp,
        ["DismissAll"] = AppStrings.Notification_DismissAll,
        ["HistoryTitleFormat"] = AppStrings.NotificationHistory_TitleFormat,
        ["HistoryOmittedFormat"] = AppStrings.NotificationHistory_OmittedFormat,
        ["HistoryActive"] = AppStrings.NotificationHistory_Active,
        ["HistoryClosed"] = AppStrings.NotificationHistory_Closed,
        ["HistoryItemFormat"] = AppStrings.NotificationHistory_ItemFormat,
        ["NotificationNameFormat"] = AppStrings.Notification_NameFormat,
        ["ProgressFormat"] = AppStrings.Notification_ProgressFormat,
        ["ProgressWithMessageFormat"] = AppStrings.Notification_ProgressWithMessageFormat,
        ["SeverityNeutral"] = "",
        ["SeverityInformation"] = AppStrings.NotificationSeverity_Information,
        ["SeveritySuccess"] = AppStrings.NotificationSeverity_Success,
        ["SeverityWarning"] = AppStrings.NotificationSeverity_Warning,
        ["SeverityError"] = AppStrings.NotificationSeverity_Error,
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
