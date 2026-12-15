// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.ObjectModel;

namespace JPSoftworks.Regedit.Core.Search;

public sealed record KeyModifiedFilter(TimeSpan? Within = null, DateOnly? From = null, DateOnly? Through = null)
{
    public static ReadOnlyCollection<TimeSpan> Presets { get; } = Array.AsReadOnly(
        new[] { TimeSpan.FromHours(1), TimeSpan.FromHours(24), TimeSpan.FromDays(7), TimeSpan.FromDays(30) });

    internal void Validate()
    {
        if (this.Within is { } within)
        {
            if (this.From is not null || this.Through is not null || !Presets.Contains(within))
            {
                throw new ArgumentException(CoreStrings.KeyModifiedFilterChooseKeyLastModifiedPreset);
            }

            return;
        }

        if (this.From is null && this.Through is null)
        {
            throw new ArgumentException(CoreStrings.KeyModifiedFilterEnterStartEndDateKey);
        }

        if (this.From > this.Through)
        {
            throw new ArgumentException(CoreStrings.KeyModifiedFilterStartDateMustBeBefore);
        }

        if (this.From is { Year: < 1601 } || this.Through is { Year: < 1601 })
        {
            throw new ArgumentException(CoreStrings.KeyModifiedFilterUseDates1601LaterKey);
        }
    }

    internal bool Matches(DateTimeOffset timestamp, DateTimeOffset now, TimeZoneInfo localZone)
    {
        if (this.Within is { } window)
        {
            return timestamp <= now && now - timestamp <= window;
        }

        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, localZone).DateTime);
        return (this.From is null || date >= this.From) && (this.Through is null || date <= this.Through);
    }
}
