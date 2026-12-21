using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The personal guest links as operations. A guest's name and dates are personal data: every one of them is marked <c>PersonalData</c>, so the site's
/// assistant never sends them to an outside model and an MCP key needs <c>guestguide:personal</c>. The link itself is in the answer of <c>guest.create</c>
/// only — afterwards nobody can read it again (only its hash is kept).
/// </summary>
public static partial class GuideOps
{
    public static readonly PluginOperationSpec GuestList = new("guest.list",
        "Alle persönlichen Gästelinks: id, name (so wird der Gast begrüßt, z. B. „Anna“ oder „Familie Muster“; first_name = derselbe Wert unter altem Namen), unit (slug und name), arrival, departure (JJJJ-MM-TT), locale (Sprache des Gastes), arrival_time " +
        "(vom Gast mitgeteilte Ankunftszeit, leer = noch nicht), source (booking = aus einer Direktbuchung, leer = von Hand), state (coming|here|left|ended|revoked), " +
        "opened_first und opened_last (wann der Gast den Link zuerst und zuletzt geöffnet hat, UTC; leer = noch nie), access, wifi_name, wifi_pass (eigener Türcode/Zugang " +
        "und eigenes WLAN dieses Gastes; leer = die Angaben der Unterkunft).",
        "{}", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec GuestRead = new("guest.read", "Ein Gästelink (id) mit allen Angaben (wie guest.list). Der Link selbst ist nicht lesbar – nur sein Fingerabdruck ist gespeichert.",
        """{"id":3}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec GuestCreate = new("guest.create",
        "Legt einen persönlichen Gästelink an (für Gäste eines Portals wie Booking.com oder Airbnb): name (Pflicht: so wird der Gast begrüßt, z. B. „Anna“ oder „Familie Muster“, höchstens 60 Zeichen; first_name wird ebenso verstanden), unit (id oder slug der Unterkunft), " +
        "arrival und departure (JJJJ-MM-TT), locale (Sprache des Gastes, ohne = Standardsprache), optional access, wifi_name, wifi_pass (eigener Türcode/Zugang und eigenes WLAN " +
        "für diesen Aufenthalt; sie gehen den Angaben der Unterkunft vor und zeigen sich nur ab dem Tag vor der Anreise). Die Antwort enthält url – den Link gibt es NUR in dieser Antwort.",
        """{"name":"Familie Muster","unit":"mir","arrival":"2027-07-03","departure":"2027-07-10","locale":"en"}""", PersonalData: true);
    public static readonly PluginOperationSpec GuestUpdate = new("guest.update",
        "Ändert einen Gästelink (id): name (oder first_name), unit, arrival, departure, locale, access, wifi_name, wifi_pass (\"\" = wieder die der Unterkunft) – nur die genannten. " +
        "Der Link bleibt derselbe. Ein hier gesetzter Name " +
        "bleibt auch bei einer Direktbuchung (deren nächste Mail überschreibt ihn nicht).", """{"id":3,"departure":"2027-07-11"}""", PersonalData: true);
    public static readonly PluginOperationSpec GuestRevoke = new("guest.revoke",
        "Sperrt einen Gästelink (id): er öffnet nicht mehr (Rückgängig gibt ihn wieder frei). Einen neuen Link erzeugt das Backoffice.", """{"id":3}""", PersonalData: true);
    public static readonly PluginOperationSpec GuestRemove = new("guest.remove", "Entfernt einen eben angelegten Gästelink (Rückgängig).", Internal: true, PersonalData: true);
    public static readonly PluginOperationSpec GuestRestore = new("guest.restore", "Stellt einen Gästelink wieder her, wie er vor einer Änderung war (Rückgängig).", Internal: true, PersonalData: true);

    private static void RegisterGuests(IPluginBuilder b)
    {
        static PluginOperationHandler H(Func<IPluginContext, JsonObject, CancellationToken, Task<JsonObject>> run) =>
            async (ctx, a, ct) => await run(ctx, a as JsonObject ?? new JsonObject(), ct);
        b.Operation(GuestList, H(GuestListAsync));
        b.Operation(GuestRead, H(GuestReadAsync));
        b.Operation(GuestCreate, H(GuestCreateAsync));
        b.Operation(GuestUpdate, H(GuestUpdateAsync));
        b.Operation(GuestRevoke, H(GuestRevokeAsync));
        b.Operation(GuestRemove, H(GuestRemoveAsync));
        b.Operation(GuestRestore, H(GuestRestoreAsync));
    }

    private static string StateOf(GuestLink g, DateOnly today, int days) =>
        g.Revoked ? "revoked" : !GuideGuests.Valid(g, today, days) ? "ended" : today < g.Arrival ? "coming" : today <= g.Departure ? "here" : "left";

    private static JsonObject GuestJson(GuestLink g, IReadOnlyDictionary<long, Unit> units, DateOnly today, int days) => new()
    {
        ["id"] = g.Id, ["name"] = g.Name, ["first_name"] = g.Name,
        ["unit"] = units.GetValueOrDefault(g.UnitId) is { } u ? new JsonObject { ["id"] = u.Id, ["slug"] = u.Slug, ["name"] = u.Name } : null,
        ["arrival"] = GuideGuests.DayText(g.Arrival), ["departure"] = GuideGuests.DayText(g.Departure), ["locale"] = g.Locale, ["arrival_time"] = g.ArrivalTime,
        ["source"] = g.FromBooking ? "booking" : "", ["state"] = StateOf(g, today, days), ["valid_until"] = GuideGuests.DayText(GuideGuests.Plus(g.Departure, days)),
        ["opened_first"] = Moment(g.OpenedFirst), ["opened_last"] = Moment(g.OpenedLast),
        ["access"] = g.Access, ["wifi_name"] = g.WifiName, ["wifi_pass"] = g.WifiPass
    };

    private static string Moment(DateTime? utc) =>
        utc is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : "";

    private static async Task<IReadOnlyDictionary<long, Unit>> UnitMapAsync(IPluginContext ctx, CancellationToken ct) =>
        (await new GuideStore(ctx.Data).UnitsAsync(ct)).ToDictionary(u => u.Id);

    /// <summary>The values of a create/update in the names <see cref="GuideGuests.SaveAsync"/> takes; <c>unit</c> may be an id or a slug.</summary>
    private static async Task<(Dictionary<string, string> Values, string? Problem)> GuestValuesAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var values = new Dictionary<string, string>();
        foreach (var f in new[] { "first_name", "arrival", "departure", "locale" }.Concat(GuideGuests.SecretFields))
            if (a.ContainsKey(f)) values[f] = Str(a, f);
        if (a.ContainsKey("name")) values["first_name"] = Str(a, "name");   // the newer word wins when both are sent
        if (a.ContainsKey("unit") || a.ContainsKey("unit_id"))
        {
            var store = new GuideStore(ctx.Data);
            var raw = Str(a, a.ContainsKey("unit") ? "unit" : "unit_id");
            var unit = long.TryParse(raw, out var id) ? await store.UnitAsync(id, ct) : await store.UnitBySlugAsync(Slug(raw), ct);
            if (unit is null) return (values, "Diese Unterkunft gibt es nicht.");
            values["unit_id"] = I(unit.Id);
        }
        return (values, null);
    }

    private static async Task<JsonObject> GuestListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var units = await UnitMapAsync(ctx, ct);
        var (today, days) = (GuideGuests.Today, GuideGuests.Days(ctx));
        var list = new JsonArray();
        foreach (var g in await GuideGuests.AllAsync(ctx.Data, ct)) list.Add(GuestJson(g, units, today, days));
        return Answer("applied", $"{list.Count} Gästelinks.", list);
    }

    private static async Task<JsonObject> GuestReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideGuests.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } g) return Failed("Diesen Gästelink gibt es nicht.");
        return Answer("applied", g.Name, GuestJson(g, await UnitMapAsync(ctx, ct), GuideGuests.Today, GuideGuests.Days(ctx)));
    }

    private static async Task<JsonObject> GuestCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (values, problem) = await GuestValuesAsync(ctx, a, ct);
        if (problem is not null) return Failed(problem);
        if (!values.ContainsKey("unit_id") && (await UnitMapAsync(ctx, ct)).Values.Where(u => u.Active).ToList() is [var only]) values["unit_id"] = I(only.Id);
        var saved = await GuideGuests.SaveAsync(ctx, 0, values, ct);
        if (saved.Link is not { } g) return Failed(saved.Error ?? "Nicht angelegt.");
        var token = await GuideGuests.MintAsync(ctx.Data, g.Id, true, ct);
        var o = GuestJson(g, await UnitMapAsync(ctx, ct), GuideGuests.Today, GuideGuests.Days(ctx));
        o["url"] = GuideGuests.Url(ctx, token, g.Locale);
        return Answer("applied", $"Gästelink für {g.Name} angelegt – der Link steht nur in dieser Antwort.", o, GuestRemove.Name, new JsonObject { ["id"] = g.Id });
    }

    private static JsonObject GuestState(GuestLink g) => new()
    {
        ["id"] = g.Id, ["first_name"] = g.Name, ["unit_id"] = I(g.UnitId), ["arrival"] = GuideGuests.DayText(g.Arrival), ["departure"] = GuideGuests.DayText(g.Departure),
        ["locale"] = g.Locale, ["revoked"] = g.Revoked, ["name_set"] = g.NameSet, ["access"] = g.Access, ["wifi_name"] = g.WifiName, ["wifi_pass"] = g.WifiPass
    };

    private static async Task<JsonObject> GuestUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideGuests.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } g) return Failed("Diesen Gästelink gibt es nicht.");
        var (values, problem) = await GuestValuesAsync(ctx, a, ct);
        if (problem is not null) return Failed(problem);
        if (values.Count == 0) return Answer("skipped-exists", "Nichts zu ändern.");
        var saved = await GuideGuests.SaveAsync(ctx, g.Id, values, ct);
        if (saved.Link is null) return Failed(saved.Error ?? "Nicht geändert.");
        return Answer("applied", $"Gästelink von {g.Name} geändert.", GuestJson(saved.Link, await UnitMapAsync(ctx, ct), GuideGuests.Today, GuideGuests.Days(ctx)),
            GuestRestore.Name, GuestState(g));
    }

    private static async Task<JsonObject> GuestRevokeAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideGuests.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } g) return Failed("Diesen Gästelink gibt es nicht.");
        if (g.Revoked) return Answer("skipped-exists", $"Der Gästelink von {g.Name} ist schon gesperrt.");
        await GuideGuests.SetRevokedAsync(ctx.Data, g.Id, true, ct);
        return Answer("applied", $"Gästelink von {g.Name} gesperrt.", null, GuestRestore.Name, GuestState(g));
    }

    private static async Task<JsonObject> GuestRemoveAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideGuests.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } g) return Answer("skipped-exists", "Schon entfernt.");
        await GuideGuests.DeleteAsync(ctx.Data, g.Id, ct);
        return Answer("applied", $"Gästelink von {g.Name} entfernt.");
    }

    private static async Task<JsonObject> GuestRestoreAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideGuests.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } g) return Failed("Diesen Gästelink gibt es nicht mehr.");
        var values = new Dictionary<string, string>();
        foreach (var f in new[] { "first_name", "unit_id", "arrival", "departure", "locale" }.Concat(GuideGuests.SecretFields)) if (a.ContainsKey(f)) values[f] = Str(a, f);
        // whose name it was goes back too (an undo journalled before 0.6 has none: then the restored name counts as the host's)
        bool? nameSet = a["name_set"] is JsonValue n && n.TryGetValue<bool>(out var ns) ? ns : null;
        var saved = await GuideGuests.SaveAsync(ctx, g.Id, values, ct, nameSet: nameSet);
        if (saved.Link is null) return Failed(saved.Error ?? "Nicht wiederhergestellt.");
        var revoked = a["revoked"] is JsonValue v && v.TryGetValue<bool>(out var r) && r;
        if (revoked != g.Revoked) await GuideGuests.SetRevokedAsync(ctx.Data, g.Id, revoked, ct);
        return Answer("applied", $"Gästelink von {g.Name} wiederhergestellt.");
    }
}
