using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.6, the sections and entries of the back office: the list says what guests really see, a section is made from the list's dialog, a row
/// goes to its place in one save, an entry moves to another section of its kind, a field hidden by its choice keeps its value, the language tabs say what
/// is left to translate. The test admin reads English.
/// </summary>
public class GuestGuideUxSectionsTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideUxSectionsTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); GuideAccess.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private async Task<long> NewSectionAsync(string kind, string title)
    {
        var made = await _f.OpAsync("section.create", new JsonObject { ["kind"] = kind, ["title"] = title });
        Assert.Equal("applied", made["status"]!.GetValue<string>());
        return made["data"]!["id"]!.GetValue<long>();
    }

    private async Task<long> NewEntryAsync(long section, string name, string category = "")
    {
        var made = await _f.OpAsync("entry.create", new JsonObject { ["section"] = section, ["name"] = name, ["category"] = category });
        Assert.Equal("applied", made["status"]!.GetValue<string>());
        return made["data"]!["id"]!.GetValue<long>();
    }

    private List<string> EntryNames(long section) =>
        _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM p_guestguide_entries WHERE section_id = {0} ORDER BY sort, id", section).ToList());

    private List<string> SectionTitles() =>
        _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT title AS Value FROM p_guestguide_sections ORDER BY sort, id").ToList());

    private string Data(long section) =>
        _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT data AS Value FROM p_guestguide_sections WHERE id = {0}", section).AsEnumerable().Single());

    /// <summary>The table row of the list that names <paramref name="text"/>.</summary>
    private static string Row(string html, string text) =>
        Regex.Matches(html, "<tr.*?</tr>", RegexOptions.Singleline).Select(m => m.Value).First(r => r.Contains(text));

    private static Dictionary<string, string> EntryForm(long section, string name, Dictionary<string, string>? more = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["section"] = section.ToString(), ["name"] = name, ["active"] = "true", ["map_mode"] = "address", ["for"] = "all"
        };
        foreach (var (k, v) in more ?? new()) fields[k] = v;
        return fields;
    }

    [Fact]
    public async Task A_section_is_made_from_the_list_and_opens_with_its_entries()
    {
        await _f.InstallAsync();
        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/sections"));
        Assert.Contains("Create section", list);
        Assert.Contains("value=\"create\"", list);
        var res = await _f.PostAsync("/admin/p/guestguide/sections/0", new Dictionary<string, string> { ["action"] = "create", ["kind"] = "places", ["title"] = "Strände Neu" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var url = res.Headers.Location!.ToString();
        Assert.Matches(@"/admin/p/guestguide/sections/\d+$", url);
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.Contains("Section \"Strände Neu\" created – now add its entries.", page);
        Assert.Contains("Add a place", page);                                      // the entries' list is there at once
        // an empty title takes the kind's default title
        res = await _f.PostAsync("/admin/p/guestguide/sections/0", new Dictionary<string, string> { ["action"] = "create", ["kind"] = "text", ["title"] = "" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("Section \"Info\" created.", Decode(await _f.Admin.GetStringAsync(res.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task The_list_says_what_guests_really_see()
    {
        await _f.InstallAsync();
        var id = await NewSectionAsync("places", "Badestellen");
        Assert.Contains("empty – not shown", Row(Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/sections")), "Badestellen"));
        await NewEntryAsync(id, "Plaža Soline", "Strand");
        var row = Row(Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/sections")), "Badestellen");
        Assert.Contains(">visible<", row);
        Assert.Contains("Places & tips", row);                                     // the kind under a title that does not say it
        Assert.Contains("Hide", row);
        var hidden = await _f.PostAsync("/admin/p/guestguide/sections", new Dictionary<string, string> { ["action"] = "toggle", ["id"] = id.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, hidden.StatusCode);
        row = Row(Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/sections")), "Badestellen");
        Assert.Contains(">hidden<", row);
        Assert.Contains("Show", row);
    }

    [Fact]
    public async Task Fields_of_a_choice_show_only_with_it_and_keep_their_value_while_hidden()
    {
        await _f.InstallAsync();
        var help = await NewSectionAsync("help", "Hilfe Test");
        var url = "/admin/p/guestguide/sections/" + help;
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.Contains("data-ui-show-field=\"host_whatsapp_mode\" data-ui-show-values=\"own\"", page);
        Assert.Contains("data-ui-show-field=\"emergency_mode\" data-ui-show-values=\"on\"", page);
        Assert.DoesNotContain("Only with", page);
        // everything posted (no script): an own number
        var res = await _f.PostAsync(url, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["kind"] = "help", ["active"] = "true", ["for"] = "all", ["host_phone"] = "+385 91 111 2222",
            ["host_whatsapp_mode"] = "own", ["host_whatsapp"] = "+385 91 333 4444", ["emergency_mode"] = "on", ["emergency"] = "112"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        // the browser hides (and does not post) the number once "the phone's" and "no button" are chosen: saved, the stored values stay
        res = await _f.PostAsync(url, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["kind"] = "help", ["active"] = "true", ["for"] = "all", ["host_phone"] = "+385 91 111 2222",
            ["host_whatsapp_mode"] = "phone", ["emergency_mode"] = "none"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var data = JsonNode.Parse(Data(help))!;
        Assert.Equal("phone", data["host_whatsapp_mode"]!.GetValue<string>());
        Assert.Equal("+385 91 333 4444", data["host_whatsapp"]!.GetValue<string>());
        Assert.Equal("none", data["emergency_mode"]!.GetValue<string>());
        Assert.Equal("112", data["emergency"]!.GetValue<string>());

        // an entry's own map link, hidden while the route comes from the address
        var places = await NewSectionAsync("places", "Karten Test");
        var entry = await NewEntryAsync(places, "Aussichtspunkt");
        var entryUrl = "/admin/p/guestguide/entries/" + entry;
        Assert.Contains("data-ui-show-field=\"map_mode\" data-ui-show-values=\"own\"", Decode(await _f.Admin.GetStringAsync(entryUrl)));
        res = await _f.PostAsync(entryUrl, EntryForm(places, "Aussichtspunkt", new() { ["map_mode"] = "own", ["map_url"] = "https://maps.example.com/x" }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        res = await _f.PostAsync(entryUrl, EntryForm(places, "Aussichtspunkt"));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var read = await _f.OpAsync("entry.read", new JsonObject { ["id"] = entry });
        Assert.Equal("address", read["data"]!["map_mode"]!.GetValue<string>());
        Assert.Equal("https://maps.example.com/x", read["data"]!["map_url"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_row_goes_to_its_place_in_one_save()
    {
        await _f.InstallAsync();
        var id = await NewSectionAsync("places", "Reihenfolge");
        await NewEntryAsync(id, "Alpha");
        await NewEntryAsync(id, "Beta");
        var gamma = await NewEntryAsync(id, "Gamma");
        var url = "/admin/p/guestguide/entries/" + gamma;
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.Contains("Position in the list", page);
        Assert.Contains("After \"Alpha\"", page);
        var res = await _f.PostAsync(url, EntryForm(id, "Gamma", new() { ["position"] = "first" }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(new[] { "Gamma", "Alpha", "Beta" }, EntryNames(id));
        var alphaId = _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_guestguide_entries WHERE name = 'Alpha' AND section_id = {0}", id).AsEnumerable().Single());
        res = await _f.PostAsync(url, EntryForm(id, "Gamma", new() { ["position"] = "after:" + alphaId }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(new[] { "Alpha", "Gamma", "Beta" }, EntryNames(id));

        // a section, the same way
        res = await _f.PostAsync("/admin/p/guestguide/sections/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["kind"] = "places", ["title"] = "Reihenfolge", ["active"] = "true", ["for"] = "all", ["position"] = "first"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("Reihenfolge", SectionTitles()[0]);
    }

    [Fact]
    public async Task An_entry_moves_to_another_section_of_its_kind()
    {
        await _f.InstallAsync();
        var food = await NewSectionAsync("places", "Essen Test");
        var shops = await NewSectionAsync("places", "Einkaufen Test");
        await NewEntryAsync(food, "Konoba", "Restaurant");
        var bakery = await NewEntryAsync(food, "Pekara", "Bäckerei");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/entries/" + bakery));
        Assert.Contains("name=\"section_id\"", page);
        Assert.Contains("Einkaufen Test", page);
        Assert.Contains("data-ui-show-field=\"section_id\"", page);               // the place in the list belongs to the section it is in
        var res = await _f.PostAsync("/admin/p/guestguide/entries/" + bakery, EntryForm(food, "Pekara", new() { ["section_id"] = shops.ToString(), ["category"] = "Bäckerei", ["position"] = "first" }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/admin/p/guestguide/sections/" + shops, res.Headers.Location!.ToString());
        Assert.Equal(new[] { "Pekara" }, EntryNames(shops));
        Assert.Equal(new[] { "Konoba" }, EntryNames(food));
        Assert.Contains("Saved and moved to \"Einkaufen Test\".", Decode(await _f.Admin.GetStringAsync(res.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task An_entry_is_hidden_from_the_list_and_deleted_only_in_its_editor()
    {
        await _f.InstallAsync();
        var id = await NewSectionAsync("places", "Winter");
        var bar = await NewEntryAsync(id, "Strandbar", "Bar");
        var url = "/admin/p/guestguide/sections/" + id;
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.DoesNotContain("value=\"deleteEntry\"", page);
        Assert.Contains("value=\"toggleEntry\"", page);
        var res = await _f.PostAsync(url, new Dictionary<string, string> { ["action"] = "toggleEntry", ["id"] = bar.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.False((await _f.OpAsync("entry.read", new JsonObject { ["id"] = bar }))["data"]!["active"]!.GetValue<bool>());
        Assert.Contains(">hidden<", Row(Decode(await _f.Admin.GetStringAsync(url)), "Strandbar"));
        Assert.Contains("value=\"delete\"", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/entries/" + bar)));
    }

    [Fact]
    public async Task The_editors_name_the_categories_in_use_and_explain_the_text_format()
    {
        await _f.InstallAsync();
        var id = await NewSectionAsync("places", "Strände Kategorien");
        await NewEntryAsync(id, "Soline", "Strand");
        await NewEntryAsync(id, "Dražica", "Kiesstrand");
        await NewEntryAsync(id, "Bošana", "strand");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/entries/0?section=" + id));
        Assert.Contains("Already used: Strand · Kiesstrand.", page);
        Assert.Contains("New paragraph", page);
        Assert.Contains("an empty line", page);
        Assert.DoesNotContain("Nothing else", page);
        // a review button has nothing to format
        var closing = await NewSectionAsync("closing", "Bewerten Test");
        Assert.DoesNotContain("Formatting texts", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/entries/0?section=" + closing)));
        // the section's own fields first, the texts after; the address part in a card of its own with the address it gives
        var help = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/sections/" + await NewSectionAsync("help", "Reihenfolge Hilfe")));
        Assert.True(help.IndexOf(">Host<", StringComparison.Ordinal) < help.IndexOf(">Texts<", StringComparison.Ordinal));
        Assert.Contains("Name in the address", help);
        Assert.Matches("Gives https?://[^ ]+/guide/info/reihenfolge-hilfe", help);
    }

    [Fact]
    public async Task The_language_tabs_say_what_is_left_to_translate()
    {
        await _f.InstallAsync();
        var id = await NewSectionAsync("places", "Übersetzen");
        await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["intro"] = "Die schönsten Strände." });
        await NewEntryAsync(id, "Soline", "Strand");
        var url = "/admin/p/guestguide/sections/" + id;
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.Contains("English · 4 to do", page);                                // title, intro, the entry's name and category
        Assert.Contains("(default)", page);
        var res = await _f.PostAsync(url + "?lang=en", new Dictionary<string, string> { ["action"] = "save", ["lang"] = "en", ["title"] = "Translating", ["intro"] = "The finest beaches." });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        page = Decode(await _f.Admin.GetStringAsync(url + "?lang=en"));
        Assert.Contains("English · 2 to do", page);
        Assert.Contains("not translated", Row(page, "Soline"));
    }
}
