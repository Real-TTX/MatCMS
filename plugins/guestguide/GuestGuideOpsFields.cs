using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The host's own fields as operations (0.9). The fields themselves (name, icon, secret or not) are ordinary content; their VALUES may be codes and belong
/// to units and guests, so reading and setting them is personal data — like <c>unit.secrets</c> and <c>guest.*</c>.
/// </summary>
public static partial class GuideOps
{
    public static readonly PluginOperationSpec FieldList = new("field.list",
        "Die eigenen Felder der Gästemappe (z. B. Parkplatz, Tor-Code) in ihrer Reihenfolge: id, name, icon, secret (true = nur mit QR-Karte oder ab dem Tag vor der Anreise " +
        "über den Gästelink), active, translations (Sprachen mit übersetztem Namen). Die Werte je Unterkunft und Gast liest field.values. " + LocaleArg + ".", "{}", Writes: false);
    public static readonly PluginOperationSpec FieldCreate = new("field.create",
        "Legt ein eigenes Feld an: name (Pflicht, höchstens 60 Zeichen), icon (Tabler-Name, z. B. ti-parking), secret (true für Codes und Passwörter), active. " +
        "Gäste sehen es erst, wenn eine Unterkunft oder ein Gästelink einen Wert dafür hat (field.set_values).", """{"name":"Tor-Code","icon":"ti-fence","secret":true}""");
    public static readonly PluginOperationSpec FieldUpdate = new("field.update",
        "Ändert ein eigenes Feld (id): name, icon, secret, active – nur die genannten. Mit locale wird name als Übersetzung gespeichert (leer = Übersetzung entfernen).",
        """{"id":2,"locale":"en","name":"Gate code"}""");
    public static readonly PluginOperationSpec FieldMove = new("field.move", "Verschiebt ein eigenes Feld (id) in der Reihenfolge: by -1 = einen Platz nach vorn, 1 = nach hinten.", """{"id":2,"by":-1}""");
    public static readonly PluginOperationSpec FieldDelete = new("field.delete",
        "Schaltet ein eigenes Feld (id) ab: Gäste sehen es nicht mehr, die Werte bleiben (Rückgängig schaltet es wieder an).", """{"id":2}""");
    public static readonly PluginOperationSpec FieldValues = new("field.values",
        "Die Werte der eigenen Felder einer Unterkunft (unit: id oder slug) oder eines Gästelinks (guest: id): je Feld id, name, secret, value; bei einer Unterkunft auch translations.",
        """{"unit":"mir"}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec FieldSetValues = new("field.set_values",
        "Setzt Werte der eigenen Felder einer Unterkunft (unit: id oder slug) oder nur für einen Gast (guest: id des Gästelinks; geht dem Wert der Unterkunft vor). values: Feld-id oder " +
        "Feldname → Wert (höchstens 300 Zeichen, leer = entfernen), nur die genannten. Mit locale wird der Wert der Unterkunft als Übersetzung gespeichert.",
        """{"guest":3,"values":{"Parkplatz":"Platz 12","Tor-Code":"4711"}}""", PersonalData: true);
    public static readonly PluginOperationSpec FieldRemove = new("field.remove", "Entfernt ein eben angelegtes eigenes Feld (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec FieldRestore = new("field.restore", "Stellt ein eigenes Feld wieder her, wie es vor einer Änderung war (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec FieldOrder = new("field.order", "Setzt die Reihenfolge der eigenen Felder zurück (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec FieldRestoreValues = new("field.restore_values", "Setzt Werte der eigenen Felder zurück (Rückgängig).", Internal: true, PersonalData: true);

    private static void RegisterFields(IPluginBuilder b)
    {
        static PluginOperationHandler H(Func<IPluginContext, JsonObject, CancellationToken, Task<JsonObject>> run) =>
            async (ctx, a, ct) => await run(ctx, a as JsonObject ?? new JsonObject(), ct);
        b.Operation(FieldList, H(FieldListAsync));
        b.Operation(FieldCreate, H(FieldCreateAsync));
        b.Operation(FieldUpdate, H(FieldUpdateAsync));
        b.Operation(FieldMove, H(FieldMoveAsync));
        b.Operation(FieldDelete, H((c, a, t) => SwitchOffAsync(c, "field", a, t)));
        b.Operation(FieldValues, H(FieldValuesAsync));
        b.Operation(FieldSetValues, H(FieldSetValuesAsync));
        b.Operation(FieldRemove, H((c, a, t) => RemoveAsync(c, "field", a, t)));
        b.Operation(FieldRestore, H(RestoreAsync));
        b.Operation(FieldOrder, H(FieldOrderAsync));
        b.Operation(FieldRestoreValues, H(FieldRestoreValuesAsync));
    }

    private static JsonObject FieldJson(ExtraField f) => new() { ["id"] = f.Id, ["name"] = f.Name, ["icon"] = f.ShownIcon, ["secret"] = f.Secret, ["active"] = f.Active };

    private static async Task<JsonObject> FieldListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (texts, l) = await TextsAsync(ctx, a, ct);
        var all = await new GuideStore(ctx.Data).TextsAsync(null, ct);
        var def = GuideView.DefaultLocale(ctx);
        var list = new JsonArray();
        foreach (var f in await GuideFields.AllAsync(ctx.Data, ct))
        {
            var o = FieldJson(f with { Name = texts.Get("field", f.Id, l, "name", f.Name) });
            o["translations"] = new JsonArray(ctx.Site.Locales.Where(x => x != def && all.Has("field", f.Id, x, "name")).Select(x => (JsonNode)x).ToArray());
            list.Add(o);
        }
        return Answer("applied", $"{list.Count} eigene Felder.", list);
    }

    private static async Task<JsonObject> FieldCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var r = await GuideFields.SaveAsync(ctx, 0, Values(a, new[] { "name", "icon", "secret", "active" }), null, ct);
        if (r.Error is not null) return Failed(r.Error);
        var f = (await GuideFields.GetAsync(ctx.Data, r.Id, ct))!;
        return Answer("applied", $"Feld „{f.Name}“ angelegt.", FieldJson(f), FieldRemove.Name, new JsonObject { ["id"] = f.Id });
    }

    private static async Task<JsonObject> FieldUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideFields.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } f) return Failed("Dieses Feld gibt es nicht.");
        var locale = Locale(ctx, a, out var problem);
        if (problem is not null) return Failed(problem);
        var values = Values(a, new[] { "name", "icon", "secret", "active" });
        if (values.Count == 0) return Answer("skipped-exists", "Nichts zu ändern.");
        var before = await GuideActions.StateAsync(ctx, "field", f.Id, false, ct);
        var r = await GuideFields.SaveAsync(ctx, f.Id, values, locale, ct);
        if (r.Error is not null) return Failed(r.Error);
        return Answer("applied", $"Feld „{f.Name}“ geändert.", FieldJson((await GuideFields.GetAsync(ctx.Data, f.Id, ct))!), FieldRestore.Name, before);
    }

    private static async Task<JsonObject> FieldMoveAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (await GuideFields.GetAsync(ctx.Data, Long(a, "id"), ct) is not { } f) return Failed("Dieses Feld gibt es nicht.");
        var by = a["by"] is JsonNode n && int.TryParse(n.ToString(), out var i) ? Math.Sign(i) : 0;
        if (by == 0) return Failed("by muss -1 oder 1 sein.");
        var order = new JsonArray((await GuideFields.AllAsync(ctx.Data, ct)).Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["sort"] = x.Sort }).ToArray());
        await GuideActions.MoveAsync(new GuideStore(ctx.Data).Fields, DataQuery.Everything, f.Id, by, ct);
        return Answer("applied", $"Feld „{f.Name}“ verschoben.", null, FieldOrder.Name, new JsonObject { ["order"] = order });
    }

    private static async Task<JsonObject> FieldOrderAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        if (a["order"] is not JsonArray order) return Failed("order fehlt.");
        foreach (var o in order.OfType<JsonObject>())
            if (await GuideFields.GetAsync(ctx.Data, Long(o, "id"), ct) is { } f)
                await store.Fields.UpdateAsync(f.Id, new Dictionary<string, object?> { ["sort"] = Long(o, "sort") }, ct);
        return Answer("applied", "Reihenfolge wiederhergestellt.");
    }

    // ---- values -----------------------------------------------------------------------------------------------------

    /// <summary>Whose values an operation means: <c>unit</c> (id or slug) or <c>guest</c> (a link's id) — exactly one of them.</summary>
    private static async Task<(string Owner, long Id, string Name, string? Problem)> FieldOwnerAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        if (a.ContainsKey("unit") == a.ContainsKey("guest")) return ("", 0, "", "Entweder unit oder guest nennen.");
        if (a.ContainsKey("guest"))
            return await GuideGuests.GetAsync(ctx.Data, Long(a, "guest"), ct) is { } g ? (GuideFields.OwnerGuest, g.Id, g.Name, null) : ("", 0, "", "Diesen Gästelink gibt es nicht.");
        var store = new GuideStore(ctx.Data);
        var raw = Str(a, "unit");
        var unit = long.TryParse(raw, out var id) ? await store.UnitAsync(id, ct) : await store.UnitBySlugAsync(Slug(raw), ct);
        return unit is null ? ("", 0, "", "Diese Unterkunft gibt es nicht.") : (GuideFields.OwnerUnit, unit.Id, unit.Name, null);
    }

    private static async Task<JsonArray> FieldValuesJsonAsync(IPluginContext ctx, string owner, long ownerId, CancellationToken ct)
    {
        var values = await GuideFields.ValuesAsync(ctx.Data, owner, ownerId, ct);
        var texts = owner == GuideFields.OwnerUnit ? await new GuideStore(ctx.Data).TextsOfAsync("unit", ownerId, ct) : new Dictionary<string, Dictionary<string, string>>();
        var list = new JsonArray();
        foreach (var f in await GuideFields.AllAsync(ctx.Data, ct))
        {
            var o = new JsonObject { ["id"] = f.Id, ["name"] = f.Name, ["secret"] = f.Secret, ["active"] = f.Active, ["value"] = values.GetValueOrDefault(f.Id) ?? "" };
            if (owner == GuideFields.OwnerUnit)
                o["translations"] = new JsonObject(texts.Where(t => t.Value.ContainsKey(f.Key)).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value[f.Key])));
            list.Add(o);
        }
        return list;
    }

    private static async Task<JsonObject> FieldValuesAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (owner, id, name, problem) = await FieldOwnerAsync(ctx, a, ct);
        return problem is not null ? Failed(problem) : Answer("applied", name, await FieldValuesJsonAsync(ctx, owner, id, ct));
    }

    private static async Task<JsonObject> FieldSetValuesAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (owner, id, name, problem) = await FieldOwnerAsync(ctx, a, ct);
        if (problem is not null) return Failed(problem);
        var locale = Locale(ctx, a, out problem);
        if (problem is not null) return Failed(problem);
        if (locale == GuideView.DefaultLocale(ctx)) locale = null;
        if (locale is not null && owner == GuideFields.OwnerGuest) return Failed("Der Wert eines Gastes gilt in jeder Sprache (locale nur bei unit).");
        if (a["values"] is not JsonObject given || given.Count == 0) return Failed("values fehlt.");
        var fields = await GuideFields.AllAsync(ctx.Data, ct);
        var values = new Dictionary<string, string>();
        foreach (var (key, _) in given)
        {
            var named = long.TryParse(key, out var fid) && fields.Any(f => f.Id == fid) ? fields.Where(f => f.Id == fid).ToList()
                : fields.Where(f => string.Equals(f.Name, key.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count != 1) return Failed(named.Count == 0 ? $"Das Feld „{key}“ gibt es nicht (siehe field.list)." : $"Mehrere Felder heißen „{key}“ – bitte die id nennen.");
            values[named[0].Key] = Str(given, key);
        }
        var stored = await GuideFields.ValuesAsync(ctx.Data, owner, id, ct);
        var texts = owner == GuideFields.OwnerUnit ? await new GuideStore(ctx.Data).TextsOfAsync("unit", id, ct) : new Dictionary<string, Dictionary<string, string>>();
        if (locale is not null && values.Keys.FirstOrDefault(k => !stored.ContainsKey(GuideFields.IdOf(k))) is { } none)
            return Failed($"„{fields.First(f => f.Key == none).Name}“ hat in der Standardsprache noch keinen Wert.");
        // the undo: what each named field held, with its translations (removing a value removes them too)
        var before = new JsonObject { ["owner"] = owner, ["id"] = id, ["values"] = new JsonObject(values.Keys.Select(k => KeyValuePair.Create(k, (JsonNode?)(stored.GetValueOrDefault(GuideFields.IdOf(k)) ?? "")))),
            ["texts"] = new JsonObject(ctx.Site.Locales.Where(l => owner == GuideFields.OwnerUnit && l != GuideView.DefaultLocale(ctx)).Select(l => KeyValuePair.Create(l,
                (JsonNode?)new JsonObject(values.Keys.Select(k => KeyValuePair.Create(k, (JsonNode?)(texts.GetValueOrDefault(l)?.GetValueOrDefault(k) ?? ""))))))) };
        if (locale is null) await GuideFields.SetAsync(ctx.Data, owner, id, values, ct);
        else await new GuideStore(ctx.Data).SetTextsAsync("unit", id, locale, values.ToDictionary(v => v.Key, v => Line(v.Value, GuideFields.ValueMax)), ct);
        return Answer("applied", $"Felder von „{name}“ gespeichert.", await FieldValuesJsonAsync(ctx, owner, id, ct), FieldRestoreValues.Name, before);
    }

    private static async Task<JsonObject> FieldRestoreValuesAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var (owner, id) = (Str(a, "owner"), Long(a, "id"));
        var there = owner == GuideFields.OwnerUnit ? await new GuideStore(ctx.Data).UnitAsync(id, ct) is not null
            : owner == GuideFields.OwnerGuest && await GuideGuests.GetAsync(ctx.Data, id, ct) is not null;
        if (!there || a["values"] is not JsonObject values) return Failed("Das gibt es nicht mehr.");
        await GuideFields.SetAsync(ctx.Data, owner, id, values.ToDictionary(v => v.Key, v => v.Value?.ToString() ?? ""), ct);
        if (owner == GuideFields.OwnerUnit && a["texts"] is JsonObject texts)
            foreach (var (locale, fields) in texts)
                if (fields is JsonObject o) await new GuideStore(ctx.Data).SetTextsAsync("unit", id, locale, o.ToDictionary(v => v.Key, v => v.Value?.ToString() ?? ""), ct);
        return Answer("applied", "Werte wiederhergestellt.");
    }
}
