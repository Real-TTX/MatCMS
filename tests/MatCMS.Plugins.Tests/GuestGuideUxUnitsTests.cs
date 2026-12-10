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
/// Guest Guide 0.6, the units' back office: the list says what is missing, the editor is one form (the side's buttons save first, deleting is away from
/// "Save"), the times show only with "own times" and a hidden field keeps its value, the Wi-Fi page comes back with the saved card first, the print page
/// prints the units ticked, and taking over from the booking plugin is a card only while something is new. The test admin reads English.
/// </summary>
public class GuestGuideUxUnitsTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideUxUnitsTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); GuideAccess.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string S(long id) => id.ToString(CultureInfo.InvariantCulture);

    private async Task<long> NewUnitAsync(string name, Dictionary<string, string>? more = null)
    {
        await _f.InstallAsync();
        var fields = new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["times_mode"] = "own", ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-" + name,
            ["secret_mode"] = "key", ["wifi_qr"] = "true", ["active"] = "true"
        };
        foreach (var (k, v) in more ?? new()) fields[k] = v;
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", fields);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    private async Task<JsonNode> ReadAsync(long id) => (await _f.OpAsync("unit.read", new JsonObject { ["id"] = id }))["data"]!;
    private string Key(long id) => _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT qr_key AS Value FROM p_guestguide_units WHERE id = {0}", id).AsEnumerable().Single());

    [Fact]
    public async Task Enter_in_the_unit_form_saves_and_never_locks_the_cards()
    {
        var id = await NewUnitAsync("Enter");
        var html = await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + S(id));
        // the browser presses the FIRST submit of the form when Enter is hit in a field: it must be "save", the card lock only asks in a dialog
        var form = System.Text.RegularExpressions.Regex.Match(html, "<form[^>]*action=\"/admin/p/guestguide/units/" + S(id) + "\"[\\s\\S]*?</form>").Value;
        var first = System.Text.RegularExpressions.Regex.Match(form, "<button[^>]*type=\"submit\"[^>]*>").Value;
        Assert.Contains("value=\"save\"", first);
        Assert.Contains("value=\"newKey\"", form);                                                    // still there, inside the dialog after "Save"
        Assert.Contains("data-ui-opens=\"gg-lock\"", form);
    }

    [Fact]
    public async Task The_list_says_what_is_missing_and_whether_guests_see_the_unit()
    {
        var full = await NewUnitAsync("Komplett", new() { ["wifi_pass"] = "pw-1", ["access"] = "Box 1" });
        var bare = await NewUnitAsync("Leer", new() { ["wifi_name"] = "", ["active"] = "" });
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units"));
        Assert.Contains(">Wi-Fi & access<", page);
        Assert.Matches(new Regex(">Komplett<.*?>complete<.*?>visible<", RegexOptions.Singleline), page);
        Assert.Matches(new Regex(">Leer<.*?>Wi-Fi and access missing<.*?>hidden<", RegexOptions.Singleline), page);
        Assert.DoesNotContain(">Web address<", page);                                 // the address is no column of its own any more
        Assert.DoesNotContain("/units/" + S(full) + "/card\"", page);                  // printing is on the unit's page and the print page
        Assert.True(bare > full);
    }

    [Fact]
    public async Task The_times_show_only_with_own_times_and_a_hidden_field_keeps_its_value()
    {
        var id = await NewUnitAsync("Zeitfeld");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + S(id)));
        Assert.Matches(new Regex("data-ui-show-field=\"times_mode\" data-ui-show-values=\"own\"><label for=\"[^\"]*\">Check-in from"), page);
        Assert.DoesNotContain("Only with \"Own times\"", page);

        // the browser hides check-in/-out under "the house's times" and posts nothing for them: saved, and the unit keeps its own times for later
        var res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Zeitfeld", ["times_mode"] = "house", ["wifi_name"] = "Netz", ["secret_mode"] = "key", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.DoesNotContain("error", res.Headers.Location!.ToString());
        var unit = await ReadAsync(id);
        Assert.Equal("house", unit["times_mode"]!.GetValue<string>());
        Assert.Equal("15:00", unit["check_in"]!.GetValue<string>());

        // without the script every field posts — that is accepted as well
        res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Zeitfeld", ["times_mode"] = "none", ["check_in"] = "15:00", ["check_out"] = "10:00", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("none", (await ReadAsync(id))["times_mode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Locking_old_cards_saves_what_was_typed_first_and_refuses_on_an_error()
    {
        var id = await NewUnitAsync("Sperre");
        var key = Key(id);
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + S(id)));
        Assert.Contains("Lock old cards", page);
        Assert.Contains("View as a guest", page);
        Assert.DoesNotContain("Formatting texts</h2>", page);                          // the format rules are a dialog now, not a card

        var res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string>
        {
            ["action"] = "newKey", ["lang"] = "de", ["name"] = "Sperre", ["times_mode"] = "house", ["wifi_name"] = "Getippt", ["secret_mode"] = "key", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.NotEqual(key, Key(id));
        Assert.Equal("Getippt", (await ReadAsync(id))["wifi_name"]!.GetValue<string>());

        // an error in the form: shown, and no new key
        key = Key(id);
        res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string>
        {
            ["action"] = "newKey", ["lang"] = "de", ["name"] = "", ["times_mode"] = "house", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(key, Key(id));

        // deleting is its own small form: it posts nothing but the action
        res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string> { ["action"] = "delete" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("failed", (await _f.OpAsync("unit.read", new JsonObject { ["id"] = id }))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_wifi_page_comes_back_with_the_saved_card_first()
    {
        var a = await NewUnitAsync("Erste");
        var b = await NewUnitAsync("Zweite", new() { ["secret_mode"] = "open", ["wifi_name"] = "" });
        var res = await _f.PostAsync("/admin/p/guestguide/access", new Dictionary<string, string>
        {
            ["action"] = "save", ["id"] = S(b), ["wifi_name"] = "Zweit-Netz", ["wifi_pass"] = "pw", ["access"] = "Box"
        });
        Assert.Equal("/admin/p/guestguide/access?u=" + S(b), res.Headers.Location!.ToString());
        var page = Decode(await _f.Admin.GetStringAsync(res.Headers.Location!.ToString()));
        var second = page.IndexOf(">Zweite</h2>", StringComparison.Ordinal);
        var others = page.IndexOf(">Other units<", StringComparison.Ordinal);
        var first = page.IndexOf(">Erste</h2>", StringComparison.Ordinal);
        Assert.True(second > 0 && others > second && first > others, "saved card first, then the others");
        Assert.Contains("Visible to anyone", page);
        Assert.Contains("Only with QR card or guest link", page);
        Assert.Contains("You translate the access text", page);
        Assert.True(a > 0);
    }

    [Fact]
    public async Task The_print_page_prints_the_units_ticked()
    {
        var a = await NewUnitAsync("Druck-A");
        var b = await NewUnitAsync("Druck-B", new() { ["wifi_name"] = "" });
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/print"));
        Assert.Contains("no Wi-Fi entered", page);
        Assert.Matches(new Regex("data-ui-show-field=\"lang\" data-ui-show-values=\"de\">"), page);   // the English line only for a card that is not English
        Assert.Contains("Second line in English", page);

        var units = _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_guestguide_units ORDER BY sort, id").AsEnumerable().ToList());
        var res = await _f.PostAsync("/admin/p/guestguide/print", new Dictionary<string, string>
        {
            ["pick"] = "1", ["units~" + units.IndexOf(b)] = "true", ["format"] = "a6", ["lang"] = "de"
        });
        Assert.Equal("/admin/p/guestguide/print?pdf=1&format=a6&lang=de&units=" + S(b), res.Headers.Location!.ToString());
        var pdf = await _f.Admin.GetAsync(res.Headers.Location!.ToString());
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);

        // the list drawn but nothing ticked: said so, no PDF of everything
        res = await _f.PostAsync("/admin/p/guestguide/print", new Dictionary<string, string> { ["pick"] = "1", ["format"] = "a6", ["lang"] = "de" });
        Assert.Equal("/admin/p/guestguide/print", res.Headers.Location!.ToString());
        Assert.True(a > 0);
    }

    [Fact]
    public async Task Taking_over_is_a_card_only_while_something_is_new_and_a_linked_unit_updates_from_its_page()
    {
        await _f.InstallAsync();
        _f.Db(db =>
        {
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_properties (name, slug, address, check_in, check_out, sort) VALUES ('Villa Ux', 'villa-ux', 'Ulica 2', '15:00', '10:00', 0)");
            var house = db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_booking_properties WHERE slug = 'villa-ux'").AsEnumerable().First();
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_units (property_id, name, slug, active, wifi) VALUES ({0}, 'Ux Galeb', 'ux-galeb', 1, 'Ux / Pw2027')", house);
            return 0;
        });
        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units"));
        Assert.Contains("New units from Bookings (", list);
        var offered = Regex.Matches(list, "name=\"src~(\\d+)\" checked /> ([^<]+)<").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        var pos = offered.Single(o => o.Item2.StartsWith("Ux Galeb")).Item1;
        var res = await _f.PostAsync("/admin/p/guestguide/units", new Dictionary<string, string> { ["action"] = "import", ["src~" + pos] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units"));
        Assert.DoesNotContain("Ux Galeb · Villa Ux", Regex.Match(list, "New units from.*?</form>", RegexOptions.Singleline).Value);
        Assert.Contains("Update from Bookings", list);
        Assert.Contains("from Bookings", list);

        var id = (await _f.OpAsync("unit.list", new JsonObject()))["data"]!.AsArray().Single(u => u!["source"]!.GetValue<string>() == "booking:ux-galeb")!["id"]!.GetValue<long>();
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + S(id)));
        Assert.Contains("Taken over from Bookings", page);
        Assert.Contains("Update now", page);
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_booking_units SET name = 'Ux Galeb Neu' WHERE slug = 'ux-galeb'"));
        res = await _f.PostAsync("/admin/p/guestguide/units/" + S(id), new Dictionary<string, string> { ["action"] = "sync" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("Ux Galeb Neu", (await ReadAsync(id))["name"]!.GetValue<string>());
    }
}
