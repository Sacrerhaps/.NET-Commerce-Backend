namespace CommerceBackend.Web.Shared;

/// <summary>Dates are stored as UTC and converted to Turkey time in one place for display.</summary>
public static class Clock
{
    static readonly TimeZoneInfo Turkey = Find();

    static TimeZoneInfo Find()
    {
        foreach (var id in new[] { "Europe/Istanbul", "Turkey Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;
        return TimeZoneInfo.CreateCustomTimeZone("TRT", TimeSpan.FromHours(3), "Turkey", "Turkey");
    }

    public static DateTime TurkeyClock(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Turkey);

    /// <summary>UTC equivalent of a date and time typed in Turkey time (for storing dates received from forms).</summary>
    public static DateTime Utc(DateTime turkeyClock) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(turkeyClock, DateTimeKind.Unspecified), Turkey);
}
