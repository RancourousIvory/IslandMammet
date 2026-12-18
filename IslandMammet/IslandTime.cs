using System;

namespace IslandMammet;

/// <summary>
/// Island Sanctuary runs on its own clock: each island day ("cycle") starts at 08:00 UTC,
/// and each island week ("season") starts Tuesday 08:00 UTC, the same as the weekly reset.
/// </summary>
public static class IslandTime
{
    private static readonly TimeSpan ResetHour = TimeSpan.FromHours(8);

    public static DateTime DayStart(DateTime utcNow)
    {
        var start = utcNow.Date + ResetHour;
        return utcNow >= start ? start : start.AddDays(-1);
    }

    public static DateTime NextDayStart(DateTime utcNow) => DayStart(utcNow).AddDays(1);

    public static DateTime WeekStart(DateTime utcNow)
    {
        var day = DayStart(utcNow);
        var sinceTuesday = ((int)day.DayOfWeek - (int)DayOfWeek.Tuesday + 7) % 7;
        return day.AddDays(-sinceTuesday);
    }

    public static DateTime NextWeekStart(DateTime utcNow) => WeekStart(utcNow).AddDays(7);

    /// <summary>1 = Tuesday's cycle ... 7 = Monday's cycle.</summary>
    public static int CycleNumber(DateTime utcNow) => (int)(DayStart(utcNow) - WeekStart(utcNow)).TotalDays + 1;

    public static string Until(DateTime utcNow, DateTime target)
    {
        var span = target - utcNow;
        if (span <= TimeSpan.Zero) return "now";
        return span.TotalHours >= 24
            ? $"{(int)span.TotalDays}d {span.Hours}h"
            : $"{(int)span.TotalHours}h {span.Minutes}m";
    }
}
