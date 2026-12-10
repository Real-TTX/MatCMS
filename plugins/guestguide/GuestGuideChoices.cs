using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Every place where the guide used to decide something silently ("no WhatsApp number = the phone's", "no emergency number = 112", "no map link = Google
/// from the address", "no times = none") is an explicit choice since 0.5 (docs/guestguide-plugin.md §19). Each choice is stored on its row; a row written
/// before 0.5 has none, and <see cref="MigrateAsync"/> writes the one its old behaviour meant — the readers below infer the same while a row is not yet
/// migrated, so an old backup restored later shows exactly what it showed before. A guest sees only what is switched on AND filled in.
/// </summary>
public static class GuideChoices
{
    // ---- check-in and check-out: the house's times, the unit's own, or none -----------------------------------------------

    public const string TimesHouse = "house", TimesOwn = "own", TimesNone = "none";
    public static readonly string[] TimesModes = { TimesHouse, TimesOwn, TimesNone };
    /// <summary>The house's check-in and check-out (settings group "Aufenthalt"), used by every unit set to "wie das Haus".</summary>
    public const string HouseCheckInKey = "checkIn", HouseCheckOutKey = "checkOut";

    /// <summary>A unit's choice; before 0.5: its own times when it had any, else the house's (which were empty then — nothing shown, as before).</summary>
    public static string TimesMode(Unit u) => TimesModes.Contains(u.TimesMode) ? u.TimesMode : u.CheckIn.Length > 0 || u.CheckOut.Length > 0 ? TimesOwn : TimesHouse;

    /// <summary>The unit with the times a guest sees: the house's, its own, or none.</summary>
    public static Unit WithTimes(IPluginContext ctx, Unit u) => TimesMode(u) switch
    {
        TimesHouse => u with { CheckIn = Line(ctx.Settings.Get(HouseCheckInKey), 40), CheckOut = Line(ctx.Settings.Get(HouseCheckOutKey), 40) },
        TimesNone => u with { CheckIn = "", CheckOut = "" },
        _ => u
    };

    // ---- the host's WhatsApp: the phone number, a number of its own, or none ---------------------------------------------

    public const string WaPhone = "phone", WaOwn = "own", WaNone = "none";
    public static readonly string[] WhatsappModes = { WaPhone, WaOwn, WaNone };

    /// <summary>A help section's choice; before 0.5 an empty WhatsApp field meant "the phone's number".</summary>
    public static string WhatsappMode(Section s) => WhatsappModes.Contains(s.Get("host_whatsapp_mode")) ? s.Get("host_whatsapp_mode") : s.Get("host_whatsapp").Length > 0 ? WaOwn : WaPhone;

    /// <summary>The number the WhatsApp button opens ("" = no button).</summary>
    public static string HostWhatsapp(Section s) => WhatsappMode(s) switch { WaPhone => s.Get("host_phone"), WaOwn => s.Get("host_whatsapp"), _ => "" };

    // ---- the emergency number: shown (with its number) or not -----------------------------------------------------------

    public const string EmergencyOn = "on", EmergencyNone = "none";
    public static readonly string[] EmergencyModes = { EmergencyOn, EmergencyNone };
    public const string DefaultEmergency = "112";

    /// <summary>Before 0.5 the button was always there.</summary>
    public static string EmergencyMode(Section s) => EmergencyModes.Contains(s.Get("emergency_mode")) ? s.Get("emergency_mode") : EmergencyOn;

    /// <summary>The number of the emergency button ("" = no button). An unmigrated row without a number keeps the 112 it showed.</summary>
    public static string Emergency(Section s) => EmergencyMode(s) == EmergencyNone ? "" : s.Get("emergency") is { Length: > 0 } n ? n : s.Data.ContainsKey("emergency_mode") ? "" : DefaultEmergency;

    // ---- the route button: from the address, a link of its own, or none ------------------------------------------------

    public const string MapAddress = "address", MapOwn = "own", MapNone = "none";
    public static readonly string[] MapModes = { MapAddress, MapOwn, MapNone };
    /// <summary>The map service a route from the address opens (settings group "Aufenthalt").</summary>
    public const string MapProviderKey = "mapProvider";
    public static readonly string[] MapProviders = { "google", "apple", "osm" };

    /// <summary>Before 0.5: a link of its own when a usable (https) one was filled in, else a search for the address.</summary>
    public static string MapMode(string mode, string mapUrl) => MapModes.Contains(mode) ? mode : OwnMap(mapUrl).Length > 0 ? MapOwn : MapAddress;

    /// <summary>A map link of its own: only https (a map app opens it).</summary>
    public static string OwnMap(string? url) => SafeUrl(url) is { Length: > 0 } u && u.StartsWith("https://", StringComparison.Ordinal) ? u : "";
    public static string MapMode(Section s) => MapMode(s.Get("map_mode"), s.Get("map_url"));
    public static string MapMode(Entry e) => MapMode(e.MapMode, e.MapUrl);

    /// <summary>The route button's address ("" = no button).</summary>
    public static string Route(IPluginContext ctx, string mode, string mapUrl, string query) => MapMode(mode, mapUrl) switch
    {
        MapOwn => OwnMap(mapUrl),
        MapAddress => RouteFor(ctx.Settings.Get(MapProviderKey), query),
        _ => ""
    };

    public static string Route(IPluginContext ctx, Section s) => Route(ctx, s.Get("map_mode"), s.Get("map_url"), s.Get("address"));

    /// <summary>
    /// An entry's route. A place (<paramref name="byName"/>) is found by its NAME and address: the map then opens the place itself (reviews, hours),
    /// not only a pin on the street; an arrival point (the car park) by its address alone.
    /// </summary>
    public static string Route(IPluginContext ctx, Entry e, bool byName) =>
        Route(ctx, e.MapMode, e.MapUrl, byName && e.Address.Length > 0 && e.Name.Length > 0 ? e.Name + ", " + e.Address : e.Address);

    /// <summary>A search for an address on the chosen map service (Google Maps when nothing was chosen — what every guide did before).</summary>
    public static string RouteFor(string provider, string query)
    {
        var q = (query ?? "").Replace('\n', ' ').Trim();
        if (q.Length == 0) return "";
        var e = Uri.EscapeDataString(q);
        return provider switch
        {
            "apple" => "https://maps.apple.com/?q=" + e,
            "osm" => "https://www.openstreetmap.org/search?query=" + e,
            _ => "https://www.google.com/maps/search/?api=1&query=" + e
        };
    }

    // ---- the quick bar on a unit's home: Wi-Fi, times, the host ----------------------------------------------------------

    public const string QuickbarKey = "quickbar";
    public const string QuickWifi = "wifi", QuickTimes = "times", QuickHost = "host";
    public static readonly string[] QuickItems = { QuickWifi, QuickTimes, QuickHost };

    /// <summary>Whether the quick bar shows a piece. Never saved = all three, as before.</summary>
    public static bool Quick(IPluginContext ctx, string item)
    {
        var v = ctx.Settings.Get(QuickbarKey);
        return v.Split(',', StringSplitOptions.TrimEntries).Contains(item);
    }

    // ---- the onboarding steps of a personal link: which, and in what order ---------------------------------------------

    public const string StepsOption = "onboarding.steps";
    public const string StepTravel = "travel", StepTime = "time", StepCheckin = "checkin", StepKeys = "keys", StepStay = "stay", StepDeparture = "departure";
    public static readonly string[] Steps = { StepTravel, StepTime, StepCheckin, StepKeys, StepStay, StepDeparture };

    /// <summary>
    /// The steps in their order with on/off — stored as <c>travel,time,-checkin,…</c> (a minus = off). A step missing in the stored list (a newer
    /// version brought it) is added at its place in the default order, switched on; an unknown name is dropped.
    /// </summary>
    public static IReadOnlyList<(string Step, bool On)> ReadSteps(string stored)
    {
        var list = new List<(string, bool)>();
        foreach (var raw in (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var on = !raw.StartsWith('-');
            var name = raw.TrimStart('-');
            if (Steps.Contains(name) && list.All(x => x.Item1 != name)) list.Add((name, on));
        }
        for (var i = 0; i < Steps.Length; i++)
            if (list.All(x => x.Item1 != Steps[i])) list.Insert(Math.Min(i, list.Count), (Steps[i], true));
        return list;
    }

    public static string WriteSteps(IEnumerable<(string Step, bool On)> steps) => string.Join(",", steps.Select(s => (s.On ? "" : "-") + s.Step));

    public static async Task<IReadOnlyList<(string Step, bool On)>> StepsAsync(IPluginContext ctx, CancellationToken ct) =>
        ReadSteps(await new GuideStore(ctx.Data).OptionAsync(StepsOption, ct));

    // ---- the languages the guide is offered in --------------------------------------------------------------------------

    public const string LanguagesOption = "languages";

    /// <summary>
    /// The site's languages the guide is offered in: all of them while nothing was chosen (as before), else the chosen ones — the default language
    /// always, its texts are the ones every other language falls back on.
    /// </summary>
    public static IReadOnlyList<string> Offered(IReadOnlyList<string> siteLocales, string def, string stored)
    {
        var chosen = (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (chosen.Length == 0) return siteLocales;
        return siteLocales.Where(l => l == def || chosen.Contains(l)).ToList();
    }

    public static async Task<IReadOnlyList<string>> LanguagesAsync(IPluginContext ctx, CancellationToken ct) =>
        Offered(ctx.Site.Locales, GuideView.DefaultLocale(ctx), await new GuideStore(ctx.Data).OptionAsync(LanguagesOption, ct));

    // ---- the migration -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes every choice a row of before 0.5 made silently, so the back office shows it as chosen and the next edit does not change it: the units'
    /// times, the help sections' WhatsApp and emergency number (an empty number becomes the 112 it showed), the route of the arrival section and of
    /// every entry. Runs at every load (a restore of an older backup brings rows without them) and touches only rows that have no choice yet.
    /// </summary>
    public static async Task<int> MigrateAsync(IPluginContext ctx, CancellationToken ct)
    {
        // 0.6 stamps when a guest opens a link; a link made before that has no stamp, which must read "unknown", not "not opened"
        var since = new GuideStore(ctx.Data);
        if ((await since.OptionAsync(GuideGuests.OpenedSinceOption, ct)).Length == 0)
            await since.SetOptionAsync(GuideGuests.OpenedSinceOption, DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ct);
        var store = new GuideStore(ctx.Data);
        var changed = 0;
        foreach (var r in await store.Units.QueryAsync(DataQuery.Everything, ct))
        {
            if (TimesModes.Contains(r.Text("times_mode"))) continue;
            await store.Units.UpdateAsync(r.Id, new Dictionary<string, object?> { ["times_mode"] = TimesMode(GuideStore.UnitOf(r)) }, ct);
            changed++;
        }
        foreach (var r in await store.Sections.QueryAsync(DataQuery.Everything, ct))
        {
            var s = GuideStore.SectionOf(r);
            var data = s.Data.DeepClone() as JsonObject ?? new JsonObject();
            var dirty = false;
            if (s.Kind == SectionKind.Help)
            {
                if (!WhatsappModes.Contains(s.Get("host_whatsapp_mode"))) { data["host_whatsapp_mode"] = WhatsappMode(s); dirty = true; }
                if (!EmergencyModes.Contains(s.Get("emergency_mode")))
                {
                    data["emergency_mode"] = EmergencyOn;
                    if (s.Get("emergency").Length == 0) data["emergency"] = DefaultEmergency;
                    dirty = true;
                }
            }
            if (s.Kind == SectionKind.Arrival && !MapModes.Contains(s.Get("map_mode"))) { data["map_mode"] = MapMode(s); dirty = true; }
            if (!dirty) continue;
            await store.Sections.UpdateAsync(r.Id, new Dictionary<string, object?> { ["data"] = data.ToJsonString() }, ct);
            changed++;
        }
        foreach (var r in await store.Entries.QueryAsync(DataQuery.Everything, ct))
        {
            if (MapModes.Contains(r.Text("map_mode"))) continue;
            await store.Entries.UpdateAsync(r.Id, new Dictionary<string, object?> { ["map_mode"] = MapMode(GuideStore.EntryOf(r)) }, ct);
            changed++;
        }
        return changed;
    }
}
