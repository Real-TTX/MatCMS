using System.Globalization;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// Admin → Buchungen → Rentlio: the key (a setting of the group "Kanäle"), the webhook address to enter at Rentlio, which unit is which Rentlio unit
/// type, how the last import and the last closing went, and "Jetzt abgleichen". The unit types are asked from Rentlio when the page is opened.
/// </summary>
public static class BookingAdminRentlio
{
    private static string R => BookingAdmin.Root;

    public static IAdminSection Register(IAdminSection s) => s.Page("rentlio", null, PageAsync);

    private static async Task<PluginResult> PageAsync(IPluginContext ctx, CancellationToken ct)
    {
        var self = R + "rentlio";
        var store = new BookingStore(ctx.Data);
        var units = (await store.UnitsAsync(ct)).Where(u => u.Active).ToList();
        var f = ctx.Request;
        if (f.IsPost)
        {
            if (!BookingRentlio.Connected(ctx)) return PluginResult.Redirect(self, ctx.T("booking.rl.err.noKeyShort"), true);
            switch (f.Action)
            {
                case "map":
                {
                    var unit = units.FirstOrDefault(u => B.Num(u.Id) == f.F("unit"));
                    if (unit is null) return PluginResult.Redirect(self, ctx.T("booking.admin.chooseUnit"), true);
                    long? type = long.TryParse(f.F("type"), NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t > 0 ? t : null;
                    var why = await BookingRentlio.SetMapAsync(ctx, unit.Id, type, ct);
                    if (why is not null) return PluginResult.Redirect(self, BookingStrings.Shown(ctx.T, why), true);
                    return PluginResult.Redirect(self, ctx.T(type is null ? "booking.rl.unmapped" : "booking.rl.mapped", unit.Name));
                }
                case "sync":
                {
                    var pull = await BookingRentlio.PullAsync(ctx, ct);
                    await BookingRentlio.PushAsync(ctx, ct);
                    return pull.Error.Length > 0
                        ? PluginResult.Redirect(self, ctx.T("booking.rl.syncFailed", BookingStrings.Shown(ctx.T, pull.Error)), true)
                        : PluginResult.Redirect(self, ctx.T("booking.rl.synced", pull.Created, pull.Updated, pull.Cancelled));
                }
                case "probe":
                {
                    var (properties, probeError) = await BookingRentlio.ProbeAsync(ctx, ct);
                    return probeError is null ? PluginResult.Redirect(self, ctx.T("booking.rl.probeOk", properties)) : PluginResult.Redirect(self, BookingStrings.Shown(ctx.T, probeError), true);
                }
                case "token":
                    await BookingRentlio.TokenAsync(ctx.Data, renew: true, ct);
                    return PluginResult.Redirect(self, ctx.T("booking.rl.tokenRenewed"));
            }
            return PluginResult.Redirect(self);
        }

        var head = Ui.PageHead(null, ctx.T("booking.rl.nav"), Ui.Button(ctx.T("booking.admin.navChannels"), R + "channels", UiButtonKind.Ghost, "ti-arrow-left", small: true));
        var settings = R + "_settings?group=booking.ch.group";
        if (!BookingRentlio.Connected(ctx))
            return PluginResult.Page(Ui.Stack(head,
                Ui.Card(ctx.T("booking.rl.notConnected"), Ui.Stack(
                    Ui.Text(ctx.T("booking.rl.intro")),
                    Ui.Button(ctx.T("booking.rl.enterKey"), settings, UiButtonKind.Primary, "ti-key")))), ctx.T("booking.rl.nav"));

        var token = await BookingRentlio.TokenAsync(ctx.Data, ct: ct);
        var (lastRun, error) = await BookingRentlio.StateAsync(ctx.Data, ct);
        var maps = await BookingRentlio.MapAsync(ctx.Data, ct);
        List<RentlioType>? types = null;
        string? typesError = null;
        try { types = await BookingRentlio.TypesAsync(ctx, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            typesError = e is TaskCanceledException ? ctx.T("booking.rl.err.timeout") : BookingStrings.Shown(ctx.T, e.Message);
        }

        var state = Ui.Card(ctx.T("booking.rl.connection"), Ui.Stack(
            error.Length > 0 ? Ui.Alert(ctx.T("booking.rl.lastError", BookingStrings.Shown(ctx.T, error)), UiTone.Error) : null,
            BookingRentlio.ReadOnly(ctx) ? Ui.Alert(ctx.T("booking.rl.readOnlyOn"), UiTone.Warning) : null,
            Ui.KeyValue(
                (ctx.T("booking.rl.lastRun"), lastRun is null ? ctx.T("booking.rl.never") : BookingMail.Local(ctx.T, lastRun)),
                (ctx.T("booking.rl.webhookUrl"), BookingRentlio.WebhookUrl(ctx, token)),
                (ctx.T("booking.rl.webhookToken"), token)),
            Ui.Muted(ctx.T("booking.rl.webhookHelp")),
            Ui.Inline(
                Ui.Action(ctx.T("booking.rl.syncNow"), "sync", "0", UiButtonKind.Primary, icon: "ti-refresh") with { WithLabel = true },
                Ui.Action(ctx.T("booking.rl.probe"), "probe", "0", icon: "ti-plug-connected") with { WithLabel = true },
                Ui.Action(ctx.T("booking.rl.renewToken"), "token", "0", confirm: ctx.T("booking.rl.renewTokenConfirm"), icon: "ti-key") with { WithLabel = true },
                Ui.Button(ctx.T("booking.rl.settings"), settings, UiButtonKind.Ghost, "ti-settings", small: true))));

        var options = new List<UiOption> { Ui.Option("", ctx.T("booking.rl.none")) };
        if (types is not null)
            options.AddRange(types.Select(t => Ui.Option(B.Num(t.TypeId), (types.Select(x => x.PropertyId).Distinct().Count() > 1 ? t.PropertyName + " · " : "") + t.TypeName)));
        var mapping = Ui.Card(ctx.T("booking.rl.mapping"), Ui.Stack(
            typesError is not null ? Ui.Alert(ctx.T("booking.rl.typesFailed", typesError), UiTone.Warning) : null,
            Ui.Table(new[] { Ui.Column(ctx.T("booking.admin.unit")), Ui.Column(ctx.T("booking.rl.colType")), Ui.Column(ctx.T("booking.admin.colState")) },
                units.Select(u =>
                {
                    var m = maps.FirstOrDefault(x => x.UnitId == u.Id);
                    var opts = options.ToList();
                    // a mapped type Rentlio did not list (the account changed, or Rentlio is not reachable just now) stays choosable as it is
                    if (m is not null && opts.All(o => o.Value != B.Num(m.TypeId))) opts.Add(Ui.Option(B.Num(m.TypeId), m.TypeName));
                    return Ui.Row(
                        Ui.Stack(Ui.Text(u.Name), u.Contains.Count > 0 ? Ui.Muted(ctx.T("booking.admin.wholeHouse")) : null),
                        types is null && m is null ? Ui.Muted("–") : Ui.Form(Ui.Hidden("unit", B.Num(u.Id)),
                            Ui.Select("type", ctx.T("booking.rl.colType"), m is null ? "" : B.Num(m.TypeId), opts.ToArray()),
                            Ui.Submit(ctx.T("booking.rl.map"), UiButtonKind.Ghost, "action", "map", small: true)),
                        m is null ? Ui.Muted(ctx.T("booking.rl.notMapped"))
                            : m.PushError.Length > 0 ? Ui.Badge(ctx.T("booking.admin.error", BookingStrings.Shown(ctx.T, m.PushError)), UiTone.Error)
                            : Ui.Stack(Ui.Badge(m.PushedAt is null ? ctx.T("booking.rl.notPushed") : ctx.T("booking.rl.pushedAt", BookingMail.Local(ctx.T, m.PushedAt)), m.PushedAt is null ? UiTone.Warning : UiTone.Success),
                                Ui.Muted(ctx.T("booking.rl.closedDays", m.Closed.Count(d => d >= B.Today)))));
                }), emptyText: ctx.T("booking.rl.noUnits"))
                with { Below = units.Count == 0 ? new UiNode[] { Ui.Button(ctx.T("booking.admin.addUnit"), R + "units/new", icon: "ti-plus") } : Array.Empty<UiNode>() },
            Ui.Muted(ctx.T("booking.rl.mappingHelp"))));

        return PluginResult.Page(Ui.Stack(head, Ui.Columns(new UiNode?[] { mapping }, new UiNode?[] { state })), ctx.T("booking.rl.nav"));
    }
}
