namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Guest Guide — the digital guest folder of a holiday home, a villa or an apartment, opened by the guests through a QR code in the apartment
/// (docs/guestguide-plugin.md). Units with Wi-Fi, check-in/-out, access and appliances; sections as tiles (arrival, the apartment, house rules, help and
/// emergency, places such as beaches, food and trips, the goodbye with review and rebooking), every text in every language of the site; the secrets only
/// behind the QR key; printed cards as PDF. Units of the booking plugin are taken over through the event <c>lodging.units</c> — neither plugin knows the
/// other. A native plugin, written against <c>MatCMS.Plugin.Abstractions</c> only.
/// </summary>
public sealed class GuestGuidePlugin : IPlugin
{
    /// <inheritdoc />
    public void Configure(IPluginBuilder b)
    {
        GuideStrings.Register(b);
        GuideStore.Declare(b.Data);
        GuideGuests.Declare(b.Data);
        b.Settings.Add(new SettingSpec(GuidePrint.GuestUrlKey, "guestguide.set.guestUrl") { Group = "guestguide.set.group", Help = "guestguide.set.guestUrlHelp" });
        b.Settings.Add(new SettingSpec(GuidePrint.CardColorKey, "guestguide.set.cardColor", SettingKind.Color) { Default = "#0f766e", Help = "guestguide.set.cardColorHelp" });
        b.Settings.Choice(GuideAccess.UnitListKey, "guestguide.set.unitList", "all", new[]
        {
            new FieldOption("all", "guestguide.set.unitListAll"), new FieldOption("own", "guestguide.set.unitListOwn")
        }, "guestguide.set.unitListHelp");
        b.Settings.Choice(GuidePublic.ChromeKey, "guestguide.set.chrome", "site", new[]
        {
            new FieldOption("site", "guestguide.set.chromeSite"), new FieldOption("app", "guestguide.set.chromeApp")
        }, "guestguide.set.chromeHelp");
        b.Settings.Add(new SettingSpec(GuideGuests.DaysKey, "guestguide.set.linkDays", SettingKind.Number) { Default = "14", Help = "guestguide.set.linkDaysHelp" });
        GuidePublic.Register(b);
        GuideAdmin.Register(b);
        GuideOps.Register(b);
        b.Lifecycle.OnInstall((ctx, ct) => GuideActions.SeedAsync(ctx, ct));
        b.Lifecycle.OnLoad((ctx, ct) => GuideActions.EnsureKeysAsync(ctx, ct));
        // personal links: the booking plugin (or any other that keeps stays) asks for one; a daily job deletes the ended ones
        b.On(GuideGuests.LinkEvent, GuideGuests.LinkEventAsync);
        b.Job("guest-links", JobSchedule.EveryInterval(TimeSpan.FromHours(24)), async (ctx, ct) => await GuideGuests.PurgeAsync(ctx, ct));
        // a menu item may point at the guide; the units' own pages without their key (the key is on the card only)
        b.LinkTargets("guestguide.links.group", async (ctx, ct) =>
        {
            var list = new List<LinkTarget> { new(ctx.T("guestguide.pub.title"), GuidePublic.Root) };
            list.AddRange((await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active).Select(u => new LinkTarget(ctx.T("guestguide.links.unit", u.Name), GuidePublic.Root + "/" + u.Slug)));
            return list;
        });
    }
}
