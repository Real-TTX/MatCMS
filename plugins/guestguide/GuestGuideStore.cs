using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The tables of the guide and the plain reads and writes on them. A row carries its texts in the site's DEFAULT language; every other language lives in
/// <c>texts</c>, field by field, and overlays the row (<see cref="GuideTexts"/>) — so a site with two languages and one with seven share one model.
/// </summary>
public sealed class GuideStore
{
    public const string TUnits = "units", TSections = "sections", TEntries = "entries", TTexts = "texts", TOptions = "options";

    /// <summary>The fields that have a translation, per kind of row. Everything else (addresses, phone numbers, links, Wi-Fi) is the same in every language.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Translatable = new Dictionary<string, string[]>
    {
        ["unit"] = new[] { "name", "summary", "access", "checkout_notes", "appliances", "ob_travel", "ob_checkin", "ob_keys" },
        ["section"] = new[] { "title", "intro", "body" },
        ["entry"] = new[] { "name", "text", "category", "hours", "distance", "discount" },
        ["field"] = new[] { "name" }
    };

    private readonly IPluginData _data;
    public GuideStore(IPluginData data) => _data = data;

    public IDataTable Units => _data.Table(TUnits);
    public IDataTable Sections => _data.Table(TSections);
    public IDataTable Entries => _data.Table(TEntries);
    public IDataTable Texts => _data.Table(TTexts);
    public IDataTable Options => _data.Table(TOptions);
    public IDataTable Fields => _data.Table(GuideFields.TFields);

    /// <summary>One of the guide's own options ("" while never written).</summary>
    public async Task<string> OptionAsync(string key, CancellationToken ct = default) =>
        await Options.FindAsync(DataQuery.Everything.Eq("name", key), ct) is { } r ? r.Text("value") : "";

    public async Task SetOptionAsync(string key, string value, CancellationToken ct = default)
    {
        if (await Options.FindAsync(DataQuery.Everything.Eq("name", key), ct) is { } r) await Options.UpdateAsync(r.Id, new Dictionary<string, object?> { ["value"] = value }, ct);
        else await Options.InsertAsync(new Dictionary<string, object?> { ["name"] = key, ["value"] = value }, ct);
    }

    public static void Declare(IDataBuilder b)
    {
        b.Table(TUnits, t => t.Text("slug", required: true, def: "").Text("name", required: true, def: "").Text("summary").Text("image")
            .Text("wifi_name").Text("wifi_pass").Text("access").Text("check_in").Text("check_out").Text("checkout_notes").Text("appliances")
            .Text("secret_mode").Text("qr_key").Bool("wifi_qr", def: "1").Text("source").Int("sort", def: "0").Bool("active", def: "1")
            .Text("ob_travel").Text("ob_checkin").Text("ob_keys").Text("times_mode").UniqueIndex("slug"));
        b.Table(TSections, t => t.Text("kind", required: true, def: "text").Text("slug", required: true, def: "").Text("title").Text("intro").Text("body").Text("icon")
            .Json("data").Text("units").Int("sort", def: "0").Bool("active", def: "1").UniqueIndex("slug"));
        b.Table(TEntries, t => t.Int("section_id", required: true, def: "0").Text("name").Text("text").Text("category").Text("icon").Text("image")
            .Text("address").Text("map_url").Text("phone").Text("whatsapp").Text("web_url").Text("hours").Text("distance").Text("discount")
            .Text("units").Int("sort", def: "0").Bool("active", def: "1").Text("map_mode").Index("section_id"));
        // small settings of the guide that depend on the site (its languages) or are an order (the onboarding steps) — a host setting can be neither
        b.Table(TOptions, t => t.Text("name", required: true, def: "").Text("value").UniqueIndex("name"));
        b.Table(TTexts, t => t.Text("kind", required: true, def: "").Int("item_id", required: true, def: "0").Text("locale", required: true, def: "")
            .Text("field", required: true, def: "").Text("value").UniqueIndex("kind", "item_id", "locale", "field").Index("locale"));
    }

    // ---- mapping ------------------------------------------------------------------------------------------------------

    public static Unit UnitOf(DataRow r) => new(r.Id, r.Text("slug"), r.Text("name"), r.Text("summary"), r.Text("image"), r.Text("wifi_name"), r.Text("wifi_pass"),
        r.Text("access"), r.Text("check_in"), r.Text("check_out"), r.Text("checkout_notes"), r.Text("appliances"), r.Text("secret_mode") == "open" ? "open" : "key",
        r.Text("qr_key"), r.IsNull("wifi_qr") || r.Bool("wifi_qr"), r.Text("source"), r.Int("sort"), r.IsNull("active") || r.Bool("active"),
        r.Text("ob_travel"), r.Text("ob_checkin"), r.Text("ob_keys"), r.Text("times_mode"));

    public static Section SectionOf(DataRow r) => new(r.Id, SectionKind.IsKnown(r.Text("kind")) ? r.Text("kind") : SectionKind.Text, r.Text("slug"), r.Text("title"),
        r.Text("intro"), r.Text("body"), r.Text("icon"), r.Json("data") as JsonObject ?? new JsonObject(), Ids(r.Text("units")), r.Int("sort"), r.IsNull("active") || r.Bool("active"));

    public static Entry EntryOf(DataRow r) => new(r.Id, r.Int("section_id"), r.Text("name"), r.Text("text"), r.Text("category"), r.Text("icon"), r.Text("image"),
        r.Text("address"), r.Text("map_url"), r.Text("phone"), r.Text("whatsapp"), r.Text("web_url"), r.Text("hours"), r.Text("distance"), r.Text("discount"),
        Ids(r.Text("units")), r.Int("sort"), r.IsNull("active") || r.Bool("active"), r.Text("map_mode"));

    /// <summary>A comma list of ids, as the "for which units" columns keep it.</summary>
    public static IReadOnlyList<long> Ids(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(x => x > 0).Distinct().ToList();

    public static string IdList(IEnumerable<long> ids) => string.Join(",", ids.Where(x => x > 0).Distinct().OrderBy(x => x).Select(x => x.ToString(CultureInfo.InvariantCulture)));

    // ---- reads --------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<Unit>> UnitsAsync(CancellationToken ct = default) =>
        (await Units.QueryAsync(DataQuery.Everything, ct)).Select(UnitOf).OrderBy(u => u.Sort).ThenBy(u => u.Id).ToList();

    public async Task<Unit?> UnitAsync(long id, CancellationToken ct = default) => id > 0 && await Units.GetAsync(id, ct) is { } r ? UnitOf(r) : null;

    public async Task<Unit?> UnitBySlugAsync(string slug, CancellationToken ct = default) =>
        slug.Length > 0 && await Units.FindAsync(DataQuery.Everything.Eq("slug", slug), ct) is { } r ? UnitOf(r) : null;

    public async Task<IReadOnlyList<Section>> SectionsAsync(CancellationToken ct = default) =>
        (await Sections.QueryAsync(DataQuery.Everything, ct)).Select(SectionOf).OrderBy(s => s.Sort).ThenBy(s => s.Id).ToList();

    public async Task<Section?> SectionAsync(long id, CancellationToken ct = default) => id > 0 && await Sections.GetAsync(id, ct) is { } r ? SectionOf(r) : null;

    public async Task<Section?> SectionBySlugAsync(string slug, CancellationToken ct = default) =>
        slug.Length > 0 && await Sections.FindAsync(DataQuery.Everything.Eq("slug", slug), ct) is { } r ? SectionOf(r) : null;

    public async Task<IReadOnlyList<Entry>> EntriesAsync(long sectionId, CancellationToken ct = default) =>
        (await Entries.QueryAsync(DataQuery.Everything.Eq("section_id", sectionId), ct)).Select(EntryOf).OrderBy(e => e.Sort).ThenBy(e => e.Id).ToList();

    public async Task<IReadOnlyList<Entry>> AllEntriesAsync(CancellationToken ct = default) =>
        (await Entries.QueryAsync(DataQuery.Everything, ct)).Select(EntryOf).OrderBy(e => e.Sort).ThenBy(e => e.Id).ToList();

    public async Task<Entry?> EntryAsync(long id, CancellationToken ct = default) => id > 0 && await Entries.GetAsync(id, ct) is { } r ? EntryOf(r) : null;

    // ---- translations -------------------------------------------------------------------------------------------------

    /// <summary>Every translation of one language (or of all languages when <paramref name="locale"/> is null).</summary>
    public async Task<GuideTexts> TextsAsync(string? locale, CancellationToken ct = default)
    {
        var q = locale is null ? DataQuery.Everything : DataQuery.Everything.Eq("locale", locale);
        return new GuideTexts((await Texts.QueryAsync(q, ct)).Select(r => (r.Text("kind"), r.Int("item_id"), r.Text("locale"), r.Text("field"), r.Text("value"))));
    }

    /// <summary>The translations of one row: locale → field → value.</summary>
    public async Task<Dictionary<string, Dictionary<string, string>>> TextsOfAsync(string kind, long id, CancellationToken ct = default)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var r in await Texts.QueryAsync(DataQuery.Everything.Eq("kind", kind).Eq("item_id", id), ct))
        {
            if (!result.TryGetValue(r.Text("locale"), out var map)) result[r.Text("locale")] = map = new Dictionary<string, string>(StringComparer.Ordinal);
            map[r.Text("field")] = r.Text("value");
        }
        return result;
    }

    /// <summary>Writes the translations of one row in one language: an empty value removes the field (the default language shows again).</summary>
    public async Task SetTextsAsync(string kind, long id, string locale, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        if (!Translatable.TryGetValue(kind, out var fields)) return;
        foreach (var (field, value) in values)
        {
            // a unit's value of one of the host's own fields (0.9) is translated under the field's key
            if (!fields.Contains(field) && !(kind == "unit" && GuideFields.IsKey(field))) continue;
            var where = DataQuery.Everything.Eq("kind", kind).Eq("item_id", id).Eq("locale", locale).Eq("field", field);
            var row = await Texts.FindAsync(where, ct);
            if (value.Trim().Length == 0)
            {
                if (row is not null) await Texts.DeleteAsync(row.Id, ct);
            }
            else if (row is null)
                await Texts.InsertAsync(new Dictionary<string, object?> { ["kind"] = kind, ["item_id"] = id, ["locale"] = locale, ["field"] = field, ["value"] = value }, ct);
            else if (row.Text("value") != value)
                await Texts.UpdateAsync(row.Id, new Dictionary<string, object?> { ["value"] = value }, ct);
        }
    }

    public Task DeleteTextsAsync(string kind, long id, CancellationToken ct = default) =>
        Texts.DeleteWhereAsync(DataQuery.Everything.Eq("kind", kind).Eq("item_id", id), ct);

    // ---- slugs --------------------------------------------------------------------------------------------------------

    /// <summary>Unit addresses that are taken by the guide itself (<c>/guide/info/…</c>, the QR picture).</summary>
    public static readonly string[] ReservedUnitSlugs = { "info", "qr", "assets", "print", GuideGuests.Segment };

    /// <summary>A free slug for a unit or section: the wanted one, else with -2, -3 … (never one of the reserved).</summary>
    public async Task<string> FreeSlugAsync(IDataTable table, string wanted, long exceptId, bool unit, CancellationToken ct = default)
    {
        var baseSlug = GuideText.Slug(wanted);
        if (baseSlug.Length == 0) baseSlug = unit ? "unit" : "info";
        for (var n = 1; n < 500; n++)
        {
            var candidate = n == 1 ? baseSlug : baseSlug + "-" + n.ToString(CultureInfo.InvariantCulture);
            if (unit && ReservedUnitSlugs.Contains(candidate)) continue;
            var other = await table.FindAsync(DataQuery.Everything.Eq("slug", candidate), ct);
            if (other is null || other.Id == exceptId) return candidate;
        }
        return baseSlug + "-" + Guid.NewGuid().ToString("N")[..6];
    }

    /// <summary>The next sort number at the end of a list.</summary>
    public static async Task<long> NextSortAsync(IDataTable table, DataQuery where, CancellationToken ct = default)
    {
        var rows = await table.QueryAsync(where, ct);
        return rows.Count == 0 ? 10 : rows.Max(r => r.Int("sort")) + 10;
    }
}

/// <summary>The translations of a language, looked up per row and field; a missing one falls back to the row's own (the default language's) text.</summary>
public sealed class GuideTexts
{
    private readonly Dictionary<(string Kind, long Id, string Locale, string Field), string> _map = new();

    public GuideTexts(IEnumerable<(string Kind, long Id, string Locale, string Field, string Value)> rows)
    {
        foreach (var r in rows) if (r.Value.Trim().Length > 0) _map[(r.Kind, r.Id, r.Locale, r.Field)] = r.Value;
    }

    public static readonly GuideTexts None = new(Array.Empty<(string, long, string, string, string)>());

    public string Get(string kind, long id, string locale, string field, string fallback) =>
        _map.TryGetValue((kind, id, locale, field), out var v) ? v : fallback;

    public bool Has(string kind, long id, string locale, string field) => _map.ContainsKey((kind, id, locale, field));

    /// <summary>The unit with its texts in <paramref name="locale"/>.</summary>
    public Unit For(Unit u, string locale) => u with
    {
        Name = Get("unit", u.Id, locale, "name", u.Name), Summary = Get("unit", u.Id, locale, "summary", u.Summary),
        Access = Get("unit", u.Id, locale, "access", u.Access), CheckoutNotes = Get("unit", u.Id, locale, "checkout_notes", u.CheckoutNotes),
        Appliances = Get("unit", u.Id, locale, "appliances", u.Appliances), ObTravel = Get("unit", u.Id, locale, "ob_travel", u.ObTravel),
        ObCheckin = Get("unit", u.Id, locale, "ob_checkin", u.ObCheckin), ObKeys = Get("unit", u.Id, locale, "ob_keys", u.ObKeys)
    };

    public Section For(Section s, string locale) => s with
    {
        Title = Get("section", s.Id, locale, "title", s.Title), Intro = Get("section", s.Id, locale, "intro", s.Intro), Body = Get("section", s.Id, locale, "body", s.Body)
    };

    public Entry For(Entry e, string locale) => e with
    {
        Name = Get("entry", e.Id, locale, "name", e.Name), Text = Get("entry", e.Id, locale, "text", e.Text), Category = Get("entry", e.Id, locale, "category", e.Category),
        Hours = Get("entry", e.Id, locale, "hours", e.Hours), Distance = Get("entry", e.Id, locale, "distance", e.Distance),
        Discount = Get("entry", e.Id, locale, "discount", e.Discount)
    };
}
