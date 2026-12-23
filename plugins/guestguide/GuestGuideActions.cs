using System.Globalization;
using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Every change to the guide — the back office's forms and the operations (AI, MCP) go through here, so both clean, check and store alike. Values come
/// in as strings by field name; only the fields named are changed. A language other than the site's default writes the translatable fields into the
/// translations and everything else (addresses, phones, links) into the row, which is the same in every language.
/// </summary>
public static class GuideActions
{
    private enum K { Line, Text, Url, Image, Icon, Bool, Ids, Slug }

    private static readonly Dictionary<string, (K Kind, int Max)> UnitFields = new()
    {
        ["name"] = (K.Line, 120), ["slug"] = (K.Slug, 60), ["summary"] = (K.Line, 300), ["image"] = (K.Image, 500), ["wifi_name"] = (K.Line, 100),
        ["wifi_pass"] = (K.Line, 100), ["access"] = (K.Text, 2000), ["check_in"] = (K.Line, 40), ["check_out"] = (K.Line, 40),
        ["checkout_notes"] = (K.Text, 3000), ["appliances"] = (K.Text, 6000), ["secret_mode"] = (K.Line, 10), ["wifi_qr"] = (K.Bool, 0), ["active"] = (K.Bool, 0),
        // the onboarding of a personal link (§18): how to get here, what the check-in asks, where and when the keys are handed over — none of them secret
        ["ob_travel"] = (K.Text, 3000), ["ob_checkin"] = (K.Text, 2000), ["ob_keys"] = (K.Text, 2000),
        // 0.5: which check-in/-out a guest sees — the house's, the unit's own, none (GuideChoices)
        ["times_mode"] = (K.Line, 10)
    };

    /// <summary>The unit's secrets: never in an answer or an undo of an operation that is not marked as personal data.</summary>
    public static readonly string[] SecretFields = { "wifi_pass", "access" };

    private static readonly Dictionary<string, (K Kind, int Max)> SectionFields = new()
    {
        ["title"] = (K.Line, 120), ["slug"] = (K.Slug, 60), ["intro"] = (K.Text, 1000), ["body"] = (K.Text, 8000), ["icon"] = (K.Icon, 50), ["units"] = (K.Ids, 0), ["active"] = (K.Bool, 0)
    };

    /// <summary>The fixed fields a section keeps in its <c>data</c>, by kind (none of them is translated: addresses, numbers, links).</summary>
    public static readonly Dictionary<string, (string Kind, int Max, bool Url)> SectionData = new()
    {
        ["address"] = (SectionKind.Arrival, 300, false), ["map_url"] = (SectionKind.Arrival, 1000, true),
        ["host_name"] = (SectionKind.Help, 60, false), ["host_phone"] = (SectionKind.Help, 40, false), ["host_whatsapp"] = (SectionKind.Help, 40, false), ["emergency"] = (SectionKind.Help, 20, false),
        ["book_url"] = (SectionKind.Closing, 1000, true), ["code"] = (SectionKind.Closing, 40, false),
        // 0.5: the explicit choices (GuideChoices) — what the WhatsApp button opens, whether there is an emergency button, where the route leads
        ["host_whatsapp_mode"] = (SectionKind.Help, 10, false), ["emergency_mode"] = (SectionKind.Help, 10, false), ["map_mode"] = (SectionKind.Arrival, 10, false)
    };

    /// <summary>The values a choice may take; anything else is refused with the field's name.</summary>
    private static readonly Dictionary<string, string[]> ChoiceValues = new()
    {
        ["times_mode"] = GuideChoices.TimesModes, ["host_whatsapp_mode"] = GuideChoices.WhatsappModes, ["emergency_mode"] = GuideChoices.EmergencyModes,
        ["map_mode"] = GuideChoices.MapModes
    };

    private static bool BadChoice(string key, string value) => ChoiceValues.TryGetValue(key, out var allowed) && !allowed.Contains(value);

    private static readonly Dictionary<string, (K Kind, int Max)> EntryFields = new()
    {
        ["name"] = (K.Line, 160), ["text"] = (K.Text, 3000), ["category"] = (K.Line, 60), ["icon"] = (K.Icon, 50), ["image"] = (K.Image, 500),
        ["address"] = (K.Text, 300), ["map_url"] = (K.Url, 1000), ["phone"] = (K.Line, 40), ["whatsapp"] = (K.Line, 40), ["web_url"] = (K.Url, 1000),
        ["hours"] = (K.Text, 500), ["distance"] = (K.Line, 80), ["discount"] = (K.Line, 120), ["units"] = (K.Ids, 0), ["active"] = (K.Bool, 0),
        ["map_mode"] = (K.Line, 10)
    };

    public static IEnumerable<string> UnitFieldNames => UnitFields.Keys;
    public static IEnumerable<string> SectionFieldNames => SectionFields.Keys.Concat(SectionData.Keys);
    public static IEnumerable<string> EntryFieldNames => EntryFields.Keys;

    public static bool On(string? v) => v is "on" or "true" or "1" or "yes" or "True";

    private static object? Clean(K kind, int max, string raw) => kind switch
    {
        K.Line => Line(raw, max),
        K.Text => Clip(raw, max),
        K.Url => Clip(raw, max) is var u && u.Length > 0 ? SafeUrl(u) : "",
        K.Image => SafeImage(raw),
        K.Icon => CleanIcon(raw),
        K.Bool => On(raw.Trim()) ? 1L : 0L,
        K.Ids => GuideStore.IdList(GuideStore.Ids(raw)),
        _ => Line(raw, max)
    };

    /// <summary>A Tabler icon name (<c>ti-beach</c>, also written without the prefix); anything else is dropped.</summary>
    public static string CleanIcon(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.StartsWith("ti ")) s = s[3..].Trim();
        if (s.Length > 0 && !s.StartsWith("ti-")) s = "ti-" + s;
        return s.Length is > 3 and <= 50 && s[3..].All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') ? s : "";
    }

    private static bool Translates(string kind, string field) => GuideStore.Translatable[kind].Contains(field);

    // ---- units --------------------------------------------------------------------------------------------------------

    public sealed record Saved(long Id, string? Error);

    public static async Task<Saved> SaveUnitAsync(IPluginContext ctx, long id, IReadOnlyDictionary<string, string> values, string? locale, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var existing = id > 0 ? await store.UnitAsync(id, ct) : null;
        if (id > 0 && existing is null) return new Saved(0, ctx.T("guestguide.err.noUnit"));
        var def = GuideView.DefaultLocale(ctx);
        var lang = string.IsNullOrWhiteSpace(locale) ? def : locale.Trim();
        var translate = lang != def && existing is not null;
        var row = new Dictionary<string, object?>();
        var texts = new Dictionary<string, string>();
        // 0.9: the values of the host's own fields — their own table in the default language, a translation of the unit in another
        var extras = values.Where(v => GuideFields.IsKey(v.Key)).ToDictionary(v => v.Key, v => v.Value ?? "");
        if (translate) foreach (var (key, raw) in extras) texts[key] = Line(raw, GuideFields.ValueMax);
        foreach (var (key, raw) in values)
        {
            if (!UnitFields.TryGetValue(key, out var rule) || key == "slug") continue;
            var v = Clean(rule.Kind, rule.Max, raw ?? "");
            if (key == "secret_mode") v = Line(raw, 10) == "open" ? "open" : "key";
            if (BadChoice(key, v as string ?? "")) return new Saved(0, ctx.T("guestguide.err.choice", key));
            if (translate && Translates("unit", key)) texts[key] = (string)v!;
            else row[key] = v;
        }
        // the times are checked only when they are written (a save of the Wi-Fi alone must not fail on them)
        if (values.ContainsKey("times_mode") || values.ContainsKey("check_in") || values.ContainsKey("check_out"))
        {
            string After(string col, string current) => row.TryGetValue(col, out var x) ? (string)x! : current;
            var timesMode = After("times_mode", existing is null ? "" : GuideChoices.TimesMode(existing));
            // a time sent without its choice to a unit that shows the house's or none: say so, never store what no guest sees
            if (existing is not null && !values.ContainsKey("times_mode") && timesMode != GuideChoices.TimesOwn
                && (After("check_in", "").Length > 0 || After("check_out", "").Length > 0) && (row.ContainsKey("check_in") || row.ContainsKey("check_out")))
                return new Saved(0, ctx.T("guestguide.err.timesIgnored"));
            // "own times" with none filled in would show nothing — the choice for that is "none"
            if (timesMode == GuideChoices.TimesOwn && After("check_in", existing?.CheckIn ?? "").Length == 0 && After("check_out", existing?.CheckOut ?? "").Length == 0)
                return new Saved(0, ctx.T("guestguide.err.timesMissing"));
        }
        if (existing is null)
        {
            var name = row.TryGetValue("name", out var n) ? (string)n! : "";
            if (name.Length == 0) return new Saved(0, ctx.T("guestguide.err.nameMissing"));
            row["slug"] = await store.FreeSlugAsync(store.Units, values.TryGetValue("slug", out var s) && Slug(s).Length > 0 ? s : name, 0, true, ct);
            row["qr_key"] = NewKey();
            row.TryAdd("active", 1L);
            row.TryAdd("wifi_qr", 1L);
            row.TryAdd("secret_mode", "key");
            // a new unit without a choice: its own times when it brings any (an import), else the house's
            if (!row.ContainsKey("times_mode"))
                row["times_mode"] = row.TryGetValue("check_in", out var ci) && ((string)ci!).Length > 0 || row.TryGetValue("check_out", out var co) && ((string)co!).Length > 0
                    ? GuideChoices.TimesOwn : GuideChoices.TimesHouse;
            row["sort"] = await GuideStore.NextSortAsync(store.Units, DataQuery.Everything, ct);
            var newId = await store.Units.InsertAsync(row, ct);
            await GuideFields.SetAsync(ctx.Data, GuideFields.OwnerUnit, newId, extras, ct);
            return new Saved(newId, null);
        }
        if (row.TryGetValue("name", out var nm) && ((string)nm!).Length == 0) return new Saved(0, ctx.T("guestguide.err.nameMissing"));
        if (values.TryGetValue("slug", out var slug) && Slug(slug) is { Length: > 0 } wanted && wanted != existing.Slug)
            row["slug"] = await store.FreeSlugAsync(store.Units, wanted, existing.Id, true, ct);
        if (row.Count > 0) await store.Units.UpdateAsync(existing.Id, row, ct);
        if (texts.Count > 0) await store.SetTextsAsync("unit", existing.Id, lang, texts, ct);
        if (!translate) await GuideFields.SetAsync(ctx.Data, GuideFields.OwnerUnit, existing.Id, extras, ct);
        return new Saved(existing.Id, null);
    }

    /// <summary>A new QR key: every printed card and every cookie of the old one stop working.</summary>
    public static async Task<string> NewQrKeyAsync(IPluginContext ctx, long unitId, CancellationToken ct)
    {
        var key = NewKey();
        await new GuideStore(ctx.Data).Units.UpdateAsync(unitId, new Dictionary<string, object?> { ["qr_key"] = key }, ct);
        return key;
    }

    /// <summary>
    /// Deletes a unit with its translations. A section or entry that was meant ONLY for it would otherwise turn into one for every unit (an empty list
    /// means "all") — it loses the unit and is switched off instead.
    /// </summary>
    public static async Task DeleteUnitAsync(IPluginContext ctx, long id, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        foreach (var (table, rows) in new[] { (store.Sections, await store.Sections.QueryAsync(DataQuery.Everything, ct)), (store.Entries, await store.Entries.QueryAsync(DataQuery.Everything, ct)) })
            foreach (var r in rows)
            {
                var ids = GuideStore.Ids(r.Text("units"));
                if (!ids.Contains(id)) continue;
                var rest = ids.Where(x => x != id).ToList();
                var change = new Dictionary<string, object?> { ["units"] = GuideStore.IdList(rest) };
                if (rest.Count == 0) change["active"] = 0L;
                await table.UpdateAsync(r.Id, change, ct);
            }
        await store.DeleteTextsAsync("unit", id, ct);
        await GuideFields.DeleteOwnerAsync(ctx.Data, GuideFields.OwnerUnit, id, ct);
        await store.Units.DeleteAsync(id, ct);
    }

    // ---- sections -----------------------------------------------------------------------------------------------------

    public static async Task<Saved> SaveSectionAsync(IPluginContext ctx, long id, string? kind, IReadOnlyDictionary<string, string> values, string? locale, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var existing = id > 0 ? await store.SectionAsync(id, ct) : null;
        if (id > 0 && existing is null) return new Saved(0, ctx.T("guestguide.err.noSection"));
        var theKind = existing?.Kind ?? (SectionKind.IsKnown(kind) ? kind! : "");
        if (theKind.Length == 0) return new Saved(0, ctx.T("guestguide.err.kind"));
        var def = GuideView.DefaultLocale(ctx);
        var lang = string.IsNullOrWhiteSpace(locale) ? def : locale.Trim();
        var translate = lang != def && existing is not null;
        var row = new Dictionary<string, object?>();
        var texts = new Dictionary<string, string>();
        var data = existing?.Data.DeepClone() as JsonObject ?? new JsonObject();
        var dataChanged = false;
        foreach (var (key, raw) in values)
        {
            if (SectionData.TryGetValue(key, out var d))
            {
                if (d.Kind != theKind) continue;
                var v = d.Url ? (Clip(raw, d.Max) is var u && u.Length > 0 ? SafeUrl(u) : "") : key == "address" ? Clip(raw, d.Max) : Line(raw, d.Max);
                if (BadChoice(key, v)) return new Saved(0, ctx.T("guestguide.err.choice", key));
                data[key] = v;
                dataChanged = true;
                continue;
            }
            if (key == "preset") { data["preset"] = Slug(raw); dataChanged = true; continue; }
            if (!SectionFields.TryGetValue(key, out var rule) || key == "slug") continue;
            var value = Clean(rule.Kind, rule.Max, raw ?? "");
            if (translate && Translates("section", key)) texts[key] = (string)value!;
            else row[key] = value;
        }
        if (existing is null)
        {
            // a new section states its choices at once (the old silent defaults, written down): WhatsApp = the phone's, 112, a route from the address
            if (theKind == SectionKind.Help)
            {
                data.TryAdd("host_whatsapp_mode", JsonValue.Create(data["host_whatsapp"]?.ToString() is { Length: > 0 } ? GuideChoices.WaOwn : GuideChoices.WaPhone));
                data.TryAdd("emergency_mode", JsonValue.Create(GuideChoices.EmergencyOn));
                if (data["emergency"]?.ToString() is not { Length: > 0 }) data["emergency"] = GuideChoices.DefaultEmergency;
            }
            if (theKind == SectionKind.Arrival)
                data.TryAdd("map_mode", JsonValue.Create(GuideChoices.OwnMap(data["map_url"]?.ToString()).Length > 0 ? GuideChoices.MapOwn : GuideChoices.MapAddress));
        }
        // the choices are checked when one of them (or its value) is written, or for a new section — a translation or a title alone never fails on them
        if ((existing is null || values.Keys.Any(SectionData.ContainsKey)) && Check(ctx, theKind, data, values) is { } problem) return new Saved(0, problem);
        if (values.TryGetValue("units", out var unitsRaw) && await UnknownUnitsAsync(store, unitsRaw, ct)) return new Saved(0, ctx.T("guestguide.err.unitsUnknown"));
        if (dataChanged || existing is null) row["data"] = data.ToJsonString();
        if (existing is null)
        {
            row["kind"] = theKind;
            var wanted = values.TryGetValue("slug", out var s) && Slug(s).Length > 0 ? s
                : row.TryGetValue("title", out var t) && ((string)t!).Length > 0 ? (string)t! : data["preset"]?.ToString() is { Length: > 0 } p ? p : theKind;
            row["slug"] = await store.FreeSlugAsync(store.Sections, wanted, 0, false, ct);
            row.TryAdd("active", 1L);
            row["sort"] = await GuideStore.NextSortAsync(store.Sections, DataQuery.Everything, ct);
            return new Saved(await store.Sections.InsertAsync(row, ct), null);
        }
        if (values.TryGetValue("slug", out var slug) && Slug(slug) is { Length: > 0 } ws && ws != existing.Slug)
            row["slug"] = await store.FreeSlugAsync(store.Sections, ws, existing.Id, false, ct);
        if (row.Count > 0) await store.Sections.UpdateAsync(existing.Id, row, ct);
        if (texts.Count > 0) await store.SetTextsAsync("section", existing.Id, lang, texts, ct);
        return new Saved(existing.Id, null);
    }

    /// <summary>
    /// "For which units" sent as something that names no unit here (slugs instead of ids, a deleted unit): refused — stored, it would mean "all units"
    /// (nothing parsed) or nobody (unknown ids).
    /// </summary>
    private static async Task<bool> UnknownUnitsAsync(GuideStore store, string raw, CancellationToken ct)
    {
        if (raw.Trim().Length == 0) return false;
        var ids = GuideStore.Ids(raw);
        var known = (await store.UnitsAsync(ct)).Select(u => u.Id).ToHashSet();
        return ids.Count == 0 || ids.Any(id => !known.Contains(id));
    }

    /// <summary>
    /// A choice that asks for a value needs it (an own WhatsApp number, an emergency number, a map link of its own), a WhatsApp button needs a number
    /// with its country code, and a value sent WITHOUT its choice to a choice that ignores it is refused — it would be stored and seen by nobody.
    /// </summary>
    private static string? Check(IPluginContext ctx, string kind, JsonObject data, IReadOnlyDictionary<string, string> values)
    {
        string Get(string k) => data[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        bool Ignored(string valueKey, string modeKey, string needed, string mode) =>
            !values.ContainsKey(modeKey) && values.TryGetValue(valueKey, out var v) && v.Trim().Length > 0 && mode != needed;
        var probe = new Section(0, kind, "", "", "", "", "", data, Array.Empty<long>(), 0, true);
        if (kind == SectionKind.Help)
        {
            var wa = GuideChoices.WhatsappMode(probe);
            if (Ignored("host_whatsapp", "host_whatsapp_mode", GuideChoices.WaOwn, wa)) return ctx.T("guestguide.err.whatsappIgnored");
            if (wa == GuideChoices.WaOwn && Get("host_whatsapp").Length == 0) return ctx.T("guestguide.err.whatsappMissing");
            if (wa == GuideChoices.WaOwn && WhatsappUrl(Get("host_whatsapp")).Length == 0) return ctx.T("guestguide.err.whatsappNumber");
            if (wa == GuideChoices.WaPhone && Get("host_phone").Length > 0 && WhatsappUrl(Get("host_phone")).Length == 0) return ctx.T("guestguide.err.whatsappNumber");
            if (GuideChoices.EmergencyMode(probe) == GuideChoices.EmergencyOn && data.ContainsKey("emergency_mode") && Get("emergency").Length == 0) return ctx.T("guestguide.err.emergencyMissing");
        }
        if (kind == SectionKind.Arrival)
        {
            if (Ignored("map_url", "map_mode", GuideChoices.MapOwn, GuideChoices.MapMode(probe))) return ctx.T("guestguide.err.mapIgnored");
            if (GuideChoices.MapMode(probe) == GuideChoices.MapOwn && GuideChoices.OwnMap(Get("map_url")).Length == 0) return ctx.T("guestguide.err.mapMissing");
        }
        return null;
    }

    public static async Task DeleteSectionAsync(IPluginContext ctx, long id, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        foreach (var e in await store.EntriesAsync(id, ct)) await store.DeleteTextsAsync("entry", e.Id, ct);
        await store.Entries.DeleteWhereAsync(DataQuery.Everything.Eq("section_id", id), ct);
        await store.DeleteTextsAsync("section", id, ct);
        await store.Sections.DeleteAsync(id, ct);
    }

    /// <summary>Moves a row one place up (-1) or down (+1) among its siblings and renumbers them 10, 20, 30 …</summary>
    public static async Task MoveAsync(IDataTable table, DataQuery siblings, long id, int by, CancellationToken ct)
    {
        var rows = (await table.QueryAsync(siblings, ct)).OrderBy(r => r.Int("sort")).ThenBy(r => r.Id).ToList();
        var i = rows.FindIndex(r => r.Id == id);
        var j = i + by;
        if (i < 0 || j < 0 || j >= rows.Count) return;
        (rows[i], rows[j]) = (rows[j], rows[i]);
        await RenumberAsync(table, rows, ct);
    }

    /// <summary>
    /// Moves a row to the top of its siblings (<paramref name="afterId"/> 0) or right after the sibling <paramref name="afterId"/> — one save puts it anywhere,
    /// where the arrows took a page load per place. A sibling that is not there (deleted meanwhile) leaves the order as it is.
    /// </summary>
    public static async Task MoveToAsync(IDataTable table, DataQuery siblings, long id, long afterId, CancellationToken ct)
    {
        var rows = (await table.QueryAsync(siblings, ct)).OrderBy(r => r.Int("sort")).ThenBy(r => r.Id).ToList();
        var i = rows.FindIndex(r => r.Id == id);
        if (i < 0 || afterId == id) return;
        var row = rows[i];
        rows.RemoveAt(i);
        var at = afterId == 0 ? 0 : rows.FindIndex(r => r.Id == afterId) + 1;
        if (at <= 0 && afterId != 0) return;
        rows.Insert(at, row);
        await RenumberAsync(table, rows, ct);
    }

    private static async Task RenumberAsync(IDataTable table, IReadOnlyList<DataRow> rows, CancellationToken ct)
    {
        for (var k = 0; k < rows.Count; k++)
            if (rows[k].Int("sort") != (k + 1) * 10) await table.UpdateAsync(rows[k].Id, new Dictionary<string, object?> { ["sort"] = (long)((k + 1) * 10) }, ct);
    }

    // ---- entries ------------------------------------------------------------------------------------------------------

    public static async Task<Saved> SaveEntryAsync(IPluginContext ctx, long id, long sectionId, IReadOnlyDictionary<string, string> values, string? locale, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var existing = id > 0 ? await store.EntryAsync(id, ct) : null;
        if (id > 0 && existing is null) return new Saved(0, ctx.T("guestguide.err.noEntry"));
        var section = await store.SectionAsync(existing?.SectionId ?? sectionId, ct);
        if (section is null) return new Saved(0, ctx.T("guestguide.err.noSection"));
        if (!SectionKind.HasEntries(section.Kind)) return new Saved(0, ctx.T("guestguide.err.noEntries"));
        var def = GuideView.DefaultLocale(ctx);
        var lang = string.IsNullOrWhiteSpace(locale) ? def : locale.Trim();
        var translate = lang != def && existing is not null;
        var row = new Dictionary<string, object?>();
        var texts = new Dictionary<string, string>();
        foreach (var (key, raw) in values)
        {
            if (!EntryFields.TryGetValue(key, out var rule)) continue;
            var v = Clean(rule.Kind, rule.Max, raw ?? "");
            if (BadChoice(key, v as string ?? "")) return new Saved(0, ctx.T("guestguide.err.choice", key));
            if (translate && Translates("entry", key)) texts[key] = (string)v!;
            else row[key] = v;
        }
        // a route of its own needs its link; a link sent without the choice to an entry that ignores it is refused (nobody would see it)
        var mapMode = row.TryGetValue("map_mode", out var mm) ? (string)mm! : existing is null ? "" : GuideChoices.MapMode(existing);
        var mapUrl = row.TryGetValue("map_url", out var mu) ? (string)mu! : existing?.MapUrl ?? "";
        if (existing is not null && !values.ContainsKey("map_mode") && row.ContainsKey("map_url") && mapUrl.Length > 0 && mapMode != GuideChoices.MapOwn)
            return new Saved(0, ctx.T("guestguide.err.mapIgnored"));
        if (mapMode == GuideChoices.MapOwn && GuideChoices.OwnMap(mapUrl).Length == 0) return new Saved(0, ctx.T("guestguide.err.mapMissing"));
        // a review button without its address would be a heading with nothing under it
        if (section.Kind == SectionKind.Closing && SafeUrl(row.TryGetValue("web_url", out var wu) ? (string)wu! : existing?.WebUrl ?? "").Length == 0)
            return new Saved(0, ctx.T("guestguide.err.reviewUrl"));
        if (values.TryGetValue("units", out var unitsRaw) && await UnknownUnitsAsync(store, unitsRaw, ct)) return new Saved(0, ctx.T("guestguide.err.unitsUnknown"));
        if (existing is null)
        {
            var name = row.TryGetValue("name", out var n) ? (string)n! : "";
            if (name.Length == 0) return new Saved(0, ctx.T("guestguide.err.nameMissing"));
            if (!row.ContainsKey("map_mode")) row["map_mode"] = GuideChoices.OwnMap(mapUrl).Length > 0 ? GuideChoices.MapOwn : GuideChoices.MapAddress;
            row["section_id"] = section.Id;
            row.TryAdd("active", 1L);
            row["sort"] = await GuideStore.NextSortAsync(store.Entries, DataQuery.Everything.Eq("section_id", section.Id), ct);
            return new Saved(await store.Entries.InsertAsync(row, ct), null);
        }
        if (row.TryGetValue("name", out var nm) && ((string)nm!).Length == 0) return new Saved(0, ctx.T("guestguide.err.nameMissing"));
        if (values.TryGetValue("section_id", out var sid) && long.TryParse(sid, out var target) && target != existing.SectionId
            && await store.SectionAsync(target, ct) is { } to && SectionKind.HasEntries(to.Kind))
        {
            row["section_id"] = to.Id;
            row["sort"] = await GuideStore.NextSortAsync(store.Entries, DataQuery.Everything.Eq("section_id", to.Id), ct);
        }
        if (row.Count > 0) await store.Entries.UpdateAsync(existing.Id, row, ct);
        if (texts.Count > 0) await store.SetTextsAsync("entry", existing.Id, lang, texts, ct);
        return new Saved(existing.Id, null);
    }

    public static async Task DeleteEntryAsync(IPluginContext ctx, long id, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        await store.DeleteTextsAsync("entry", id, ct);
        await store.Entries.DeleteAsync(id, ct);
    }

    // ---- the state of a row (undo) ----------------------------------------------------------------------------------

    /// <summary>A row and its translations as JSON — what an undo writes back. The unit's secrets are left out unless asked for.</summary>
    public static async Task<JsonObject?> StateAsync(IPluginContext ctx, string kind, long id, bool secrets, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var table = TableOf(store, kind);
        if (await table.GetAsync(id, ct) is not { } r) return null;
        var row = new JsonObject();
        foreach (var (k, v) in r)
        {
            if (k is "id" || kind == "unit" && !secrets && SecretFields.Contains(k)) continue;
            row[k] = v switch { null => null, long l => l, int i => i, double d => d, bool b => b ? 1L : 0L, DateTime t => t.ToString("O", CultureInfo.InvariantCulture), _ => v.ToString() };
        }
        var texts = new JsonObject();
        foreach (var (locale, fields) in await store.TextsOfAsync(kind, id, ct))
        {
            var o = new JsonObject();
            foreach (var (f, v) in fields)
                // the values of the host's own fields are never part of a unit's state: they have operations (and an undo) of their own
                if (kind != "unit" || !GuideFields.IsKey(f) && (secrets || !SecretFields.Contains(f))) o[f] = v;
            texts[locale] = o;
        }
        return new JsonObject { ["kind"] = kind, ["id"] = id, ["row"] = row, ["texts"] = texts };
    }

    /// <summary>Writes a state back onto the row it came from (which must still exist): every column it carries, and its translations replaced.</summary>
    public static async Task<bool> RestoreAsync(IPluginContext ctx, JsonObject state, CancellationToken ct)
    {
        var kind = state["kind"]?.GetValue<string>() ?? "";
        var id = state["id"] is JsonValue iv && iv.TryGetValue<long>(out var x) ? x : 0;
        if (!GuideStore.Translatable.ContainsKey(kind) || id <= 0) return false;
        var store = new GuideStore(ctx.Data);
        var table = TableOf(store, kind);
        if (await table.GetAsync(id, ct) is null) return false;
        IEnumerable<string> columns = kind switch
        {
            "unit" => UnitFields.Keys.Append("qr_key").Append("sort").Append("source"),
            "section" => SectionFields.Keys.Append("data").Append("sort"),
            "field" => new[] { "name", "icon", "secret", "active", "sort" },
            _ => EntryFields.Keys.Append("section_id").Append("sort")
        };
        var allowed = columns.ToHashSet();
        var values = new Dictionary<string, object?>();
        if (state["row"] is JsonObject row)
            foreach (var (k, v) in row)
                if (allowed.Contains(k)) values[k] = v is JsonValue jv ? (jv.TryGetValue<long>(out var l) ? l : jv.TryGetValue<bool>(out var bo) ? (bo ? 1L : 0L) : jv.TryGetValue<string>(out var s) ? s : jv.ToString()) : v?.ToJsonString();
        if (values.Count > 0) await table.UpdateAsync(id, values, ct);
        if (state["texts"] is JsonObject texts)
        {
            var secretsKept = kind == "unit" && !texts.Any(t => t.Value is JsonObject o && SecretFields.Any(o.ContainsKey));
            foreach (var r in await store.Texts.QueryAsync(DataQuery.Everything.Eq("kind", kind).Eq("item_id", id), ct))
                if (!(secretsKept && SecretFields.Contains(r.Text("field"))) && !(kind == "unit" && GuideFields.IsKey(r.Text("field")))) await store.Texts.DeleteAsync(r.Id, ct);
            foreach (var (locale, fields) in texts)
                if (fields is JsonObject o)
                    await store.SetTextsAsync(kind, id, locale, o.ToDictionary(p => p.Key, p => p.Value?.ToString() ?? ""), ct);
        }
        return true;
    }

    private static IDataTable TableOf(GuideStore store, string kind) => kind switch { "unit" => store.Units, "section" => store.Sections, "field" => store.Fields, _ => store.Entries };

    // ---- the start --------------------------------------------------------------------------------------------------

    /// <summary>The standard sections, once at installation: titles empty (they follow the visitor's language), nothing else — the owners write the rest.</summary>
    public static async Task SeedAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (await store.Sections.CountAsync(null, ct) > 0) return;
        var sort = 10L;
        foreach (var (kind, slug, preset, icon) in new[]
                 {
                     (SectionKind.Arrival, "arrival", "", ""), (SectionKind.Apartment, "apartment", "", ""), (SectionKind.Rules, "house-rules", "", ""),
                     (SectionKind.Help, "help", "", ""), (SectionKind.Places, "beaches", "beaches", "ti-beach"), (SectionKind.Places, "shopping", "shopping", "ti-shopping-cart"),
                     (SectionKind.Places, "food", "food", "ti-tools-kitchen-2"), (SectionKind.Places, "trips", "trips", "ti-route"), (SectionKind.Closing, "goodbye", "", "")
                 })
        {
            var data = new JsonObject();
            if (preset.Length > 0) data["preset"] = preset;
            if (kind == SectionKind.Help)
            {
                data["emergency"] = GuideChoices.DefaultEmergency;
                data["emergency_mode"] = GuideChoices.EmergencyOn;
                data["host_whatsapp_mode"] = GuideChoices.WaPhone;
            }
            if (kind == SectionKind.Arrival) data["map_mode"] = GuideChoices.MapAddress;
            await store.Sections.InsertAsync(new Dictionary<string, object?>
            {
                ["kind"] = kind, ["slug"] = slug, ["title"] = "", ["icon"] = icon, ["data"] = data.ToJsonString(), ["units"] = "", ["sort"] = sort, ["active"] = 1L
            }, ct);
            sort += 10;
        }
    }

    /// <summary>Every unit has a QR key (a unit written by an import or a restore of an older copy may come without).</summary>
    public static async Task EnsureKeysAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        foreach (var r in await store.Units.QueryAsync(DataQuery.Everything, ct))
            if (r.Text("qr_key").Length == 0) await store.Units.UpdateAsync(r.Id, new Dictionary<string, object?> { ["qr_key"] = NewKey() }, ct);
    }

    // ---- units from another plugin (lodging.units) -------------------------------------------------------------------

    public const string UnitsEvent = "lodging.units";

    /// <summary>One unit another plugin offers (the booking plugin answers <c>lodging.units</c>).</summary>
    public sealed record Offered(string Key, string Name, string House, string Summary, string Image, string CheckIn, string CheckOut, string Wifi, string Access, string Address, string Origin);

    /// <summary>What the plugins that keep rentable units answer — without knowing them: the event <c>lodging.units</c> {} → {units:[…], source}.</summary>
    public static async Task<IReadOnlyList<Offered>> OfferedAsync(IPluginContext ctx, CancellationToken ct)
    {
        var list = new List<Offered>();
        foreach (var answer in await ctx.Events.CollectAsync(UnitsEvent, new JsonObject(), ct))
        {
            var source = Slug(answer["source"]?.ToString() ?? "");
            if (source.Length == 0 || answer["units"] is not JsonArray units) continue;
            foreach (var u in units.OfType<JsonObject>().Take(500))
            {
                string S(string k, int max) => Line(u[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "", max);
                string T(string k, int max) => Clip(u[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "", max);
                var key = Slug(S("key", 60));
                if (key.Length == 0 || S("name", 120).Length == 0) continue;
                list.Add(new Offered(key, S("name", 120), S("house", 120), S("summary", 300), SafeImage(S("image", 500)), S("check_in", 40), S("check_out", 40),
                    T("wifi", 300), T("access", 2000), T("address", 300), source + ":" + key));
            }
        }
        return list;
    }

    /// <summary>
    /// Takes units over as COPIES (the guide works on without the other plugin): a new one for every key not here yet, and for one already taken over
    /// only name and times are brought up to date. Wi-Fi and access only where this side is still empty. The other plugin's single Wi-Fi text
    /// ("name / password") is split when it can be.
    /// </summary>
    public static async Task<(int Created, int Updated)> ImportAsync(IPluginContext ctx, IReadOnlyCollection<string>? only, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var known = await store.UnitsAsync(ct);
        int created = 0, updated = 0;
        var offered = await OfferedAsync(ctx, ct);
        foreach (var o in offered)
        {
            if (only is not null && !only.Contains(o.Origin)) continue;
            var (ssid, pass) = SplitWifi(o.Wifi);
            var mine = known.FirstOrDefault(u => u.Source == o.Origin);
            if (mine is null)
            {
                var r = await SaveUnitAsync(ctx, 0, new Dictionary<string, string>
                {
                    ["name"] = o.Name, ["slug"] = o.Key, ["summary"] = o.Summary, ["image"] = o.Image, ["check_in"] = o.CheckIn, ["check_out"] = o.CheckOut,
                    ["wifi_name"] = ssid, ["wifi_pass"] = pass, ["access"] = o.Access
                }, null, ct);
                if (r.Error is null)
                {
                    await store.Units.UpdateAsync(r.Id, new Dictionary<string, object?> { ["source"] = o.Origin }, ct);
                    created++;
                }
                continue;
            }
            var change = new Dictionary<string, string> { ["name"] = o.Name };
            // the times only where the unit keeps its own: "like the house" or "none" is the host's choice and stays
            if (GuideChoices.TimesMode(mine) == GuideChoices.TimesOwn)
            {
                if (o.CheckIn.Length > 0) change["check_in"] = o.CheckIn;
                if (o.CheckOut.Length > 0) change["check_out"] = o.CheckOut;
            }
            if (mine.WifiName.Length == 0 && mine.WifiPass.Length == 0 && o.Wifi.Length > 0) { change["wifi_name"] = ssid; change["wifi_pass"] = pass; }
            if (mine.Access.Length == 0 && o.Access.Length > 0) change["access"] = o.Access;
            if (mine.Image.Length == 0 && o.Image.Length > 0) change["image"] = o.Image;
            var saved = await SaveUnitAsync(ctx, mine.Id, change, null, ct);
            if (saved.Error is null) updated++;
            else ctx.Log($"Gästemappe: Übernehmen von {o.Origin} abgelehnt: {saved.Error}");
        }
        // the house's address for the arrival section, while that has none
        var address = offered.FirstOrDefault(o => o.Address.Length > 0 && (only is null || only.Contains(o.Origin)))?.Address;
        if (created + updated > 0 && address is not null)
            foreach (var s in (await store.SectionsAsync(ct)).Where(s => s.Kind == SectionKind.Arrival && s.Get("address").Length == 0).Take(1))
                await SaveSectionAsync(ctx, s.Id, null, new Dictionary<string, string> { ["address"] = address }, null, ct);
        return (created, updated);
    }

    /// <summary>
    /// "Villa-Gast / Sommer2026", "WLAN: Villa-Gast, Passwort: Sommer2026", "Villa-Gast\nSommer2026" → (name, password). What cannot be split goes
    /// into the password whole, where the guest sees it next to the copy button and the host splits it in the form.
    /// </summary>
    public static (string Name, string Password) SplitWifi(string text)
    {
        var t = (text ?? "").Replace("\r", "").Trim();
        if (t.Length == 0) return ("", "");
        string Strip(string s)
        {
            s = s.Trim().Trim(',', ';', '|').Trim();
            foreach (var label in new[] { "wlan", "wifi", "wi-fi", "ssid", "netz", "network", "name", "passwort", "password", "pass", "pw", "key", "lozinka", "heslo", "contraseña" })
                if (s.StartsWith(label, StringComparison.OrdinalIgnoreCase) && s.Length > label.Length && s[label.Length] is ':' or ' ')
                    return s[(label.Length + 1)..].Trim().TrimStart(':').Trim();
            return s;
        }
        var lines = t.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 2) return (Line(Strip(lines[0]), 100), Line(Strip(lines[1]), 100));
        foreach (var sep in new[] { " / ", " | ", ", ", "; " })
        {
            var parts = t.Split(sep, 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0) return (Line(Strip(parts[0]), 100), Line(Strip(parts[1]), 100));
        }
        return ("", Line(t, 100));
    }
}
