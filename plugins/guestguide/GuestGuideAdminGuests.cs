using System.Globalization;
using System.Runtime.CompilerServices;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Admin → Gästemappe → Gästelinks (docs/guestguide-plugin.md §18): a personal link for a guest of a portal (Booking.com, Airbnb, Rentlio) or of a site
/// without the booking plugin — the name the guest is greeted with ("Anna", "Familie Muster"), unit, dates, language. The link is shown ONCE, right after it
/// was made (only its hash is stored): a message to copy or send on WhatsApp, the link itself, its QR code. Later only "new link" helps, which ends the old
/// one. The list is filtered by state (current and coming, past, blocked) and shows whether the guest opened the link and the arrival time a guest told.
/// </summary>
public static partial class GuideAdmin
{
    public static string GuestUrl(long id) => Section + "/guests/" + I(id);

    /// <summary>The back office's own language (dates of the guest list): the admin reads it in German or English.</summary>
    private static string AdminLang => GuideLanguages.AdminLang;

    private const string GuestTabCurrent = "current", GuestTabPast = "past", GuestTabRevoked = "revoked", GuestTabAll = "all";

    /// <summary>Which tab of the list a link belongs to: blocked, gone by (departed — still open for the review, or ended), or current and coming.</summary>
    private static string GuestTabOf(GuestLink g, DateOnly today) => g.Revoked ? GuestTabRevoked : today > g.Departure ? GuestTabPast : GuestTabCurrent;

    /// <summary>The most useful order per tab: who comes next first; who left last first; the last blocked first.</summary>
    private static IEnumerable<GuestLink> GuestOrder(IEnumerable<GuestLink> links, string tab) => tab switch
    {
        GuestTabCurrent => links.OrderBy(g => g.Arrival).ThenBy(g => g.Id),
        GuestTabPast => links.OrderByDescending(g => g.Departure).ThenByDescending(g => g.Id),
        _ => links.OrderByDescending(g => g.Created ?? DateTime.MinValue).ThenByDescending(g => g.Id)
    };

    /// <summary>Since when visits are stamped (<see cref="GuideGuests.OpenedSinceOption"/>, written by the first load of 0.6).</summary>
    private static async Task<DateTime?> OpenedSinceAsync(IPluginContext ctx, CancellationToken ct) =>
        DateTime.TryParse(await new GuideStore(ctx.Data).OptionAsync(GuideGuests.OpenedSinceOption, ct), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;

    private static UiBadge OpenedBadge(IPluginContext ctx, GuestLink g, DateTime? since) => GuideGuests.Opened(g, since) switch
    {
        true => Ui.Badge(ctx.T("guestguide.admin.guestOpened"), UiTone.Success),
        null => Ui.Badge(ctx.T("guestguide.admin.guestOpenedUnknown")),
        _ => Ui.Badge(ctx.T("guestguide.admin.guestNotOpened"))
    };

    public static async Task<PluginResult> GuestsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var since = await OpenedSinceAsync(ctx, ct);
        var allUnits = await new GuideStore(ctx.Data).UnitsAsync(ct);
        var units = allUnits.ToDictionary(u => u.Id);
        var today = GuideGuests.Today;
        var days = GuideGuests.Days(ctx);
        var all = await GuideGuests.AllAsync(ctx.Data, ct);
        var counts = all.GroupBy(g => GuestTabOf(g, today)).ToDictionary(x => x.Key, x => x.Count());
        int Count(string tab) => tab == GuestTabAll ? all.Count : counts.GetValueOrDefault(tab);
        var wanted = ctx.Request.Q("state");
        var tab = wanted is GuestTabPast or GuestTabRevoked or GuestTabAll ? wanted : GuestTabCurrent;
        var shown = tab == GuestTabAll
            ? new[] { GuestTabCurrent, GuestTabPast, GuestTabRevoked }.SelectMany(t => GuestOrder(all.Where(g => GuestTabOf(g, today) == t), t)).ToList()
            : GuestOrder(all.Where(g => GuestTabOf(g, today) == tab), tab).ToList();

        // the links with a value of their own in a secret field count as "own access" too
        var secret = (await GuideFields.ActiveAsync(ctx.Data, ct)).Where(f => f.Secret).Select(f => f.Id).ToHashSet();
        var ownFields = (await GuideFields.AllValuesAsync(ctx.Data, GuideFields.OwnerGuest, ct)).Where(x => x.Value.Keys.Any(secret.Contains)).Select(x => x.Key).ToHashSet();
        var rows = shown.Select(g => Ui.RowFor(g.Name + " " + (units.GetValueOrDefault(g.UnitId)?.Name ?? "") + " " + GuideGuests.Shown(g.Arrival, AdminLang),
            // the name is the way to the link; a direct booking's link says where it came from right under it
            g.FromBooking ? Ui.Stack(Ui.Link(g.Name, GuestUrl(g.Id)), Ui.Muted(ctx.T("guestguide.admin.guestFromBooking"))) : Ui.Link(g.Name, GuestUrl(g.Id)),
            // 0.8: a link with a door code of its own says so (never the code itself — a list is read over a shoulder)
            g.HasOwnSecrets || ownFields.Contains(g.Id)
                ? Ui.Stack(Ui.Text(units.GetValueOrDefault(g.UnitId)?.Name ?? "—"), Ui.Muted(ctx.T("guestguide.admin.guestOwnSecrets")))
                : Ui.Text(units.GetValueOrDefault(g.UnitId)?.Name ?? "—") with { Inline = true },
            Ui.Stack(Ui.Text(GuideGuests.Shown(g.Arrival, AdminLang) + " – " + GuideGuests.Shown(g.Departure, AdminLang)), GuestState(ctx, g, today, days)),
            Ui.Stack(OpenedBadge(ctx, g, since),
                g.ArrivalTime.Length > 0 ? Ui.Muted(ctx.T("guestguide.admin.guestArrivalAt", g.ArrivalTime)) : null),
            new UiButton(ctx.T("guestguide.admin.edit")) { Href = GuestUrl(g.Id), Kind = UiButtonKind.Ghost, Icon = "ti-pencil", Small = true, IconOnly = true }));

        var unitColumn = Ui.Column(ctx.T("guestguide.admin.unit"));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.guestName")), allUnits.Count > 1 ? unitColumn : GuestColumnOffPhone(unitColumn), Ui.Column(ctx.T("guestguide.admin.stayDates")),
                Ui.Column(ctx.T("guestguide.admin.guestCol")), Ui.Column("", actions: true)
            },
            rows, searchPlaceholder: all.Count > 8 ? ctx.T("guestguide.admin.search") : null, pageSize: 50, emptyText: GuestsEmptyText(ctx, tab, all.Count, allUnits.Any(u => u.Active))) with
        {
            Below = new UiNode?[]
            {
                allUnits.Any(u => u.Active)
                    ? Ui.Button(ctx.T("guestguide.admin.newGuest"), GuestUrl(0), icon: "ti-plus")
                    : Ui.Button(ctx.T("guestguide.admin.guestNeedsUnitButton"), UnitUrl(0), UiButtonKind.Primary, "ti-home-plus"),
                all.Count > 0 ? Ui.Muted(ctx.T("guestguide.admin.guestsHelp", days)) : null
            }.OfType<UiNode>().ToList()
        };

        // the state filter (the owner's rule: a status filter is tabs) — only once there is something to filter; a tab without links stays out
        UiNode? tabs = null;
        if (all.Count > 0)
        {
            UiTab Tab(string t, string key) => Ui.Tab(ctx.T(key, Count(t)), Section + "/guests" + (t == GuestTabCurrent ? "" : "?state=" + t), t == tab);
            tabs = Ui.Tabs(new[]
            {
                Tab(GuestTabCurrent, "guestguide.admin.guestTabCurrent"),
                Count(GuestTabPast) > 0 || tab == GuestTabPast ? Tab(GuestTabPast, "guestguide.admin.guestTabPast") : null,
                Count(GuestTabRevoked) > 0 || tab == GuestTabRevoked ? Tab(GuestTabRevoked, "guestguide.admin.guestTabRevoked") : null,
                Tab(GuestTabAll, "guestguide.admin.guestTabAll")
            }.OfType<UiTab>().ToArray());
        }
        return PluginResult.Page(Ui.Stack(tabs, table), ctx.T("guestguide.admin.guests"));
    }

    private static string GuestsEmptyText(IPluginContext ctx, string tab, int total, bool hasUnits)
    {
        if (!hasUnits) return ctx.T("guestguide.admin.noGuestsNoUnit");
        if (total == 0) return ctx.T("guestguide.admin.noGuestsHint");
        return tab switch
        {
            GuestTabPast => ctx.T("guestguide.admin.noGuestsPast"),
            GuestTabRevoked => ctx.T("guestguide.admin.noGuestsRevoked"),
            _ => ctx.T("guestguide.admin.noGuestsCurrent")
        };
    }

    /// <summary>A column only a wide screen needs (one unit: its name in every row says nothing). A host before the property shows it everywhere.</summary>
    private static UiColumn GuestColumnOffPhone(UiColumn c)
    {
        try { return GuestColumnOffPhoneCall(c); }
        catch (Exception e) when (e is MissingMethodException or MissingFieldException or TypeLoadException) { return c; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static UiColumn GuestColumnOffPhoneCall(UiColumn c) => c with { Phone = false };

    /// <summary>The state of a link with what matters next: arrives in n days / tomorrow / today, here, leaves today, left (link until …), ended, blocked.</summary>
    private static UiNode GuestState(IPluginContext ctx, GuestLink g, DateOnly today, int days)
    {
        if (g.Revoked) return Ui.Badge(ctx.T("guestguide.admin.guestRevoked"), UiTone.Warning);
        if (!GuideGuests.Valid(g, today, days)) return Ui.Badge(ctx.T("guestguide.admin.guestEnded"));
        var until = g.Arrival.DayNumber - today.DayNumber;
        if (until > 1) return Ui.Badge(ctx.T("guestguide.admin.guestComingIn", until), UiTone.Info);
        if (until == 1) return Ui.Badge(ctx.T("guestguide.admin.guestComingTomorrow"), UiTone.Info);
        if (until == 0) return Ui.Badge(ctx.T("guestguide.admin.guestArrivesToday"), UiTone.Success);
        if (today < g.Departure) return Ui.Badge(ctx.T("guestguide.admin.guestHere"), UiTone.Success);
        if (today == g.Departure) return Ui.Badge(ctx.T("guestguide.admin.guestLeavesToday"), UiTone.Success);
        return Ui.Badge(ctx.T("guestguide.admin.guestLeftUntil", GuideGuests.Shown(GuideGuests.Plus(g.Departure, days), AdminLang)));
    }

    private enum ShareKind { Created, Renewed, Again }

    /// <summary>An empty own field's placeholder: "Wie die Unterkunft: 4711" — or "Wie die Unterkunft (leer)" when the unit has none either.</summary>
    private static string OwnPlaceholder(IPluginContext ctx, string? unitValue) =>
        unitValue is { Length: > 0 } v ? ctx.T("guestguide.guest.ownAsUnit", Line(v, 60)) : ctx.T("guestguide.guest.ownAsUnitEmpty");

    public static async Task<PluginResult> GuestAsync(IPluginContext ctx, CancellationToken ct)
    {
        var id = Id(ctx);
        var guest = id > 0 ? await GuideGuests.GetAsync(ctx.Data, id, ct) : null;
        if (id > 0 && guest is null) return PluginResult.Redirect(Section + "/guests");
        var units = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active || u.Id == guest?.UnitId).ToList();
        if (units.Count == 0) return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.guestNeedsUnit"), true);
        var fields = await GuideFields.ActiveAsync(ctx.Data, ct);
        var ownExtras = await GuideFields.ValuesAsync(ctx.Data, GuideFields.OwnerGuest, guest?.Id ?? 0, ct);
        var fromBooking = guest is { FromBooking: true };
        var req = ctx.Request;
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                {
                    // a direct booking's link follows its booking (dates and unit come from there): only the name and the language are the host's
                    // 0.8: the guest's own door code and Wi-Fi are the host's in both cases
                    var values = Posted(ctx, (fromBooking ? new[] { "first_name", "locale" } : new[] { "first_name", "unit_id", "arrival", "departure", "locale" })
                        .Concat(GuideGuests.SecretFields).Concat(FieldKeys(fields)).ToArray());
                    if (guest is null)
                    {
                        // the same form sent again (a reload of the answer, the browser's "send again?"): no second link — the one it made gets a fresh token
                        var once = GuideGuests.Once(req.F("once"));
                        if (once.Length > 0 && await GuideGuests.ByOnceAsync(ctx.Data, once, ct) is { } made)
                        {
                            if (made.Revoked) await GuideGuests.SetRevokedAsync(ctx.Data, made.Id, false, ct);
                            var again = await GuideGuests.MintAsync(ctx.Data, made.Id, true, ct);
                            return await ShareAsync(ctx, (await GuideGuests.GetAsync(ctx.Data, made.Id, ct))!, again, ShareKind.Again, ct);
                        }
                        var created = await GuideGuests.SaveAsync(ctx, 0, values, ct, once: once);
                        if (created.Link is null) { error = created.Error; break; }
                        return await ShareAsync(ctx, created.Link, await GuideGuests.MintAsync(ctx.Data, created.Link.Id, true, ct), ShareKind.Created, ct);
                    }
                    var saved = await GuideGuests.SaveAsync(ctx, guest.Id, values, ct);
                    if (saved.Link is null) { error = saved.Error; break; }
                    // the language is in the link that was sent: a change reaches the guest only with a new one
                    return PluginResult.Redirect(GuestUrl(guest.Id), saved.Link.Locale != guest.Locale ? ctx.T("guestguide.admin.guestLocaleChanged") : ctx.T("guestguide.admin.saved"));
                }
                case "renew" when guest is not null:
                {
                    if (guest.Revoked) await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, false, ct);
                    var token = await GuideGuests.MintAsync(ctx.Data, guest.Id, true, ct);
                    return await ShareAsync(ctx, (await GuideGuests.GetAsync(ctx.Data, guest.Id, ct))!, token, ShareKind.Renewed, ct);
                }
                case "revoke" when guest is not null:
                    await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, true, ct);
                    return PluginResult.Redirect(GuestUrl(guest.Id), ctx.T("guestguide.admin.guestRevokedDone"));
                case "unrevoke" when guest is not null:
                    // the tokens stayed: the link already sent opens again (a new one is "renew")
                    await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, false, ct);
                    return PluginResult.Redirect(GuestUrl(guest.Id), ctx.T("guestguide.admin.guestUnrevoked"));
                case "delete" when guest is not null && guest.FromBooking:
                    // a direct booking would ask for its link again at the next mail: deleting is kept as a revocation, the daily job removes it at its end
                    await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, true, ct);
                    await ctx.Data.Table(GuideGuests.TKeys).DeleteWhereAsync(DataQuery.Everything.Eq("guest_id", guest.Id), ct);
                    return PluginResult.Redirect(Section + "/guests", ctx.T("guestguide.admin.guestDeletedBooking", guest.Name));
                case "delete" when guest is not null:
                    await GuideGuests.DeleteAsync(ctx.Data, guest.Id, ct);
                    return PluginResult.Redirect(Section + "/guests", ctx.T("guestguide.admin.deleted", guest.Name));
            }
        }

        string V(string field, string current) => req.IsPost && req.Form.ContainsKey(field) ? req.F(field) : current;
        var today = GuideGuests.Today;
        var def = GuideView.DefaultLocale(ctx);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var bookingHelp = fromBooking ? ctx.T("guestguide.admin.guestFromBookingHelp") : null;
        UiNode unitField = units.Count == 1
            ? Ui.Hidden("unit_id", I(units[0].Id))
            // several units: a new link starts with none chosen — a silently preselected first unit made links for the wrong apartment
            : Ui.Select("unit_id", ctx.T("guestguide.admin.unit"), V("unit_id", guest is null ? "" : I(guest.UnitId)),
                (guest is null ? new[] { Ui.Option("", ctx.T("guestguide.admin.guestChooseUnit")) } : Array.Empty<UiOption>()).Concat(units.Select(u => Ui.Option(I(u.Id), u.Name))).ToArray())
                with { Required = true, Disabled = fromBooking, Help = bookingHelp };
        var nights = guest is null ? 0 : guest.Departure.DayNumber - guest.Arrival.DayNumber;
        // the unit's own values as the empty fields' placeholder — what the guest gets while nothing is filled in
        var guestUnit = guest is null ? (units.Count == 1 ? units[0] : null) : units.FirstOrDefault(u => u.Id == guest.UnitId);
        var unitExtras = await GuideFields.ValuesAsync(ctx.Data, GuideFields.OwnerUnit, guestUnit?.Id ?? 0, ct);
        var form = Ui.Form(
            error is null ? null : Ui.Alert(error, UiTone.Error),
            guest is null ? Ui.Hidden("once", V("once", GuideGuests.NewOnce())) : null,
            Ui.Input("first_name", ctx.T("guestguide.field.guestName"), V("first_name", guest?.Name ?? "")) with { Required = true, MaxLength = GuideGuests.NameMax, Help = ctx.T("guestguide.field.guestNameHelp") },
            unitField,
            Ui.Input("arrival", ctx.T("guestguide.field.arrival"), V("arrival", guest is null ? "" : GuideGuests.DayText(guest.Arrival)), UiInputType.Date)
                with { Required = true, Disabled = fromBooking, Help = units.Count == 1 ? bookingHelp : null },
            Ui.Input("departure", ctx.T("guestguide.field.departure"), V("departure", guest is null ? "" : GuideGuests.DayText(guest.Departure)), UiInputType.Date)
                with { Required = true, Disabled = fromBooking, Help = nights > 0 ? ctx.T("guestguide.admin.guestNights", nights) : null },
            langs.Count > 1
                ? (UiNode)(Ui.Select("locale", ctx.T("guestguide.field.guestLocale"), V("locale", guest?.Locale ?? def), langs.Select(l => Ui.Option(l, GuideLanguages.Name(l))).ToArray())
                    with { Help = guest is null ? ctx.T("guestguide.field.guestLocaleHelp") : ctx.T("guestguide.field.guestLocaleHelpEdit") })
                : Ui.Hidden("locale", def),
            // 0.8 (Andrea, Villa Šogi): a door code per stay — what is filled in here stands in for the unit's, empty = the unit's
            Ui.Heading(ctx.T("guestguide.guest.ownSecrets"), 3),
            Ui.Muted(ctx.T("guestguide.guest.ownSecretsHelp")),
            Ui.TextArea("access", ctx.T("guestguide.field.access"), V("access", guest?.Access ?? ""), 2)
                with { Placeholder = OwnPlaceholder(ctx, guestUnit?.Access), Help = ctx.T("guestguide.guest.ownAccessHelp") },
            Ui.Grid(200,
                Ui.Input("wifi_name", ctx.T("guestguide.field.wifiName"), V("wifi_name", guest?.WifiName ?? "")) with { MaxLength = GuideGuests.WifiMax, Placeholder = OwnPlaceholder(ctx, guestUnit?.WifiName) },
                Ui.Input("wifi_pass", ctx.T("guestguide.field.wifiPass"), V("wifi_pass", guest?.WifiPass ?? "")) with { MaxLength = GuideGuests.WifiMax, Placeholder = OwnPlaceholder(ctx, guestUnit?.WifiPass) }),
            FieldInputs(fields, f => V(f.Key, ownExtras.GetValueOrDefault(f.Id) ?? ""), f => OwnPlaceholder(ctx, unitExtras.GetValueOrDefault(f.Id))),
            Ui.FormActions(
                Ui.Submit(guest is null ? ctx.T("guestguide.admin.createGuest") : ctx.T("guestguide.admin.save"), name: "action", value: "save", icon: guest is null ? "ti-link" : null),
                Ui.Button(ctx.T("guestguide.admin.guestCancel"), Section + "/guests", UiButtonKind.Ghost)),
            guest is null ? Ui.Muted(ctx.T("guestguide.admin.newGuestNext")) : null);

        if (guest is null)
            return PluginResult.Page(Ui.Card(ctx.T("guestguide.admin.guestCard"), form with { Narrow = true }), ctx.T("guestguide.admin.newGuest"));

        var days = GuideGuests.Days(ctx);
        var ended = today > GuideGuests.Plus(guest.Departure, days);
        var unitActive = units.Any(u => u.Id == guest.UnitId && u.Active);
        // what the host comes back for ("send Anna the link again") comes first — on a phone too, above the form
        var head = Ui.PageHead(null, null,
            ended ? null : Ui.Action(ctx.T("guestguide.admin.guestRenew"), "renew", null, UiButtonKind.Ghost, guest.Revoked ? null : ctx.T("guestguide.admin.guestRenewConfirm"), "ti-send") with { WithLabel = true },
            GuideGuests.Valid(guest, today, days) && unitActive
                // small like the action beside it (a one-button form is always small)
                ? Ui.Button(ctx.T("guestguide.admin.viewAsGuest"), GuidePublic.PreviewUrl(ctx, guest), UiButtonKind.Ghost, "ti-eye", small: true) with { NewTab = true }
                : null);

        var facts = new List<(string, string)>
        {
            (ctx.T("guestguide.admin.origin"), (guest.Created is { } c ? GuideGuests.ShownTime(c, AdminLang) + " · " : "") +
                (guest.FromBooking ? ctx.T("guestguide.admin.guestFromBooking") : ctx.T("guestguide.admin.guestByHand")))
        };
        if (guest.OpenedFirst is not { } first)
            facts.Add((ctx.T("guestguide.admin.guestOpened"), GuideGuests.Opened(guest, await OpenedSinceAsync(ctx, ct)) switch
            {
                true => ctx.T("guestguide.admin.guestOpenedByTime"), null => ctx.T("guestguide.admin.guestOpenedUnknown"), _ => ctx.T("guestguide.admin.guestNotOpenedYet")
            }));
        else
        {
            facts.Add((ctx.T("guestguide.admin.guestOpenedFirst"), GuideGuests.ShownTime(first, AdminLang)));
            if (guest.OpenedLast is { } last && last - first >= TimeSpan.FromMinutes(1)) facts.Add((ctx.T("guestguide.admin.guestOpenedLast"), GuideGuests.ShownTime(last, AdminLang)));
        }
        facts.Add((ctx.T("guestguide.admin.arrivalTime"), guest.ArrivalTime.Length > 0 ? guest.ArrivalTime : ctx.T("guestguide.admin.notTold")));
        facts.Add((ctx.T("guestguide.admin.guestValid"), GuideGuests.Shown(GuideGuests.Plus(guest.Departure, days), AdminLang)));

        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("guestguide.admin.guestLink"),
                GuestState(ctx, guest, today, days),
                Ui.KeyValue(facts.ToArray()),
                Ui.Muted(ctx.T("guestguide.admin.guestOnce")),
                Ui.Form(Ui.FormActions(
                    guest.Revoked
                        ? Ui.Submit(ctx.T("guestguide.admin.guestUnrevoke"), UiButtonKind.Ghost, "action", "unrevoke", null, "ti-link")
                        : Ui.Submit(ctx.T("guestguide.admin.guestRevoke"), UiButtonKind.Ghost, "action", "revoke", ctx.T("guestguide.admin.guestRevokeConfirm"), "ti-link-off"),
                    // a direct booking's link is never really deleted (the booking would make it again): blocking is the one way, and says so
                    guest.FromBooking ? null : Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.guestDeleteConfirm", guest.Name), "ti-trash"))),
                guest.FromBooking ? null : Ui.Muted(ctx.T("guestguide.admin.guestActionsHelp")))
        };
        return PluginResult.Page(Ui.Stack(head, Ui.Columns(new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.guestCard"), form) }, side)), guest.Name);
    }

    /// <summary>
    /// The one time the link is shown: a ready message in the guest's language to copy (portal chats) or send on WhatsApp, the link alone, its QR code,
    /// and the preview of what the guest sees. Answered to the POST itself (no redirect — the token must not wait anywhere for the next page); a reload
    /// posts the form again and gets the same link a fresh token (the form's one-time value), never a second guest.
    /// </summary>
    private static async Task<PluginResult> ShareAsync(IPluginContext ctx, GuestLink g, string token, ShareKind kind, CancellationToken ct)
    {
        var unit = await new GuideStore(ctx.Data).UnitAsync(g.UnitId, ct);
        var def = GuideView.DefaultLocale(ctx);
        var texts = g.Locale == def ? GuideTexts.None : await new GuideStore(ctx.Data).TextsAsync(g.Locale, ct);
        var unitName = unit is null ? "" : texts.For(unit, g.Locale).Name;
        var url = GuideGuests.Url(ctx, token, g.Locale);
        var message = GuideGuests.Message(g, unitName, url);
        var leave = ctx.T("guestguide.admin.shareDoneConfirm");
        UiButton Copy(string label, string field, UiButtonKind kindOf, string icon) =>
            new(label) { NoSubmit = true, Kind = kindOf, Icon = icon, Data = new Dictionary<string, string> { ["copy"] = "#" + field } };
        UiButton Away(string label, string href, string icon) =>
            Ui.Button(label, href, UiButtonKind.Ghost, icon) with { Data = new Dictionary<string, string> { ["confirm"] = leave } };
        var done = kind switch
        {
            ShareKind.Created => Ui.Alert(ctx.T("guestguide.admin.guestCreated", g.Name), UiTone.Success),
            ShareKind.Renewed => Ui.Alert(ctx.T("guestguide.admin.guestRenewed", g.Name), UiTone.Success),
            _ => Ui.Alert(ctx.T("guestguide.admin.guestDuplicate"), UiTone.Info)
        };
        return PluginResult.Page(Ui.Columns(
            new UiNode?[]
            {
                done,
                Ui.Alert(ctx.T("guestguide.admin.guestShownOnce"), UiTone.Warning),
                Ui.Card(ctx.T("guestguide.admin.shareMessageCard", g.Name),
                    Ui.TextArea("message", ctx.T("guestguide.admin.message"), message, 5) with { Help = ctx.T("guestguide.admin.messageEditHelp") },
                    Ui.Inline(
                        Copy(ctx.T("guestguide.admin.shareCopyMessage"), "f-message", UiButtonKind.Primary, "ti-copy"),
                        Ui.Button(ctx.T("guestguide.admin.shareWhatsapp"), GuideGuests.WhatsappShare(message), UiButtonKind.Ghost, "ti-brand-whatsapp") with { NewTab = true }),
                    Ui.Muted(ctx.T("guestguide.admin.shareWhere"))),
                Ui.Card(ctx.T("guestguide.admin.guestLink"),
                    Ui.Input("link", ctx.T("guestguide.admin.guestLinkField"), url),
                    Ui.Inline(
                        Copy(ctx.T("guestguide.admin.shareCopyLink"), "f-link", UiButtonKind.Ghost, "ti-link"),
                        // the preview, not the link itself: the token stays out of the host's history and the host's look does not count as the guest's
                        Ui.Button(ctx.T("guestguide.admin.viewAsGuest"), GuidePublic.PreviewUrl(ctx, g), UiButtonKind.Ghost, "ti-eye") with { NewTab = true })),
                Ui.Inline(
                    Away(ctx.T("guestguide.admin.shareDone"), Section + "/guests", "ti-check"),
                    Away(ctx.T("guestguide.admin.anotherGuest"), GuestUrl(0), "ti-plus"))
            },
            new UiNode?[]
            {
                // the token is shown on this one answer only, so its QR code is drawn into it (an address of its own would carry the token)
                Ui.Card(ctx.T("guestguide.admin.qr"), Ui.Html(QrCode.Encode(url).ToSvg()), Ui.Muted(ctx.T("guestguide.admin.guestQrHelp")))
            }), g.Name).WithHeader("Cache-Control", "no-store").WithHeader("Referrer-Policy", "no-referrer");
    }
}
