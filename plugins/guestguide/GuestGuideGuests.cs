using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// A guest's personal link (docs/guestguide-plugin.md §18): who (the name the guest is greeted with — "Anna", "Familie Muster"; column <c>first_name</c>), which
/// unit, when, in which language — the arrival time the guest told, and when the GUEST first and last opened it (0.6; an admin's look never counts).
/// <see cref="NameSet"/>: the host (back office or an operation) wrote the name — a direct booking's next ask leaves it alone; before that the booking's
/// corrected name still comes through.
/// </summary>
public sealed record GuestLink(long Id, string Name, long UnitId, DateOnly Arrival, DateOnly Departure, string Locale, string ArrivalTime, string Source,
    string Ref, bool Checkin, DateTime? Created, bool Revoked, DateTime? OpenedFirst = null, DateTime? OpenedLast = null, bool NameSet = false,
    string Access = "", string WifiName = "", string WifiPass = "")
{
    /// <summary>0.8: this guest has a way in or a Wi-Fi of their own (a door code per stay) — it stands in for the unit's.</summary>
    public bool HasOwnSecrets => Access.Length > 0 || WifiName.Length > 0 || WifiPass.Length > 0;

    /// <summary>Came from another plugin (a direct booking), not typed in the back office.</summary>
    public bool FromBooking => Ref.Length > 0;
}

/// <summary>
/// Personal guest links: <c>/guide/g/{token}</c> greets the guest by name and leads them through their arrival step by step (<see cref="GuidePublic"/>'s
/// onboarding). The token is 192 random bits and only its SHA-256 is stored — a copy of the database opens no link. A link ends N days after departure
/// (setting <c>linkDays</c>) and a daily job deletes it then; the secrets (Wi-Fi password, the way in) show only from the day before arrival to the day
/// of departure. Two ways to a link: the back office (portal guests, a site without the booking plugin) and the event <c>lodging.guide_link</c>, which
/// the booking plugin asks for its direct bookings — neither plugin knows the other.
/// </summary>
public static class GuideGuests
{
    public const string TGuests = "guests", TKeys = "guest_keys";
    public const string LinkEvent = "lodging.guide_link", CheckinEvent = "lodging.checkin", StayEvent = "lodging.stay";
    public const string Segment = "g";
    /// <summary>
    /// The address an ADMIN previews a guest's page under (<c>/guide/g/vorschau</c>): never a token (<see cref="LooksLikeToken"/> needs 20 characters), so
    /// for anybody else it is an unknown link like any other.
    /// </summary>
    public const string PreviewToken = "vorschau";
    /// <summary>The cookie a visit of the personal link leaves, so the whole guide (Wi-Fi on the unit's page too) knows the guest during the stay.</summary>
    public const string Cookie = "guest";
    public const string DaysKey = "linkDays";
    public const int DefaultDays = 14, MaxNights = 120, MaxKeysPerGuest = 12;

    public static void Declare(IDataBuilder b)
    {
        b.Table(TGuests, t => t.Text("first_name", required: true, def: "").Int("unit_id", required: true, def: "0").Text("arrival", required: true, def: "")
            .Text("departure", required: true, def: "").Text("locale").Text("arrival_time").Timestamp("arrival_time_at").Text("source").Text("ref")
            .Bool("checkin", def: "0").Timestamp("created").Bool("revoked", def: "0").Index("ref").Index("unit_id")
            // 0.6: the hash of the new-link form's one-time value (a reload of the answer must not make a second link), when the GUEST opened the link,
            // whether the host wrote the name
            .Text("once").Timestamp("opened_first").Timestamp("opened_last").Bool("name_set", def: "0")
            // 0.8: the guest's own way in and Wi-Fi (a door code per stay) — empty = the unit's. Secrets like the unit's: shown only in the window
            .Text("access").Text("wifi_name").Text("wifi_pass"));
        b.Table(TKeys, t => t.Int("guest_id", required: true, def: "0").Text("hash", required: true, def: "").Timestamp("created").UniqueIndex("hash").Index("guest_id"));
    }

    // ---- pure rules ---------------------------------------------------------------------------------------------------

    /// <summary>The houses' day — Central European like the booking plugin's (Croatia, Spain, Germany): "the day before arrival" is a day there.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(Local(DateTime.UtcNow));

    /// <summary>A stored moment (UTC) as the back office reads it, in the houses' time: "12.07.2027, 18:30" / "12 Jul 2027, 18:30".</summary>
    public static string ShownTime(DateTime utc, string lang)
    {
        var local = Local(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return Shown(DateOnly.FromDateTime(local), lang) + ", " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static TimeZoneInfo? _zone;
    private static DateTime Local(DateTime utc)
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(utc, _zone ??= TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")); }
        catch (TimeZoneNotFoundException) { return utc.AddHours(1); }
    }

    /// <summary>How many days after departure a link keeps working (and is then deleted).</summary>
    public static int Days(IPluginContext ctx) =>
        int.TryParse(ctx.Settings.Get(DaysKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 0, 365) : DefaultDays;

    /// <summary>The link opens at all: not revoked, not past its end.</summary>
    public static bool Valid(GuestLink g, DateOnly today, int days) => !g.Revoked && today <= Plus(g.Departure, days);

    /// <summary>A day plus <paramref name="n"/> days that never throws: a row from a restore or a typo near year 1 or 9999 must not break a page or the deletion job.</summary>
    public static DateOnly Plus(DateOnly d, int n) => DateOnly.FromDayNumber((int)Math.Clamp((long)d.DayNumber + n, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));

    /// <summary>How far a link's dates may lie: from a year back (a link made after the stay, for the review) to three years ahead.</summary>
    public static bool Plausible(DateOnly d, DateOnly today) => d >= Plus(today, -366) && d <= Plus(today, 3 * 366);

    /// <summary>The Wi-Fi password and the way in: from the day before arrival up to the day of departure — never weeks early, never after.</summary>
    public static bool SecretsOpen(GuestLink g, DateOnly today) => !g.Revoked && today >= Plus(g.Arrival, -1) && today <= g.Departure;

    /// <summary>The day the deletion job removes a link: the first day it is no longer valid.</summary>
    public static DateOnly DeleteFrom(GuestLink g, int days) => Plus(g.Departure, days + 1);

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>A token as this plugin makes them (32 URL-safe characters); anything else is not even looked up.</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: >= 20 and <= 64 } && token.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    public static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string DayText(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A date as guests read it — by hand: the image runs with invariant globalization, where every culture would format the same.</summary>
    public static string Shown(DateOnly d, string locale) => (locale ?? "").Split('-')[0] switch
    {
        "en" => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
        "nl" => d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
        "es" or "it" or "fr" => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        _ => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
    };

    /// <summary>An arrival time as a guest may tell it: "HH:mm" between 00:00 and 23:59, anything else is refused.</summary>
    public static string? Time(string? text) =>
        TimeOnly.TryParseExact((text ?? "").Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : null;

    /// <summary>The longest name a link keeps ("Familie Muster-Schneiderhahn" fits; a whole address does not).</summary>
    public const int NameMax = 60;

    /// <summary>The name as the host typed it — "Anna", "Familie Muster", "Anna & Ben": one line, single spaces, at most <see cref="NameMax"/> characters.</summary>
    public static string GuestName(string? name) => Line(string.Join(' ', Line(name, 4 * NameMax).Split(' ', StringSplitOptions.RemoveEmptyEntries)), NameMax);

    /// <summary>
    /// How a booking's guest name greets: the first name ("Dr. Anna Muster" → "Anna") — but a family stays a family ("Familie Müller", "Fam. Müller") and a
    /// name with only titles before it keeps them ("Herr Müller", "Mr Smith"): "Willkommen, Familie!" or "Willkommen, Müller!" greet nobody.
    /// </summary>
    public static string FirstName(string? name)
    {
        var words = Line(name, 4 * NameMax).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "";
        if (Families.Contains(words[0].TrimEnd('.'))) return GuestName(string.Join(' ', words));
        var rest = words.Where(w => !IsTitle(w)).ToList();
        if (rest.Count == 0) return GuestName(words[0]);
        // only the family name is left after the titles: greet with them ("Herr Dr. Müller")
        if (rest.Count == 1 && IsTitle(words[0])) return GuestName(string.Join(' ', words.TakeWhile(w => w != rest[0]).Append(rest[0])));
        return GuestName(rest[0]);
    }

    private static bool IsTitle(string w) => w.EndsWith('.') || Titles.Contains(w);
    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase) { "Herr", "Frau", "Mr", "Mrs", "Ms", "Dr", "Prof", "Gospodin", "Gospođa", "Sig", "Mme", "M" };
    private static readonly HashSet<string> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        "Familie", "Fam", "Family", "Obitelj", "Rodina", "Familia", "Famiglia", "Famille", "Gezin", "Rodzina"
    };

    // ---- store ------------------------------------------------------------------------------------------------------

    public static GuestLink Of(DataRow r) => new(r.Id, r.Text("first_name"), r.Int("unit_id"), Day(r.Text("arrival")) ?? DateOnly.MinValue,
        Day(r.Text("departure")) ?? DateOnly.MinValue, r.Text("locale"), r.Text("arrival_time"), r.Text("source"), r.Text("ref"),
        !r.IsNull("checkin") && r.Bool("checkin"), r.Timestamp("created"), !r.IsNull("revoked") && r.Bool("revoked"),
        r.Timestamp("opened_first"), r.Timestamp("opened_last"), !r.IsNull("name_set") && r.Bool("name_set"),
        r.Text("access"), r.Text("wifi_name"), r.Text("wifi_pass"));

    /// <summary>The guest's own secret fields (0.8), in the names <see cref="SaveAsync"/> takes.</summary>
    public static readonly string[] SecretFields = { "access", "wifi_name", "wifi_pass" };
    public const int AccessMax = 2000, WifiMax = 100;

    /// <summary>
    /// The unit as THIS guest sees it (0.8): a field the host filled in on the guest's link stands in for the unit's, an empty one leaves the unit's.
    /// Only for the guest's own unit — another unit, or no guest, is the unit as it is. Whether the secrets SHOW is still the window's and the key's
    /// business (<see cref="GuideAccess.Unlocked"/>); this only says WHICH secrets.
    /// </summary>
    public static Unit ForGuest(Unit unit, GuestLink? g) =>
        g is null || g.UnitId != unit.Id || !g.HasOwnSecrets ? unit : unit with
        {
            Access = g.Access.Length > 0 ? g.Access : unit.Access,
            WifiName = g.WifiName.Length > 0 ? g.WifiName : unit.WifiName,
            WifiPass = g.WifiPass.Length > 0 ? g.WifiPass : unit.WifiPass
        };

    public static async Task<IReadOnlyList<GuestLink>> AllAsync(IPluginData data, CancellationToken ct = default) =>
        (await data.Table(TGuests).QueryAsync(DataQuery.Everything, ct)).Select(Of).OrderBy(g => g.Arrival).ThenBy(g => g.Id).ToList();

    public static async Task<GuestLink?> GetAsync(IPluginData data, long id, CancellationToken ct = default) =>
        id > 0 && await data.Table(TGuests).GetAsync(id, ct) is { } r ? Of(r) : null;

    /// <summary>The link a token belongs to (only by its hash), or null.</summary>
    public static async Task<GuestLink?> FindAsync(IPluginData data, string? token, CancellationToken ct = default)
    {
        if (!LooksLikeToken(token)) return null;
        var key = await data.Table(TKeys).FindAsync(DataQuery.Everything.Eq("hash", Hash(token!)), ct);
        return key is null ? null : await GetAsync(data, key.Int("guest_id"), ct);
    }

    /// <summary>
    /// A fresh token for a link (only its hash is stored). Earlier ones keep working — every mail of a booking carries its own — up to the newest
    /// <see cref="MaxKeysPerGuest"/>; <paramref name="replace"/> ends all earlier ones first ("Neu erzeugen" in the back office).
    /// </summary>
    public static async Task<string> MintAsync(IPluginData data, long guestId, bool replace, CancellationToken ct = default)
    {
        var keys = data.Table(TKeys);
        if (replace) await keys.DeleteWhereAsync(DataQuery.Everything.Eq("guest_id", guestId), ct);
        var token = NewToken();
        await keys.InsertAsync(new Dictionary<string, object?> { ["guest_id"] = guestId, ["hash"] = Hash(token), ["created"] = DateTime.UtcNow }, ct);
        var all = (await keys.QueryAsync(DataQuery.Everything.Eq("guest_id", guestId), ct)).OrderByDescending(k => k.Id).ToList();
        foreach (var old in all.Skip(MaxKeysPerGuest)) await keys.DeleteAsync(old.Id, ct);
        return token;
    }

    public sealed record Saved(GuestLink? Link, string? Error);

    /// <summary>The new-link form's one-time value: 128 random bits, hex. Only its hash is kept on the link it made.</summary>
    public static string NewOnce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>A posted one-time value as this plugin makes them (32 hex characters), else "" — anything else is not looked up.</summary>
    public static string Once(string? posted)
    {
        var v = (posted ?? "").Trim();
        return v.Length == 32 && v.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? v : "";
    }

    /// <summary>The link a one-time value already made (the same form posted again: a reload, the browser's "send again?"), or null.</summary>
    public static async Task<GuestLink?> ByOnceAsync(IPluginData data, string once, CancellationToken ct = default) =>
        Once(once) is { Length: > 0 } v && await data.Table(TGuests).FindAsync(DataQuery.Everything.Eq("once", Hash(v)), ct) is { } r ? Of(r) : null;

    /// <summary>
    /// A GUEST opened the link (never an admin's look, never the preview): the first time is kept, the last one at most once an hour — not a write on
    /// every view.
    /// </summary>
    /// <summary>The option that records when 0.6 began stamping visits: a link made before it has no stamp although its guest may have opened it.</summary>
    public const string OpenedSinceOption = "opened.since";

    /// <summary>Whether the host can tell that the guest opened the link: yes (a stamp, or an arrival time the guest told), not yet, or unknown (made before stamping).</summary>
    public static bool? Opened(GuestLink g, DateTime? since) =>
        g.OpenedFirst is not null || g.ArrivalTime.Length > 0 ? true
        : since is { } s && (g.Created is not { } c || DateTime.SpecifyKind(c, DateTimeKind.Utc) < s) ? null : false;

    /// <summary>
    /// A request a PERSON made in a browser — not a link preview (WhatsApp, Telegram, iMessage … fetch the page as soon as the link is pasted or sent, on
    /// the host's device too) or a portal's link scanner. A browser that sends Sec-Fetch-* must say it navigates to a document; older ones send none, so
    /// the user agent decides then.
    /// </summary>
    public static bool ByPerson(RequestData r)
    {
        var mode = r.Header("Sec-Fetch-Mode");
        if (mode.Length > 0 && mode != "navigate") return false;
        var dest = r.Header("Sec-Fetch-Dest");
        if (dest.Length > 0 && dest != "document") return false;
        var ua = r.Header("User-Agent");
        if (ua.Length == 0) return false;
        foreach (var bot in PreviewAgents) if (ua.Contains(bot, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static readonly string[] PreviewAgents =
    {
        "WhatsApp", "facebookexternalhit", "Facebot", "TelegramBot", "Slackbot", "Twitterbot", "LinkedInBot", "Discordbot", "SkypeUriPreview", "Applebot",
        "Googlebot", "bingbot", "Viber", "Signal", "bot", "crawler", "spider", "preview", "curl", "wget", "python-requests", "HeadlessChrome"
    };

    public static async Task MarkOpenedAsync(IPluginData data, GuestLink g, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (g.OpenedFirst is null)
            await data.Table(TGuests).UpdateAsync(g.Id, new Dictionary<string, object?> { ["opened_first"] = now, ["opened_last"] = now }, ct);
        else if (g.OpenedLast is not { } last || now - DateTime.SpecifyKind(last, DateTimeKind.Utc) >= TimeSpan.FromHours(1))
            await data.Table(TGuests).UpdateAsync(g.Id, new Dictionary<string, object?> { ["opened_last"] = now }, ct);
    }

    /// <summary>
    /// Creates or changes a link from values by name (<c>first_name</c> = the guest's name as typed, <c>unit_id</c>, <c>arrival</c>, <c>departure</c>, <c>locale</c>); only the named
    /// fields change. The same checks for the back office, the operations and the booking plugin's event. <paramref name="nameSet"/>: null = the host wrote
    /// the values (a new or changed name counts as the host's), else as given (the booking's event: false; an undo: what was stored before).
    /// <paramref name="once"/>: the new-link form's one-time value, kept as its hash on a new link.
    /// </summary>
    public static async Task<Saved> SaveAsync(IPluginContext ctx, long id, IReadOnlyDictionary<string, string> values, CancellationToken ct, string source = "", string reference = "",
        bool? checkin = null, bool? nameSet = null, string once = "")
    {
        var table = ctx.Data.Table(TGuests);
        var existing = id > 0 ? await GetAsync(ctx.Data, id, ct) : null;
        if (id > 0 && existing is null) return new Saved(null, ctx.T("guestguide.err.noGuest"));
        string V(string k, string current) => values.TryGetValue(k, out var v) ? v : current;

        var name = GuestName(V("first_name", existing?.Name ?? ""));
        if (name.Length == 0) return new Saved(null, ctx.T("guestguide.err.guestName"));
        var unitId = long.TryParse(V("unit_id", existing is null ? "0" : I(existing.UnitId)), NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? u : 0;
        if (await new GuideStore(ctx.Data).UnitAsync(unitId, ct) is null) return new Saved(null, ctx.T("guestguide.err.guestUnit"));
        var arrival = Day(V("arrival", existing is null ? "" : DayText(existing.Arrival)));
        var departure = Day(V("departure", existing is null ? "" : DayText(existing.Departure)));
        if (arrival is null || departure is null || departure <= arrival || departure.Value.DayNumber - arrival.Value.DayNumber > MaxNights
            || !Plausible(arrival.Value, Today) || !Plausible(departure.Value, Today))
            return new Saved(null, ctx.T("guestguide.err.guestDates", MaxNights));
        var locale = V("locale", existing?.Locale ?? "").Trim();
        // only a language the guide is offered in (Gästemappe → Sprachen): the link and its WhatsApp text speak it
        if (!(await GuideChoices.LanguagesAsync(ctx, ct)).Contains(locale)) locale = GuideView.DefaultLocale(ctx);

        var row = new Dictionary<string, object?>
        {
            ["first_name"] = name, ["unit_id"] = unitId, ["arrival"] = DayText(arrival.Value), ["departure"] = DayText(departure.Value), ["locale"] = locale
        };
        // 0.8: the guest's own way in and Wi-Fi — only the named ones change, "" clears (the unit's apply again)
        foreach (var f in SecretFields)
            if (values.TryGetValue(f, out var sv)) row[f] = f == "access" ? Clip(sv, AccessMax) : Line(sv, WifiMax);
        if (checkin is not null) row["checkin"] = checkin.Value ? 1L : 0L;
        if (nameSet is { } set) row["name_set"] = set ? 1L : 0L;
        else if (values.ContainsKey("first_name") && (existing is null || existing.Name != name)) row["name_set"] = 1L;
        if (existing is null)
        {
            if (Once(once) is { Length: > 0 } o) row["once"] = Hash(o);
            row["source"] = Line(source, 40);
            row["ref"] = Line(reference, 80);
            row["created"] = DateTime.UtcNow;
            row["revoked"] = 0L;
            row.TryAdd("checkin", 0L);
            row.TryAdd("name_set", 0L);
            var newId = await table.InsertAsync(row, ct);
            await GuideFields.SetAsync(ctx.Data, GuideFields.OwnerGuest, newId, values, ct);
            return new Saved(await GetAsync(ctx.Data, newId, ct), null);
        }
        await table.UpdateAsync(existing.Id, row, ct);
        await GuideFields.SetAsync(ctx.Data, GuideFields.OwnerGuest, existing.Id, values, ct);     // 0.9: only the fields named among the values
        return new Saved(await GetAsync(ctx.Data, existing.Id, ct), null);
    }

    public static async Task SetRevokedAsync(IPluginData data, long id, bool revoked, CancellationToken ct = default)
    {
        // the tokens stay: a revoked link simply does not open (Valid), and taking the revocation back (undo) opens the same link again. The back office's
        // "new link" replaces them — that is the way when the old message is in the wrong hands.
        await data.Table(TGuests).UpdateAsync(id, new Dictionary<string, object?> { ["revoked"] = revoked ? 1L : 0L }, ct);
    }

    public static async Task DeleteAsync(IPluginData data, long id, CancellationToken ct = default)
    {
        await data.Table(TKeys).DeleteWhereAsync(DataQuery.Everything.Eq("guest_id", id), ct);
        await GuideFields.DeleteOwnerAsync(data, GuideFields.OwnerGuest, id, ct);
        await data.Table(TGuests).DeleteAsync(id, ct);
    }

    public static Task SetArrivalTimeAsync(IPluginData data, long id, string time, CancellationToken ct = default) =>
        data.Table(TGuests).UpdateAsync(id, new Dictionary<string, object?> { ["arrival_time"] = time, ["arrival_time_at"] = DateTime.UtcNow }, ct);

    /// <summary>The daily job: every link past its end is deleted with its tokens (names and dates are not kept longer than they are useful).</summary>
    public static async Task<int> PurgeAsync(IPluginContext ctx, CancellationToken ct)
    {
        var today = Today;
        var days = Days(ctx);
        var gone = 0;
        foreach (var g in await AllAsync(ctx.Data, ct))
        {
            try { if (today >= DeleteFrom(g, days)) { await DeleteAsync(ctx.Data, g.Id, ct); gone++; } }
            catch (Exception ex) when (ex is not OperationCanceledException) { ctx.Log("Gästelink " + g.Id + " nicht gelöscht: " + ex.Message); }
        }
        // tokens of a link that no longer exists (a restore of an older backup, a crash between the two deletes)
        var ids = (await AllAsync(ctx.Data, ct)).Select(g => g.Id).ToHashSet();
        foreach (var k in await ctx.Data.Table(TKeys).QueryAsync(DataQuery.Everything, ct))
            if (!ids.Contains(k.Int("guest_id"))) await ctx.Data.Table(TKeys).DeleteAsync(k.Id, ct);
        foreach (var owner in (await GuideFields.AllValuesAsync(ctx.Data, GuideFields.OwnerGuest, ct)).Keys.Where(x => !ids.Contains(x)))
            await GuideFields.DeleteOwnerAsync(ctx.Data, GuideFields.OwnerGuest, owner, ct);
        return gone;
    }

    // ---- addresses ----------------------------------------------------------------------------------------------------

    /// <summary>The link's path on this site, in the guest's language (<c>/en/guide/g/…</c>).</summary>
    public static string LocalPath(IPluginContext ctx, string token, string locale) => GuidePublic.Url(ctx, Segment + "/" + token, null, locale);

    /// <summary>
    /// The full address for a message or a mail: on the guide's own domain when one is set (<c>https://guide.villa.eu/g/…</c>, with the language prefix the
    /// domain routing understands), else the site's address.
    /// </summary>
    public static string Url(IPluginContext ctx, string token, string locale)
    {
        var own = (ctx.Settings.Get(GuidePrint.GuestUrlKey) ?? "").Trim().TrimEnd('/');
        // https only: the token is in the address, a plain-http one would travel readable through every network on the way
        if (Uri.TryCreate(own, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Query.Length == 0)
        {
            // a guest address that still ends in /guide (the site itself) takes the prefix before /guide; a domain of its own takes it in front
            if (own.EndsWith(GuidePublic.Root, StringComparison.Ordinal)) return own[..^GuidePublic.Root.Length] + GuidePublic.Prefix(ctx, locale) + GuidePublic.Root + "/" + Segment + "/" + token;
            return own + GuidePublic.Prefix(ctx, locale) + "/" + Segment + "/" + token;
        }
        return ctx.Site.Origin.TrimEnd('/') + LocalPath(ctx, token, locale);
    }

    /// <summary>The text of the WhatsApp message, in the guest's language.</summary>
    public static string Message(GuestLink g, string unitName, string url) =>
        string.Format(CultureInfo.InvariantCulture, GuideStrings.Text(g.Locale, "guestguide.guest.message"), g.Name, unitName, url);

    /// <summary>The "share on WhatsApp" address: no number, the guest picks the chat (the host has the guest's number in WhatsApp, not here).</summary>
    public static string WhatsappShare(string message) => "https://wa.me/?text=" + Uri.EscapeDataString(message);

    // ---- the booking plugin (and any other) asks for a link -----------------------------------------------------------

    /// <summary>
    /// <c>lodging.guide_link</c> {source, unit, ref, name, arrival, departure, locale, checkin, mint} → with <c>mint</c>: {url, path, expires} — a fresh token for
    /// the stay <c>ref</c> (created on the first ask, brought up to date after that: dates move, a guest changes the unit); without: {available} — whether
    /// the guide has the unit at all (the other plugin decides whether to show its button). Null when the unit is not here, the link was revoked or ended.
    /// </summary>
    public static async Task<JsonNode?> LinkEventAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        if (payload is not JsonObject p) return null;
        string S(string k, int max) => Line(p[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "", max);
        bool B(string k) => p[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var source = Slug(S("source", 40));
        var unitKey = Slug(S("unit", 80));
        if (unitKey.Length == 0) return null;
        if (await UnitForAsync(ctx, source, unitKey, ct) is not { } unit) return null;
        var reference = S("ref", 80);
        var existing = reference.Length < 3 ? null : (await ctx.Data.Table(TGuests).QueryAsync(DataQuery.Everything.Eq("ref", reference), ct)).Select(Of).FirstOrDefault();
        if (existing is { Revoked: true }) return null;                                       // revoked (or deleted by hand) here: never brought back by the other plugin
        if (!B("mint")) return new JsonObject { ["available"] = true };
        if (reference.Length < 3) return null;
        var values = new Dictionary<string, string>
        {
            ["first_name"] = FirstName(S("name", 120)), ["unit_id"] = I(unit.Id), ["arrival"] = S("arrival", 10), ["departure"] = S("departure", 10), ["locale"] = S("locale", 10)
        };
        // a name the HOST wrote stays: "Anna" made into "Familie Muster" must not be undone by the next mail — until then the booking's name comes through
        // (a typo corrected in the booking reaches the guide)
        if (existing is { NameSet: true } || existing is not null && values["first_name"].Length == 0) values.Remove("first_name");
        // the flag stays as it is when the host's name is kept (null + no name = untouched); a name from the booking is never the host's
        var saved = await SaveAsync(ctx, existing?.Id ?? 0, values, ct, source, reference, B("checkin"), nameSet: existing is { NameSet: true } ? null : false);
        if (saved.Link is not { } g || !Valid(g, Today, Days(ctx))) return null;
        var token = await MintAsync(ctx.Data, g.Id, false, ct);
        return new JsonObject
        {
            ["url"] = Url(ctx, token, g.Locale), ["path"] = LocalPath(ctx, token, g.Locale), ["expires"] = DayText(Plus(g.Departure, Days(ctx)))
        };
    }

    /// <summary>
    /// The guide's unit for another plugin's unit: the one taken over from it (<c>source:key</c>). Only when the guide took over NO unit from that source
    /// (it was set up by hand) does the slug decide — never a hand-made unit that merely shares a slug with a stranger's.
    /// </summary>
    private static async Task<Unit?> UnitForAsync(IPluginContext ctx, string source, string unitKey, CancellationToken ct)
    {
        if (unitKey.Length == 0) return null;
        var units = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active).ToList();
        if (source.Length > 0 && units.FirstOrDefault(u => u.Source == source + ":" + unitKey) is { } taken) return taken;
        if (source.Length > 0 && units.Any(u => u.Source.StartsWith(source + ":", StringComparison.Ordinal))) return null;
        return units.FirstOrDefault(u => u.Slug == unitKey);
    }

    /// <summary>
    /// A link that came from another plugin's stay is checked against that stay on every use (<c>lodging.stay</c> {ref} → {status, source, unit, arrival,
    /// departure}): a stay that is no longer confirmed (cancelled, …) does not open its link — the door code must not reach a guest who no longer comes —
    /// and moved dates or another unit are taken over. No answer (the plugin switched off or removed) leaves the link as it is. Null = does not open.
    /// </summary>
    public static async Task<GuestLink?> FollowStayAsync(IPluginContext ctx, GuestLink g, CancellationToken ct)
    {
        if (!g.FromBooking) return g;
        foreach (var a in await ctx.Events.CollectAsync(StayEvent, new JsonObject { ["ref"] = g.Ref }, ct))
        {
            if (a is not JsonObject o) continue;
            string S(string k, int max) => Line(o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "", max);
            if (S("status", 20) != "confirmed") return null;
            var values = new Dictionary<string, string>();
            if (Day(S("arrival", 10)) is { } ar && ar != g.Arrival) values["arrival"] = DayText(ar);
            if (Day(S("departure", 10)) is { } de && de != g.Departure) values["departure"] = DayText(de);
            if (await UnitForAsync(ctx, Slug(S("source", 40)), Slug(S("unit", 80)), ct) is { } unit && unit.Id != g.UnitId) values["unit_id"] = I(unit.Id);
            if (values.Count == 0) return g;
            return (await SaveAsync(ctx, g.Id, values, ct)).Link ?? g;
        }
        return g;
    }

    /// <summary>What the stay's own plugin says about its online check-in: available (still possible), done; with <paramref name="mint"/> also a local path to it.</summary>
    public static async Task<(bool Available, bool Done, string Path)> CheckinAsync(IPluginContext ctx, GuestLink g, bool mint, CancellationToken ct)
    {
        if (!g.Checkin || g.Ref.Length == 0) return (false, false, "");
        foreach (var a in await ctx.Events.CollectAsync(CheckinEvent, new JsonObject { ["ref"] = g.Ref, ["mint"] = mint }, ct))
        {
            if (a is not JsonObject o) continue;
            bool B(string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
            var path = o["path"] is JsonValue pv && pv.TryGetValue<string>(out var ps) && ps.StartsWith('/') && !ps.StartsWith("//", StringComparison.Ordinal) ? ps : "";
            return (B("available"), B("done"), path);
        }
        return (false, false, "");
    }
}
