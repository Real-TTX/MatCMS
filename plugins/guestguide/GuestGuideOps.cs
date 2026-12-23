using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The guide for other programs — the site's AI assistant, the cloud's MCP, the site's own MCP server (docs/plugin-system-v2.md §3.2a). Every write goes
/// through <see cref="GuideActions"/> like the back office's forms and answers with an <c>undo</c>. The units' secrets (Wi-Fi password, access code) are
/// never part of an ordinary answer: they have their own operations, marked as personal data, so the assistant never sends them to an outside model and
/// an MCP key needs <c>guestguide:personal</c> for them.
/// </summary>
public static partial class GuideOps
{
    private const string LocaleArg = "locale (optional: Sprache der Texte, z. B. \"en\"; ohne = Standardsprache der Website; Adressen, Telefonnummern und Links gelten für alle Sprachen)";

    public static readonly PluginOperationSpec UnitList = new("unit.list",
        "Alle Unterkünfte (Units) der Gästemappe: id, slug (Adresse /guide/{slug}), name, summary, times_mode (house = Zeiten des Hauses aus den Einstellungen, own = eigene " +
        "check_in/check_out, none = keine Zeiten zeigen), check_in, check_out, wifi_name, ob ein WLAN-Passwort und ein Zugang " +
        "gesetzt sind (wifi_pass_set, access_set), secret_mode (key = Geheimes nur über den QR-Link, open = für alle), active, source (übernommen aus einem anderen Plugin). " + LocaleArg + ".",
        "{}", Writes: false);
    public static readonly PluginOperationSpec UnitRead = new("unit.read",
        "Eine Unterkunft (id oder slug) mit allen Texten (summary, checkout_notes = vor der Abreise, appliances = Hinweise zu Geräten, ob_travel/ob_checkin/ob_keys = Schritte der " +
        "persönlichen Gästelinks: Anfahrt, Check-in, Schlüsselübergabe), ohne WLAN-Passwort und Zugangscode " +
        "(nur ob gesetzt). Dazu translations: welche Sprachen welche Felder übersetzt haben. " + LocaleArg + ".", """{"slug":"lavanda"}""", Writes: false);
    public static readonly PluginOperationSpec UnitCreate = new("unit.create",
        "Legt eine Unterkunft an: name (Pflicht), slug (optional, sonst aus dem Namen), summary, image (Bild aus der Mediathek /uploads/… oder https), times_mode " +
        "(house|own|none; ohne Angabe own, wenn Zeiten genannt sind, sonst house), check_in, check_out (Uhrzeit als Text, z. B. \"15:00\"; gelten bei times_mode own), wifi_name, checkout_notes, appliances (Text: Absätze, Listen mit \"- \", **fett**, [Link](https://…)), secret_mode (key|open), active; " +
        "für die persönlichen Gästelinks: ob_travel (Anfahrt und Parken), ob_checkin (was zum Check-in mitzubringen ist), ob_keys (wo und wann die Schlüssel übergeben werden – " +
        "OHNE Code; der Code gehört in access). " +
        "WLAN-Passwort und Zugang setzt unit.set_secrets. Eine neue Unterkunft bekommt ihren QR-Schlüssel selbst.",
        """{"name":"Apartment Lavanda","summary":"2 Schlafzimmer, Terrasse mit Meerblick","check_in":"15:00","check_out":"10:00","wifi_name":"Villa-Nika-Guest"}""");
    public static readonly PluginOperationSpec UnitUpdate = new("unit.update",
        "Ändert eine Unterkunft (id): dieselben Felder wie unit.create, nur die genannten. Mit locale werden name, summary, checkout_notes, appliances und die ob_-Texte als Übersetzung " +
        "gespeichert (leerer Text = Übersetzung entfernen). WLAN-Passwort und Zugang nicht hier, sondern mit unit.set_secrets.", """{"id":2,"locale":"en","summary":"2 bedrooms, terrace with sea view"}""");
    public static readonly PluginOperationSpec UnitDelete = new("unit.delete",
        "Schaltet eine Unterkunft (id) ab: ihre Seite antwortet nicht mehr, nichts wird gelöscht (Rückgängig schaltet sie wieder an).", """{"id":2}""");
    public static readonly PluginOperationSpec UnitSecrets = new("unit.secrets",
        "WLAN-Name und -Passwort und den Zugang (Schlüsselbox-Code, Türcode …) einer Unterkunft (id) lesen, mit dem QR-Link der Karte.", """{"id":2}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec UnitSetSecrets = new("unit.set_secrets",
        "Setzt WLAN-Passwort (wifi_pass), WLAN-Name (wifi_name) und/oder den Zugang (access) einer Unterkunft (id); mit locale den Zugangstext in dieser Sprache. " +
        "new_key: true erzeugt einen neuen QR-Schlüssel (alte Karten gelten dann nicht mehr).", """{"id":2,"wifi_pass":"Sommer2026"}""", PersonalData: true);
    public static readonly PluginOperationSpec UnitImport = new("unit.import",
        "Übernimmt Unterkünfte aus einem anderen Plugin, das sie führt (z. B. dem Buchungs-Plugin), als Kopie: neue werden angelegt, schon übernommene bekommen den Namen " +
        "neu, die Zeiten nur bei times_mode own. Ohne Argument alle; mit only eine Liste der Herkunft (\"booking:lavanda\").", "{}");

    public static readonly PluginOperationSpec SectionList = new("section.list",
        "Alle Abschnitte (Kacheln der Startseite) in ihrer Reihenfolge: id, kind (arrival = Ankommen, apartment = Dein Apartment, rules = Hausregeln, help = Hilfe & Notfall, " +
        "places = Orte/Tipps wie Strände, Essen, Einkaufen, Ausflüge, closing = Abschluss mit Bewerten/Wieder buchen, text = freier Text), slug, title (leer = Standardtitel der " +
        "Art in der Sprache des Gastes), icon, units (leer = für alle Unterkünfte), entries (Zahl), active. " + LocaleArg + ".", "{}", Writes: false);
    public static readonly PluginOperationSpec SectionRead = new("section.read",
        "Ein Abschnitt (id oder slug) mit seinen Feldern und allen Einträgen. Feste Felder je Art: arrival address, map_mode (address = Route aus der Adresse, own = eigener " +
        "Link map_url, none = kein Route-Knopf), map_url; help host_name (Name des Gastgebers, z. B. „Andrea“), host_phone, host_whatsapp_mode (phone = gleiche Nummer wie " +
        "host_phone, own = eigene Nummer host_whatsapp, none = kein WhatsApp), host_whatsapp, emergency_mode (on|none), emergency (die Nummer, z. B. 112); " +
        "closing book_url, code (Stammgast-Code). " + LocaleArg + ".", """{"slug":"food"}""", Writes: false);
    public static readonly PluginOperationSpec SectionCreate = new("section.create",
        "Legt einen Abschnitt an: kind (Pflicht, siehe section.list), title, intro (kurzer Text oben), body (Text unten), icon (Tabler-Name, z. B. ti-beach), units (Liste von " +
        "Unterkunfts-ids, leer = alle), active, und die festen Felder der Art (siehe section.read). Er erscheint erst, wenn er Inhalt hat.",
        """{"kind":"places","title":"Essen & Bars","icon":"ti-tools-kitchen-2"}""");
    public static readonly PluginOperationSpec SectionUpdate = new("section.update",
        "Ändert einen Abschnitt (id): dieselben Felder wie section.create außer kind, nur die genannten. Mit locale werden title, intro und body als Übersetzung gespeichert.",
        """{"id":5,"intro":"Unsere Lieblingsplätze in Biograd."}""");
    public static readonly PluginOperationSpec SectionMove = new("section.move",
        "Verschiebt einen Abschnitt (id) in der Reihenfolge: by -1 = einen Platz nach vorn, 1 = nach hinten.", """{"id":5,"by":-1}""");
    public static readonly PluginOperationSpec SectionDelete = new("section.delete",
        "Schaltet einen Abschnitt (id) ab (Gäste sehen ihn nicht mehr; Rückgängig schaltet ihn wieder an).", """{"id":5}""");

    public static readonly PluginOperationSpec EntryList = new("entry.list",
        "Die Einträge eines Abschnitts (section: id oder slug): id, name, category, text, address, map_mode (address|own|none), map_url, phone, whatsapp, web_url, hours, distance, discount, icon, image, units, active. " + LocaleArg + ".",
        """{"section":"food"}""", Writes: false);
    public static readonly PluginOperationSpec EntryRead = new("entry.read", "Ein Eintrag (id) mit allen Feldern und seinen Übersetzungen. " + LocaleArg + ".", """{"id":17}""", Writes: false);
    public static readonly PluginOperationSpec EntryCreate = new("entry.create",
        "Legt einen Eintrag in einem Abschnitt an (section: id oder slug; nicht in apartment/text). name (Pflicht). Je nach Art: places/help: category (z. B. Restaurant, Bar, " +
        "Sandstrand, Apotheke), text, address, map_mode (address = Route aus der Adresse, own = eigener Link map_url, none = kein Route-Knopf), map_url, phone, whatsapp (leer = kein WhatsApp), web_url, hours (Öffnungszeiten als Text), distance " +
        "(\"350 m · 5 min zu Fuß\"), discount (Rabatt-Hinweis, nur places), image; rules: icon (ti-smoking-no, ti-paw-off, ti-volume-off, ti-confetti-off, ti-swimming, ti-recycle, …) " +
        "und text; arrival: icon, text (Parken, Schlüssel, Anreise …), address; closing: name + web_url = ein Bewertungs-Knopf. units: Liste von Unterkunfts-ids (leer = alle).",
        """{"section":"food","name":"Konoba Marina","category":"Restaurant","address":"Obala kralja Petra Krešimira IV 12, Biograd","hours":"täglich 12–23 Uhr","phone":"+385 23 383 123","discount":"10 % mit dieser Gästemappe"}""");
    public static readonly PluginOperationSpec EntryUpdate = new("entry.update",
        "Ändert einen Eintrag (id): dieselben Felder wie entry.create, nur die genannten; section verschiebt ihn in einen anderen Abschnitt. Mit locale werden name, text, " +
        "category, hours, distance und discount als Übersetzung gespeichert.", """{"id":17,"locale":"en","hours":"daily 12 noon – 11 pm"}""");
    public static readonly PluginOperationSpec EntryDelete = new("entry.delete", "Schaltet einen Eintrag (id) ab (Rückgängig schaltet ihn wieder an).", """{"id":17}""");

    public static readonly PluginOperationSpec UnitRemove = new("unit.remove", "Entfernt eine eben angelegte Unterkunft (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec UnitRestore = new("unit.restore", "Stellt eine Unterkunft wieder her, wie sie vor einer Änderung war (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec UnitRestoreSecrets = new("unit.restore_secrets", "Stellt WLAN und Zugang einer Unterkunft wieder her (Rückgängig).", Internal: true, PersonalData: true);
    public static readonly PluginOperationSpec SectionOrder = new("section.order", "Setzt die Reihenfolge der Abschnitte zurück (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec SectionRemove = new("section.remove", "Entfernt einen eben angelegten Abschnitt (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec SectionRestore = new("section.restore", "Stellt einen Abschnitt wieder her, wie er vor einer Änderung war (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec EntryRemove = new("entry.remove", "Entfernt einen eben angelegten Eintrag (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec EntryRestore = new("entry.restore", "Stellt einen Eintrag wieder her, wie er vor einer Änderung war (Rückgängig).", Internal: true);

    public static void Register(IPluginBuilder b)
    {
        static PluginOperationHandler H(Func<IPluginContext, JsonObject, CancellationToken, Task<JsonObject>> run) =>
            async (ctx, a, ct) => await run(ctx, a as JsonObject ?? new JsonObject(), ct);
        b.Operation(UnitList, H(UnitListAsync));
        b.Operation(UnitRead, H(UnitReadAsync));
        b.Operation(UnitCreate, H(UnitCreateAsync));
        b.Operation(UnitUpdate, H(UnitUpdateAsync));
        b.Operation(UnitDelete, H((c, a, t) => SwitchOffAsync(c, "unit", a, t)));
        b.Operation(UnitSecrets, H(UnitSecretsAsync));
        b.Operation(UnitSetSecrets, H(UnitSetSecretsAsync));
        b.Operation(UnitImport, H(UnitImportAsync));
        b.Operation(SectionList, H(SectionListAsync));
        b.Operation(SectionRead, H(SectionReadAsync));
        b.Operation(SectionCreate, H(SectionCreateAsync));
        b.Operation(SectionUpdate, H(SectionUpdateAsync));
        b.Operation(SectionMove, H(SectionMoveAsync));
        b.Operation(SectionDelete, H((c, a, t) => SwitchOffAsync(c, "section", a, t)));
        b.Operation(EntryList, H(EntryListAsync));
        b.Operation(EntryRead, H(EntryReadAsync));
        b.Operation(EntryCreate, H(EntryCreateAsync));
        b.Operation(EntryUpdate, H(EntryUpdateAsync));
        b.Operation(EntryDelete, H((c, a, t) => SwitchOffAsync(c, "entry", a, t)));
        b.Operation(UnitRemove, H((c, a, t) => RemoveAsync(c, "unit", a, t)));
        b.Operation(UnitRestore, H(RestoreAsync));
        b.Operation(UnitRestoreSecrets, H(RestoreAsync));
        b.Operation(SectionOrder, H(SectionOrderAsync));
        b.Operation(SectionRemove, H((c, a, t) => RemoveAsync(c, "section", a, t)));
        b.Operation(SectionRestore, H(RestoreAsync));
        b.Operation(EntryRemove, H((c, a, t) => RemoveAsync(c, "entry", a, t)));
        b.Operation(EntryRestore, H(RestoreAsync));
        RegisterGuests(b);
        RegisterFields(b);
        b.Operation(OptionsRead, H(OptionsReadAsync));
        b.Operation(OptionsUpdate, H(OptionsUpdateAsync));
        b.Operation(OptionsRestore, H(OptionsRestoreAsync));
    }

    // ---- the guide's own options (0.5): onboarding steps and languages -------------------------------------------------

    public static readonly PluginOperationSpec OptionsRead = new("options.read",
        "Die Einstellungen der Gästemappe, die keine Website-Einstellungen sind: steps (die Schritte eines persönlichen Gästelinks in ihrer Reihenfolge, je " +
        "{step, on}; step ist travel = Anreise, time = Ankunftszeit, checkin = Check-in, keys = Schlüsselübergabe, stay = Vor Ort, departure = Abreise) und " +
        "languages (die Sprachen der Website, in denen die Mappe angeboten wird; all = true, solange alle).", "{}", Writes: false);
    public static readonly PluginOperationSpec OptionsUpdate = new("options.update",
        "Setzt steps (Liste in der gewünschten Reihenfolge, je {step, on}; fehlende Schritte kommen eingeschaltet an ihren Platz) und/oder languages (Liste von " +
        "Sprachkürzeln der Website; die Standardsprache ist immer dabei; leere Liste oder alle = alle Sprachen).",
        """{"steps":[{"step":"keys","on":true},{"step":"travel","on":false}],"languages":["de","en"]}""");
    public static readonly PluginOperationSpec OptionsRestore = new("options.restore", "Setzt die Optionen zurück (Rückgängig).", Internal: true);

    private static async Task<JsonObject> OptionsStateAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        return new JsonObject { ["steps"] = await store.OptionAsync(GuideChoices.StepsOption, ct), ["languages"] = await store.OptionAsync(GuideChoices.LanguagesOption, ct) };
    }

    private static async Task<JsonObject> OptionsReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var steps = new JsonArray((await GuideChoices.StepsAsync(ctx, ct)).Select(s => (JsonNode)new JsonObject { ["step"] = s.Step, ["on"] = s.On }).ToArray());
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        return Answer("applied", "Optionen der Gästemappe.", new JsonObject
        {
            ["steps"] = steps, ["languages"] = new JsonArray(langs.Select(l => (JsonNode)l).ToArray()), ["all"] = langs.Count == ctx.Site.Locales.Count,
            ["site_languages"] = new JsonArray(ctx.Site.Locales.Select(l => (JsonNode)l).ToArray())
        });
    }

    private static async Task<JsonObject> OptionsUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var before = await OptionsStateAsync(ctx, ct);
        if (a["steps"] is JsonArray steps)
        {
            var list = new List<(string, bool)>();
            foreach (var s in steps.OfType<JsonObject>())
            {
                var name = Str(s, "step");
                if (!GuideChoices.Steps.Contains(name)) return Failed($"Den Schritt „{name}“ gibt es nicht (travel, time, checkin, keys, stay, departure).");
                list.Add((name, s["on"] is not JsonValue v || !v.TryGetValue<bool>(out var on) || on));
            }
            await store.SetOptionAsync(GuideChoices.StepsOption, GuideChoices.WriteSteps(GuideChoices.ReadSteps(GuideChoices.WriteSteps(list))), ct);
        }
        if (a["languages"] is JsonArray languages)
        {
            var wanted = languages.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList();
            if (wanted.FirstOrDefault(l => !ctx.Site.Locales.Contains(l)) is { } bad) return Failed($"Die Website hat die Sprache „{bad}“ nicht (vorhanden: {string.Join(", ", ctx.Site.Locales)}).");
            var def = GuideView.DefaultLocale(ctx);
            var chosen = ctx.Site.Locales.Where(l => l == def || wanted.Contains(l)).ToList();
            await store.SetOptionAsync(GuideChoices.LanguagesOption, wanted.Count == 0 || chosen.Count == ctx.Site.Locales.Count ? "" : string.Join(",", chosen), ct);
        }
        return Answer("applied", "Optionen gespeichert.", (await OptionsReadAsync(ctx, a, ct))["data"]?.DeepClone(), OptionsRestore.Name, before);
    }

    private static async Task<JsonObject> OptionsRestoreAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        await store.SetOptionAsync(GuideChoices.StepsOption, Str(a, "steps"), ct);
        await store.SetOptionAsync(GuideChoices.LanguagesOption, Str(a, "languages"), ct);
        return Answer("applied", "Optionen zurückgesetzt.");
    }

    // ---- answers ----------------------------------------------------------------------------------------------------

    private static JsonObject Answer(string status, string message, JsonNode? data = null, string? undo = null, JsonObject? undoArgs = null)
    {
        var o = new JsonObject { ["status"] = status, ["message"] = message };
        if (data is not null) o["data"] = data;
        if (undo is not null) o["undo"] = new JsonObject { ["name"] = undo, ["args"] = undoArgs ?? new JsonObject() };
        return o;
    }

    private static JsonObject Failed(string message) => Answer("failed", message);

    private static string Str(JsonObject a, string key) => a[key] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "1" : "0",
        JsonValue v => v.ToJsonString(),
        JsonArray arr => string.Join(",", arr.Select(x => x?.ToString() ?? "")),
        _ => ""
    };

    private static long Long(JsonObject a, string key) =>
        a[key] is JsonValue v && (v.TryGetValue<long>(out var l) || (v.TryGetValue<string>(out var s) && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out l))) ? l : 0;

    /// <summary>The values an operation names among the allowed fields, as the actions take them.</summary>
    private static Dictionary<string, string> Values(JsonObject a, IEnumerable<string> allowed, params string[] except)
    {
        var values = new Dictionary<string, string>();
        foreach (var f in allowed)
            if (!except.Contains(f) && a.ContainsKey(f)) values[f] = Str(a, f);
        return values;
    }

    private static string? Locale(IPluginContext ctx, JsonObject a, out string? problem)
    {
        problem = null;
        var l = Str(a, "locale").Trim();
        if (l.Length == 0) return null;
        if (!ctx.Site.Locales.Contains(l)) { problem = $"Die Website hat die Sprache „{l}“ nicht (vorhanden: {string.Join(", ", ctx.Site.Locales)})."; return null; }
        return l;
    }

    private static async Task<(GuideTexts Texts, string Locale)> TextsAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var def = GuideView.DefaultLocale(ctx);
        var l = Locale(ctx, a, out _) ?? def;
        return (l == def ? GuideTexts.None : await new GuideStore(ctx.Data).TextsAsync(l, ct), l);
    }

    private static async Task<JsonObject> TranslationsOfAsync(GuideStore store, string kind, long id, CancellationToken ct, bool secrets = false)
    {
        var o = new JsonObject();
        foreach (var (l, fields) in await store.TextsOfAsync(kind, id, ct))
            o[l] = new JsonArray(fields.Keys.Where(f => kind != "unit" || !GuideFields.IsKey(f) && (secrets || !GuideActions.SecretFields.Contains(f))).Select(f => (JsonNode)f).ToArray());
        return o;
    }

    // ---- units ------------------------------------------------------------------------------------------------------

    private static JsonObject UnitJson(Unit u) => new()
    {
        ["id"] = u.Id, ["slug"] = u.Slug, ["name"] = u.Name, ["summary"] = u.Summary, ["image"] = u.Image, ["times_mode"] = GuideChoices.TimesMode(u), ["check_in"] = u.CheckIn, ["check_out"] = u.CheckOut,
        ["wifi_name"] = u.WifiName, ["wifi_pass_set"] = u.WifiPass.Length > 0, ["access_set"] = u.Access.Length > 0, ["secret_mode"] = u.SecretMode,
        ["wifi_qr"] = u.WifiQr, ["active"] = u.Active, ["source"] = u.Source, ["url"] = GuidePublic.Root + "/" + u.Slug
    };

    private static async Task<Unit?> FindUnitAsync(GuideStore store, JsonObject a, CancellationToken ct) =>
        Long(a, "id") is > 0 and var id ? await store.UnitAsync(id, ct) : Str(a, "slug") is { Length: > 0 } slug ? await store.UnitBySlugAsync(GuideText.Slug(slug), ct) : null;

    private static async Task<JsonObject> UnitListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var list = new JsonArray();
        foreach (var u in await new GuideStore(ctx.Data).UnitsAsync(ct)) list.Add(UnitJson(texts.For(u, l)));
        return Answer("applied", $"{list.Count} Unterkünfte.", list);
    }

    private static async Task<JsonObject> UnitReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindUnitAsync(store, a, ct) is not { } u) return Failed("Diese Unterkunft gibt es nicht.");
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var o = UnitJson(texts.For(u, l));
        var shown = texts.For(u, l);
        o["checkout_notes"] = shown.CheckoutNotes;
        o["appliances"] = shown.Appliances;
        o["ob_travel"] = shown.ObTravel;
        o["ob_checkin"] = shown.ObCheckin;
        o["ob_keys"] = shown.ObKeys;
        o["translations"] = await TranslationsOfAsync(store, "unit", u.Id, ct);
        return Answer("applied", u.Name, o);
    }

    private static async Task<JsonObject> UnitCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var values = Values(a, GuideActions.UnitFieldNames, GuideActions.SecretFields);
        var r = await GuideActions.SaveUnitAsync(ctx, 0, values, null, ct);
        if (r.Error is not null) return Failed(r.Error);
        var u = (await new GuideStore(ctx.Data).UnitAsync(r.Id, ct))!;
        return Answer("applied", $"Unterkunft „{u.Name}“ angelegt (/guide/{u.Slug}).", UnitJson(u), UnitRemove.Name, new JsonObject { ["id"] = u.Id });
    }

    private static async Task<JsonObject> UnitUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindUnitAsync(store, a, ct) is not { } u) return Failed("Diese Unterkunft gibt es nicht.");
        var locale = Locale(ctx, a, out var problem);
        if (problem is not null) return Failed(problem);
        var before = await GuideActions.StateAsync(ctx, "unit", u.Id, false, ct);
        var values = Values(a, GuideActions.UnitFieldNames, GuideActions.SecretFields);
        if (values.Count == 0) return Answer("skipped-exists", "Nichts zu ändern (WLAN-Passwort und Zugang setzt unit.set_secrets).");
        var r = await GuideActions.SaveUnitAsync(ctx, u.Id, values, locale, ct);
        if (r.Error is not null) return Failed(r.Error);
        return Answer("applied", $"Unterkunft „{u.Name}“ geändert.", UnitJson((await store.UnitAsync(u.Id, ct))!), UnitRestore.Name, before);
    }

    private static async Task<JsonObject> UnitSecretsAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindUnitAsync(store, a, ct) is not { } u) return Failed("Diese Unterkunft gibt es nicht.");
        var def = GuideView.DefaultLocale(ctx);
        var access = new JsonObject { [def] = u.Access };
        foreach (var (l, fields) in await store.TextsOfAsync("unit", u.Id, ct))
            if (fields.TryGetValue("access", out var t)) access[l] = t;
        return Answer("applied", u.Name, new JsonObject
        {
            ["id"] = u.Id, ["wifi_name"] = u.WifiName, ["wifi_pass"] = u.WifiPass, ["access"] = access, ["card_url"] = GuidePrint.CardUrl(ctx, u, def)
        });
    }

    private static async Task<JsonObject> UnitSetSecretsAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindUnitAsync(store, a, ct) is not { } u) return Failed("Diese Unterkunft gibt es nicht.");
        var locale = Locale(ctx, a, out var problem);
        if (problem is not null) return Failed(problem);
        var before = await GuideActions.StateAsync(ctx, "unit", u.Id, true, ct);
        var values = Values(a, new[] { "wifi_name", "wifi_pass", "access" });
        if (locale is not null && locale != GuideView.DefaultLocale(ctx)) values.Remove("wifi_pass");
        if (values.Count > 0)
        {
            var r = await GuideActions.SaveUnitAsync(ctx, u.Id, values, locale, ct);
            if (r.Error is not null) return Failed(r.Error);
        }
        var renewed = a["new_key"] is JsonValue nk && nk.TryGetValue<bool>(out var yes) && yes;
        if (renewed) await GuideActions.NewQrKeyAsync(ctx, u.Id, ct);
        if (values.Count == 0 && !renewed) return Answer("skipped-exists", "Nichts zu ändern.");
        return Answer("applied", $"Geheimes von „{u.Name}“ gesetzt" + (renewed ? ", neuer QR-Schlüssel – die Karten neu drucken." : "."), null, UnitRestoreSecrets.Name, before);
    }

    private static async Task<JsonObject> UnitImportAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var only = a["only"] is JsonArray arr ? arr.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToHashSet() : null;
        var offered = await GuideActions.OfferedAsync(ctx, ct);
        if (offered.Count == 0) return Answer("skipped-exists", "Kein Plugin bietet Unterkünfte an (z. B. das Buchungs-Plugin ist nicht an).");
        var before = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Select(u => u.Id).ToHashSet();
        var (created, updated) = await GuideActions.ImportAsync(ctx, only, ct);
        var made = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => !before.Contains(u.Id)).ToList();
        // undo removes what was new; an update of a known unit's name and times is not taken back
        return Answer("applied", $"{created} Unterkünfte angelegt, {updated} aktualisiert.", new JsonArray(made.Select(u => (JsonNode)UnitJson(u)).ToArray()),
            made.Count > 0 ? UnitRemove.Name : null, made.Count > 0 ? new JsonObject { ["ids"] = new JsonArray(made.Select(u => (JsonNode)u.Id).ToArray()) } : null);
    }

    // ---- sections ---------------------------------------------------------------------------------------------------

    private static JsonObject SectionJson(IPluginContext ctx, Section s, int entries) => new()
    {
        ["id"] = s.Id, ["kind"] = s.Kind, ["slug"] = s.Slug, ["title"] = s.Title, ["shown_title"] = GuidePublic.TitleOf(ctx, s), ["intro"] = s.Intro, ["body"] = s.Body,
        ["icon"] = s.ShownIcon, ["units"] = new JsonArray(s.Units.Select(x => (JsonNode)x).ToArray()), ["entries"] = entries, ["active"] = s.Active,
        ["data"] = s.Data.DeepClone(),
        // the choices as they apply (also for a row the migration has not reached yet)
        ["choices"] = s.Kind switch
        {
            SectionKind.Help => new JsonObject { ["host_whatsapp_mode"] = GuideChoices.WhatsappMode(s), ["emergency_mode"] = GuideChoices.EmergencyMode(s) },
            SectionKind.Arrival => new JsonObject { ["map_mode"] = GuideChoices.MapMode(s) },
            _ => new JsonObject()
        }
    };

    private static async Task<Section?> FindSectionAsync(GuideStore store, JsonObject a, string key, CancellationToken ct)
    {
        if (Long(a, key) is > 0 and var id) return await store.SectionAsync(id, ct);
        var slug = Str(a, key == "id" ? "slug" : key);
        return slug.Length > 0 && !long.TryParse(slug, out _) ? await store.SectionBySlugAsync(GuideText.Slug(slug), ct) : null;
    }

    private static async Task<JsonObject> SectionListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var entries = await store.AllEntriesAsync(ct);
        var list = new JsonArray();
        foreach (var s in await store.SectionsAsync(ct)) list.Add(SectionJson(ctx, texts.For(s, l), entries.Count(e => e.SectionId == s.Id)));
        return Answer("applied", $"{list.Count} Abschnitte.", list);
    }

    private static async Task<JsonObject> SectionReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindSectionAsync(store, a, "id", ct) is not { } s) return Failed("Diesen Abschnitt gibt es nicht.");
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var entries = await store.EntriesAsync(s.Id, ct);
        var o = SectionJson(ctx, texts.For(s, l), entries.Count);
        o["items"] = new JsonArray(entries.Select(e => (JsonNode)EntryJson(texts.For(e, l))).ToArray());
        o["translations"] = await TranslationsOfAsync(store, "section", s.Id, ct);
        return Answer("applied", GuidePublic.TitleOf(ctx, s), o);
    }

    private static async Task<JsonObject> SectionCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var kind = Str(a, "kind").Trim();
        if (!SectionKind.IsKnown(kind)) return Failed($"kind muss eins sein von: {string.Join(", ", SectionKind.All)}.");
        var r = await GuideActions.SaveSectionAsync(ctx, 0, kind, Values(a, GuideActions.SectionFieldNames.Append("preset")), null, ct);
        if (r.Error is not null) return Failed(r.Error);
        var s = (await new GuideStore(ctx.Data).SectionAsync(r.Id, ct))!;
        return Answer("applied", $"Abschnitt „{GuidePublic.TitleOf(ctx, s)}“ angelegt.", SectionJson(ctx, s, 0), SectionRemove.Name, new JsonObject { ["id"] = s.Id });
    }

    private static async Task<JsonObject> SectionUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindSectionAsync(store, a, "id", ct) is not { } s) return Failed("Diesen Abschnitt gibt es nicht.");
        var locale = Locale(ctx, a, out var problem);
        if (problem is not null) return Failed(problem);
        var before = await GuideActions.StateAsync(ctx, "section", s.Id, false, ct);
        var values = Values(a, GuideActions.SectionFieldNames);
        if (values.Count == 0) return Answer("skipped-exists", "Nichts zu ändern.");
        var r = await GuideActions.SaveSectionAsync(ctx, s.Id, null, values, locale, ct);
        if (r.Error is not null) return Failed(r.Error);
        var now = (await store.SectionAsync(s.Id, ct))!;
        return Answer("applied", $"Abschnitt „{GuidePublic.TitleOf(ctx, now)}“ geändert.", SectionJson(ctx, now, (await store.EntriesAsync(s.Id, ct)).Count), SectionRestore.Name, before);
    }

    private static async Task<JsonObject> SectionMoveAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindSectionAsync(store, a, "id", ct) is not { } s) return Failed("Diesen Abschnitt gibt es nicht.");
        var by = Math.Sign(Long(a, "by") != 0 ? Long(a, "by") : (a["by"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0));
        if (by == 0) return Failed("by muss -1 oder 1 sein.");
        var order = new JsonArray((await store.SectionsAsync(ct)).Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["sort"] = x.Sort }).ToArray());
        await GuideActions.MoveAsync(store.Sections, DataQuery.Everything, s.Id, by, ct);
        return Answer("applied", $"Abschnitt „{GuidePublic.TitleOf(ctx, s)}“ verschoben.", null, SectionOrder.Name, new JsonObject { ["order"] = order });
    }

    private static async Task<JsonObject> SectionOrderAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (a["order"] is not JsonArray order) return Failed("order fehlt.");
        foreach (var o in order.OfType<JsonObject>())
            if (Long(o, "id") is > 0 and var id && await store.Sections.GetAsync(id, ct) is not null)
                await store.Sections.UpdateAsync(id, new Dictionary<string, object?> { ["sort"] = Long(o, "sort") }, ct);
        return Answer("applied", "Reihenfolge wiederhergestellt.");
    }

    // ---- entries ----------------------------------------------------------------------------------------------------

    private static JsonObject EntryJson(Entry e) => new()
    {
        ["id"] = e.Id, ["section"] = e.SectionId, ["name"] = e.Name, ["category"] = e.Category, ["text"] = e.Text, ["icon"] = e.Icon, ["image"] = e.Image, ["address"] = e.Address,
        ["map_mode"] = GuideChoices.MapMode(e), ["map_url"] = e.MapUrl, ["phone"] = e.Phone, ["whatsapp"] = e.Whatsapp, ["web_url"] = e.WebUrl, ["hours"] = e.Hours, ["distance"] = e.Distance, ["discount"] = e.Discount,
        ["units"] = new JsonArray(e.Units.Select(x => (JsonNode)x).ToArray()), ["active"] = e.Active
    };

    private static async Task<JsonObject> EntryListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindSectionAsync(store, a, "section", ct) is not { } s) return Failed("Diesen Abschnitt gibt es nicht (section: id oder slug).");
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var list = new JsonArray((await store.EntriesAsync(s.Id, ct)).Select(e => (JsonNode)EntryJson(texts.For(e, l))).ToArray());
        return Answer("applied", $"{list.Count} Einträge in „{GuidePublic.TitleOf(ctx, s)}“.", list);
    }

    private static async Task<JsonObject> EntryReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await store.EntryAsync(Long(a, "id"), ct) is not { } e) return Failed("Diesen Eintrag gibt es nicht.");
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var o = EntryJson(texts.For(e, l));
        o["translations"] = await TranslationsOfAsync(store, "entry", e.Id, ct);
        return Answer("applied", e.Name, o);
    }

    private static async Task<JsonObject> EntryCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await FindSectionAsync(store, a, "section", ct) is not { } s) return Failed("Diesen Abschnitt gibt es nicht (section: id oder slug).");
        var r = await GuideActions.SaveEntryAsync(ctx, 0, s.Id, Values(a, GuideActions.EntryFieldNames), null, ct);
        if (r.Error is not null) return Failed(r.Error);
        var e = (await store.EntryAsync(r.Id, ct))!;
        return Answer("applied", $"Eintrag „{e.Name}“ in „{GuidePublic.TitleOf(ctx, s)}“ angelegt.", EntryJson(e), EntryRemove.Name, new JsonObject { ["id"] = e.Id });
    }

    private static async Task<JsonObject> EntryUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await store.EntryAsync(Long(a, "id"), ct) is not { } e) return Failed("Diesen Eintrag gibt es nicht.");
        var locale = Locale(ctx, a, out var problem);
        if (problem is not null) return Failed(problem);
        var before = await GuideActions.StateAsync(ctx, "entry", e.Id, false, ct);
        var values = Values(a, GuideActions.EntryFieldNames);
        if (a.ContainsKey("section") && await FindSectionAsync(store, a, "section", ct) is { } to) values["section_id"] = to.Id.ToString(CultureInfo.InvariantCulture);
        if (values.Count == 0) return Answer("skipped-exists", "Nichts zu ändern.");
        var r = await GuideActions.SaveEntryAsync(ctx, e.Id, e.SectionId, values, locale, ct);
        if (r.Error is not null) return Failed(r.Error);
        return Answer("applied", $"Eintrag „{e.Name}“ geändert.", EntryJson((await store.EntryAsync(e.Id, ct))!), EntryRestore.Name, before);
    }

    // ---- switch off, remove, restore --------------------------------------------------------------------------------

    private static IDataTable TableOf(GuideStore store, string kind) => kind switch { "unit" => store.Units, "section" => store.Sections, "field" => store.Fields, _ => store.Entries };

    private static string RestoreName(string kind) => kind switch { "unit" => UnitRestore.Name, "section" => SectionRestore.Name, "field" => FieldRestore.Name, _ => EntryRestore.Name };

    private static async Task<JsonObject> SwitchOffAsync(IPluginContext ctx, string kind, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        long id = kind switch
        {
            "unit" => (await FindUnitAsync(store, a, ct))?.Id ?? 0,
            "section" => (await FindSectionAsync(store, a, "id", ct))?.Id ?? 0,
            _ => Long(a, "id")
        };
        var table = TableOf(store, kind);
        if (id <= 0 || await table.GetAsync(id, ct) is not { } row) return Failed("Das gibt es nicht.");
        if (!(row.IsNull("active") || row.Bool("active"))) return Answer("skipped-exists", "Ist schon abgeschaltet.");
        var before = await GuideActions.StateAsync(ctx, kind, id, false, ct);
        await table.UpdateAsync(id, new Dictionary<string, object?> { ["active"] = 0L }, ct);
        return Answer("applied", "Abgeschaltet.", null, RestoreName(kind), before);
    }

    private static async Task<JsonObject> RemoveAsync(IPluginContext ctx, string kind, JsonObject a, CancellationToken ct)
    {
        var ids = a["ids"] is JsonArray arr ? arr.Select(x => x is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0).Where(x => x > 0).ToList() : new List<long> { Long(a, "id") };
        var n = 0;
        foreach (var id in ids.Where(x => x > 0))
        {
            switch (kind)
            {
                case "unit": await GuideActions.DeleteUnitAsync(ctx, id, ct); break;
                case "section": await GuideActions.DeleteSectionAsync(ctx, id, ct); break;
                case "field": await GuideFields.DeleteAsync(ctx.Data, id, ct); break;
                default: await GuideActions.DeleteEntryAsync(ctx, id, ct); break;
            }
            n++;
        }
        return Answer(n > 0 ? "applied" : "skipped-exists", $"{n} entfernt.");
    }

    private static async Task<JsonObject> RestoreAsync(IPluginContext ctx, JsonObject a, CancellationToken ct) =>
        await GuideActions.RestoreAsync(ctx, a, ct) ? Answer("applied", "Wiederhergestellt.") : Failed("Das gibt es nicht mehr.");
}

/// <summary>The icons the back office offers (a Tabler name and the key of its label). Anything else a Tabler name typed through an operation.</summary>
public static class GuideIcons
{
    public static readonly (string Icon, string Key)[] Rules =
    {
        ("ti-smoking-no", "guestguide.icon.noSmoking"), ("ti-paw-off", "guestguide.icon.noPets"), ("ti-paw", "guestguide.icon.pets"), ("ti-volume-off", "guestguide.icon.quiet"),
        ("ti-confetti-off", "guestguide.icon.noParty"), ("ti-users", "guestguide.icon.visitors"), ("ti-swimming", "guestguide.icon.pool"), ("ti-recycle", "guestguide.icon.waste"),
        ("ti-bulb", "guestguide.icon.energy"), ("ti-air-conditioning", "guestguide.icon.aircon"), ("ti-shoe", "guestguide.icon.shoes"), ("ti-bath", "guestguide.icon.towels"),
        ("ti-grill", "guestguide.icon.grill"), ("ti-umbrella", "guestguide.icon.umbrella"), ("ti-wind", "guestguide.icon.wind"),
        ("ti-alert-triangle", "guestguide.icon.warning"), ("ti-flame-off", "guestguide.icon.noFire"), ("ti-key", "guestguide.icon.key"), ("ti-clock", "guestguide.icon.time"),
        ("ti-baby-carriage", "guestguide.icon.children"), ("ti-parking", "guestguide.icon.parking"), ("ti-info-circle", "guestguide.icon.info")
    };

    public static readonly (string Icon, string Key)[] Info =
    {
        ("ti-parking", "guestguide.icon.parking"), ("ti-key", "guestguide.icon.key"), ("ti-car", "guestguide.icon.car"), ("ti-plane", "guestguide.icon.plane"),
        ("ti-bus", "guestguide.icon.bus"), ("ti-ship", "guestguide.icon.ferry"), ("ti-door", "guestguide.icon.door"), ("ti-clock", "guestguide.icon.time"),
        ("ti-map-pin", "guestguide.icon.place"), ("ti-info-circle", "guestguide.icon.info")
    };

    /// <summary>For the host's own fields (0.9).</summary>
    public static readonly (string Icon, string Key)[] Field =
    {
        ("ti-key", "guestguide.icon.key"), ("ti-lock", "guestguide.icon.lock"), ("ti-fence", "guestguide.icon.gate"), ("ti-door", "guestguide.icon.door"),
        ("ti-parking", "guestguide.icon.parking"), ("ti-car", "guestguide.icon.car"), ("ti-bike", "guestguide.icon.bike"), ("ti-elevator", "guestguide.icon.elevator"),
        ("ti-building-warehouse", "guestguide.icon.storage"), ("ti-bell", "guestguide.icon.bell"), ("ti-wifi", "guestguide.icon.wifi"), ("ti-swimming", "guestguide.icon.pool"),
        ("ti-recycle", "guestguide.icon.waste"), ("ti-clock", "guestguide.icon.time"), ("ti-map-pin", "guestguide.icon.place"), ("ti-info-circle", "guestguide.icon.info")
    };

    public static readonly (string Icon, string Key)[] Review =
    {
        ("ti-brand-google", "guestguide.icon.google"), ("ti-brand-airbnb", "guestguide.icon.airbnb"), ("ti-star", "guestguide.icon.star"), ("ti-world", "guestguide.icon.web")
    };

    public static readonly (string Icon, string Key)[] Section =
    {
        ("ti-map-pin", "guestguide.icon.place"), ("ti-home", "guestguide.icon.home"), ("ti-list-check", "guestguide.icon.rules"), ("ti-lifebuoy", "guestguide.icon.help"),
        ("ti-beach", "guestguide.icon.beach"), ("ti-shopping-cart", "guestguide.icon.shopping"), ("ti-tools-kitchen-2", "guestguide.icon.food"), ("ti-glass-full", "guestguide.icon.bar"),
        ("ti-coffee", "guestguide.icon.coffee"), ("ti-route", "guestguide.icon.trip"), ("ti-ship", "guestguide.icon.ferry"), ("ti-bike", "guestguide.icon.bike"),
        ("ti-mountain", "guestguide.icon.hiking"), ("ti-swimming", "guestguide.icon.pool"), ("ti-car", "guestguide.icon.car"), ("ti-pill", "guestguide.icon.pharmacy"),
        ("ti-first-aid-kit", "guestguide.icon.doctor"), ("ti-heart", "guestguide.icon.heart"), ("ti-star", "guestguide.icon.star"), ("ti-sun", "guestguide.icon.sun"),
        ("ti-camera", "guestguide.icon.sights"), ("ti-wifi", "guestguide.icon.wifi"), ("ti-info-circle", "guestguide.icon.info")
    };
}
