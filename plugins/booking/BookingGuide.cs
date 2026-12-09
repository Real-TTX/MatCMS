using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// The guest guide of a stay (0.19, docs/guestguide-plugin.md §18) — without knowing the guide plugin: two event conventions, JSON only.
/// <list type="bullet">
/// <item><c>lodging.guide_link</c> (asked HERE, answered by a guide): {source, unit, ref, name, arrival, departure, locale, checkin, mint} → {url, path} (mint) or
/// {available}. The guest page shows "Ihre Gästemappe" when a guide has the unit; the click and the guest mails get a personal link of their own.</item>
/// <item><c>lodging.checkin</c> (answered HERE): {ref: "booking:{id}", mint} → {available, done, path} — the guide's onboarding step "check-in" leads to this
/// plugin's online check-in through a fresh key of the booking, marked <c>via = guide</c>: a key that did not come by mail never shows remembered data.</item>
/// </list>
/// Without a guide nothing of this shows; the guide works without this plugin.
/// </summary>
public static class BookingGuide
{
    public const string LinkEvent = "lodging.guide_link", CheckinEvent = "lodging.checkin", StayEvent = "lodging.stay";
    public const string Via = "guide";

    private static string Ref(Booking b) => "booking:" + b.Id.ToString(CultureInfo.InvariantCulture);

    private static long RefId(string? reference) =>
        reference is { } r && r.StartsWith("booking:", StringComparison.Ordinal) && long.TryParse(r[8..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    /// <summary>A confirmed stay that has not ended: the only one a guide link is made for.</summary>
    public static bool Fits(Booking b) => b.Status == BookingStatus.Confirmed && b.Departure >= B.Today && !BookingRentlio.IsExternal(b);

    /// <summary>
    /// Asks the site's guide: without <paramref name="mint"/> only whether it has the unit (the guest page's button), with it a personal link of its own for
    /// this stay (null = no guide, unit not in it, or the guide's link for this stay was revoked).
    /// </summary>
    public static async Task<(string Url, string Path)?> LinkAsync(IPluginContext ctx, Booking b, Unit? unit, bool mint, CancellationToken ct)
    {
        if (unit is null || !Fits(b)) return null;
        var payload = new JsonObject
        {
            ["source"] = "booking", ["unit"] = unit.Slug, ["ref"] = Ref(b), ["name"] = b.Name, ["arrival"] = b.Arrival.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["departure"] = b.Departure.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["locale"] = b.Locale, ["checkin"] = true, ["mint"] = mint
        };
        foreach (var answer in await ctx.Events.CollectAsync(LinkEvent, payload, ct))
        {
            if (answer is not JsonObject o) continue;
            if (!mint) { if (o["available"] is JsonValue v && v.TryGetValue<bool>(out var yes) && yes) return ("", ""); continue; }
            var url = o["url"] is JsonValue uv && uv.TryGetValue<string>(out var u) && (u.StartsWith("https://", StringComparison.Ordinal) || u.StartsWith("http://", StringComparison.Ordinal)) ? u : "";
            var path = o["path"] is JsonValue pv && pv.TryGetValue<string>(out var p) && p.StartsWith('/') && !p.StartsWith("//", StringComparison.Ordinal) ? p : "";
            if (url.Length > 0 || path.Length > 0) return (url, path);
        }
        return null;
    }

    /// <summary><c>/buchung/gast/{key}/mappe</c>: the guest page's button — a fresh guide link only on the click, then there.</summary>
    public static async Task<PluginResult> OpenAsync(IPluginContext ctx, CancellationToken ct)
    {
        var key = ctx.Request.R("key");
        var b = await BookingFlow.ByKeyAsync(ctx.Data, key, ct);
        if (b is null || await BookingFlow.IsGuideKeyAsync(ctx.Data, key, ct)) return PluginResult.NotFound();   // the guide's own key cannot make guide links
        var back = BookingFlow.GuestPath + key;
        var link = await LinkAsync(ctx, b, await new BookingStore(ctx.Data).UnitAsync(b.UnitId, ct), true, ct);
        if (link is not { } l) return PluginResult.Redirect(back);
        // the guide may live on a domain of its own (https://guide.villa.eu) — otherwise its local path, which the domain routing understands
        var result = l.Url.StartsWith("https://", StringComparison.Ordinal) && !SameSite(ctx, l.Url) ? PluginResult.RedirectExternal(l.Url) : PluginResult.Redirect(l.Path.Length > 0 ? l.Path : back);
        return result.WithHeader("Referrer-Policy", "no-referrer").WithHeader("Cache-Control", "no-store");
    }

    private static bool SameSite(IPluginContext ctx, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && Uri.TryCreate(ctx.Site.Origin, UriKind.Absolute, out var o) && string.Equals(u.Host, o.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>lodging.checkin</c> {ref, mint} → {available, done, path}: whether the stay's online check-in can still be filled in (until the day of arrival), whether it
    /// was, and with <c>mint</c> a fresh key's check-in address. Only for a confirmed stay of this site that has not ended; anything else answers nothing.
    /// </summary>
    public static async Task<JsonNode?> CheckinEventAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        if (payload is not JsonObject p) return null;
        var id = RefId(p["ref"] is JsonValue rv && rv.TryGetValue<string>(out var r) ? r : null);
        if (id <= 0 || await BookingFlow.GetAsync(ctx.Data, id, ct) is not { } b || !Fits(b)) return null;
        var row = await ctx.Data.Table(BookingStore.TBookings).GetAsync(b.Id, ct);
        var o = new JsonObject { ["available"] = b.Arrival >= B.Today, ["done"] = row?.Timestamp("checkin_at") is not null };
        if (p["mint"] is JsonValue mv && mv.TryGetValue<bool>(out var mint) && mint && b.Arrival >= B.Today && row?.Timestamp("checkin_at") is null)
        {
            // ONE such key per booking: the newest replaces the one before (a click is not a reason for another row, and an older copy stops working)
            foreach (var old in await ctx.Data.Table(BookingStore.TKeys).QueryAsync(DataQuery.Everything.Eq("booking_id", b.Id).Eq("via", Via), ct))
                await ctx.Data.Table(BookingStore.TKeys).DeleteAsync(old.Id, ct);
            o["path"] = BookingFlow.GuestPath + await BookingFlow.NewKeyAsync(ctx.Data, b.Id, ct, Via) + "/checkin";
        }
        return o;
    }

    /// <summary>
    /// <c>lodging.stay</c> {ref} → {status, source, unit, arrival, departure}: what became of a stay the guide made a link for — asked on every view of the
    /// link, so a cancelled stay's link stops opening at once (the code of the door must not reach a guest who no longer comes) and moved dates or another
    /// unit follow. Any status is answered (the guide decides); a portal stay or one of another site answers nothing.
    /// </summary>
    public static async Task<JsonNode?> StayEventAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        if (payload is not JsonObject p) return null;
        var id = RefId(p["ref"] is JsonValue rv && rv.TryGetValue<string>(out var r) ? r : null);
        if (id <= 0 || await BookingFlow.GetAsync(ctx.Data, id, ct) is not { } b || BookingRentlio.IsExternal(b)) return null;
        var unit = await new BookingStore(ctx.Data).UnitAsync(b.UnitId, ct);
        return new JsonObject
        {
            ["status"] = b.Status == BookingStatus.Confirmed ? "confirmed" : b.Status, ["source"] = "booking", ["unit"] = unit?.Slug ?? "",
            ["arrival"] = b.Arrival.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["departure"] = b.Departure.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };
    }
}
