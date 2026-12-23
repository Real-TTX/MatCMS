using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Admin → Gästemappe → Eigene Felder (0.9, docs/guestguide-plugin.md §23): the list of the host's own fields in the order guests see them, and a field's own
/// page. The values are entered where the thing is — on the unit's page and on the guest link; this file also draws those inputs, so the three forms agree.
/// </summary>
public static partial class GuideAdmin
{
    public static string FieldUrl(long id) => Section + "/fields/" + I(id);

    public static async Task<PluginResult> FieldsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var req = ctx.Request;
        if (req.IsPost && long.TryParse(req.F("id"), out var fid) && await GuideFields.GetAsync(ctx.Data, fid, ct) is { } target)
        {
            switch (req.Action)
            {
                case "up" or "down":
                    await GuideActions.MoveAsync(store.Fields, DataQuery.Everything, target.Id, req.Action == "up" ? -1 : 1, ct);
                    break;
                case "toggle":
                    await store.Fields.UpdateAsync(target.Id, new Dictionary<string, object?> { ["active"] = target.Active ? 0L : 1L }, ct);
                    break;
                case "delete":
                    await GuideFields.DeleteAsync(ctx.Data, target.Id, ct);
                    return PluginResult.Redirect(Section + "/fields", ctx.T("guestguide.admin.deleted", target.Name));
            }
            return PluginResult.Redirect(Section + "/fields");
        }

        var fields = await GuideFields.AllAsync(ctx.Data, ct);
        var units = (await store.UnitsAsync(ct)).Where(u => u.Active).ToList();
        var values = await GuideFields.AllValuesAsync(ctx.Data, GuideFields.OwnerUnit, ct);
        var rows = fields.Select((f, i) => Ui.RowFor(f.Name,
            Ui.Link(f.Name, FieldUrl(f.Id)),
            f.Secret ? Ui.Badge(ctx.T("guestguide.field.secretBadge"), UiTone.Info) : Ui.Badge(ctx.T("guestguide.field.publicBadge")),
            ctx.T("guestguide.field.filledUnits", units.Count(u => values.GetValueOrDefault(u.Id)?.ContainsKey(f.Id) == true), units.Count),
            f.Active ? Ui.Badge(ctx.T("guestguide.sec.visible"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.sec.hidden"), UiTone.Muted),
            Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(f.Id), icon: "ti-arrow-up") : null,
                i < fields.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(f.Id), icon: "ti-arrow-down") : null,
                ToggleAction(ctx, f.Active, "toggle", f.Id),
                Ui.Button(ctx.T("guestguide.admin.edit"), FieldUrl(f.Id), UiButtonKind.Ghost, "ti-pencil", small: true),
                Ui.Action(ctx.T("guestguide.admin.delete"), "delete", I(f.Id), UiButtonKind.Danger, ctx.T("guestguide.field.deleteConfirm", f.Name), "ti-trash"))));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.field.visibility")), Ui.Column(ctx.T("guestguide.admin.units")),
                Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            }, rows, emptyText: ctx.T("guestguide.admin.noFields")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("guestguide.admin.newField"), FieldUrl(0), icon: "ti-plus") }
        };
        return PluginResult.Page(Ui.Stack(Ui.Muted(ctx.T("guestguide.admin.fieldsHelp")), table), ctx.T("guestguide.admin.fields"));
    }

    public static async Task<PluginResult> FieldAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var id = Id(ctx);
        var field = id > 0 ? await GuideFields.GetAsync(ctx.Data, id, ct) : null;
        if (id > 0 && field is null) return PluginResult.Redirect(Section + "/fields");
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var (lang, def, isDefault) = Language(ctx, langs);
        if (field is null) (lang, isDefault) = (def, true);
        var req = ctx.Request;
        string? error = null;
        if (req.IsPost && req.Action == "save")
        {
            var values = isDefault ? Posted(ctx, new[] { "name", "icon", "secret", "active" }, "secret", "active") : Posted(ctx, new[] { "name" });
            var r = await GuideFields.SaveAsync(ctx, field?.Id ?? 0, values, lang, ct);
            if (r.Error is null)
                return field is null
                    ? PluginResult.Redirect(Section + "/fields", ctx.T("guestguide.field.created", values.GetValueOrDefault("name") ?? ""))
                    : PluginResult.Redirect(FieldUrl(r.Id) + (isDefault ? "" : "?lang=" + lang), ctx.T("guestguide.admin.saved"));
            error = r.Error;
        }
        string V(string name, string current) => req.IsPost && req.Form.ContainsKey(name) ? req.F(name) : current;
        bool B(string name, bool current) => req.IsPost && req.Form.ContainsKey("name") ? On(req.F(name)) : current;
        var texts = field is null || langs.Count < 2 ? GuideTexts.None : await store.TextsAsync(null, ct);
        var tabs = field is null ? null : LanguageTabs(ctx, langs, FieldUrl(field.Id), lang, def,
            l => Untranslated(texts, "field", field.Id, l, new Dictionary<string, string> { ["name"] = field.Name }));
        var actions = Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
            Ui.Button(ctx.T("guestguide.field.backToFields"), Section + "/fields", UiButtonKind.Ghost));
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);
        var form = isDefault
            ? Ui.Form(alert, Ui.Hidden("lang", lang), tabs, Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                Ui.Input("name", ctx.T("guestguide.field.name"), V("name", field?.Name ?? "")) with
                    { Required = true, MaxLength = GuideFields.NameMax, Placeholder = ctx.T("guestguide.field.namePlaceholderField") },
                Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", field?.Icon ?? ""), IconOptions(ctx, GuideIcons.Field, ctx.T("guestguide.field.iconStandard"))),
                Ui.Checkbox("secret", ctx.T("guestguide.field.secret"), B("secret", field?.Secret ?? false)) with { Help = ctx.T("guestguide.field.secretFieldHelp") },
                Ui.Checkbox("active", ctx.T("guestguide.field.active"), B("active", field?.Active ?? true))), actions)
            : Ui.Form(alert, Ui.Hidden("lang", lang), tabs, Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                Untranslated(ctx, Ui.Input("name", ctx.T("guestguide.field.name"), V("name", texts.Get("field", field!.Id, lang, "name", ""))) with
                    { MaxLength = GuideFields.NameMax, Placeholder = field.Name }, V("name", texts.Get("field", field.Id, lang, "name", "")), field.Name)), actions);
        return PluginResult.Page(form with { Action = FieldUrl(field?.Id ?? 0) }, field?.Name ?? ctx.T("guestguide.admin.newField"));
    }

    /// <summary>A unit's texts to translate with its own fields' values that are words — what the tabs of its editor count, by the translations page's rule.</summary>
    private static IReadOnlyDictionary<string, string> TextsOf(Unit u, IReadOnlyList<ExtraField> fields, IReadOnlyDictionary<long, string> values) =>
        TextsOf(u).Concat(fields.Where(f => GuideFields.IsWords(values.GetValueOrDefault(f.Id) ?? "")).Select(f => KeyValuePair.Create(f.Key, values[f.Id]))).ToDictionary(x => x.Key, x => x.Value);

    // ---- the values, on a unit's page and on a guest link ------------------------------------------------------------------

    /// <summary>The names the forms post the fields under.</summary>
    private static IEnumerable<string> FieldKeys(IEnumerable<ExtraField> fields) => fields.Select(f => f.Key);

    /// <summary>One input per field, two in a row; null without fields. <paramref name="idSuffix"/> keeps the ids apart where several units share a page.</summary>
    private static UiNode? FieldInputs(IReadOnlyList<ExtraField> fields, Func<ExtraField, string> value, Func<ExtraField, string?>? placeholder = null, string? idSuffix = null) =>
        fields.Count == 0 ? null : Ui.Grid(200, fields.Select(f =>
        {
            var input = Ui.Input(f.Key, f.Name, value(f)) with { MaxLength = GuideFields.ValueMax, Placeholder = placeholder?.Invoke(f) };
            return (UiNode)(idSuffix is null ? input : input with { Id = f.Key + idSuffix });
        }).ToArray());

    /// <summary>The unit page's card: a value per field, or — while there are none — the one line that says the fields exist and where to make them.</summary>
    private static UiNode FieldsCard(IPluginContext ctx, IReadOnlyList<ExtraField> fields, Func<ExtraField, string> value) =>
        Ui.Card(ctx.T("guestguide.admin.fields"),
            fields.Count == 0 ? Ui.Muted(ctx.T("guestguide.field.cardEmpty")) : FieldInputs(fields, value),
            Ui.Link(ctx.T(fields.Count == 0 ? "guestguide.admin.newField" : "guestguide.field.manage"), fields.Count == 0 ? FieldUrl(0) : Section + "/fields"));
}
