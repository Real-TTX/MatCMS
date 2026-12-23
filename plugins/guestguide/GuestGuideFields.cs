using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>A field the host defined ("Parkplatz", "Tor-Code"): its name in the default language, its icon, and whether its values are secret.</summary>
public sealed record ExtraField(long Id, string Name, string Icon, bool Secret, long Sort, bool Active)
{
    /// <summary>The name of the field in the forms and, for a unit's translated value, in the table <c>texts</c>.</summary>
    public string Key => GuideFields.KeyOf(Id);
    public string ShownIcon => Icon.Length > 0 ? Icon : Secret ? "ti-key" : "ti-info-circle";
}

/// <summary>A field with a value, as a guest sees it. <paramref name="Own"/>: the value was entered for this guest, not for the unit.</summary>
public sealed record Extra(long FieldId, string Name, string Icon, bool Secret, string Value, bool Own = false);

/// <summary>
/// The host's own fields (0.9, docs/guestguide-plugin.md §23): defined once for the guide, a value per unit, and — like the door code of 0.8 — a value per
/// guest link that stands in for the unit's. A secret field's values follow the rule of the door code: only with the card's key or in the guest's window,
/// never in an answer of an operation that is not personal data, never to an AI. A field without a value is not shown to anybody.
/// </summary>
public static class GuideFields
{
    public const string TFields = "fields", TValues = "field_values";
    public const string OwnerUnit = "unit", OwnerGuest = "guest";
    public const int NameMax = 60, ValueMax = 300;
    private const string Prefix = "field_";

    public static void Declare(IDataBuilder b)
    {
        b.Table(TFields, t => t.Text("name", required: true, def: "").Text("icon").Bool("secret", def: "0").Int("sort", def: "0").Bool("active", def: "1"));
        b.Table(TValues, t => t.Int("field_id", required: true, def: "0").Text("owner", required: true, def: "").Int("owner_id", required: true, def: "0").Text("value")
            .UniqueIndex("field_id", "owner", "owner_id").Index("owner", "owner_id"));
    }

    // ---- names --------------------------------------------------------------------------------------------------------

    public static string KeyOf(long id) => Prefix + I(id);
    public static bool IsKey(string name) => IdOf(name) > 0;
    public static long IdOf(string name) =>
        name.StartsWith(Prefix, StringComparison.Ordinal) && long.TryParse(name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    // ---- pure rules ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a guest sees of the fields, in their order: the guest's own value, else the unit's; a field with neither is left out.
    /// </summary>
    public static IReadOnlyList<Extra> Merge(IEnumerable<ExtraField> fields, IReadOnlyDictionary<long, string> unit, IReadOnlyDictionary<long, string> guest) =>
        fields.Where(f => f.Active).Select(f => guest.GetValueOrDefault(f.Id) is { Length: > 0 } own ? new Extra(f.Id, f.Name, f.ShownIcon, f.Secret, own, true)
            : new Extra(f.Id, f.Name, f.ShownIcon, f.Secret, unit.GetValueOrDefault(f.Id) ?? "")).Where(e => e.Value.Length > 0).ToList();

    /// <summary>
    /// Whether a value is words a guest of another language needs translated ("Platz 12 hinter dem Haus") — a bare code or number ("4711#", "B-12") is the same
    /// in every language and must not stand on the list of missing translations.
    /// </summary>
    public static bool IsWords(string value) => value.Contains(' ') && value.Split(' ').Any(w => w.Count(char.IsLetter) >= 3);

    // ---- store --------------------------------------------------------------------------------------------------------

    private static readonly IReadOnlyDictionary<long, string> NoValues = new Dictionary<long, string>();

    public static ExtraField Of(DataRow r) => new(r.Id, r.Text("name"), r.Text("icon"), !r.IsNull("secret") && r.Bool("secret"), r.Int("sort"), r.IsNull("active") || r.Bool("active"));

    public static async Task<IReadOnlyList<ExtraField>> AllAsync(IPluginData data, CancellationToken ct = default) =>
        (await data.Table(TFields).QueryAsync(DataQuery.Everything, ct)).Select(Of).OrderBy(f => f.Sort).ThenBy(f => f.Id).ToList();

    public static async Task<IReadOnlyList<ExtraField>> ActiveAsync(IPluginData data, CancellationToken ct = default) =>
        (await AllAsync(data, ct)).Where(f => f.Active).ToList();

    public static async Task<ExtraField?> GetAsync(IPluginData data, long id, CancellationToken ct = default) =>
        id > 0 && await data.Table(TFields).GetAsync(id, ct) is { } r ? Of(r) : null;

    /// <summary>The values of one unit or one guest link by field.</summary>
    public static async Task<IReadOnlyDictionary<long, string>> ValuesAsync(IPluginData data, string owner, long ownerId, CancellationToken ct = default) =>
        ownerId <= 0 ? NoValues : (await data.Table(TValues).QueryAsync(DataQuery.Everything.Eq("owner", owner).Eq("owner_id", ownerId), ct))
            .Where(r => r.Text("value").Length > 0).ToDictionary(r => r.Int("field_id"), r => r.Text("value"));

    /// <summary>The values of every unit (or every guest link): owner → field → value.</summary>
    public static async Task<IReadOnlyDictionary<long, IReadOnlyDictionary<long, string>>> AllValuesAsync(IPluginData data, string owner, CancellationToken ct = default) =>
        (await data.Table(TValues).QueryAsync(DataQuery.Everything.Eq("owner", owner), ct)).Where(r => r.Text("value").Length > 0).GroupBy(r => r.Int("owner_id"))
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<long, string>)g.ToDictionary(r => r.Int("field_id"), r => r.Text("value")));

    /// <summary>
    /// Writes the values named by <see cref="KeyOf"/> among <paramref name="values"/> (anything else is left to the caller); "" removes one. A key of a field
    /// that does not exist is skipped. A unit's value that is removed takes its translations with it.
    /// </summary>
    public static async Task SetAsync(IPluginData data, string owner, long ownerId, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        var table = data.Table(TValues);
        foreach (var (key, raw) in values)
        {
            if (IdOf(key) is not (> 0 and var id) || await GetAsync(data, id, ct) is null) continue;
            var value = Line(raw, ValueMax);
            var row = await table.FindAsync(DataQuery.Everything.Eq("field_id", id).Eq("owner", owner).Eq("owner_id", ownerId), ct);
            if (value.Length == 0)
            {
                if (row is not null) await table.DeleteAsync(row.Id, ct);
                if (owner == OwnerUnit) await new GuideStore(data).Texts.DeleteWhereAsync(DataQuery.Everything.Eq("kind", "unit").Eq("item_id", ownerId).Eq("field", key), ct);
            }
            else if (row is null)
                await table.InsertAsync(new Dictionary<string, object?> { ["field_id"] = id, ["owner"] = owner, ["owner_id"] = ownerId, ["value"] = value }, ct);
            else if (row.Text("value") != value) await table.UpdateAsync(row.Id, new Dictionary<string, object?> { ["value"] = value }, ct);
        }
    }

    public static Task DeleteOwnerAsync(IPluginData data, string owner, long ownerId, CancellationToken ct = default) =>
        data.Table(TValues).DeleteWhereAsync(DataQuery.Everything.Eq("owner", owner).Eq("owner_id", ownerId), ct);

    /// <summary>
    /// The active units' fields as this visitor sees them, in the visitor's language: the names and the units' values translated, the values of
    /// <paramref name="guest"/>'s own link over them for the guest's unit only.
    /// </summary>
    public static async Task<Func<Unit, Unit>> OverlayAsync(IPluginData data, GuideTexts texts, string locale, GuestLink? guest, CancellationToken ct)
    {
        var fields = (await ActiveAsync(data, ct)).Select(f => f with { Name = texts.Get("field", f.Id, locale, "name", f.Name) }).ToList();
        if (fields.Count == 0) return u => u;
        var units = await AllValuesAsync(data, OwnerUnit, ct);
        var own = guest is null ? NoValues : await ValuesAsync(data, OwnerGuest, guest.Id, ct);
        return u =>
        {
            var values = (units.GetValueOrDefault(u.Id) ?? NoValues).ToDictionary(v => v.Key, v => texts.Get("unit", u.Id, locale, KeyOf(v.Key), v.Value));
            return u with { Extras = Merge(fields, values, guest?.UnitId == u.Id ? own : NoValues) };
        };
    }

    // ---- changes ------------------------------------------------------------------------------------------------------

    /// <summary>Creates or changes a field from values by name (<c>name</c>, <c>icon</c>, <c>secret</c>, <c>active</c>); in another language only its name, as a translation.</summary>
    public static async Task<GuideActions.Saved> SaveAsync(IPluginContext ctx, long id, IReadOnlyDictionary<string, string> values, string? locale, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var existing = id > 0 ? await GetAsync(ctx.Data, id, ct) : null;
        if (id > 0 && existing is null) return new GuideActions.Saved(0, ctx.T("guestguide.err.noField"));
        var def = GuideView.DefaultLocale(ctx);
        var lang = string.IsNullOrWhiteSpace(locale) ? def : locale.Trim();
        var row = new Dictionary<string, object?>();
        if (values.TryGetValue("name", out var name))
        {
            if (existing is not null && lang != def)
                await store.SetTextsAsync("field", existing.Id, lang, new Dictionary<string, string> { ["name"] = Line(name, NameMax) }, ct);
            else row["name"] = Line(name, NameMax);
        }
        if (values.TryGetValue("icon", out var icon)) row["icon"] = GuideActions.CleanIcon(icon);
        if (values.TryGetValue("secret", out var secret)) row["secret"] = GuideActions.On(secret) ? 1L : 0L;
        if (values.TryGetValue("active", out var active)) row["active"] = GuideActions.On(active) ? 1L : 0L;
        if (row.TryGetValue("name", out var n) ? ((string)n!).Length == 0 : existing is null) return new GuideActions.Saved(0, ctx.T("guestguide.err.nameMissing"));
        if (existing is null)
        {
            row.TryAdd("secret", 0L);
            row.TryAdd("active", 1L);
            row["sort"] = await GuideStore.NextSortAsync(store.Fields, DataQuery.Everything, ct);
            return new GuideActions.Saved(await store.Fields.InsertAsync(row, ct), null);
        }
        if (row.Count > 0) await store.Fields.UpdateAsync(existing.Id, row, ct);
        return new GuideActions.Saved(existing.Id, null);
    }

    /// <summary>Deletes a field with every value of it, the units' and the guests', and all their translations.</summary>
    public static async Task DeleteAsync(IPluginData data, long id, CancellationToken ct)
    {
        var store = new GuideStore(data);
        await data.Table(TValues).DeleteWhereAsync(DataQuery.Everything.Eq("field_id", id), ct);
        await store.Texts.DeleteWhereAsync(DataQuery.Everything.Eq("kind", "unit").Eq("field", KeyOf(id)), ct);
        await store.DeleteTextsAsync("field", id, ct);
        await store.Fields.DeleteAsync(id, ct);
    }
}
