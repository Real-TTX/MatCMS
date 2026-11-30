using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Booking;

/// <summary>A unit of this site sold through Rentlio: its unit type there, and the days this site closed there last.</summary>
public sealed record RentlioMap(long Id, long UnitId, long TypeId, string TypeName, long PropertyId, string PropertyName, IReadOnlySet<DateOnly> Closed,
    DateTime? PushedAt, string PushError);

/// <summary>A unit type of a Rentlio account (what this site maps a unit to).</summary>
public sealed record RentlioType(long PropertyId, string PropertyName, long TypeId, string TypeName, int MaxOccupancy);

/// <summary>What one run of the import did.</summary>
public sealed record RentlioPull(int Created, int Updated, int Cancelled, int Skipped, string Error);

/// <summary>
/// The connection to Rentlio (rentl.io), a channel manager with an open API — the way to Booking.com and Airbnb without being their partner (both have
/// closed their APIs to newcomers): Rentlio holds the portal connections, this site talks to Rentlio. Optional — without a key nothing here runs.
/// <list type="bullet">
/// <item>IN: a reservation in Rentlio (a portal's or one typed in there) becomes a REAL booking here — confirmed, with guest, persons and the portal's
/// price as its bill — not a bare block. Fast by webhook (<see cref="WebhookPath"/>), safe by a job that reads every reservation changed since the last
/// successful run. A change in Rentlio moves the nights, a cancellation frees them. Nothing a webhook carries is believed: it only names a reservation,
/// which this site then reads from Rentlio itself with its own key.</item>
/// <item>OUT: every night taken here (requests, bookings, blocks, portal calendars — with the whole-house rule and the buffer days) closes the mapped
/// unit type in Rentlio, which closes it on the portals within seconds instead of the hours an iCal round takes. Written as a STOP-SELL (<c>closed</c>),
/// never as stock: what Rentlio sold itself keeps its stock at 0 even before this site knows it, so this site can never open a night Rentlio sold. And
/// only days THIS site closed are ever opened again (<see cref="RentlioMap.Closed"/>) — a day the host closed in Rentlio stays closed.</item>
/// </list>
/// A stay that came from Rentlio is changed and cancelled THERE: the admin and the operations refuse to move it here (it would come back on the next run).
/// </summary>
public static class BookingRentlio
{
    public const string KeyKey = "rentlio.key", ReadOnlyKey = "rentlio.readOnly";
    public const string WebhookPath = "/buchung/rentlio/";
    public const string Source = "rentlio", RefPrefix = "rentlio:";
    public const string ApiBase = "https://api.rentl.io/v1/";
    /// <summary>How far ahead this site closes days in Rentlio (Rentlio takes three years, the portals look about two).</summary>
    public const int Days = 730;
    public const int MaxBytes = 4 * 1024 * 1024;
    private const string MetaToken = "rentlio.token", MetaPulled = "rentlio.pulled", MetaRun = "rentlio.lastrun", MetaError = "rentlio.error";

    /// <summary>The test seam: a handler in place of the real, address-checking one.</summary>
    public static Func<HttpMessageHandler>? HandlerFactory { get; set; }

    /// <summary>The address Rentlio is called at — the test may point it elsewhere; a real site always talks to api.rentl.io.</summary>
    public static string BaseUrl { get; set; } = ApiBase;

    // one import at a time: a webhook and the job (or two webhooks) must not both create the same reservation
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static void Declare(ISettingsBuilder s) => s
        .Add(new SettingSpec(KeyKey, "booking.rl.set.key", SettingKind.Secret) { Help = "booking.rl.set.keyHelp" })
        .Add(new SettingSpec(ReadOnlyKey, "booking.rl.set.readOnly", SettingKind.Bool) { Default = "0", Help = "booking.rl.set.readOnlyHelp" });

    public static void Configure(IPluginBuilder b)
    {
        // Rentlio's verification is a token in the body only (no signature) — the address carries a second secret of its own, and the content is never
        // believed anyway. Answers during maintenance too: a portal's booking must not wait for the site.
        b.Route(WebhookPath + "{token}", WebhookAsync, new PublicRouteOptions { Methods = PluginMethod.Post, Webhook = true, DuringMaintenance = true, PostsPerMinute = 120 });
        b.Job("rentlio-pull", JobSchedule.EveryInterval(TimeSpan.FromMinutes(10)), async (ctx, ct) =>
        {
            if (!Connected(ctx)) return;
            await PullAsync(ctx, ct);
            await PushAsync(ctx, ct);
        });
        // the push compares with what was sent last and calls Rentlio only for a difference — cheap enough to run often, and it catches every change of
        // nights that no page handed on at once (a portal's calendar read, a block, an expired request)
        b.Job("rentlio-push", JobSchedule.EveryInterval(TimeSpan.FromMinutes(2)), async (ctx, ct) => { if (Connected(ctx)) await PushAsync(ctx, ct); });
    }

    public static bool Connected(IPluginContext ctx) => (ctx.Settings.Get(KeyKey) ?? "").Trim().Length > 0;
    public static bool ReadOnly(IPluginContext ctx) => ctx.Settings.Get(ReadOnlyKey) is "1" or "true";

    /// <summary>A stay that came from Rentlio: it is changed and cancelled there, never here.</summary>
    public static bool IsExternal(Booking b) => b.Source == Source;

    // ---- the mapping --------------------------------------------------------------------------------------------

    private static RentlioMap M(DataRow r) => new(r.Id, r.Int("unit_id"), r.Int("type_id"), r.Text("type_name"), r.Int("property_id"), r.Text("property_name"),
        r.Text("closed").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(B.Day).OfType<DateOnly>().ToHashSet(), r.Timestamp("pushed_at"), r.Text("push_error"));

    public static async Task<List<RentlioMap>> MapAsync(IPluginData data, CancellationToken ct = default) =>
        (await data.Table(BookingStore.TRentlioMap).QueryAsync(DataQuery.Everything.OrderBy("unit_id"), ct)).Select(M).ToList();

    /// <summary>
    /// Maps a unit to a Rentlio unit type (null = no longer). A unit type serves one unit only (a stay there must land on ONE unit here). Unmapping opens
    /// in Rentlio the days this site had closed there; mapping closes what is taken here at once. Returns null, or why not (packed).
    /// </summary>
    public static async Task<string?> SetMapAsync(IPluginContext ctx, long unitId, long? typeId, CancellationToken ct)
    {
        var table = ctx.Data.Table(BookingStore.TRentlioMap);
        var current = (await MapAsync(ctx.Data, ct)).FirstOrDefault(m => m.UnitId == unitId);
        if (current?.TypeId == typeId) return null;
        RentlioType? type = null;
        if (typeId is { } tid)
        {
            if ((await MapAsync(ctx.Data, ct)).FirstOrDefault(m => m.TypeId == tid && m.UnitId != unitId) is { } other)
                return BookingStrings.Pack("booking.rl.err.typeTaken", (await new BookingStore(ctx.Data).UnitAsync(other.UnitId, ct))?.Name ?? "#" + other.UnitId);
            try { type = (await TypesAsync(ctx, ct)).FirstOrDefault(t => t.TypeId == tid); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return Error(e); }
            if (type is null) return BookingStrings.Pack("booking.rl.err.noType", tid);
        }
        string? warning = null;
        if (current is not null)
        {
            // what this site closed there opens again — else the unit stays shut on every portal after it is unmapped here
            if (current.Closed.Any(d => d >= B.Today) && !ReadOnly(ctx))
                try
                {
                    using var c = Client(ctx);
                    await WriteDaysAsync(c, current.TypeId, current.Closed.Where(d => d >= B.Today).ToDictionary(d => d, _ => false), ct);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { warning = BookingStrings.Pack("booking.rl.err.notReopened", Shown(e)); }
            await table.DeleteAsync(current.Id, ct);
        }
        if (type is not null)
        {
            await table.InsertAsync(new Dictionary<string, object?>
            {
                ["unit_id"] = unitId, ["type_id"] = type.TypeId, ["type_name"] = B.Clip(type.TypeName, 200), ["property_id"] = type.PropertyId,
                ["property_name"] = B.Clip(type.PropertyName, 200), ["closed"] = "", ["created"] = DateTime.UtcNow
            }, ct);
            await PushAsync(ctx, ct);
        }
        return warning;
    }

    // ---- talking to Rentlio -------------------------------------------------------------------------------------

    private static HttpClient Client(IPluginContext ctx)
    {
        var key = (ctx.Settings.Get(KeyKey) ?? "").Trim();
        if (key.Length == 0) throw new HttpRequestException(BookingStrings.Pack("booking.rl.err.noKey"));
        // the address is fixed (api.rentl.io), still it goes through the same wall as every other call of the plugin
        var client = new HttpClient(HandlerFactory?.Invoke() ?? BookingNet.Handler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20), BaseAddress = BookingNet.Check(BaseUrl) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("ApiKey", key);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MatCMS-Buchungen/1.0");
        return client;
    }

    private static async Task<JsonNode?> SendAsync(HttpClient c, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        var bytes = await BookingNet.ReadAsync(res, MaxBytes, "booking.rl.err.tooBig", ct);
        JsonNode? json = null;
        try { json = bytes.Length == 0 ? null : JsonNode.Parse(bytes); } catch { /* not JSON — said below */ }
        if (res.IsSuccessStatusCode) return json;
        // Rentlio's errors: {"message": …} or {"code": 400, "errors": {"field": "…"}}
        var why = json?["message"] is JsonValue m && m.TryGetValue<string>(out var msg) ? msg
            : json?["errors"] is JsonObject errs ? string.Join("; ", errs.Select(e => e.Key + ": " + e.Value)) : res.ReasonPhrase ?? "";
        throw new HttpRequestException((int)res.StatusCode switch
        {
            401 or 403 => BookingStrings.Pack("booking.rl.err.keyRefused"),
            429 => BookingStrings.Pack("booking.rl.err.rate"),
            _ => BookingStrings.Pack("booking.net.status", (int)res.StatusCode + (why.Length > 0 ? ": " + B.Clip(why, 200) : ""))
        });
    }

    /// <summary>Every item of a listing, page by page (Rentlio: <c>{data:[…], perPage, total}</c>; at most 100 pages — a guard, not a limit anybody meets).</summary>
    private static async Task<List<JsonObject>> ListAsync(HttpClient c, string path, CancellationToken ct)
    {
        var all = new List<JsonObject>();
        for (var page = 1; page <= 100; page++)
        {
            var answer = await SendAsync(c, HttpMethod.Get, path + (path.Contains('?') ? "&" : "?") + "page=" + page, null, ct);
            var items = (answer as JsonArray ?? answer?["data"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
            all.AddRange(items);
            var total = L(answer as JsonObject, "total");
            if (items.Count == 0 || answer is JsonArray || (total > 0 && all.Count >= total)) break;
        }
        return all;
    }

    /// <summary>Whether the key works: the number of properties the account has, or why not (packed).</summary>
    public static async Task<(int Properties, string? Error)> ProbeAsync(IPluginContext ctx, CancellationToken ct)
    {
        try
        {
            using var c = Client(ctx);
            return ((await ListAsync(c, "properties", ct)).Count, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return (0, Error(e)); }
    }

    /// <summary>The unit types of the account (all its properties) — what a unit can be mapped to.</summary>
    public static async Task<List<RentlioType>> TypesAsync(IPluginContext ctx, CancellationToken ct)
    {
        using var c = Client(ctx);
        var list = new List<RentlioType>();
        foreach (var p in await ListAsync(c, "properties", ct))
            foreach (var t in await ListAsync(c, "properties/" + L(p, "id") + "/unit-types", ct))
                list.Add(new RentlioType(L(p, "id"), S(p, "name"), L(t, "id"), S(t, "name"), (int)L(t, "maxOccupancy")));
        return list;
    }

    /// <summary>Unit → unit type of some properties: a reservation names the unit, the mapping is by unit type.</summary>
    private static async Task<Dictionary<long, long>> UnitTypesAsync(HttpClient c, IEnumerable<long> properties, CancellationToken ct)
    {
        var map = new Dictionary<long, long>();
        foreach (var p in properties.Where(p => p > 0).Distinct())
            foreach (var u in await ListAsync(c, "properties/" + p + "/units", ct))
                map[L(u, "id")] = L(u, "unitTypesId");
        return map;
    }

    /// <summary>Currency id → code ("EUR"); empty when Rentlio does not say.</summary>
    private static async Task<Dictionary<long, string>> CurrenciesAsync(HttpClient c, CancellationToken ct)
    {
        try { return (await ListAsync(c, "enums/currencies", ct)).GroupBy(x => L(x, "id")).ToDictionary(g => g.Key, g => S(g.First(), "code").ToUpperInvariant()); }
        catch (HttpRequestException) { return new(); }
    }

    // ---- reading Rentlio's answers (leniently: numbers may come as text, dates as unix seconds or as "YYYY-MM-DD") ----

    private static long L(JsonObject? o, string k) => o?[k] is JsonValue v
        ? v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? (long)d : v.TryGetValue<string>(out var s) && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l) ? l : 0
        : 0;
    private static double D(JsonObject? o, string k) => o?[k] is JsonValue v
        ? v.TryGetValue<double>(out var d) ? d : v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0
        : 0;
    private static string S(JsonObject? o, string k) => o?[k] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToString()).Trim() : "";

    /// <summary>
    /// A day of Rentlio: unix seconds (UTC) read in the houses' time — Rentlio stores a day as midnight, and midnight in Croatia is 23:00 UTC the day
    /// before; read as UTC that would move every stay one day early. A "YYYY-MM-DD" text is taken as it is.
    /// </summary>
    public static DateOnly? Day(JsonObject? o, string k)
    {
        if (o?[k] is not JsonValue v) return null;
        if (v.TryGetValue<string>(out var s) && B.Day(s) is { } d) return d;
        var secs = L(o, k);
        if (secs <= 0) return null;
        return DateOnly.FromDateTime(B.Local(DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime));
    }

    // ---- IN: a reservation becomes a booking ----------------------------------------------------------------------

    /// <summary>Rentlio's states that hold no nights: refused, cancelled, deleted with penalty. All others (confirmed, waiting, accepted, option, in house, departed) do.</summary>
    public static bool IsCancelled(long status) => status is 3 or 5 or 6;

    /// <summary>
    /// Takes one reservation (an item of the list or the answer of <c>/details</c> — the guest is <c>guestName…</c> in one, <c>holder</c> in the other).
    /// Returns what happened: created, updated, cancelled, unchanged or skipped (a unit type not mapped here, a stay that is over).
    /// </summary>
    public static async Task<string> ApplyAsync(IPluginContext ctx, JsonObject r, IReadOnlyDictionary<long, long> unitTypes, IReadOnlyList<RentlioMap> maps,
        IReadOnlyDictionary<long, string> currencies, CancellationToken ct)
    {
        var id = L(r, "id");
        if (id <= 0) return "skipped";
        var unitsId = L(r, "unitsId");
        var typeId = unitTypes.TryGetValue(unitsId, out var tid) && tid > 0 ? tid : L(r, "unitTypesId") is > 0 and var t1 ? t1 : L(r, "unitsTypesId");
        var map = maps.FirstOrDefault(m => m.TypeId == typeId);
        var store = new BookingStore(ctx.Data);
        var reference = RefPrefix + id;
        var existing = (await ctx.Data.Table(BookingStore.TBookings).QueryAsync(DataQuery.Everything.Eq("ext_ref", reference).OrderBy("id", descending: true), ct))
            .Select(BookingFlow.Map).FirstOrDefault();
        var channel = S(r, "otaChannelName") is { Length: > 0 } ota ? ota : S(r, "salesChannelName") is { Length: > 0 } sales ? sales : "Rentlio";
        channel = B.Clip(channel, 60);

        if (IsCancelled(L(r, "status")))
        {
            if (existing is null || !existing.Holds) return "skipped";
            await BookingFlow.MoveAsync(ctx.Data, existing.Id, BookingStatus.Cancelled, "In Rentlio storniert (" + channel + ", Reservierung " + id + ")", null, ct);
            return "cancelled";
        }
        if (map is null)
        {
            // moved in Rentlio onto a unit type not connected here, off a unit that still is: its old nights here must not stay taken
            // (only when Rentlio named the new type — a reservation whose type could not be read is left as it is — and never a stay that is over:
            // after the host re-mapped the unit, the old type's PAST stays must not turn into cancellations)
            if (typeId > 0 && existing is { Holds: true } && existing.Departure > B.Today && maps.Any(m => m.UnitId == existing.UnitId))
            {
                await BookingFlow.MoveAsync(ctx.Data, existing.Id, BookingStatus.Cancelled, "In Rentlio auf eine hier nicht verbundene Einheit verlegt (" + channel + ", Reservierung " + id + ")", null, ct);
                return "cancelled";
            }
            return "skipped";
        }
        var unit = await store.UnitAsync(map.UnitId, ct);
        if (unit is null || Day(r, "arrivalDate") is not { } arrival) return "skipped";
        var nights = (int)Math.Clamp(L(r, "totalNights"), 0, Pricing.MaxNights);
        var departure = Day(r, "departureDate") is { } dep && dep > arrival ? dep : arrival.AddDays(Math.Max(1, nights));
        if (departure.DayNumber - arrival.DayNumber > Pricing.MaxNights) return "skipped";
        if (existing is null && departure <= B.Today) return "skipped";                  // history is not imported

        var holder = r["holder"] as JsonObject;
        var name = B.Clip(S(r, "guestName") is { Length: > 0 } gn ? gn : S(holder, "name"), 120);
        var email = B.Clip(S(r, "guestEmail") is { Length: > 0 } ge ? ge : S(holder, "email"), 200).ToLowerInvariant();
        var phone = B.Clip(S(r, "guestContactNumber") is { Length: > 0 } gp ? gp : S(holder, "contactNumber"), 60);
        var adults = (int)Math.Clamp(L(r, "adults"), 0, 50);
        var children = (int)Math.Clamp(L(r, "childrenAbove12") + L(r, "childrenUnder12"), 0, 50);
        var amount = D(r, "totalReservationPrice") is > 0 and var tr ? tr : D(r, "totalPrice");
        var cents = (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero);
        var code = currencies.TryGetValue(L(r, "currencyId"), out var cc) ? cc : "";
        var cur = BookingPlugin.Currency(ctx);
        // a price in another currency is shown as it came and counts 0 here — this site's sums are in ONE currency
        var foreign = code.Length == 3 && code != cur;
        var line = new QuoteLine("portal", "Preis laut " + channel, 1, foreign ? 0 : cents, foreign ? 0 : cents)
            { Detail = foreign ? amount.ToString("0.00", CultureInfo.InvariantCulture) + " " + code : "" };
        var total = foreign ? 0 : cents;
        var commission = D(r, "channelCommissionNominal");
        var note = B.Clip(S(r, "note"), 3000);
        var guestId = email.Contains('@') ? await BookingFlow.GuestAsync(ctx.Data, name, email, phone, "", ct) : 0;
        var all = await store.UnitsAsync(ct);

        if (existing is null || !existing.Holds)
        {
            string conflict = "";
            long bookingId = 0;
            await ctx.Data.InTransactionAsync(async tx =>
            {
                await tx.Table(BookingStore.TMeta).UpdateWhereAsync(DataQuery.Everything.Eq("name", "__lock"), new Dictionary<string, object?> { ["value"] = "" }, ct);
                var n = await tx.Table(BookingStore.TSequences).NextNumberAsync("booking-" + arrival.Year, ct: ct);
                bookingId = await tx.Table(BookingStore.TBookings).InsertAsync(new Dictionary<string, object?>
                {
                    ["number"] = arrival.Year + "-" + n.ToString("0000", CultureInfo.InvariantCulture), ["unit_id"] = unit.Id, ["guest_id"] = guestId,
                    ["arrival"] = B.Iso(arrival), ["departure"] = B.Iso(departure), ["adults"] = Math.Max(1, adults), ["children"] = children, ["extras"] = "",
                    ["status"] = BookingStatus.Confirmed, ["source"] = Source, ["ext_ref"] = reference, ["ext_channel"] = channel,
                    ["quote"] = BookingFlow.QuoteJson(new[] { line }), ["total"] = total, ["name"] = name, ["email"] = email, ["phone"] = phone, ["message"] = note,
                    ["host_note"] = commission > 0 ? "Provision " + channel + ": " + commission.ToString("0.00", CultureInfo.InvariantCulture) + (code.Length > 0 ? " " + code : "") : "",
                    ["locale"] = "", ["confirmed_at"] = DateTime.UtcNow, ["created"] = DateTime.UtcNow, ["updated"] = DateTime.UtcNow,
                    ["history"] = new JsonArray(new JsonObject { ["at"] = DateTime.UtcNow.ToString("o"), ["text"] = "Aus Rentlio übernommen (" + channel + ", Reservierung " + id + ")" }).ToJsonString()
                }, ct);
                conflict = await PlaceAsync(tx, bookingId, unit, all, arrival, departure, channel, ct);
                if (conflict.Length > 0) await tx.Table(BookingStore.TBookings).UpdateAsync(bookingId, new Dictionary<string, object?> { ["conflict"] = conflict }, ct);
            }, ct);
            await TellConflictAsync(ctx, bookingId, unit, channel, "", conflict, ct);
            return "created";
        }

        var row = (await ctx.Data.Table(BookingStore.TBookings).GetAsync(existing.Id, ct))!;
        var moved = existing.UnitId != unit.Id || existing.Arrival != arrival || existing.Departure != departure;
        var changed = moved || existing.Adults != Math.Max(1, adults) || existing.Children != children || existing.Total != total || existing.Name != name
            || existing.Email != email || existing.Phone != phone || row.Text("ext_channel") != channel || existing.Message != note;
        if (!changed) return "unchanged";
        var before = row.Text("conflict");
        var after = before;
        await ctx.Data.InTransactionAsync(async tx =>
        {
            await tx.Table(BookingStore.TMeta).UpdateWhereAsync(DataQuery.Everything.Eq("name", "__lock"), new Dictionary<string, object?> { ["value"] = "" }, ct);
            if (moved)
            {
                await tx.Table(BookingStore.TNights).DeleteWhereAsync(DataQuery.Everything.Eq("booking_id", existing.Id), ct);
                after = await PlaceAsync(tx, existing.Id, unit, all, arrival, departure, channel, ct);
            }
            var history = row.Json("history") as JsonArray ?? new JsonArray();
            history = (JsonArray)history.DeepClone();
            history.Add(new JsonObject
            {
                ["at"] = DateTime.UtcNow.ToString("o"),
                ["text"] = "In Rentlio geändert" + (moved ? ": " + unit.Name + ", " + B.Date(arrival) + " – " + B.Date(departure) : "") + " (" + channel + ")"
            });
            await tx.Table(BookingStore.TBookings).UpdateAsync(existing.Id, new Dictionary<string, object?>
            {
                ["unit_id"] = unit.Id, ["arrival"] = B.Iso(arrival), ["departure"] = B.Iso(departure), ["adults"] = Math.Max(1, adults), ["children"] = children,
                ["quote"] = BookingFlow.QuoteJson(new[] { line }), ["total"] = total, ["name"] = name, ["email"] = email, ["phone"] = phone, ["message"] = note,
                ["ext_channel"] = channel, ["conflict"] = after, ["guest_id"] = guestId > 0 ? guestId : existing.GuestId, ["updated"] = DateTime.UtcNow,
                ["history"] = history.ToJsonString()
            }, ct);
        }, ct);
        await TellConflictAsync(ctx, existing.Id, unit, channel, before, after, ct);
        return "updated";
    }

    /// <summary>
    /// Writes the nights of an imported stay — for itself and the units it contains, as every stay does. A night already taken here is NOT taken
    /// (the portal sold what this site had sold too): the stay keeps the others, and the clash is written down on it. Returns the clash (packed) or "".
    /// </summary>
    private static async Task<string> PlaceAsync(IPluginData tx, long bookingId, Unit unit, IReadOnlyList<Unit> all, DateOnly arrival, DateOnly departure, string channel, CancellationToken ct)
    {
        var units = BookingStore.Occupies(unit, all);
        var present = await BookingStore.NightsIn(tx, units, arrival, departure, ct);
        var taken = present.Where(n => n.BookingId != bookingId).ToList();
        var busy = present.Select(n => (n.UnitId, n.Day)).ToHashSet();                 // its own nights too: placing again only adds what is missing
        for (var d = arrival; d < departure; d = d.AddDays(1))
            foreach (var u in units)
                if (busy.Add((u, d)))
                    await tx.Table(BookingStore.TNights).InsertAsync(new Dictionary<string, object?>
                    {
                        ["unit_id"] = u, ["night"] = B.Iso(d), ["booking_id"] = bookingId, ["block_id"] = 0, ["origin"] = unit.Id
                    }, ct);
        if (taken.Count == 0) return "";
        var numbers = new Dictionary<long, string>();
        foreach (var id in taken.Where(n => n.BookingId > 0).Select(n => n.BookingId).Distinct())
            numbers[id] = (await tx.Table(BookingStore.TBookings).GetAsync(id, ct))?.Text("number") ?? "#" + id;
        var clash = taken.Select(n => n.BookingId > 0 ? BookingStrings.Item("booking.ical.clashBooking", numbers[n.BookingId]) : BookingStrings.Item("booking.ical.clashBlock")).Distinct().ToList();
        var days = taken.Select(n => n.Day).Distinct().OrderBy(d => d).ToList();
        return BookingStrings.Pack("booking.ical.clash", channel, BookingStrings.Item("date", B.Iso(days[0])), BookingStrings.Item("date", B.Iso(days[^1].AddDays(1))), BookingStrings.List(clash));
    }

    /// <summary>
    /// A stay a portal sold over nights taken here keeps only its free nights (<see cref="PlaceAsync"/>). Once the others are free again — the request
    /// here ran out, the booking here was cancelled — they are the portal guest's: taken at once, so the site never offers them a second time and the
    /// push keeps them closed in Rentlio. Runs before every push (a calendar's blocks heal the same way on each read).
    /// </summary>
    public static async Task HealAsync(IPluginContext ctx, CancellationToken ct)
    {
        var rows = (await ctx.Data.Table(BookingStore.TBookings).QueryAsync(DataQuery.Everything.Eq("source", Source).Eq("status", BookingStatus.Confirmed)
            .Where("departure", DataOp.Gt, B.Iso(B.Today)), ct)).Where(r => r.Text("conflict").Length > 0).ToList();
        if (rows.Count == 0) return;
        var all = await new BookingStore(ctx.Data).UnitsAsync(ct);
        foreach (var row in rows)
        {
            var b = BookingFlow.Map(row);
            if (all.FirstOrDefault(u => u.Id == b.UnitId) is not { } unit) continue;
            await ctx.Data.InTransactionAsync(async tx =>
            {
                await tx.Table(BookingStore.TMeta).UpdateWhereAsync(DataQuery.Everything.Eq("name", "__lock"), new Dictionary<string, object?> { ["value"] = "" }, ct);
                var now = await tx.Table(BookingStore.TBookings).GetAsync(b.Id, ct);                 // read again under the lock: an import may have moved it
                if (now is null || now.Text("status") != BookingStatus.Confirmed || now.Text("conflict").Length == 0
                    || now.Text("arrival") != row.Text("arrival") || now.Text("departure") != row.Text("departure") || now.Int("unit_id") != row.Int("unit_id")) return;
                var after = await PlaceAsync(tx, b.Id, unit, all, b.Arrival, b.Departure, now.Text("ext_channel"), ct);
                if (after != now.Text("conflict"))
                    await tx.Table(BookingStore.TBookings).UpdateAsync(b.Id, new Dictionary<string, object?> { ["conflict"] = after, ["updated"] = DateTime.UtcNow }, ct);
            }, ct);
        }
    }

    /// <summary>A NEW clash is mailed to the host once (the same template as a calendar's).</summary>
    private static async Task TellConflictAsync(IPluginContext ctx, long bookingId, Unit unit, string channel, string before, string after, CancellationToken ct)
    {
        if (after.Length == 0 || after == before || BookingPlugin.NotifyAddress(ctx) is not { Length: > 0 } host) return;
        await BookingMail.SendAsync(ctx, BookingMail.Conflict, host, new Dictionary<string, string>
        {
            ["einheit"] = unit.Name, ["kanal"] = "Rentlio · " + channel, ["konflikte"] = BookingStrings.Shown(BookingStrings.German, after), ["website"] = ctx.Site.Name,
            ["admin_link"] = (ctx.Site.Origin ?? "").TrimEnd('/') + BookingAdmin.Root + "bookings/" + bookingId
        }, ct);
    }

    /// <summary>
    /// Reads every reservation of the mapped properties changed since the last SUCCESSFUL run (a day of overlap — Rentlio does not say which clock its
    /// "modifiedAt" filter uses; reading one twice changes nothing) and takes it. The first run reads the last two years.
    /// </summary>
    public static async Task<RentlioPull> PullAsync(IPluginContext ctx, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        int created = 0, updated = 0, cancelled = 0, skipped = 0;
        try
        {
            var maps = await MapAsync(ctx.Data, ct);
            var started = DateTime.UtcNow;
            using var c = Client(ctx);
            if (maps.Count > 0)
            {
                var unitTypes = await UnitTypesAsync(c, maps.Select(m => m.PropertyId), ct);
                var currencies = await CurrenciesAsync(c, ct);
                var since = await MetaAsync(ctx.Data, MetaPulled, ct) is { Length: > 0 } w && DateTime.TryParse(w, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var last)
                    ? last.AddDays(-1) : started.AddYears(-2);
                var query = "reservations?perPage=100&order_by=modifiedAt&order_direction=ASC"
                    + "&propertiesId=" + string.Join(",", maps.Select(m => m.PropertyId).Where(p => p > 0).Distinct())
                    + "&modifiedAtFrom=" + Uri.EscapeDataString(since.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture))
                    + "&modifiedAtTo=" + Uri.EscapeDataString(started.AddDays(2).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
                foreach (var r in await ListAsync(c, query, ct))
                    switch (await ApplyAsync(ctx, r, unitTypes, maps, currencies, ct))
                    {
                        case "created": created++; break;
                        case "updated": updated++; break;
                        case "cancelled": cancelled++; break;
                        case "skipped": skipped++; break;
                    }
            }
            await SetMetaAsync(ctx.Data, MetaPulled, started.ToString("o", CultureInfo.InvariantCulture), ct);
            await SetMetaAsync(ctx.Data, MetaRun, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), ct);
            await SetMetaAsync(ctx.Data, MetaError, "", ct);
            return new RentlioPull(created, updated, cancelled, skipped, "");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or BookingException)
        {
            var why = e is BookingException be ? be.Packed : Error(e);
            await SetMetaAsync(ctx.Data, MetaRun, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), ct);
            await SetMetaAsync(ctx.Data, MetaError, why, ct);
            return new RentlioPull(created, updated, cancelled, skipped, why);
        }
        finally { Gate.Release(); }
    }

    // ---- the webhook ------------------------------------------------------------------------------------------------

    /// <summary>The secret of the webhook (in its address AND as Rentlio's body token) — made the first time it is asked for.</summary>
    public static async Task<string> TokenAsync(IPluginData data, bool renew = false, CancellationToken ct = default)
    {
        if (!renew && await MetaAsync(data, MetaToken, ct) is { Length: >= 20 } t) return t;
        var token = BookingIcal.NewToken();
        await SetMetaAsync(data, MetaToken, token, ct);
        return token;
    }

    public static string WebhookUrl(IPluginContext ctx, string token) => (ctx.Site.Origin ?? "").TrimEnd('/') + WebhookPath + token;

    private static bool Same(string a, string b) =>
        a.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>
    /// <c>POST /buchung/rentlio/{token}</c>: Rentlio says a reservation changed. Only its id is used — the reservation is then read from Rentlio with this
    /// site's key. Answers 200 whenever the secret fits, also when reading failed (the job reads it again): Rentlio repeats a failed delivery only hourly
    /// and switches a webhook off after 50 failures.
    /// </summary>
    private static async Task<PluginResult> WebhookAsync(IPluginContext ctx, CancellationToken ct)
    {
        var stored = await MetaAsync(ctx.Data, MetaToken, ct) ?? "";
        if (!Same(stored, ctx.Request.R("token")) || !Connected(ctx)) return PluginResult.NotFound();
        JsonObject? body = null;
        try { body = JsonNode.Parse(ctx.Request.Body) as JsonObject; } catch { /* not JSON */ }
        if (body is null || !Same(stored, S(body, "token"))) return PluginResult.Json(new JsonObject { ["ok"] = false }, 403);
        var ev = body["event"] as JsonObject;
        var type = S(ev, "type");
        var id = L(ev?["payload"] as JsonObject, "id");
        if (id <= 0 || !(type.StartsWith("reservation-", StringComparison.Ordinal) || type.StartsWith("ota-reservation-", StringComparison.Ordinal)))
            return PluginResult.Json(new JsonObject { ["ok"] = true, ["ignored"] = true });
        var result = "";
        await Gate.WaitAsync(ct);
        try
        {
            var maps = await MapAsync(ctx.Data, ct);
            using var c = Client(ctx);
            if (await SendAsync(c, HttpMethod.Get, "reservations/" + id + "/details", null, ct) is JsonObject details)
            {
                var r = details["data"] as JsonObject ?? details;
                result = await ApplyAsync(ctx, r, await UnitTypesAsync(c, maps.Select(m => m.PropertyId).Append(L(r, "propertiesId")), ct), maps, await CurrenciesAsync(c, ct), ct);
            }
        }
        // ANY failure is still a 200 (a busy database too): Rentlio switches a webhook off after 50 failed deliveries, and the job reads the reservation again
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            ctx.Log("Rentlio-Webhook: " + e.Message);
            try { await SetMetaAsync(ctx.Data, MetaError, e is BookingException be ? be.Packed : Error(e), CancellationToken.None); } catch { /* said in the log */ }
        }
        finally { Gate.Release(); }
        try { await BookingFederation.PushAllNowAsync(ctx, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested) { ctx.Log("Rentlio-Webhook: " + e.Message); }
        return PluginResult.Json(new JsonObject { ["ok"] = true, ["result"] = result }).WithHeader("Cache-Control", "no-store");
    }

    // ---- OUT: closing days in Rentlio -------------------------------------------------------------------------------


    /// <summary>
    /// Closes in Rentlio what is taken here and opens what THIS site closed before and is free again — only the differences to the last push. Never
    /// opens a day it did not close. Errors stay on the mapping (the next run tries again).
    /// </summary>
    public static async Task PushAsync(IPluginContext ctx, CancellationToken ct)
    {
        if (!Connected(ctx)) return;
        await HealAsync(ctx, ct);                                                        // first: nights that became its own are taken before anything is opened
        if (ReadOnly(ctx)) return;
        var maps = await MapAsync(ctx.Data, ct);
        if (maps.Count == 0) return;
        var store = new BookingStore(ctx.Data);
        var all = await store.UnitsAsync(ct);
        var today = B.Today;
        var end = today.AddDays(Days);
        HttpClient? c = null;
        try
        {
            foreach (var m in maps)
            {
                var unit = all.FirstOrDefault(u => u.Id == m.UnitId);
                if (unit is null) continue;
                var busy = await store.TakenDaysAsync(unit, all, today, end, ct);
                var before = m.Closed.Where(d => d >= today).ToHashSet();
                var change = busy.Where(d => !before.Contains(d)).ToDictionary(d => d, _ => true);
                foreach (var d in before.Where(d => !busy.Contains(d) && d < end)) change[d] = false;
                if (change.Count == 0 && m.PushError.Length == 0) continue;
                var values = new Dictionary<string, object?>();
                try
                {
                    if (change.Count > 0) await WriteDaysAsync(c ??= Client(ctx), m.TypeId, change, ct);
                    values["closed"] = string.Join(",", busy.Order().Select(B.Iso));
                    values["pushed_at"] = DateTime.UtcNow; values["push_error"] = "";
                }
                // a timeout of ONE unit type is its own error — the other types are still pushed
                catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { values["push_error"] = B.Clip(Error(e), 300); }
                await ctx.Data.Table(BookingStore.TRentlioMap).UpdateAsync(m.Id, values, ct);
            }
        }
        finally { c?.Dispose(); }
    }

    /// <summary><c>POST /unit-types/{id}/availrates</c> with <c>{days:[{date, closed}]}</c>, in parts of 365 days (Rentlio's limit).</summary>
    private static async Task WriteDaysAsync(HttpClient c, long typeId, IReadOnlyDictionary<DateOnly, bool> days, CancellationToken ct)
    {
        foreach (var part in days.OrderBy(d => d.Key).Chunk(365))
        {
            var arr = new JsonArray();
            foreach (var (day, closed) in part) arr.Add(new JsonObject { ["date"] = B.Iso(day), ["closed"] = closed });
            await SendAsync(c, HttpMethod.Post, "unit-types/" + typeId + "/availrates", new JsonObject { ["days"] = arr }, ct);
        }
    }

    /// <summary>After a change made by a page: hands it to Rentlio at once (at most 5 s; what does not get through, the job sends).</summary>
    public static async Task PushNowAsync(IPluginContext ctx, CancellationToken ct)
    {
        if (!Connected(ctx) || ReadOnly(ctx)) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try { await PushAsync(ctx, cts.Token); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { /* the job sends it again */ }
    }

    // ---- state ------------------------------------------------------------------------------------------------------

    /// <summary>When the import last ran, and why it failed (packed; "" = it went through).</summary>
    public static async Task<(DateTime? LastRun, string Error)> StateAsync(IPluginData data, CancellationToken ct = default) =>
        (await MetaAsync(data, MetaRun, ct) is { Length: > 0 } r && DateTime.TryParse(r, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null,
            await MetaAsync(data, MetaError, ct) ?? "");

    private static async Task<string?> MetaAsync(IPluginData data, string name, CancellationToken ct) =>
        (await data.Table(BookingStore.TMeta).FindAsync(DataQuery.Everything.Eq("name", name), ct))?.Text("value");

    private static async Task SetMetaAsync(IPluginData data, string name, string value, CancellationToken ct)
    {
        var t = data.Table(BookingStore.TMeta);
        if (await t.FindAsync(DataQuery.Everything.Eq("name", name), ct) is { } row) await t.UpdateAsync(row.Id, new Dictionary<string, object?> { ["value"] = value }, ct);
        else await t.InsertAsync(new Dictionary<string, object?> { ["name"] = name, ["value"] = value }, ct);
    }

    /// <summary>A failed call as a stored reason (packed): a timeout in words, anything else as it came.</summary>
    private static string Error(Exception e) => e is TaskCanceledException ? BookingStrings.Pack("booking.rl.err.timeout") : B.Clip(e.Message, 300);
    private static string Shown(Exception e) => BookingStrings.Shown(BookingStrings.German, Error(e));
}
