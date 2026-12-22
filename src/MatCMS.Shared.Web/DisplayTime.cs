namespace MatCMS.Shared.Web;

/// <summary>
/// A stored (UTC) time as the back office shows it. The images set no time zone, so <c>ToLocalTime()</c> is a no-op in the
/// container and a page showed UTC as if it were the reader's time — on a developer's PC it looked right. German time, unless
/// the operator gives the container a <c>TZ</c> of its own. Deliberately not a <c>TZ</c> in the Dockerfile: that would also move
/// what plugins compute with the process's zone (a shop coupon's stored last day would read as the day after).
/// </summary>
public static class DisplayTime
{
    private static readonly TimeZoneInfo Zone = FindZone();

    /// <summary>A value read back from SQLite has no kind; every stored time is UTC, so it counts as that.</summary>
    public static DateTime ToDisplayTime(this DateTime time) => time.Kind == DateTimeKind.Local
        ? time
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time, DateTimeKind.Utc), Zone);

    public static DateTimeOffset ToDisplayTime(this DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Zone);

    private static TimeZoneInfo FindZone()
    {
        if (Environment.GetEnvironmentVariable("TZ") is { Length: > 0 }) return TimeZoneInfo.Local;
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }
}
