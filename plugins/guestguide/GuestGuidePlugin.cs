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
    /// <summary>The settings' groups: each is a page of its own (<c>_settings?group=…</c>) in the section's menu.</summary>
    public const string GroupLook = "guestguide.set.groupLook", GroupStay = "guestguide.set.groupStay", GroupCards = "guestguide.set.groupCards";

    /// <inheritdoc />
    public void Configure(IPluginBuilder b)
    {
        GuideStrings.Register(b);
        GuideStore.Declare(b.Data);
        GuideGuests.Declare(b.Data);
        GuideFields.Declare(b.Data);
        // the settings in three groups — the host draws them as a sub-menu of the settings page, the section's menu links each; a group runs from the
        // setting that names it to the next one that names another, so the ORDER below decides the groups. The keys are the ones of before 0.5.
        b.Settings.Add(new SettingSpec(GuidePublic.ChromeKey, "guestguide.set.chrome", SettingKind.Choice)
        {
            Group = GroupLook, Default = "site", Help = "guestguide.set.chromeHelp",
            Options = new[] { new FieldOption("site", "guestguide.set.chromeSite"), new FieldOption("app", "guestguide.set.chromeApp") }
        });
        b.Settings.Choice(GuideAccess.UnitListKey, "guestguide.set.unitList", "all", new[]
        {
            new FieldOption("all", "guestguide.set.unitListAll"), new FieldOption("own", "guestguide.set.unitListOwn")
        }, "guestguide.set.unitListHelp");
        b.Settings.Add(new SettingSpec(GuideChoices.QuickbarKey, "guestguide.set.quickbar", SettingKind.MultiChoice)
        {
            Default = string.Join(",", GuideChoices.QuickItems), Help = "guestguide.set.quickbarHelp",
            Options = new[]
            {
                new FieldOption(GuideChoices.QuickWifi, "guestguide.set.quickWifi"), new FieldOption(GuideChoices.QuickTimes, "guestguide.set.quickTimes"),
                new FieldOption(GuideChoices.QuickHost, "guestguide.set.quickHost")
            }
        });
        // the map service is how routes are SHOWN to guests, so it belongs to the guest view (0.6; before it stood under the times by declaration order)
        b.Settings.Add(new SettingSpec(GuideChoices.MapProviderKey, "guestguide.set.mapProvider", SettingKind.Choice)
        {
            Default = "google", Help = "guestguide.set.mapProviderHelp",
            Options = new[] { new FieldOption("google", "Google Maps"), new FieldOption("apple", "Apple Maps"), new FieldOption("osm", "OpenStreetMap") }
        });
        b.Settings.Add(new SettingSpec(GuideChoices.HouseCheckInKey, "guestguide.set.checkIn") { Group = GroupStay, Help = "guestguide.set.houseTimesHelp" });
        b.Settings.Add(new SettingSpec(GuideChoices.HouseCheckOutKey, "guestguide.set.checkOut") { Help = "guestguide.set.checkOutHelp" });
        b.Settings.Add(new SettingSpec(GuidePrint.GuestUrlKey, "guestguide.set.guestUrl") { Group = GroupCards, Help = "guestguide.set.guestUrlHelp" });
        b.Settings.Add(new SettingSpec(GuidePrint.CardColorKey, "guestguide.set.cardColor", SettingKind.Color) { Default = "#0f766e", Help = "guestguide.set.cardColorHelp" });
        b.Settings.Add(new SettingSpec(GuideGuests.DaysKey, "guestguide.set.linkDays", SettingKind.Number) { Default = "14", Min = 1, Max = 365, Help = "guestguide.set.linkDaysHelp" });
        // 0.7: the host hears by mail what a guest told through the link (empty = no mail — never "the bookings' address" by silent default)
        b.Settings.Add(new SettingSpec(GuideNotify.NotifyKey, "guestguide.set.notify") { Help = "guestguide.set.notifyHelp" });
        b.MailTemplate(GuideNotify.ArrivalSpec);
        GuidePublic.Register(b);
        GuideAdmin.Register(b);
        GuideOps.Register(b);
        b.Lifecycle.OnInstall((ctx, ct) => GuideActions.SeedAsync(ctx, ct));
        b.Lifecycle.OnLoad(async (ctx, ct) =>
        {
            await GuideActions.EnsureKeysAsync(ctx, ct);
            // 0.5: the silent defaults of the rows written before become explicit choices (and a restored older backup gets them too)
            await GuideChoices.MigrateAsync(ctx, ct);
        });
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
