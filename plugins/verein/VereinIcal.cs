using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MatCMS.Plugin.Verein;

/// <summary>
/// The club's dates as iCalendar feeds to subscribe to in a phone or Outlook calendar:
/// <c>/verein/termine.ics</c> — everybody, the PUBLIC events only;
/// <c>/verein/kalender/{token}.ics</c> — one member's own feed (a calendar app cannot sign in, so the secret link is the key): every event that is not
/// a draft, plus the meetings the person is invited to. A member can replace the link, which ends the old one.
/// Filters (1.18, the calendar view's types): <c>?art=</c> on the public feed (one kind of event), <c>?typ=termine|sitzungen</c> on a member's own.
/// Birthdays, anniversaries and names of members are in NO feed — a feed address is a link that gets passed on.
/// </summary>
public static class VereinIcal
{
    public const string PublicFeed = "/verein/termine.ics";
    public static string PersonalFeed(string token) => "/verein/kalender/" + token + ".ics";

    public static void Configure(IPluginBuilder b)
    {
        var read = new PublicRouteOptions { Methods = PluginMethod.Get, DefaultLanguageOnly = true };
        b.Route(PublicFeed, PublicAsync, read);
        b.Route("/verein/kalender/{token}", PersonalAsync, read);
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();

    private static async Task<PluginResult> PublicAsync(IPluginContext ctx, CancellationToken ct)
    {
        // ?art=Umzug: only one kind of event (a feed "Umzüge" next to the whole plan); public events only, never a birthday or a name of a member
        var kind = ctx.Request.Q("art").Trim();
        var events = (await new VereinStore(ctx.Data).EventsAsync(ct)).Where(e => !e.Draft && e.Public && (kind.Length == 0 || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase)));
        var name = ctx.T("verein.ical.public", VereinSettings.Club(ctx)) + (kind.Length > 0 ? " · " + V.Clip(kind, 60) : "");
        return Calendar(ctx, name, events, Array.Empty<Meeting>());
    }

    private static async Task<PluginResult> PersonalAsync(IPluginContext ctx, CancellationToken ct)
    {
        var token = ctx.Request.R("token");
        if (token.EndsWith(".ics", StringComparison.OrdinalIgnoreCase)) token = token[..^4];
        if (token.Length != 40 || !token.All(Uri.IsHexDigit)) return PluginResult.NotFound();
        var store = new VereinStore(ctx.Data);
        var p = (await store.PeopleAsync(ct)).FirstOrDefault(x => !x.Child && x.Active && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(x.CalToken), Encoding.ASCII.GetBytes(token)));
        // the site account must still be open: one switched off under Admin → Mitglieder is out of the member area, and out of its feed too
        if (p is null || !p.HasAccount || await ctx.Members.FindAsync(p.MemberId, ct) is not { IsActive: true }) return PluginResult.NotFound();
        var boardRoles = VereinSettings.BoardList(ctx);
        var board = p.Roles.Any(r => boardRoles.Contains(r, StringComparer.OrdinalIgnoreCase));
        // ?typ=termine / ?typ=sitzungen: one of the two only (the calendar view's filter); birthdays are never in a feed — a feed is a link that gets passed on
        var type = ctx.Request.Q("typ");
        var events = type == VereinCalendar.Meeting ? Enumerable.Empty<Event>() : (await store.EventsAsync(ct)).Where(e => !e.Draft);
        var meetings = type == VereinCalendar.Event ? Enumerable.Empty<Meeting>() : (await store.MeetingsAsync(ct)).Where(m => board || VereinStore.InAudience(p, m.Audience, boardRoles));
        return Calendar(ctx, ctx.T("verein.ical.mine", VereinSettings.Club(ctx)), events, meetings);
    }

    /// <summary>The calendar; with <paramref name="download"/> as a file to open (one event: "add to calendar"), else as a feed to subscribe to.</summary>
    internal static PluginResult Calendar(IPluginContext ctx, string name, IEnumerable<Event> events, IEnumerable<Meeting> meetings, string? download = null)
    {
        var origin = VereinMail.Origin(ctx);
        var host = new Uri(origin.Length > 0 ? origin : "https://localhost").Host;
        var sb = new StringBuilder();
        void L(string line) => sb.Append(Fold(line)).Append("\r\n");
        L("BEGIN:VCALENDAR"); L("VERSION:2.0"); L("PRODID:-//MatCMS//Verein//DE"); L("CALSCALE:GREGORIAN"); L("METHOD:PUBLISH");
        L("X-WR-CALNAME:" + Esc(name)); L("X-WR-TIMEZONE:Europe/Berlin"); L("REFRESH-INTERVAL;VALUE=DURATION:PT6H"); L("X-PUBLISHED-TTL:PT6H");
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        foreach (var e in events)
        {
            if (!V.TryParse(e.Starts, out var start, out var hasTime)) continue;
            L("BEGIN:VEVENT"); L("UID:event-" + e.Id + "@" + host); L("DTSTAMP:" + stamp);
            Times(L, start, hasTime, e.Ends, 2);
            L("SUMMARY:" + Esc(e.Title + (e.Cancelled ? ctx.T("verein.ical.cancelled") : "")));
            if (e.Place.Length > 0) L("LOCATION:" + Esc(e.Place));
            var desc = new List<string>();
            if (e.Description.Length > 0) desc.Add(e.Description);
            if (e.Meeting.Length > 0 && !e.Public) desc.Add(ctx.T("verein.ical.meetingPoint", e.Meeting));
            if (desc.Count > 0) L("DESCRIPTION:" + Esc(string.Join("\n\n", desc)));
            if (origin.Length > 0) L("URL:" + origin + (e.Public ? VereinEvents.PagePath(e.Id) : VereinPublic.Base + "/termine/" + e.Id));
            if (e.Cancelled) L("STATUS:CANCELLED");
            L("END:VEVENT");
        }
        foreach (var m in meetings)
        {
            if (!V.TryParse(m.Starts, out var start, out var hasTime)) continue;
            L("BEGIN:VEVENT"); L("UID:meeting-" + m.Id + "@" + host); L("DTSTAMP:" + stamp);
            Times(L, start, hasTime, "", 2);
            L("SUMMARY:" + Esc(m.Title + (m.Status == VereinStore.Cancelled ? ctx.T("verein.ical.cancelled") : "")));
            if (m.Place.Length > 0) L("LOCATION:" + Esc(m.Place));
            if (m.Agenda.Length > 0) L("DESCRIPTION:" + Esc(ctx.T("verein.ical.agenda") + "\n" + m.Agenda));
            if (origin.Length > 0) L("URL:" + origin + VereinPublic.Base + "/sitzungen/" + m.Id);
            if (m.Status == VereinStore.Cancelled) L("STATUS:CANCELLED");
            L("END:VEVENT");
        }
        L("END:VCALENDAR");
        return download is null
            ? PluginResult.Text(sb.ToString(), "text/calendar; charset=utf-8").WithHeader("Cache-Control", "private, max-age=900")
            : PluginResult.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/calendar; charset=utf-8", download);
    }

    /// <summary>A date with a time is written in UTC (no time-zone block needed); a date alone as an all-day entry.</summary>
    /// <remarks>The admin's date-and-time field stores a day picked without a time as "T00:00" — so 00:00 counts as "no time" at both ends: a start at
    /// 00:00 with such an end is an all-day entry through its last day (it used to end at midnight before the last day), and a timed start with a
    /// day-only end two or more days later runs through that day (it used to become two hours). A midnight end the next day stays midnight (a ball).</remarks>
    private static void Times(Action<string> L, DateTime start, bool hasTime, string ends, int defaultHours)
    {
        var endOk = V.TryParse(ends, out var en, out var endHasTime);
        var endIsDay = !endOk || !endHasTime || en.TimeOfDay == TimeSpan.Zero;
        if (!hasTime || (start.TimeOfDay == TimeSpan.Zero && endIsDay))
        {
            var endDay = endOk && en.Date >= start.Date ? en.Date.AddDays(1) : start.Date.AddDays(1);
            L("DTSTART;VALUE=DATE:" + start.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            L("DTEND;VALUE=DATE:" + endDay.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            return;
        }
        var s = Utc(start);
        var end = endOk && endIsDay && en.Date > start.Date.AddDays(1) ? Utc(en.Date.AddDays(1))
            : endOk && endHasTime && en > start ? Utc(en) : s.AddHours(defaultHours);
        L("DTSTART:" + s.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        L("DTEND:" + end.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>A typed local time in UTC. A time in the spring-forward gap (02:30 on the last Sunday of March) does not exist and made
    /// ConvertTimeToUtc throw — the whole feed answered 500; such a time is read an hour later, as a clock would show it.</summary>
    private static DateTime Utc(DateTime local)
    {
        var t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (V.Zone.IsInvalidTime(t)) t = t.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(t, V.Zone);
    }

    /// <summary>Text for a property value. Line breaks become "\n"; every other control character goes — a lone CR (from <c>?art=</c> of a
    /// passed-on link, say) would otherwise end the line and start a property of its own.</summary>
    private static string Esc(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").Replace("\r\n", "\n"))
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case ';': sb.Append("\\;"); break;
                case ',': sb.Append("\\,"); break;
                case '\n': sb.Append("\\n"); break;
                default: if (!char.IsControl(ch)) sb.Append(ch); break;
            }
        return sb.ToString();
    }

    /// <summary>Lines longer than 75 octets are folded (RFC 5545) — never inside a UTF-8 character, nor between the two halves of an emoji.</summary>
    private static string Fold(string line)
    {
        var bytes = Encoding.UTF8.GetByteCount(line);
        if (bytes <= 75) return line;
        var sb = new StringBuilder();
        var count = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var n = rune.Utf8SequenceLength;
            if (count + n > 74) { sb.Append("\r\n "); count = 1; }
            sb.Append(rune.ToString());
            count += n;
        }
        return sb.ToString();
    }
}
