using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// The channels as operations (0.16): the portals' calendars and the Rentlio connection — their state, reading them now, and which unit is which
/// Rentlio unit type. No personal data: a portal's stays that a run brings in are read with the <c>stay.*</c> operations. Addresses of portal
/// calendars carry their portal's secret, so only their host name comes out; the export addresses and the webhook secret never do. The Rentlio key
/// is a setting and stays in the admin.
/// </summary>
internal static partial class BookingOps
{
    public static readonly PluginOperationSpec ChannelList = new("channel.list",
        "Kanäle auflisten: die eingelesenen Portal-Kalender (iCal) je Einheit mit Stand (zuletzt gelesen, zuletzt geändert, Fehler, Zahl der Belegungen, " +
        "Überschneidungen, „leer gelesen – Belegungen bleiben“) und die Rentlio-Anbindung (verbunden, letzter Abgleich, Fehler, Zuordnung Einheit → Rentlio-Unit-Type, " +
        "Zahl der in Rentlio geschlossenen Tage). Adressen nur als Hostname.", "{}", Writes: false);
    public static readonly PluginOperationSpec ChannelSync = new("channel.sync",
        "Kanäle jetzt abgleichen statt auf den nächsten Lauf zu warten: feed = einen Portal-Kalender lesen, all: true = alle Portal-Kalender, rentlio: true = " +
        "Reservierungen aus Rentlio übernehmen und die Belegung an Rentlio schicken. Ohne Angabe: alles. Nicht rückgängig zu machen (es übernimmt nur, was die Portale sagen).",
        """{"feed"?: 4, "all"?: true, "rentlio"?: true}""");
    public static readonly PluginOperationSpec ChannelTypes = new("channel.types",
        "Die Unit-Types des verbundenen Rentlio-Kontos auflisten (Objekt, id, Name, max. Personen) — die Auswahl für channel.map.", "{}", Writes: false);
    public static readonly PluginOperationSpec ChannelMap = new("channel.map",
        "Eine Einheit einem Rentlio-Unit-Type zuordnen (type: id aus channel.types) oder die Zuordnung lösen (type: null). Danach kommen Rentlio-Reservierungen " +
        "dieses Unit-Types als Buchungen dieser Einheit herein, und belegte Nächte schließen ihn in Rentlio (und damit auf Booking.com/Airbnb). Ein Unit-Type gehört " +
        "zu höchstens einer Einheit; „ganzes Haus“ ist ein eigener Unit-Type. Lösen öffnet in Rentlio wieder, was diese Seite dort geschlossen hatte.",
        """{"unit": 3 oder "apartment-slug", "type": 12345 oder null}""");
    public static readonly PluginOperationSpec ChannelRestore = new("channel.restore", "Stellt die vorige Rentlio-Zuordnung einer Einheit wieder her (Rückgängig).", Internal: true);

    private static void RegisterChannels(IPluginBuilder b)
    {
        b.Operation(ChannelList, ChannelListAsync);
        b.Operation(ChannelSync, ChannelSyncAsync);
        b.Operation(ChannelTypes, ChannelTypesAsync);
        b.Operation(ChannelMap, ChannelMapAsync);
        b.Operation(ChannelRestore, ChannelRestoreAsync);
    }

    private static string? Stamp(DateTime? t) => t?.ToString("o", CultureInfo.InvariantCulture);
    private static string Host(string url) => url.Length == 0 ? "eingefügt" : Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";
    private static string German(string packed) => BookingStrings.Shown(BookingStrings.German, packed);

    private static Task<JsonNode?> ChannelListAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct) => Guard(async () =>
    {
        var store = new BookingStore(ctx.Data);
        var units = (await store.UnitsAsync(ct)).ToDictionary(u => u.Id);
        var feeds = new JsonArray();
        foreach (var f in await BookingIcal.FeedsAsync(ctx.Data, ct))
            feeds.Add(new JsonObject
            {
                ["id"] = f.Id, ["unit"] = f.UnitId, ["unit_name"] = units.TryGetValue(f.UnitId, out var u) ? u.Name : "", ["portal"] = f.Name, ["host"] = Host(f.Url),
                ["last_read"] = Stamp(f.LastOk), ["last_change"] = Stamp(f.LastChange), ["error"] = German(f.LastError), ["events"] = f.Events,
                ["conflicts"] = BookingIcal.ConflictsText(BookingStrings.German, f.Conflicts), ["empty_kept"] = f.EmptySince is not null
            });
        var (lastRun, error) = await BookingRentlio.StateAsync(ctx.Data, ct);
        var mapped = new JsonArray();
        foreach (var m in await BookingRentlio.MapAsync(ctx.Data, ct))
            mapped.Add(new JsonObject
            {
                ["unit"] = m.UnitId, ["unit_name"] = units.TryGetValue(m.UnitId, out var u) ? u.Name : "", ["type"] = m.TypeId, ["type_name"] = m.TypeName,
                ["property"] = m.PropertyName, ["closed_days"] = m.Closed.Count(d => d >= B.Today), ["pushed_at"] = Stamp(m.PushedAt), ["error"] = German(m.PushError)
            });
        return Answer("ok", $"{feeds.Count} Portal-Kalender, {mapped.Count} Einheit(en) mit Rentlio verbunden.", new JsonObject
        {
            ["interval_minutes"] = BookingIcal.IntervalMinutes(ctx), ["feeds"] = feeds,
            ["rentlio"] = new JsonObject
            {
                ["connected"] = BookingRentlio.Connected(ctx), ["read_only"] = BookingRentlio.ReadOnly(ctx), ["last_run"] = Stamp(lastRun), ["error"] = German(error), ["units"] = mapped
            }
        });
    });

    private static Task<JsonNode?> ChannelSyncAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct) => Guard(async () =>
    {
        var o = Args(args);
        var feedId = Whole(o, "feed");
        var all = Flag(o, "all") ?? false;
        var rentlio = Flag(o, "rentlio") ?? false;
        if (feedId is null && !all && !rentlio) all = rentlio = true;
        var lines = new List<string>();
        var feeds = (await BookingIcal.FeedsAsync(ctx.Data, ct)).Where(f => f.Url.Length > 0 && (all || f.Id == feedId)).ToList();
        if (feedId is { } fid && feeds.All(f => f.Id != fid)) throw new Refused($"Portal-Kalender {fid} nicht gefunden (oder eingefügt, ohne Adresse).");
        foreach (var f in feeds)
        {
            await BookingIcal.RunAsync(ctx, f, ct, byHand: true);
            var after = await BookingIcal.FeedAsync(ctx.Data, f.Id, ct);
            lines.Add(after is null ? f.Name : after.LastError.Length > 0 ? $"{f.Name}: Fehler – {German(after.LastError)}"
                : after.EmptySince is not null ? $"{f.Name}: leer gelesen, Belegungen bleiben bis zum nächsten Lesen" : $"{f.Name}: {after.Events} Belegungen");
        }
        if (rentlio)
        {
            if (!BookingRentlio.Connected(ctx)) { if (feedId is null && !all) throw new Refused("Rentlio ist nicht verbunden (API-Schlüssel unter Einstellungen → Kanäle)."); }
            else
            {
                var pull = await BookingRentlio.PullAsync(ctx, ct);
                await BookingRentlio.PushAsync(ctx, ct);
                lines.Add(pull.Error.Length > 0 ? "Rentlio: Fehler – " + German(pull.Error) : $"Rentlio: {pull.Created} neu, {pull.Updated} geändert, {pull.Cancelled} storniert");
            }
        }
        return Answer("applied", lines.Count == 0 ? "Nichts abzugleichen." : string.Join("; ", lines));
    });

    private static Task<JsonNode?> ChannelTypesAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct) => Guard(async () =>
    {
        if (!BookingRentlio.Connected(ctx)) throw new Refused("Rentlio ist nicht verbunden (API-Schlüssel unter Einstellungen → Kanäle).");
        var list = new JsonArray();
        foreach (var t in await BookingRentlio.TypesAsync(ctx, ct))
            list.Add(new JsonObject { ["property"] = t.PropertyId, ["property_name"] = t.PropertyName, ["type"] = t.TypeId, ["name"] = t.TypeName, ["max_persons"] = t.MaxOccupancy });
        return Answer("ok", $"{list.Count} Unit-Types in Rentlio.", list);
    });

    private static Task<JsonNode?> ChannelMapAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct) => ChannelMapCoreAsync(ctx, args, ct, undoable: true);
    private static Task<JsonNode?> ChannelRestoreAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct) => ChannelMapCoreAsync(ctx, args, ct, undoable: false);

    private static Task<JsonNode?> ChannelMapCoreAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct, bool undoable) => Guard(async () =>
    {
        if (!BookingRentlio.Connected(ctx)) throw new Refused("Rentlio ist nicht verbunden (API-Schlüssel unter Einstellungen → Kanäle).");
        var o = Args(args);
        var unit = UnitOf(await new BookingStore(ctx.Data).UnitsAsync(ct), KeyOf(o, "unit"));
        if (!o.ContainsKey("type")) throw new Refused("type fehlt: die id eines Unit-Types aus channel.types, oder null zum Lösen.");
        var type = Whole(o, "type");
        if (type is <= 0) throw new Refused("type muss eine id aus channel.types sein (oder null).");
        var before = (await BookingRentlio.MapAsync(ctx.Data, ct)).FirstOrDefault(m => m.UnitId == unit.Id);
        if (before?.TypeId == type) return Answer("unchanged", $"„{unit.Name}“ ist schon so zugeordnet.");
        var why = await BookingRentlio.SetMapAsync(ctx, unit.Id, type, ct);
        var now = (await BookingRentlio.MapAsync(ctx.Data, ct)).FirstOrDefault(m => m.UnitId == unit.Id);
        if (now?.TypeId != type) throw new Refused(why is null ? "Nicht zugeordnet." : German(why));
        var message = type is null ? $"„{unit.Name}“ ist nicht mehr mit Rentlio verbunden." : $"„{unit.Name}“ ist jetzt Rentlio-Unit-Type „{now!.TypeName}“.";
        if (why is not null) message += " Hinweis: " + German(why);
        return Answer("applied", message, new JsonObject { ["unit"] = unit.Id, ["type"] = type },
            undoable ? Undo(ChannelRestore.Name, new JsonObject { ["unit"] = unit.Id, ["type"] = before?.TypeId }) : null);
    });
}
