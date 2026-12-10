using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Admin → Gästemappe → Gästelinks (docs/guestguide-plugin.md §18): a personal link for a guest of a portal (Booking.com, Airbnb, Rentlio) or of a site
/// without the booking plugin — first name, unit, dates, language. The link is shown ONCE, right after it was made (only its hash is stored): copy it,
/// send it on WhatsApp, show its QR code. Later only "new link" helps, which ends the old one. The list shows the arrival time a guest told.
/// </summary>
public static partial class GuideAdmin
{
    public static string GuestUrl(long id) => Section + "/guests/" + I(id);

    /// <summary>The back office's own language (dates of the guest list): the admin reads it in German or English.</summary>
    private static string AdminLang => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";

    public static async Task<PluginResult> GuestsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var units = (await new GuideStore(ctx.Data).UnitsAsync(ct)).ToDictionary(u => u.Id);
        var today = GuideGuests.Today;
        var days = GuideGuests.Days(ctx);
        var guests = (await GuideGuests.AllAsync(ctx.Data, ct)).OrderBy(g => g.Departure < today).ThenBy(g => g.Arrival).ToList();
        var rows = guests.Select(g => Ui.RowFor(g.FirstName + " " + (units.GetValueOrDefault(g.UnitId)?.Name ?? ""),
            Ui.Link(g.FirstName, GuestUrl(g.Id)),
            Ui.Text(units.GetValueOrDefault(g.UnitId)?.Name ?? "—") with { Inline = true },
            Ui.Text(GuideGuests.Shown(g.Arrival, AdminLang) + " – " + GuideGuests.Shown(g.Departure, AdminLang)) with { Inline = true },
            Ui.Text(g.ArrivalTime.Length > 0 ? g.ArrivalTime : "—") with { Inline = true },
            Ui.Text(g.FromBooking ? ctx.T("guestguide.admin.guestFromBooking") : ctx.T("guestguide.admin.guestByHand")) with { Inline = true },
            State(ctx, g, today, days),
            Ui.Button(ctx.T("guestguide.admin.edit"), GuestUrl(g.Id), UiButtonKind.Ghost, "ti-pencil", small: true)));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.firstName")), Ui.Column(ctx.T("guestguide.admin.unit")), Ui.Column(ctx.T("guestguide.admin.stayDates")),
                Ui.Column(ctx.T("guestguide.admin.arrivalTime")), Ui.Column(ctx.T("guestguide.admin.origin")), Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            },
            rows, searchPlaceholder: guests.Count > 8 ? ctx.T("guestguide.admin.search") : null, pageSize: 50, emptyText: ctx.T("guestguide.admin.noGuests")) with
        {
            Below = units.Count == 0 ? Array.Empty<UiNode>() : new UiNode[] { Ui.Button(ctx.T("guestguide.admin.newGuest"), GuestUrl(0), icon: "ti-plus") }
        };
        return PluginResult.Page(Ui.Stack(Ui.PageHead(ctx.T("guestguide.admin.guestsHelp", days), null,
            Ui.Button(ctx.T("guestguide.nav.settings"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupCards), UiButtonKind.Ghost, "ti-settings")), table), ctx.T("guestguide.admin.guests"));
    }

    private static UiNode State(IPluginContext ctx, GuestLink g, DateOnly today, int days)
    {
        if (g.Revoked) return Ui.Badge(ctx.T("guestguide.admin.guestRevoked"), UiTone.Error);
        if (!GuideGuests.Valid(g, today, days)) return Ui.Badge(ctx.T("guestguide.admin.guestEnded"));
        if (today >= g.Arrival && today <= g.Departure) return Ui.Badge(ctx.T("guestguide.admin.guestHere"), UiTone.Success);
        return today < g.Arrival ? Ui.Badge(ctx.T("guestguide.admin.guestComing"), UiTone.Info) : Ui.Badge(ctx.T("guestguide.admin.guestLeft"));
    }

    public static async Task<PluginResult> GuestAsync(IPluginContext ctx, CancellationToken ct)
    {
        var id = Id(ctx);
        var guest = id > 0 ? await GuideGuests.GetAsync(ctx.Data, id, ct) : null;
        if (id > 0 && guest is null) return PluginResult.Redirect(Section + "/guests");
        var units = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active || u.Id == guest?.UnitId).ToList();
        if (units.Count == 0) return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.guestNeedsUnit"), true);
        var req = ctx.Request;
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                {
                    var values = Posted(ctx, new[] { "first_name", "unit_id", "arrival", "departure", "locale" });
                    var saved = await GuideGuests.SaveAsync(ctx, guest?.Id ?? 0, values, ct);
                    if (saved.Link is null) { error = saved.Error; break; }
                    if (guest is not null) return PluginResult.Redirect(GuestUrl(guest.Id), ctx.T("guestguide.admin.saved"));
                    return await ShareAsync(ctx, saved.Link, await GuideGuests.MintAsync(ctx.Data, saved.Link.Id, true, ct), true, ct);
                }
                case "renew" when guest is not null:
                {
                    if (guest.Revoked) await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, false, ct);
                    var token = await GuideGuests.MintAsync(ctx.Data, guest.Id, true, ct);
                    return await ShareAsync(ctx, (await GuideGuests.GetAsync(ctx.Data, guest.Id, ct))!, token, false, ct);
                }
                case "revoke" when guest is not null:
                    await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, true, ct);
                    return PluginResult.Redirect(GuestUrl(guest.Id), ctx.T("guestguide.admin.guestRevokedDone"));
                case "delete" when guest is not null && guest.FromBooking:
                    // a direct booking would ask for its link again at the next mail: deleting is kept as a revocation, the daily job removes it at its end
                    await GuideGuests.SetRevokedAsync(ctx.Data, guest.Id, true, ct);
                    await ctx.Data.Table(GuideGuests.TKeys).DeleteWhereAsync(DataQuery.Everything.Eq("guest_id", guest.Id), ct);
                    return PluginResult.Redirect(Section + "/guests", ctx.T("guestguide.admin.guestDeletedBooking", guest.FirstName));
                case "delete" when guest is not null:
                    await GuideGuests.DeleteAsync(ctx.Data, guest.Id, ct);
                    return PluginResult.Redirect(Section + "/guests", ctx.T("guestguide.admin.deleted", guest.FirstName));
            }
        }

        string V(string field, string current) => req.IsPost && req.Form.ContainsKey(field) ? req.F(field) : current;
        var today = GuideGuests.Today;
        var def = GuideView.DefaultLocale(ctx);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var form = Ui.Form(
            error is null ? null : Ui.Alert(error, UiTone.Error),
            Ui.Input("first_name", ctx.T("guestguide.field.firstName"), V("first_name", guest?.FirstName ?? "")) with { Required = true, MaxLength = 40, Help = ctx.T("guestguide.field.firstNameHelp") },
            Ui.Select("unit_id", ctx.T("guestguide.admin.unit"), V("unit_id", I(guest?.UnitId ?? units[0].Id)), units.Select(u => Ui.Option(I(u.Id), u.Name)).ToArray()),
            Ui.Input("arrival", ctx.T("guestguide.field.arrival"), V("arrival", guest is null ? "" : GuideGuests.DayText(guest.Arrival)), UiInputType.Date) with { Required = true },
            Ui.Input("departure", ctx.T("guestguide.field.departure"), V("departure", guest is null ? "" : GuideGuests.DayText(guest.Departure)), UiInputType.Date) with { Required = true },
            langs.Count > 1
                ? (UiNode)(Ui.Select("locale", ctx.T("guestguide.field.guestLocale"), V("locale", guest?.Locale ?? def), langs.Select(l => Ui.Option(l, l.ToUpperInvariant())).ToArray())
                    with { Help = ctx.T("guestguide.field.guestLocaleHelp") })
                : Ui.Hidden("locale", def),
            Ui.FormActions(Ui.Submit(guest is null ? ctx.T("guestguide.admin.createGuest") : ctx.T("guestguide.admin.save"), name: "action", value: "save", icon: guest is null ? "ti-link" : null)));

        if (guest is null)
            return PluginResult.Page(Ui.Columns(new UiNode?[] { Ui.Card(form) }, new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.newGuest"), Ui.Muted(ctx.T("guestguide.admin.newGuestHelp"))) }),
                ctx.T("guestguide.admin.newGuest"));

        var days = GuideGuests.Days(ctx);
        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("guestguide.admin.guestLink"),
                State(ctx, guest, today, days),
                Ui.KeyValue(
                    (ctx.T("guestguide.admin.arrivalTime"), guest.ArrivalTime.Length > 0 ? guest.ArrivalTime : ctx.T("guestguide.admin.notTold")),
                    (ctx.T("guestguide.admin.origin"), guest.FromBooking ? ctx.T("guestguide.admin.guestFromBooking") : ctx.T("guestguide.admin.guestByHand")),
                    (ctx.T("guestguide.admin.guestValid"), GuideGuests.Shown(GuideGuests.Plus(guest.Departure, days), AdminLang))),
                Ui.Muted(ctx.T("guestguide.admin.guestOnce")),
                Ui.Form(Ui.FormActions(
                    Ui.Submit(ctx.T("guestguide.admin.guestRenew"), UiButtonKind.Primary, "action", "renew", guest.Revoked ? null : ctx.T("guestguide.admin.guestRenewConfirm"), "ti-refresh"),
                    guest.Revoked ? null : Ui.Submit(ctx.T("guestguide.admin.guestRevoke"), UiButtonKind.Ghost, "action", "revoke", ctx.T("guestguide.admin.guestRevokeConfirm"), "ti-link-off"),
                    Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.guestDeleteConfirm", guest.FirstName), "ti-trash"))))
        };
        return PluginResult.Page(Ui.Columns(new UiNode?[] { Ui.Card(form) }, side), guest.FirstName);
    }

    /// <summary>
    /// The one time the link is shown: as text to copy, as a WhatsApp message in the guest's language, as a QR code, and the guest's page to try. Answered
    /// to the POST itself (no redirect — the token must not wait anywhere for the next page).
    /// </summary>
    private static async Task<PluginResult> ShareAsync(IPluginContext ctx, GuestLink g, string token, bool created, CancellationToken ct)
    {
        var unit = await new GuideStore(ctx.Data).UnitAsync(g.UnitId, ct);
        var def = GuideView.DefaultLocale(ctx);
        var texts = g.Locale == def ? GuideTexts.None : await new GuideStore(ctx.Data).TextsAsync(g.Locale, ct);
        var unitName = unit is null ? "" : texts.For(unit, g.Locale).Name;
        var url = GuideGuests.Url(ctx, token, g.Locale);
        var message = GuideGuests.Message(g, unitName, url);
        return PluginResult.Page(Ui.Columns(
            new UiNode?[]
            {
                Ui.Alert(created ? ctx.T("guestguide.admin.guestCreated", g.FirstName) : ctx.T("guestguide.admin.guestRenewed", g.FirstName), UiTone.Success),
                Ui.Card(ctx.T("guestguide.admin.guestLink"),
                    Ui.Input("link", ctx.T("guestguide.admin.guestLinkField"), url),
                    Ui.Muted(ctx.T("guestguide.admin.guestShownOnce")),
                    Ui.Inline(
                        Ui.Button(ctx.T("guestguide.admin.shareWhatsapp"), GuideGuests.WhatsappShare(message), UiButtonKind.Primary, "ti-brand-whatsapp") with { NewTab = true },
                        Ui.Button(ctx.T("guestguide.admin.view"), url, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true },
                        Ui.Button(ctx.T("guestguide.admin.backToGuest"), GuestUrl(g.Id), UiButtonKind.Ghost, "ti-arrow-left")),
                    Ui.TextArea("message", ctx.T("guestguide.admin.message"), message, 4))
            },
            new UiNode?[]
            {
                // the token is shown on this one answer only, so its QR code is drawn into it (an address of its own would carry the token)
                Ui.Card(ctx.T("guestguide.admin.qr"), Ui.Html(QrCode.Encode(url).ToSvg()), Ui.Muted(ctx.T("guestguide.admin.guestQrHelp")))
            }), g.FirstName).WithHeader("Cache-Control", "no-store").WithHeader("Referrer-Policy", "no-referrer");
    }
}
