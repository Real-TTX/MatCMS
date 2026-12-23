using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.9: the host's own fields (docs/guestguide-plugin.md §23) — defined once, a value per unit, a value per guest link that stands in for it;
/// a secret one only with the card's key or in the guest's window, a value never in an operation that is not personal data.
/// </summary>
public class GuestGuideFieldsTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideFieldsTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Day(int offset) => GuideGuests.DayText(GuideGuests.Today.AddDays(offset));
    private static string S(long id) => id.ToString(CultureInfo.InvariantCulture);
    private string Slug(long unit) => _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());
    private string QrKey(long unit) => _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT qr_key AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());
    private long Count(string where) => _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM p_guestguide_field_values WHERE " + where).AsEnumerable().Single());

    /// <summary>A field made on its own page in the back office; its id from the list of operations.</summary>
    private async Task<long> FieldAsync(string name, bool secret, string icon = "")
    {
        await _f.InstallAsync();
        var form = new Dictionary<string, string> { ["action"] = "save", ["lang"] = "de", ["name"] = name, ["icon"] = icon, ["active"] = "true" };
        if (secret) form["secret"] = "true";
        Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync("/admin/p/guestguide/fields/0", form)).StatusCode);
        var list = (JsonArray)(await _f.OpAsync("field.list", new JsonObject()))["data"]!;
        return list.Single(x => x!["name"]!.GetValue<string>() == name)!["id"]!.GetValue<long>();
    }

    private Dictionary<string, string> UnitForm(string name, string mode, params (long Field, string Value)[] values)
    {
        var form = new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-" + name, ["secret_mode"] = mode,
            ["wifi_qr"] = "true", ["active"] = "true"
        };
        foreach (var (f, v) in values) form[GuideFields.KeyOf(f)] = v;
        return form;
    }

    private async Task<long> UnitAsync(string name, string mode, params (long Field, string Value)[] values)
    {
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", UnitForm(name, mode, values));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    private async Task<(long Id, string Token)> LinkAsync(long unit, string name, int arrivalIn, params (long Field, string Value)[] values)
    {
        var form = new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = name, ["unit_id"] = S(unit), ["arrival"] = Day(arrivalIn), ["departure"] = Day(arrivalIn + 4), ["locale"] = "de"
        };
        foreach (var (f, v) in values) form[GuideFields.KeyOf(f)] = v;
        var page = await (await _f.PostAsync("/admin/p/guestguide/guests/0", form)).Content.ReadAsStringAsync();
        var token = Regex.Match(page, @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;
        Assert.True(token.Length > 0, "no link in the answer");
        return (_f.Db(db => db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_guestguide_guests WHERE first_name = {0}", name).AsEnumerable().Single()), token);
    }

    [Fact]
    public void A_guests_value_stands_in_for_the_units_and_an_empty_field_is_left_out()
    {
        var fields = new[]
        {
            new ExtraField(1, "Parkplatz", "ti-parking", false, 10, true), new ExtraField(2, "Tor-Code", "", true, 20, true),
            new ExtraField(3, "Leer", "", false, 30, true), new ExtraField(4, "Aus", "", false, 40, false)
        };
        var unit = new Dictionary<long, string> { [1] = "Platz 3", [2] = "1111", [4] = "nie" };
        var seen = GuideFields.Merge(fields, unit, new Dictionary<long, string> { [2] = "4711" });
        Assert.Equal(new[] { "Parkplatz=Platz 3", "Tor-Code=4711" }, seen.Select(e => e.Name + "=" + e.Value));
        Assert.Equal((false, true), (seen[0].Own, seen[1].Own));
        Assert.Equal(("ti-parking", "ti-key"), (seen[0].Icon, seen[1].Icon));                         // a secret field without an icon shows a key
        Assert.True(GuideFields.IsWords("Platz 12 hinter dem Haus"));
        Assert.False(GuideFields.IsWords("4711#"));                                                   // a bare code is no missing translation
        Assert.False(GuideFields.IsWords("B 12"));
        Assert.Equal(7, GuideFields.IdOf("field_7"));
        Assert.False(GuideFields.IsKey("field_x"));
        Assert.False(GuideFields.IsKey("access"));
    }

    [Fact]
    public async Task The_guest_sees_the_fields_on_site_the_secret_one_only_in_the_window()
    {
        var parking = await FieldAsync("Parkplatz", false, "ti-parking");
        var gate = await FieldAsync("Tor-Code", true);
        var unit = await UnitAsync("Nada", "key", (parking, "Platz 3"), (gate, "Tor 1111"));

        // tomorrow: both, the guest's own gate code in place of the unit's
        var (_, token) = await LinkAsync(unit, "Familie Horvat", 1, (gate, "Tor 4711"));
        var guest = _f.App.Browser();
        var page = Decode(await guest.GetStringAsync("/guide/g/" + token));
        Assert.True(page.IndexOf("Platz 3", StringComparison.Ordinal) > page.IndexOf("Vor Ort", StringComparison.Ordinal), "not under 'on site'");
        Assert.Contains("ti-parking", page);
        Assert.Contains("Tor 4711", page);
        Assert.DoesNotContain("Tor 1111", page);
        Assert.Contains("Tor 4711", Decode(await guest.GetStringAsync("/guide/" + Slug(unit) + "/apartment")));   // and on the unit's own page

        // in three weeks: the parking space already, the code not yet — neither the unit's nor the guest's
        var (_, early) = await LinkAsync(unit, "Ben", 20, (gate, "Tor 9090"));
        var before = Decode(await _f.App.Browser().GetStringAsync("/guide/g/" + early));
        Assert.Contains("Platz 3", before);
        Assert.Contains("Tor-Code", before);
        Assert.DoesNotContain("Tor 9090", before);
        Assert.DoesNotContain("Tor 1111", before);

        // the unit's page for a visitor with nothing: locked; with the card's key: the unit's own code, never a guest's
        var apartment = "/guide/" + Slug(unit) + "/apartment";
        var stranger = Decode(await _f.App.Browser().GetStringAsync(apartment));
        Assert.Contains("Platz 3", stranger);
        Assert.DoesNotContain("Tor 1111", stranger);
        var card = _f.App.Browser();
        await card.GetAsync("/guide/" + Slug(unit) + "?k=" + QrKey(unit));
        var withKey = Decode(await card.GetStringAsync(apartment));
        Assert.Contains("Tor 1111", withKey);
        Assert.DoesNotContain("Tor 4711", withKey);

        // the list says "own access", never the code
        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));
        Assert.Contains("Own access", list);
        Assert.DoesNotContain("Tor 4711", list);
    }

    [Fact]
    public async Task A_guests_own_secret_waits_for_the_window_even_where_the_unit_is_open()
    {
        var bike = await FieldAsync("Fahrradraum", true);
        var unit = await UnitAsync("Mir", "open", (bike, "Rad 2222"));
        Assert.Contains("Rad 2222", Decode(await _f.App.Browser().GetStringAsync("/guide/" + Slug(unit) + "/apartment")));   // open: everybody with the address
        var (id, token) = await LinkAsync(unit, "Clara", 20, (bike, "Rad 3333"));
        Assert.DoesNotContain("Rad 3333", Decode(await _f.App.Browser().GetStringAsync("/guide/g/" + token)));
        // the host's preview shows this guest's page as the guest sees it: locked too — and with the own value once the window is open
        Assert.DoesNotContain("Rad 3333", Decode(await _f.Admin.GetStringAsync("/guide/g/vorschau?guest=" + S(id))));
        await _f.OpAsync("guest.update", new JsonObject { ["id"] = id, ["arrival"] = Day(0) });
        Assert.Contains("Rad 3333", Decode(await _f.Admin.GetStringAsync("/guide/g/vorschau?guest=" + S(id))));
    }

    [Fact]
    public async Task Names_and_worded_values_are_translated()
    {
        var bins = await FieldAsync("Mülltonnen", false);
        var code = await FieldAsync("Kellercode", true);
        var unit = await UnitAsync("Ruza", "open", (bins, "Neben der Garage"), (code, "8080"));
        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations"));
        Assert.Contains("translations/field/" + S(bins), list);
        var editor = await _f.Admin.GetStringAsync("/admin/p/guestguide/translations/unit/" + S(unit) + "?lang=en");
        Assert.Contains("name=\"" + GuideFields.KeyOf(bins) + "\"", editor);
        Assert.DoesNotContain("name=\"" + GuideFields.KeyOf(code) + "\"", editor);                    // a bare code needs no translation

        await _f.PostAsync("/admin/p/guestguide/fields/" + S(bins) + "?lang=en", new Dictionary<string, string> { ["action"] = "save", ["lang"] = "en", ["name"] = "Bins" });
        await _f.PostAsync("/admin/p/guestguide/units/" + S(unit) + "?lang=en", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "en", [GuideFields.KeyOf(bins)] = "Next to the garage"
        });
        var english = Decode(await _f.App.Browser().GetStringAsync("/en/guide/" + Slug(unit) + "/apartment"));
        Assert.Contains("Bins", english);
        Assert.Contains("Next to the garage", english);
        Assert.Contains("8080", english);
        Assert.Contains("Neben der Garage", Decode(await _f.App.Browser().GetStringAsync("/guide/" + Slug(unit) + "/apartment")));   // German untouched

        // an undo of an ordinary change of the unit leaves the values' translations alone and never carries them
        var change = await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["summary"] = "Neu" });
        Assert.DoesNotContain("garage", change.ToJsonString());
        await _f.UndoAsync(change);
        Assert.Contains("Next to the garage", Decode(await _f.App.Browser().GetStringAsync("/en/guide/" + Slug(unit) + "/apartment")));
    }

    [Fact]
    public async Task The_phone_page_saves_a_value_and_a_save_without_the_field_keeps_it()
    {
        var lift = await FieldAsync("Aufzug", true);
        var unit = await UnitAsync("Sreca", "key", (lift, "L-1"));
        await _f.PostAsync("/admin/p/guestguide/access", new Dictionary<string, string> { ["action"] = "save", ["id"] = S(unit), ["wifi_name"] = "Netz", [GuideFields.KeyOf(lift)] = "L-2" });
        Assert.Equal(1, Count("owner = 'unit' AND value = 'L-2'"));
        await _f.PostAsync("/admin/p/guestguide/access", new Dictionary<string, string> { ["action"] = "save", ["id"] = S(unit), ["wifi_name"] = "Netz 2" });
        Assert.Equal(1, Count("owner = 'unit' AND value = 'L-2'"));                                   // not posted = not changed
        await _f.PostAsync("/admin/p/guestguide/units/" + S(unit), UnitForm("Sreca", "key", (lift, "")));
        Assert.Equal(0, Count("value = 'L-2'"));                                                      // emptied = removed
    }

    [Fact]
    public async Task The_operations_describe_the_fields_and_undo_every_write()
    {
        await _f.InstallAsync();
        var created = await _f.OpAsync("field.create", new JsonObject { ["name"] = "Safe", ["secret"] = true, ["icon"] = "lock" });
        var id = created["data"]!["id"]!.GetValue<long>();
        Assert.Equal("ti-lock", created["data"]!["icon"]!.GetValue<string>());
        var unit = await UnitAsync("Ljubav", "key", (id, "S-1111"));
        var (guest, _) = await LinkAsync(unit, "Dora", 5);

        // the field list never carries a value; the values are personal data
        Assert.DoesNotContain("S-1111", (await _f.OpAsync("field.list", new JsonObject())).ToJsonString());
        Assert.DoesNotContain("S-1111", (await _f.OpAsync("unit.read", new JsonObject { ["id"] = unit })).ToJsonString());
        Assert.True(GuideOps.FieldValues.PersonalData && GuideOps.FieldSetValues.PersonalData && GuideOps.FieldRestoreValues.PersonalData);

        async Task<string> ValueAsync(string owner, long ownerId) =>
            ((JsonArray)(await _f.OpAsync("field.values", new JsonObject { [owner] = ownerId }))["data"]!).Single(x => x!["id"]!.GetValue<long>() == id)!["value"]!.GetValue<string>();
        var own = await _f.OpAsync("field.set_values", new JsonObject { ["guest"] = guest, ["values"] = new JsonObject { ["safe"] = "S-2222" } });   // by name, any case
        Assert.Equal("applied", own["status"]!.GetValue<string>());
        Assert.Equal(("S-1111", "S-2222"), (await ValueAsync("unit", unit), await ValueAsync("guest", guest)));
        await _f.UndoAsync(own);
        Assert.Equal("", await ValueAsync("guest", guest));

        // removing a unit's value takes the translation along, the undo brings both back
        await _f.OpAsync("field.set_values", new JsonObject { ["unit"] = unit, ["locale"] = "en", ["values"] = new JsonObject { [S(id)] = "Box S-1111" } });
        var cleared = await _f.OpAsync("field.set_values", new JsonObject { ["unit"] = unit, ["values"] = new JsonObject { [S(id)] = "" } });
        Assert.Equal("", await ValueAsync("unit", unit));
        await _f.UndoAsync(cleared);
        Assert.Contains("Box S-1111", (await _f.OpAsync("field.values", new JsonObject { ["unit"] = unit })).ToJsonString());

        Assert.Equal("failed", (await _f.OpAsync("field.set_values", new JsonObject { ["unit"] = unit, ["values"] = new JsonObject { ["Gibt es nicht"] = "x" } }))["status"]!.GetValue<string>());
        Assert.Equal("failed", (await _f.OpAsync("field.values", new JsonObject { ["unit"] = unit, ["guest"] = guest }))["status"]!.GetValue<string>());

        var renamed = await _f.OpAsync("field.update", new JsonObject { ["id"] = id, ["name"] = "Tresor", ["secret"] = false });
        await _f.UndoAsync(renamed);
        var off = await _f.OpAsync("field.delete", new JsonObject { ["id"] = id });                    // switched off, the values stay
        Assert.Equal("S-1111", await ValueAsync("unit", unit));
        await _f.UndoAsync(off);
        var field = ((JsonArray)(await _f.OpAsync("field.list", new JsonObject()))["data"]!).Single(x => x!["id"]!.GetValue<long>() == id)!;
        Assert.Equal(("Safe", true, true), (field["name"]!.GetValue<string>(), field["secret"]!.GetValue<bool>(), field["active"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Deleting_a_guest_a_unit_or_a_field_takes_the_values_along()
    {
        var a = await FieldAsync("Schranke", true);
        var b = await FieldAsync("Dachterrasse", true);
        var unit = await UnitAsync("Zora", "key", (a, "Z-1"), (b, "Z-2"));
        var (guest, _) = await LinkAsync(unit, "Emil", 5, (a, "Z-3"), (b, "Z-4"));
        Assert.Equal(4, Count("value LIKE 'Z-%'"));
        await _f.PostAsync("/admin/p/guestguide/fields", new Dictionary<string, string> { ["action"] = "delete", ["id"] = S(a) });
        Assert.Equal(2, Count("value LIKE 'Z-%'"));
        await _f.PostAsync("/admin/p/guestguide/guests/" + S(guest), new Dictionary<string, string> { ["action"] = "delete" });
        Assert.Equal(1, Count("value LIKE 'Z-%'"));
        await _f.PostAsync("/admin/p/guestguide/units/" + S(unit), new Dictionary<string, string> { ["action"] = "delete" });
        Assert.Equal(0, Count("value LIKE 'Z-%'"));
    }
}
