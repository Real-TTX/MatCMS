using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// Holiday homes, villas and apartments (docs/booking-plugin.md). Phase B1: houses, units, seasons, prices, fees, availability without double bookings,
/// and the price of a stay — in the admin ("Preis prüfen") and for the website as JSON (<see cref="PricePath"/>), the base of the request form in B2.
/// <para>A native plugin, written against <c>MatCMS.Plugin.Abstractions</c> only — no host type, no reflection-based JSON over its own types.</para>
/// </summary>
public sealed class BookingPlugin : IPlugin
{
    public const string PricePath = "/buchung/preis";
    public const string CurrencyKey = "currency", NotifyKey = "notifyEmail", HoldKey = "holdHours", OfferKey = "offerDays", PaymentInfoKey = "paymentInfo",
        PrivacyKey = "privacyUrl";

    public static string Currency(IPluginContext ctx) => ctx.Settings.Get(CurrencyKey) is { Length: 3 } c ? c : "EUR";
    public static string NotifyAddress(IPluginContext ctx) => (ctx.Settings.Get(NotifyKey) ?? "").Trim();
    public static int HoldHours(IPluginContext ctx) => double.TryParse(ctx.Settings.Get(HoldKey), NumberStyles.Number, CultureInfo.InvariantCulture, out var h) && h >= 1 ? Math.Clamp((int)h, 1, 336) : 48;
    public static int OfferDays(IPluginContext ctx) => double.TryParse(ctx.Settings.Get(OfferKey), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 1 ? Math.Clamp((int)d, 1, 30) : 3;

    /// <inheritdoc />
    public void Configure(IPluginBuilder b)
    {
        BookingStore.Declare(b.Data);
        BookingErase.Declare(b.Data);
        BookingStrings.Register(b);
        // the first setting names the group "Allgemein": settings in front of the first named group were not reachable in the back office
        b.Settings.Add(new SettingSpec(CurrencyKey, "booking.set.currency", SettingKind.Choice)
        {
            Group = "booking.set.groupGeneral", Default = "EUR", Help = "booking.set.currencyHelp",
            Options = new[] { new FieldOption("EUR", "booking.set.eur"), new FieldOption("CHF", "booking.set.chf"), new FieldOption("GBP", "booking.set.gbp"), new FieldOption("USD", "booking.set.usd") }
        });
        b.Settings.Text(NotifyKey, "booking.set.notify", "", "booking.set.notifyHelp")
            .Number(HoldKey, "booking.set.hold", 48, 1, 336, "booking.set.holdHelp")
            .Number(OfferKey, "booking.set.offer", 3, 1, 30)
            .TextArea(PaymentInfoKey, "booking.set.paymentInfo", "", "booking.set.paymentInfoHelp")
            .Text(PrivacyKey, "booking.set.privacy", "/datenschutz", "booking.set.privacyHelp");
        BookingPayments.Declare(b.Settings);
        BookingPrint.Declare(b.Settings);
        BookingCheckin.Declare(b.Settings);
        BookingGuestMails.Declare(b.Settings);
        BookingCleaning.Declare(b.Settings);
        BookingFederation.Declare(b.Settings);
        BookingIcal.Declare(b.Settings);
        BookingRentlio.Declare(b.Settings);
        foreach (var spec in BookingMail.Specs.Concat(BookingGuestMails.Specs)) b.MailTemplate(spec);
        BookingAdmin.Configure(b);
        BookingPublic.Configure(b);
        BookingBlocks.Configure(b);
        BookingIcal.Configure(b);
        BookingRentlio.Configure(b);
        BookingCleaning.Configure(b);
        BookingFederation.Configure(b);
        BookingOps.Register(b);
        b.Job("guest-mails", JobSchedule.EveryInterval(TimeSpan.FromHours(1)), BookingGuestMails.RunAsync);
        b.Job("checkin-purge", JobSchedule.EveryInterval(TimeSpan.FromHours(24)), async (ctx, ct) => await BookingCheckin.PurgeAsync(ctx, ct));

        // what nobody answered in time runs out and frees the calendar; the guest is told
        b.Job("expire", JobSchedule.EveryInterval(TimeSpan.FromMinutes(15)), async (ctx, ct) =>
        {
            var store = new BookingStore(ctx.Data);
            foreach (var x in await BookingFlow.ExpireAsync(ctx.Data, ct))
            {
                var unit = await store.UnitAsync(x.UnitId, ct);
                var house = unit is null ? null : await store.PropertyAsync(unit.PropertyId, ct);
                await BookingFlow.NoteAsync(ctx.Data, x.Id, "Mail an den Gast: " + await BookingMail.SendAsync(ctx, BookingMail.Expired, x.Email, BookingMail.Values(ctx, x, unit, house, null), ct), ct);
            }
        });
        b.Job("payment-reminders", JobSchedule.EveryInterval(TimeSpan.FromHours(6)), BookingPayments.RemindAsync);
        b.Admin.Attention(async (ctx, ct) =>
        {
            var notes = new List<AttentionNote>();
            var open = (await BookingFlow.ListAsync(ctx.Data, new[] { BookingStatus.Request }, ct)).Count;
            if (open > 0)
                notes.Add(new AttentionNote(open == 1 ? ctx.T("booking.attn.oneRequest") : ctx.T("booking.attn.requests", open), ctx.T("booking.attn.requestsText"), BookingAdmin.Root + "bookings")
                { Tone = UiTone.Warning, Icon = "ti-calendar-question" });
            foreach (var f in await BookingIcal.FeedsAsync(ctx.Data, ct))
            {
                if (f.Conflicts.Length > 0)
                    notes.Add(new AttentionNote(ctx.T("booking.attn.doubleBooking", f.Name), BookingIcal.ConflictsText(ctx.T, f.Conflicts), BookingAdmin.Root + "channels") { Tone = UiTone.Error, Icon = "ti-calendar-x" });
                // an error that lasts: the portal's calendar has not been read for over two hours
                else if (f.LastError.Length > 0 && f.Url.Length > 0 && (f.LastOk is null || f.LastOk < DateTime.UtcNow.AddHours(-2)))
                    notes.Add(new AttentionNote(ctx.T("booking.attn.feedNotRead", f.Name), BookingStrings.Shown(ctx.T, f.LastError), BookingAdmin.Root + "channels") { Tone = UiTone.Warning, Icon = "ti-calendar-off" });
            }
            // Rentlio: a stay a portal sold over a night taken here, an import that keeps failing, days that could not be closed there
            var today = B.Iso(B.Today);
            foreach (var row in await ctx.Data.Table(BookingStore.TBookings).QueryAsync(DataQuery.Everything.Eq("source", BookingRentlio.Source).Eq("status", BookingStatus.Confirmed)
                         .Where("departure", DataOp.Ge, today), ct))
                if (row.Text("conflict") is { Length: > 0 } clash)
                    notes.Add(new AttentionNote(ctx.T("booking.attn.doubleBooking", "Rentlio · " + row.Text("ext_channel")), BookingStrings.Shown(ctx.T, clash), BookingAdmin.Root + "bookings/" + row.Id)
                    { Tone = UiTone.Error, Icon = "ti-calendar-x" });
            if (BookingRentlio.Connected(ctx))
            {
                var (lastRun, error) = await BookingRentlio.StateAsync(ctx.Data, ct);
                if (error.Length > 0)
                    notes.Add(new AttentionNote(ctx.T("booking.attn.rentlioFailed"), BookingStrings.Shown(ctx.T, error), BookingAdmin.Root + "rentlio") { Tone = UiTone.Warning, Icon = "ti-plug-x" });
                foreach (var m in (await BookingRentlio.MapAsync(ctx.Data, ct)).Where(m => m.PushError.Length > 0))
                    notes.Add(new AttentionNote(ctx.T("booking.attn.rentlioPush", m.TypeName), BookingStrings.Shown(ctx.T, m.PushError), BookingAdmin.Root + "rentlio") { Tone = UiTone.Error, Icon = "ti-plug-x" });
            }
            return notes;
        });
        b.Route(PricePath, PriceAsync, new PublicRouteOptions { Methods = PluginMethod.Get });
        b.On(LodgingUnitsEvent, LodgingUnitsAsync);
        b.On(BookingGuide.CheckinEvent, BookingGuide.CheckinEventAsync);
        b.On(BookingGuide.StayEvent, BookingGuide.StayEventAsync);

        // the row the write lock of HoldAsync updates — a transaction that starts with a write queues behind another instead of being refused
        b.Lifecycle.OnLoad(async ctx =>
        {
            var meta = ctx.Data.Table(BookingStore.TMeta);
            if (await meta.FindAsync(DataQuery.Everything.Eq("name", "__lock"), default) is null)
                await meta.InsertAsync(new Dictionary<string, object?> { ["name"] = "__lock", ["value"] = "" });
        });
    }

    /// <summary>The event convention for plugins that need this site's rentable units without knowing this plugin (the Guest Guide takes them over).</summary>
    public const string LodgingUnitsEvent = "lodging.units";

    /// <summary>
    /// <c>lodging.units</c> {} → {source, units:[{key, name, house, summary, image, check_in, check_out, address, wifi, access}]}: the ACTIVE units with their
    /// house's address and times. Only what a guest of the unit is told anyway — no prices, no bookings, no guests.
    /// </summary>
    private static async Task<JsonNode?> LodgingUnitsAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        var store = new BookingStore(ctx.Data);
        var houses = (await store.PropertiesAsync(ct)).ToDictionary(p => p.Id);
        var units = new JsonArray();
        foreach (var u in (await store.UnitsAsync(ct)).Where(u => u.Active).OrderBy(u => u.Sort).ThenBy(u => u.Id))
        {
            var house = houses.GetValueOrDefault(u.PropertyId);
            var summary = (u.Description ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            units.Add(new JsonObject
            {
                ["key"] = u.Slug, ["name"] = u.Name, ["house"] = house?.Name ?? "", ["summary"] = summary.Length > 300 ? summary[..300] : summary, ["image"] = u.Image,
                ["check_in"] = house?.CheckIn ?? "", ["check_out"] = house?.CheckOut ?? "", ["address"] = house?.Address ?? "", ["wifi"] = u.Wifi, ["access"] = u.AccessInfo
            });
        }
        return units.Count == 0 ? null : new JsonObject { ["source"] = "booking", ["units"] = units };
    }

    /// <summary>
    /// <c>GET /buchung/preis?einheit=&amp;anreise=&amp;abreise=&amp;erwachsene=&amp;kinder=&amp;extras=</c> — the bill of a stay and whether it is free. The unit by its
    /// slug or number; extras = ids of optional fees, comma-separated. Answers only for active units and never says WHY a night is taken.
    /// </summary>
    private static async Task<PluginResult> PriceAsync(IPluginContext ctx, CancellationToken ct)
    {
        var q = ctx.Request;
        var store = new BookingStore(ctx.Data);
        var key = q.Q("einheit").Trim();
        var unit = long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? await store.UnitAsync(id, ct) : await store.UnitBySlugAsync(B.Slug(key), ct);
        if (unit is null || !unit.Active) return PluginResult.Json(new JsonObject { ["ok"] = false, ["error"] = ctx.T("booking.err.unknownUnit") }, 404);
        if (B.Day(q.Q("anreise")) is not { } arrival || B.Day(q.Q("abreise")) is not { } departure)
            return PluginResult.Json(new JsonObject { ["ok"] = false, ["error"] = ctx.T("booking.err.datesNeeded") }, 400);
        int N(string k, int def) => int.TryParse(q.Q(k), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 50) : def;
        var extras = q.Q("extras").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => long.TryParse(x, out var e) ? e : 0).Where(e => e > 0).ToHashSet();
        var stay = new Stay(arrival, departure, N("erwachsene", 2), N("kinder", 0), extras);
        var quote = (await store.QuoteAsync(unit.Id, stay, Currency(ctx), ct, ctx.T))!;
        var free = stay.Nights is > 0 and <= Pricing.MaxNights && await store.IsFreeAsync(unit, arrival, departure, ct);
        var cur = Currency(ctx);
        var lines = new JsonArray();
        foreach (var l in quote.Lines)
            lines.Add(new JsonObject { ["kind"] = l.Kind, ["text"] = l.Text, ["quantity"] = l.Quantity, ["unit"] = l.Unit, ["amount"] = l.Amount, ["amountText"] = B.Money(ctx.T, l.Amount, cur), ["detail"] = l.Detail });
        var problems = new JsonArray();
        foreach (var p in quote.Problems) problems.Add(p);
        var days = new JsonArray();
        foreach (var d in quote.ArrivalDays) days.Add(d);
        return PluginResult.Json(new JsonObject
        {
            ["ok"] = quote.Ok && free, ["available"] = free, ["unit"] = unit.Slug, ["nights"] = stay.Nights, ["currency"] = cur,
            ["total"] = quote.Total, ["totalText"] = B.Money(ctx.T, quote.Total, cur), ["minNights"] = quote.MinNights, ["arrivalDays"] = days,
            ["problems"] = problems, ["lines"] = lines
        }).WithHeader("Cache-Control", "no-store");
    }
}
