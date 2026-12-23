using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Back office: what is missing in which language, and a page to translate one thing at a time (GuideAdmin). ONE rule says what "missing" means
/// (<see cref="TrItem.Missing"/>): a text that is filled in the default language, shown by the editor for that kind, and has no translation — the list,
/// its counts, the languages page and the overview all ask it. Switched-off units, sections and entries are left out: guests never see them.
/// </summary>
public static partial class GuideAdmin
{
    /// <summary>One text to translate: its field, the owner's name for it and the default language's text. <c>Private</c> texts never go to an AI.</summary>
    internal sealed record TrField(string Name, string Label, string Original, bool Long, bool Private);

    /// <summary>One row of the translations: a unit, a section or an entry, with the texts that are filled in the default language.</summary>
    internal sealed record TrItem(string Kind, long Id, string Label, string Where, string EditUrl, IReadOnlyList<TrField> Fields)
    {
        public string TranslateUrl(string lang) => Section + "/translations/" + Kind + "/" + I(Id) + "?lang=" + Uri.EscapeDataString(lang);
        public IReadOnlyList<TrField> Missing(GuideTexts texts, string lang) => Fields.Where(f => !texts.Has(Kind, Id, lang, f.Name)).ToList();
        /// <summary>Nothing of it is translated yet (as opposed to one field missing).</summary>
        public bool NoneDone(GuideTexts texts, string lang) => Fields.All(f => !texts.Has(Kind, Id, lang, f.Name));
    }

    private static TrField? Fld(IPluginContext ctx, string name, string label, string original, bool isLong = false, bool isPrivate = false) =>
        original.Trim().Length == 0 ? null : new TrField(name, ctx.T(label), original, isLong, isPrivate);

    private static IReadOnlyList<TrField> Present(params TrField?[] fields) => fields.Where(f => f is not null).Select(f => f!).ToList();

    // the fields each editor shows in another language (GuideStore.Translatable, narrowed to the ones the section's kind has)

    internal static TrItem ItemFor(IPluginContext ctx, ExtraField f) => new("field", f.Id, f.Name, ctx.T("guestguide.admin.kind.field"), FieldUrl(f.Id),
        Present(Fld(ctx, "name", "guestguide.field.name", f.Name)));

    /// <summary>The unit with its values of the host's own fields: only the ones that are words (a bare code is the same in every language); a secret one never goes to an AI.</summary>
    internal static TrItem ItemFor(IPluginContext ctx, Unit u, IReadOnlyList<ExtraField> fields, IReadOnlyDictionary<long, string>? values)
    {
        var item = ItemFor(ctx, u);
        if (values is null) return item;
        return item with
        {
            Fields = item.Fields.Concat(fields.Where(f => f.Active && GuideFields.IsWords(values.GetValueOrDefault(f.Id) ?? "")).Select(f => new TrField(f.Key, f.Name, values[f.Id], false, f.Secret))).ToList()
        };
    }

    internal static TrItem ItemFor(IPluginContext ctx, Unit u) => new("unit", u.Id, u.Name, ctx.T("guestguide.admin.kind.unit"), UnitUrl(u.Id), Present(
        Fld(ctx, "name", "guestguide.field.name", u.Name), Fld(ctx, "summary", "guestguide.field.summary", u.Summary),
        Fld(ctx, "checkout_notes", "guestguide.field.checkoutNotes", u.CheckoutNotes, true), Fld(ctx, "appliances", "guestguide.field.appliances", u.Appliances, true),
        // the way in and the key handover may hold a code: translated by hand only, never sent to an AI
        Fld(ctx, "access", "guestguide.field.access", u.Access, true, true),
        Fld(ctx, "ob_travel", "guestguide.field.obTravel", u.ObTravel, true), Fld(ctx, "ob_checkin", "guestguide.field.obCheckin", u.ObCheckin, true),
        Fld(ctx, "ob_keys", "guestguide.field.obKeys", u.ObKeys, true, true)));

    internal static TrItem ItemFor(IPluginContext ctx, Section s) => new("section", s.Id, GuidePublic.TitleOf(ctx, s), ctx.T("guestguide.admin.kind.section"), SectionUrl(s.Id), Present(
        // an empty title follows the guest's language by itself — nothing to translate
        Fld(ctx, "title", "guestguide.field.title", s.Title), Fld(ctx, "intro", "guestguide.field.intro", s.Intro, true), Fld(ctx, "body", "guestguide.field.body", s.Body, true)));

    internal static TrItem ItemFor(IPluginContext ctx, Entry e, Section s)
    {
        var places = s.Kind is SectionKind.Places or SectionKind.Help;
        return new TrItem("entry", e.Id, e.Name, ctx.T("guestguide.tr.entryIn", GuidePublic.TitleOf(ctx, s)), EntryUrl(e.Id), Present(
            Fld(ctx, "name", "guestguide.kind." + s.Kind + ".entryName", e.Name),
            places ? Fld(ctx, "category", "guestguide.field.category", e.Category) : null,
            s.Kind == SectionKind.Closing ? null : Fld(ctx, "text", "guestguide.field.text", e.Text, true),
            places ? Fld(ctx, "distance", "guestguide.field.distance", e.Distance) : null,
            places ? Fld(ctx, "hours", "guestguide.field.hours", e.Hours, true) : null,
            s.Kind == SectionKind.Places ? Fld(ctx, "discount", "guestguide.field.discount", e.Discount) : null));
    }

    /// <summary>Every switched-on thing with something to translate, in the order the owner meets it: units, then each section followed by its entries.</summary>
    internal static async Task<IReadOnlyList<TrItem>> ItemsAsync(IPluginContext ctx, GuideStore store, CancellationToken ct)
    {
        var list = new List<TrItem>();
        var fields = await GuideFields.ActiveAsync(ctx.Data, ct);
        var values = await GuideFields.AllValuesAsync(ctx.Data, GuideFields.OwnerUnit, ct);
        list.AddRange((await store.UnitsAsync(ct)).Where(u => u.Active).Select(u => ItemFor(ctx, u, fields, values.GetValueOrDefault(u.Id))));
        list.AddRange(fields.Select(f => ItemFor(ctx, f)));
        var entries = (await store.AllEntriesAsync(ct)).Where(e => e.Active).ToList();
        foreach (var s in (await store.SectionsAsync(ct)).Where(s => s.Active).OrderBy(s => s.Sort).ThenBy(s => s.Id))
        {
            list.Add(ItemFor(ctx, s));
            list.AddRange(entries.Where(e => e.SectionId == s.Id).OrderBy(e => e.Sort).ThenBy(e => e.Id).Select(e => ItemFor(ctx, e, s)));
        }
        return list.Where(i => i.Fields.Count > 0).ToList();
    }

    /// <summary>How many things still miss a text in each language (the languages other than the default).</summary>
    internal static async Task<IReadOnlyDictionary<string, int>> MissingCountsAsync(IPluginContext ctx, IReadOnlyList<string> langs, CancellationToken ct)
    {
        if (langs.Count == 0) return new Dictionary<string, int>();
        var store = new GuideStore(ctx.Data);
        var texts = await store.TextsAsync(null, ct);
        var items = await ItemsAsync(ctx, store, ct);
        return langs.ToDictionary(l => l, l => items.Count(i => i.Missing(texts, l).Count > 0));
    }

    /// <summary>"Fehlt: Text, Öffnungszeiten" or "Noch nicht übersetzt" for a row in another language; null when nothing is missing.</summary>
    internal static UiNode? MissingBadge(IPluginContext ctx, TrItem item, GuideTexts texts, string lang)
    {
        var missing = item.Missing(texts, lang);
        if (missing.Count == 0) return null;
        return item.NoneDone(texts, lang) ? Ui.Badge(ctx.T("guestguide.tr.notYet"), UiTone.Warning)
            : Ui.Badge(ctx.T("guestguide.tr.missingList", string.Join(", ", missing.Select(f => f.Label))), UiTone.Warning);
    }

    /// <summary>
    /// For an editor's form in another language: a field left empty while the default language has a text says so ("Noch nicht übersetzt – Gäste sehen
    /// hier den Text auf Deutsch") — the default text as a grey placeholder alone looked filled in.
    /// </summary>
    internal static T Untranslated<T>(IPluginContext ctx, T field, string value, string original) where T : UiField =>
        value.Trim().Length == 0 && original.Trim().Length > 0
            ? (T)((UiField)field with { Help = ctx.T("guestguide.tr.fieldMissing", GuideLanguages.Name(GuideView.DefaultLocale(ctx))) })
            : field;

    // ---- the list -----------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> TranslationsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var def = GuideView.DefaultLocale(ctx);
        var others = (await GuideChoices.LanguagesAsync(ctx, ct)).Where(l => l != def).ToList();
        if (others.Count == 0)
            return PluginResult.Page(Ui.Stack(Ui.Empty(ctx.T("guestguide.admin.oneLanguage")),
                Ui.Button(ctx.T("guestguide.admin.languages"), Section + "/languages", UiButtonKind.Ghost, "ti-world")), ctx.T("guestguide.admin.translations"));
        var texts = await store.TextsAsync(null, ct);
        var items = await ItemsAsync(ctx, store, ct);
        var counts = others.ToDictionary(l => l, l => items.Count(i => i.Missing(texts, l).Count > 0));
        // one further language: its list at once; several: "all" and one tab per language, each with what is still open
        var wanted = ctx.Request.Q("lang");
        var lang = others.Count == 1 ? others[0] : others.Contains(wanted) ? wanted : "";
        UiNode? tabs = others.Count < 2 ? null : Ui.Tabs(new[] { Ui.Tab(ctx.T("guestguide.tr.allLanguages", counts.Values.Sum()), Section + "/translations", lang == "") }
            .Concat(others.Select(l => Ui.Tab(GuideLanguages.Name(l) + " (" + I(counts[l]) + ")", Section + "/translations?lang=" + l, l == lang))).ToArray());

        var rows = new List<UiTableRow>();
        UiTable table;
        if (lang.Length > 0)
        {
            foreach (var item in items)
            {
                if (MissingBadge(ctx, item, texts, lang) is not { } missing) continue;
                var url = item.TranslateUrl(lang);
                rows.Add(Ui.RowFor(item.Label + " " + item.Where, Ui.Link(item.Label, url), Ui.Text(item.Where) with { Inline = true }, missing,
                    Ui.Button(ctx.T("guestguide.tr.translate"), url, UiButtonKind.Ghost, small: true)) with { Tags = item.Kind });
            }
            table = Ui.Table(new[]
                {
                    Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.field.kind")), Ui.Column(ctx.T("guestguide.tr.missingFields")), Ui.Column("", actions: true)
                },
                rows, searchPlaceholder: rows.Count > 10 ? ctx.T("guestguide.admin.search") : null, pageSize: 50,
                emptyText: ctx.T("guestguide.tr.allTranslatedIn", GuideLanguages.Name(lang)));
        }
        else
        {
            foreach (var item in items)
            {
                var missing = others.Where(l => item.Missing(texts, l).Count > 0).ToList();
                if (missing.Count == 0) continue;
                // the language names ARE the buttons' message: no icon, or a phone shows three identical icons (a row's icon buttons lose their words there)
                rows.Add(Ui.RowFor(item.Label + " " + item.Where, Ui.Link(item.Label, item.TranslateUrl(missing[0])), Ui.Text(item.Where) with { Inline = true },
                    Ui.Inline(missing.Select(l => (UiNode)Ui.Button(GuideLanguages.Name(l), item.TranslateUrl(l), UiButtonKind.Ghost, small: true)).ToArray())) with { Tags = item.Kind });
            }
            table = Ui.Table(new[] { Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.field.kind")), Ui.Column(ctx.T("guestguide.admin.missingIn")) },
                rows, searchPlaceholder: rows.Count > 10 ? ctx.T("guestguide.admin.search") : null, pageSize: 50, emptyText: ctx.T("guestguide.admin.allTranslated"));
        }
        if (rows.Count > 0)
            table = table with
            {
                Filter = Ui.ListFilter(ctx.T("guestguide.field.kind"), ("", ctx.T("guestguide.tr.filterAll")), ("unit", ctx.T("guestguide.admin.units")),
                    ("section", ctx.T("guestguide.admin.sections")), ("entry", ctx.T("guestguide.admin.entries")), ("field", ctx.T("guestguide.admin.fields")))
            };
        return PluginResult.Page(Ui.Stack(tabs, table), ctx.T("guestguide.admin.translations"));
    }

    // ---- one thing, one language --------------------------------------------------------------------------------------

    /// <summary>The thing behind <c>translations/{kind}/{id}</c>, switched on or not (a bookmark may lead to a hidden one).</summary>
    private static async Task<TrItem?> ItemAsync(IPluginContext ctx, GuideStore store, string kind, long id, CancellationToken ct)
    {
        switch (kind)
        {
            case "unit":
                return await store.UnitAsync(id, ct) is { } u
                    ? ItemFor(ctx, u, await GuideFields.ActiveAsync(ctx.Data, ct), await GuideFields.ValuesAsync(ctx.Data, GuideFields.OwnerUnit, id, ct)) : null;
            case "field": return await GuideFields.GetAsync(ctx.Data, id, ct) is { } f ? ItemFor(ctx, f) : null;
            case "section": return await store.SectionAsync(id, ct) is { } s ? ItemFor(ctx, s) : null;
            case "entry":
                return await store.EntryAsync(id, ct) is { } e && await store.SectionAsync(e.SectionId, ct) is { } es ? ItemFor(ctx, e, es) : null;
            default: return null;
        }
    }

    /// <summary>
    /// Translating one unit, section or entry into one language: per text the default language's original next to the field for the translation —
    /// "Speichern und nächster Text" leads on to the next thing still missing in that language, so a whole language is done without going back to the
    /// list each time. Where the site has AI, empty fields can be filled with suggestions that the owner reads before saving (never saved directly).
    /// </summary>
    public static async Task<PluginResult> TranslateAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var def = GuideView.DefaultLocale(ctx);
        var others = (await GuideChoices.LanguagesAsync(ctx, ct)).Where(l => l != def).ToList();
        var req = ctx.Request;
        var wanted = req.IsPost ? req.F("lang") : req.Q("lang");
        var lang = others.Contains(wanted) ? wanted : others.FirstOrDefault() ?? "";
        var item = await ItemAsync(ctx, store, req.R("kind"), Id(ctx), ct);
        if (item is null || lang.Length == 0 || item.Fields.Count == 0) return PluginResult.Redirect(Section + "/translations");
        var listUrl = Section + "/translations" + (others.Count > 1 ? "?lang=" + lang : "");
        var ai = AiOn(ctx);
        var stored = (await store.TextsOfAsync(item.Kind, item.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
        var values = item.Fields.ToDictionary(f => f.Name, f => stored.GetValueOrDefault(f.Name) ?? "");
        var suggested = new HashSet<string>();
        UiNode? notice = null;
        if (req.IsPost)
        {
            // only the fields this page shows — what is not posted keeps its stored text
            foreach (var f in item.Fields) if (req.Form.ContainsKey(f.Name)) values[f.Name] = req.F(f.Name);
            if (req.Action == "aiSuggest" && ai)
            {
                var (answer, error) = await SuggestSafeAsync(ctx, item, values, def, lang, ct);
                foreach (var (field, text) in answer) { values[field] = text; suggested.Add(field); }
                notice = error is not null ? Ui.Alert(ctx.T("guestguide.tr.aiFailed", error), UiTone.Warning)
                    : answer.Count == 0 ? Ui.Alert(ctx.T("guestguide.tr.aiNothing"))
                    : Ui.Alert(ctx.T("guestguide.tr.aiSuggested"));
            }
            else if (req.Action is "save" or "saveNext")
            {
                var posted = values.Where(v => req.Form.ContainsKey(v.Key)).ToDictionary(v => v.Key, v => v.Value);
                var r = item.Kind switch
                {
                    "unit" => await GuideActions.SaveUnitAsync(ctx, item.Id, posted, lang, ct),
                    "section" => await GuideActions.SaveSectionAsync(ctx, item.Id, null, posted, lang, ct),
                    "field" => await GuideFields.SaveAsync(ctx, item.Id, posted, lang, ct),
                    _ => await GuideActions.SaveEntryAsync(ctx, item.Id, 0, posted, lang, ct)
                };
                if (r.Error is null)
                {
                    if (req.Action != "saveNext") return PluginResult.Redirect(listUrl, ctx.T("guestguide.admin.savedUnit", item.Label));
                    var next = NextMissing(await ItemsAsync(ctx, store, ct), await store.TextsAsync(lang, ct), item, lang);
                    return next is null
                        ? PluginResult.Redirect(listUrl, ctx.T("guestguide.tr.allTranslatedIn", GuideLanguages.Name(lang)))
                        : PluginResult.Redirect(next.TranslateUrl(lang), ctx.T("guestguide.admin.savedUnit", item.Label));
                }
                notice = Ui.Alert(r.Error, UiTone.Error);
            }
        }

        var defName = GuideLanguages.Name(def);
        var langName = GuideLanguages.Name(lang);
        var cards = item.Fields.Select(f =>
        {
            var value = values[f.Name];
            var rows = Math.Clamp(f.Original.Split('\n').Length + 1, 2, 12);
            UiField original = f.Long
                ? Ui.TextArea("orig_" + f.Name, defName, f.Original, rows) with { Disabled = true }
                : Ui.Input("orig_" + f.Name, defName, f.Original) with { Disabled = true };
            UiField field = f.Long ? Ui.TextArea(f.Name, langName, value, rows) : Ui.Input(f.Name, langName, value);
            if (suggested.Contains(f.Name)) field = field with { Help = ctx.T("guestguide.tr.aiCheck") };
            else field = Untranslated(ctx, field, value, f.Original);
            return (UiNode)Ui.Card(f.Label, Ui.Grid(260, original, field));
        }).ToList();
        var anyForAi = item.Fields.Any(f => !f.Private);
        var form = Ui.Form(new UiNode?[] { notice, Ui.Hidden("lang", lang) }.Concat(cards).Append(
                ai && anyForAi ? Ui.Muted(ctx.T("guestguide.tr.aiHint")) : null).Append(
                Ui.FormActions(
                    Ui.Submit(ctx.T("guestguide.tr.saveNext"), name: "action", value: "saveNext", icon: "ti-arrow-right"),
                    Ui.Submit(ctx.T("guestguide.admin.save"), UiButtonKind.Ghost, name: "action", value: "save"),
                    ai && anyForAi ? Ui.Submit(ctx.T("guestguide.tr.aiSuggest"), UiButtonKind.Ghost, name: "action", value: "aiSuggest", icon: "ti-sparkles") : null,
                    Ui.Button(ctx.T("guestguide.tr.backToTranslations"), listUrl, UiButtonKind.Ghost, "ti-arrow-left")))
            .ToArray()) with { Action = Section + "/translations/" + item.Kind + "/" + I(item.Id) };

        // the same thing in the other languages, each with what is still open there
        UiNode? tabs = null;
        if (others.Count > 1)
        {
            var all = await store.TextsAsync(null, ct);
            tabs = Ui.Tabs(others.Select(l => item.Missing(all, l).Count is var n and > 0
                ? Ui.Tab(ctx.T("guestguide.tr.tabMissing", GuideLanguages.Name(l), n), item.TranslateUrl(l), l == lang)
                : Ui.Tab(GuideLanguages.Name(l), item.TranslateUrl(l), l == lang)).ToArray());
        }
        var side = Ui.Card(ctx.T("guestguide.admin.translation"),
            Ui.KeyValue((ctx.T("guestguide.field.kind"), item.Where), (ctx.T("guestguide.tr.translateFrom"), defName + " → " + langName)),
            Ui.Button(ctx.T("guestguide.tr.openEditor"), item.EditUrl, UiButtonKind.Ghost, "ti-pencil", small: true));
        return PluginResult.Page(Ui.Columns(new UiNode?[] { tabs, form }, new UiNode?[] { side }),
            ctx.T("guestguide.tr.translateTitle", item.Label, langName));
    }

    /// <summary>The next thing after <paramref name="current"/> (in the list's order, then from the top) that still misses a text in the language.</summary>
    private static TrItem? NextMissing(IReadOnlyList<TrItem> items, GuideTexts texts, TrItem current, string lang)
    {
        var at = items.ToList().FindIndex(i => i.Kind == current.Kind && i.Id == current.Id);
        return items.Skip(at + 1).Concat(items.Take(Math.Max(at, 0)))
            .FirstOrDefault(i => !(i.Kind == current.Kind && i.Id == current.Id) && i.Missing(texts, lang).Count > 0);
    }

    // ---- AI suggestions ---------------------------------------------------------------------------------------------------

    /// <summary>The site has AI. A host without the member answers "no" instead of failing the page (the call sits in its own method).</summary>
    private static bool AiOn(IPluginContext ctx)
    {
        try { return ReadAiEnabled(ctx); }
        catch (Exception e) when (e is MissingMethodException or MissingMemberException or TypeLoadException) { return false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReadAiEnabled(IPluginContext ctx) => ctx.Site.AiEnabled;

    private static async Task<(IReadOnlyDictionary<string, string> Values, string? Error)> SuggestSafeAsync(IPluginContext ctx, TrItem item,
        IReadOnlyDictionary<string, string> current, string def, string lang, CancellationToken ct)
    {
        try { return await SuggestAsync(ctx, item, current, def, lang, ct); }
        catch (Exception e) when (e is MissingMethodException or MissingMemberException or TypeLoadException) { return (new Dictionary<string, string>(), e.Message); }
    }

    /// <summary>
    /// Suggestions for the EMPTY fields only (what the owner typed is never touched or sent), and never for the way in or the key handover — they may
    /// hold a code. The guide's texts are no personal data. Nothing is saved here: the form comes back with the suggestions for the owner to read.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(IReadOnlyDictionary<string, string> Values, string? Error)> SuggestAsync(IPluginContext ctx, TrItem item,
        IReadOnlyDictionary<string, string> current, string def, string lang, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        var ask = new JsonObject();
        foreach (var f in item.Fields)
            if (!f.Private && (current.GetValueOrDefault(f.Name) ?? "").Trim().Length == 0) ask[f.Name] = f.Original;
        if (ask.Count == 0) return (result, null);
        var from = GuideLanguages.Name(def, "en");
        var to = GuideLanguages.Name(lang, "en");
        var instruction = "You translate the texts of a holiday home's digital guest guide from " + from + " into " + to + ". The user message is a JSON object; "
            + "answer with ONE JSON object with exactly the same keys, each value the translation of that key's text. Keep line breaks, lines starting with \"- \", "
            + "**bold** and [text](https://…) links as they are. Do not translate addresses, phone numbers, e-mail and web addresses, or the names of restaurants, "
            + "beaches, shops and other places. Write warmly and simply for guests. Add nothing else.";
        var answer = await ctx.Site.AskAiAsync(new PluginAiCall(new[] { new PluginAiMessage("system", instruction), new PluginAiMessage("user", ask.ToJsonString()) })
        {
            Json = true, MaxTokens = 4000
        }, ct);
        if (!answer.Ok) return (result, string.IsNullOrWhiteSpace(answer.Error) ? ctx.T("guestguide.tr.aiUnreadable") : answer.Error);
        var text = answer.Text ?? "";
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        JsonObject? obj = null;
        if (start >= 0 && end > start)
            try { obj = JsonNode.Parse(text[start..(end + 1)]) as JsonObject; } catch (System.Text.Json.JsonException) { obj = null; }
        if (obj is null) return (result, ctx.T("guestguide.tr.aiUnreadable"));
        foreach (var (key, _) in ask)
            if (obj[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0)
                result[key] = Clip(s.Trim(), 8000);
        return result.Count == 0 ? (result, ctx.T("guestguide.tr.aiUnreadable")) : (result, null);
    }

    // ---- dashboard ------------------------------------------------------------------------------------------------------

    public static async Task<UiStat?> TileAsync(IPluginContext ctx, CancellationToken ct)
    {
        var o = await OverviewAsync(ctx, ct);
        return Ui.Stat(ctx.T("guestguide.tile"), I(o.Active.Count), ctx.T("guestguide.tileSections", o.Sections.Count(o.Shown)), href: Section);
    }
}
