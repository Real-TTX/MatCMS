using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Ablage;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The store's own Markdown: one parse, drawn as HTML (and as PDF, see <see cref="AblageDocsTests"/>); nothing a text says can become markup.</summary>
public class AblageMarkdownTests
{
    [Fact]
    public void Blocks_and_emphasis_are_parsed()
    {
        var blocks = AblageMarkdown.Parse("# Titel\n\nEin **fetter** und *kursiver* Satz mit `code`.\n\n- eins\n  - zwei\n1. erstens\n- [x] erledigt\n- [ ] offen\n\n> Zitat\n\n---\n\n```\nx = 1\n```\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n");
        Assert.IsType<MdHeading>(blocks[0]);
        var para = Assert.IsType<MdPara>(blocks[1]);
        Assert.Contains(para.Runs, r => r.Text == "fetter" && r.Style == MdStyle.Bold);
        Assert.Contains(para.Runs, r => r.Text == "kursiver" && r.Style == MdStyle.Italic);
        Assert.Contains(para.Runs, r => r.Text == "code" && r.Style == MdStyle.Code);
        var items = blocks.OfType<MdItem>().ToList();
        Assert.Equal(new[] { 0, 1, 0, 0, 0 }, items.Select(i => i.Level));
        Assert.Equal(1, items[2].Number);
        Assert.Equal(new bool?[] { null, null, null, true, false }, items.Select(i => i.Check));
        Assert.Single(blocks.OfType<MdQuote>());
        Assert.Single(blocks.OfType<MdRule>());
        Assert.Equal("x = 1", Assert.Single(blocks.OfType<MdCode>()).Text);
        var table = Assert.Single(blocks.OfType<MdTable>());
        Assert.Equal(2, table.Head.Count);
        Assert.Equal("2", AblageMarkdown.Plain(table.Rows[0][1]));
    }

    [Fact]
    public void Nothing_in_the_text_becomes_markup()
    {
        var html = AblageMarkdown.Html("<script>alert(1)</script>\n\n[klick](javascript:alert(1)) [gut](https://example.org/a?b=1&c=2) [lokal](/ablage) [fremd](//evil.example)\n\n<img src=x onerror=alert(1)>");
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("javascript:", html.Replace("&lt;", ""), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://example.org/a?b=1&amp;c=2\"", html);
        Assert.Contains("href=\"/ablage\"", html);
        Assert.DoesNotContain("href=\"//evil", html);
        Assert.Null(AblageMarkdown.SafeUrl("data:text/html,x"));
        Assert.Null(AblageMarkdown.SafeUrl("java\nscript:x"));
    }

    [Fact]
    public void Small_things_behave()
    {
        var p = (MdPara)AblageMarkdown.Parse("snake_case_name bleibt. Siehe https://example.org.\nZeile eins  \nZeile zwei")[0];
        Assert.Contains("snake_case_name", AblageMarkdown.Plain(p.Runs));
        Assert.Contains(p.Runs, r => r.Href == "https://example.org" && r.Text == "https://example.org");
        Assert.Contains(p.Runs, r => r.Text.Contains("eins\nZeile zwei"));      // two trailing spaces = a hard break
        Assert.Equal("Titel", AblageMarkdown.FirstHeading("Text\n\n## Titel\n# Zweiter"));
        Assert.Contains("<ol start=\"3\">", AblageMarkdown.Html("3. drei\n4. vier"));
        Assert.Contains("<h2>Oben</h2>", AblageMarkdown.Html("# Oben"));          // a document's top heading sits under the page's own h1
        // lines to sign on are no emphasis; a trailing backslash is a hard break (trailing spaces get lost in editors)
        Assert.DoesNotContain("<strong>", AblageMarkdown.Html("Leitung: ____________________ · Protokoll: ____________________"));
        Assert.DoesNotContain("<em>", AblageMarkdown.Html("a * b * c and x _ y _ z"));
        Assert.Contains("Datum: heute<br>Ort: hier", AblageMarkdown.Html("Datum: heute \\\nOrt: hier"));
        var nested = AblageMarkdown.Html("    - tief");                          // a list that starts two levels in still closes cleanly
        Assert.Equal(Regex.Matches(nested, "<ul").Count, Regex.Matches(nested, "</ul>").Count);
        Assert.Equal(Regex.Matches(nested, "<li").Count, Regex.Matches(nested, "</li>").Count);
    }

    [Fact]
    public void Hostile_text_stays_linear()
    {
        // review 03.12.: a heading with a long run of spaces took 17 s for 2 000 spaces (backtracking regex), unmatched "[" and a table line rescanned to the end
        var inputs = new[]
        {
            "# a" + new string(' ', 200_000) + "b",
            new string('[', 100_000),
            "a|b\n" + new string(' ', 200_000) + "|",
            string.Concat(Enumerable.Repeat("[a](", 40_000)),
            string.Concat(Enumerable.Repeat("<a ", 60_000)),
            "- " + new string('-', 1) + new string(' ', 200_000) + "x",
            new string('*', 100_000), new string('_', 100_000)
        };
        foreach (var text in inputs)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            AblageMarkdown.Html(text);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{text[..Math.Min(12, text.Length)]}… took {watch.Elapsed}");
        }
        Assert.Equal("a", Assert.IsType<MdHeading>(AblageMarkdown.Parse("## a ##")[0]).Runs[0].Text);
        Assert.Equal("a#", AblageMarkdown.Plain(Assert.IsType<MdHeading>(AblageMarkdown.Parse("# a#")[0]).Runs));
        Assert.IsType<MdRule>(AblageMarkdown.Parse("* * *")[0]);
        Assert.IsType<MdPara>(AblageMarkdown.Parse("#nospace")[0]);
    }
}

/// <summary>Written documents in the whole application: writing, the version check, templates, the PDF, the rights on all of it, the operations.</summary>
public class AblageDocsTests : IClassFixture<AblageApp>
{
    private readonly AblageApp _f;
    public AblageDocsTests(AblageApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static async Task<string> TokenAsync(HttpClient c, string url) =>
        AppFactory.Token(await c.GetStringAsync(url)) ?? AppFactory.Token(await c.GetStringAsync("/anmelden/sicherheit"))!;

    private static async Task<HttpResponseMessage> PostAsync(HttpClient c, string url, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await TokenAsync(c, url);
        return await c.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    private static long IdIn(HttpResponseMessage res, string pattern)
    {
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var m = Regex.Match(res.Headers.Location!.ToString(), pattern);
        Assert.True(m.Success, res.Headers.Location!.ToString());
        return long.Parse(m.Groups[1].Value);
    }

    private long Version(long fileId) =>
        _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT version AS Value FROM p_ablage_files WHERE id = {0}", fileId).AsEnumerable().Single());

    private async Task<long> NewDocAsync(HttpClient c, long folder, string title, string template = "")
    {
        var res = await PostAsync(c, "/ablage/ordner/" + folder, new() { ["action"] = "newDoc", ["title"] = title, ["template"] = template });
        return IdIn(res, @"/ablage/datei/(\d+)/bearbeiten");
    }

    [Fact]
    public async Task The_board_writes_a_document_and_members_read_it()
    {
        var karl = await _f.AsAsync("karl");
        var id = await NewDocAsync(karl, _f.Verein, "Rundbrief Dezember");
        var editor = WebUtility.HtmlDecode(await karl.GetStringAsync("/ablage/datei/" + id + "/bearbeiten"));
        Assert.Contains("# Rundbrief Dezember", editor);

        var res = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new()
        {
            ["action"] = "save", ["base"] = "1", ["note"] = "erster Entwurf",
            ["text"] = "# Rundbrief\n\nLiebe Mitglieder, **bitte** vormerken:\n\n- [ ] Weihnachtsfeier\n\n<script>alert(1)</script>"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.EndsWith("?m=docSaved", res.Headers.Location!.ToString());
        Assert.Equal(2, Version(id));

        // Max may read the club's folder: he sees the rendered text, the script as text, and no way to edit
        var max = await _f.AsAsync("max");
        var page = await max.GetStringAsync("/ablage/datei/" + id);
        Assert.Contains("<strong>bitte</strong>", page);
        Assert.Contains("&lt;script&gt;", page);
        Assert.DoesNotContain("<script>alert", page);
        Assert.DoesNotContain("/bearbeiten\"", page);
        Assert.Equal(HttpStatusCode.NotFound, (await max.GetAsync("/ablage/datei/" + id + "/bearbeiten")).StatusCode);

        // the PDF: for whoever may read, on the letterhead, never cached; a signed-out visitor is sent to sign in
        var pdf = await max.GetAsync("/ablage/datei/" + id + "/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Contains("no-store", pdf.Headers.CacheControl!.ToString());
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(bytes, 0, 8));
        Assert.Contains("(Rundbrief)", Encoding.Latin1.GetString(bytes));
        var guest = await _f.AsAsync("guest");
        var signIn = await guest.GetAsync("/ablage/datei/" + id + "/pdf");
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.StartsWith("/anmelden", signIn.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Two_writers_never_overwrite_each_other_silently()
    {
        var karl = await _f.AsAsync("karl");
        var admin = await _f.AsAsync("admin");
        var id = await NewDocAsync(karl, _f.Vorstand, "Haushalt 2027");
        // the back office saves first …
        var adminSave = await PostAsync(admin, "/admin/p/ablage/files/" + id + "/edit", new() { ["action"] = "save", ["base"] = "1", ["text"] = "# Haushalt\n\nVom Backoffice." });
        Assert.Equal(HttpStatusCode.Redirect, adminSave.StatusCode);
        Assert.Equal(2, Version(id));
        // … Karl, who started from version 1, is stopped with his text kept
        var conflict = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new() { ["action"] = "save", ["base"] = "1", ["text"] = "# Haushalt\n\nVon Karl." });
        Assert.Equal(HttpStatusCode.OK, conflict.StatusCode);
        var html = WebUtility.HtmlDecode(await conflict.Content.ReadAsStringAsync());
        Assert.Contains("Version 2 gespeichert", html);
        Assert.Contains("Von Karl.", html);
        Assert.Equal(2, Version(id));
        // a second "save" lays his text over it as version 3; the back office's stays in the versions
        var again = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new() { ["action"] = "save", ["base"] = "2", ["text"] = "# Haushalt\n\nVon Karl." });
        Assert.EndsWith("?m=docSaved", again.Headers.Location!.ToString());
        Assert.Equal(3, Version(id));
        // the same text again writes nothing
        var same = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new() { ["action"] = "save", ["base"] = "3", ["text"] = "# Haushalt\r\n\r\nVon Karl." });
        Assert.EndsWith("?m=docUnchanged", same.Headers.Location!.ToString());
        Assert.Equal(3, Version(id));
        // the preview shows, saves nothing
        var preview = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new() { ["action"] = "preview", ["base"] = "3", ["text"] = "## Neu" });
        Assert.Contains("<h3>Neu</h3>", await preview.Content.ReadAsStringAsync());
        Assert.Equal(3, Version(id));
    }

    [Fact]
    public async Task The_editor_draws_its_preview_on_the_server_and_saves_nothing_for_it()
    {
        var karl = await _f.AsAsync("karl");
        var id = await NewDocAsync(karl, _f.Vorstand, "Kassenbericht");
        // the page: bar, desk, footer and its script — and the preview of the stored text already drawn (the script asks only once it changes)
        var page = await karl.GetStringAsync("/ablage/datei/" + id + "/bearbeiten");
        Assert.Contains("data-abe-cmd=\"bold\"", page);
        Assert.Contains("data-abe-view=\"split\"", page);
        Assert.Contains("data-abe-ready", page);                                   // the embedded script was written into the page
        Assert.Contains("<h2>Kassenbericht</h2>", page);
        Assert.Contains("abe--site", page);
        // Enter in the note field presses the form's first submit button: that must be "save", not the preview
        var form = page[page.IndexOf("data-abe ", StringComparison.Ordinal)..];
        Assert.Contains("value=\"save\"", Regex.Match(form, "<button type=\"submit\"[^>]*>").Value);

        // the live preview: JSON with the server's rendering, everything encoded, no new version
        var live = await PostAsync(karl, "/ablage/datei/" + id + "/bearbeiten", new() { ["action"] = "preview", ["live"] = "1", ["base"] = "1", ["text"] = "## Stand\n\n<b>x</b> **fett**" });
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("application/json", live.Content.Headers.ContentType!.MediaType);
        var html = JsonNode.Parse(await live.Content.ReadAsStringAsync())!["html"]!.GetValue<string>();
        Assert.Contains("<h3>Stand</h3>", html);
        Assert.Contains("&lt;b&gt;", html);
        Assert.Contains("<strong>fett</strong>", html);
        Assert.Equal(1, Version(id));

        // who may only read gets nothing (not even a rendering)
        var max = await _f.AsAsync("max");
        var denied = await max.PostAsync("/ablage/datei/" + id + "/bearbeiten", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(await max.GetStringAsync("/anmelden/sicherheit"))!, ["action"] = "preview", ["live"] = "1", ["text"] = "x"
        }));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        // the back office draws the same editor with MatUi's controls, and answers the live preview too
        var admin = await _f.AsAsync("admin");
        var back = await admin.GetStringAsync("/admin/p/ablage/files/" + id + "/edit");
        Assert.Contains("abe--admin", back);
        Assert.Contains("mat-toolbar", back);
        var adminLive = await admin.PostAsync("/admin/p/ablage/files/" + id + "/edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(back)!, ["action"] = "preview", ["live"] = "1", ["base"] = "1", ["text"] = "- [x] erledigt"
        }));
        Assert.Contains("ab-check done", JsonNode.Parse(await adminLive.Content.ReadAsStringAsync())!["html"]!.GetValue<string>());
        Assert.Equal(1, Version(id));
    }

    [Fact]
    public async Task Templates_are_filled_and_a_pdf_is_stored_beside_the_document()
    {
        var admin = await _f.AsAsync("admin");
        // the back office makes a template folder (members read, nobody writes) and writes a template in it — the plugin brings none of its own
        var page = await admin.GetStringAsync("/admin/p/ablage/folders/0?parent=0");
        Assert.DoesNotContain("starters", await admin.GetStringAsync("/admin/p/ablage/folders"));
        var made = await admin.PostAsync("/admin/p/ablage/folders/0", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "save", ["name"] = "Vorlagen", ["parent"] = "0", ["description"] = "",
            ["read_mode"] = "members", ["read_roles"] = "", ["write_mode"] = "none", ["write_roles"] = "", ["templates"] = "1"
        }));
        var templatesFolder = IdIn(made, @"/folders/(\d+)");
        page = await admin.GetStringAsync("/admin/p/ablage/folders/" + templatesFolder);
        var created = await admin.PostAsync("/admin/p/ablage/folders/" + templatesFolder, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "newDoc", ["title"] = "Protokoll", ["template"] = ""
        }));
        var templates = IdIn(created, @"/files/(\d+)/edit");
        page = await admin.GetStringAsync("/admin/p/ablage/files/" + templates + "/edit");
        var saved = await admin.PostAsync("/admin/p/ablage/files/" + templates + "/edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "save", ["base"] = "1",
            ["text"] = "# Protokoll\n\n**Datum:** {{datum}} \\\n**Protokoll:** {{name}}\n\n## Beschlüsse\n\n- "
        }));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        // Karl sees the template in his folder's form and makes minutes from it: date and his name are filled in
        var karl = await _f.AsAsync("karl");
        Assert.Contains("value=\"" + templates + "\"", await karl.GetStringAsync("/ablage/ordner/" + _f.Vorstand));
        var id = await NewDocAsync(karl, _f.Vorstand, "Protokoll März", templates.ToString());
        var text = WebUtility.HtmlDecode(Regex.Match(await karl.GetStringAsync("/ablage/datei/" + id + "/bearbeiten"), "<textarea[^>]*>([^<]*)</textarea>").Groups[1].Value);
        Assert.Contains("**Protokoll:** Karl", text);
        Assert.DoesNotContain("{{", text);
        Assert.Contains(DateTime.UtcNow.Year.ToString(), text);

        // a file that is not a template is not taken as one
        var bad = await PostAsync(karl, "/ablage/ordner/" + _f.Vorstand, new() { ["action"] = "newDoc", ["title"] = "Fremd", ["template"] = id.ToString() });
        Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
        Assert.Contains("Vorlage gibt es nicht", WebUtility.HtmlDecode(await bad.Content.ReadAsStringAsync()));

        // "Als PDF ablegen": a PDF file beside it, the next time as its next version
        var stored = await PostAsync(karl, "/ablage/datei/" + id, new() { ["action"] = "storePdf" });
        var pdfId = IdIn(stored, @"/ablage/datei/(\d+)\?m=pdfStored");
        Assert.Equal("Protokoll März.pdf", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM p_ablage_files WHERE id = {0}", pdfId).AsEnumerable().Single()));
        await PostAsync(karl, "/ablage/datei/" + id, new() { ["action"] = "storePdf" });
        Assert.Equal(2, Version(pdfId));
        var download = await karl.GetAsync("/ablage/datei/" + pdfId + "/download");
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(await download.Content.ReadAsByteArrayAsync(), 0, 4));

        // the back office: the document's page draws the text and offers editing and the PDF
        var adminFile = await admin.GetStringAsync("/admin/p/ablage/files/" + id);
        Assert.Contains("/admin/p/ablage/files/" + id + "/edit", adminFile);
        Assert.Contains("<h2>Protokoll</h2>", adminFile);
        var adminPdf = await admin.GetAsync("/admin/p/ablage/files/" + id + "/pdf");
        Assert.Equal("application/pdf", adminPdf.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Documents_through_operations_with_undo()
    {
        await _f.InstallAsync();
        async Task<JsonObject> Run(string op, JsonObject args, bool allowInternal = false)
        {
            using var scope = _f.App.Services.CreateScope();
            return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
                .RunOperationAsync(scope.ServiceProvider, "ablage." + op, args, default, allowInternal))!;
        }
        var created = await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = "Notiz KI", ["text"] = "# Notiz\n\nErste Fassung." });
        Assert.Equal("applied", created["status"]!.GetValue<string>());
        var id = created["data"]!["id"]!.GetValue<long>();
        var read = await Run("doc.read", new JsonObject { ["id"] = id });
        Assert.Equal("# Notiz\n\nErste Fassung.", read["data"]!["text"]!.GetValue<string>());
        Assert.Equal(1, read["data"]!["version"]!.GetValue<long>());

        var updated = await Run("doc.update", new JsonObject { ["id"] = id, ["text"] = "# Notiz\n\nZweite Fassung.", ["base_version"] = 1 });
        Assert.Equal("applied", updated["status"]!.GetValue<string>());
        var stale = await Run("doc.update", new JsonObject { ["id"] = id, ["text"] = "veraltet", ["base_version"] = 1 });
        Assert.Equal("failed", stale["status"]!.GetValue<string>());
        // undo = the first text again, as a new version (nothing is overwritten)
        var undo = (JsonObject)updated["undo"]!;
        await Run(undo["name"]!.GetValue<string>().Replace("ablage.", ""), (JsonObject)undo["args"]!.DeepClone(), allowInternal: true);
        Assert.Contains("Erste Fassung", (await Run("doc.read", new JsonObject { ["id"] = id }))["data"]!["text"]!.GetValue<string>());
        Assert.Equal(3, Version(id));

        // a duplicate title is not a second file; the content of other files is never read
        Assert.Equal("skipped-exists", (await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = "Notiz KI" }))["status"]!.GetValue<string>());
        var ops = _f.App.Services.GetRequiredService<PluginContributions>();
        var catalog = ops.Catalog().Where(o => o.Plugin == "ablage").ToDictionary(o => o.Name);
        Assert.True(catalog["ablage.doc.read"].PersonalData);
        Assert.True(catalog["ablage.doc.update"].Writes);
        Assert.False(catalog.ContainsKey("ablage.doc.revert"));
        Assert.DoesNotContain(ops.AssistantOperations, o => o.Owner == "ablage" && o.Name.StartsWith("doc."));
    }

    [Fact]
    public async Task Long_words_long_titles_and_tall_table_rows()
    {
        await _f.InstallAsync();
        async Task<JsonObject> Run(string op, JsonObject args)
        {
            using var scope = _f.App.Services.CreateScope();
            return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>().RunOperationAsync(scope.ServiceProvider, "ablage." + op, args, default, false))!;
        }
        // a 120-character title: the duplicate check and the upload see the same (shortened) name — the second is refused, never a silent version
        var title = new string('T', 120);
        var first = await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = title, ["text"] = "eins" });
        Assert.Equal("applied", first["status"]!.GetValue<string>());
        Assert.Equal("skipped-exists", (await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = title, ["text"] = "zwei" }))["status"]!.GetValue<string>());
        var karl = await _f.AsAsync("karl");
        var again = await PostAsync(karl, "/ablage/ordner/" + _f.Vorstand, new() { ["action"] = "newDoc", ["title"] = title });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, Version(first["data"]!["id"]!.GetValue<long>()));
        // a slash does not throw away the start of the title
        var slash = await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = "Sitzung 2025/26", ["text"] = "x" });
        var slashId = slash["data"]!["id"]!.GetValue<long>();
        Assert.Equal("Sitzung 2025-26.md", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM p_ablage_files WHERE id = {0}", slashId).AsEnumerable().Single()));

        // a word of 60 000 characters and a table row taller than a page: the PDF comes quickly and spreads over pages
        var cell = string.Join(" ", Enumerable.Repeat("Wort", 3000));
        var doc = await Run("doc.create", new JsonObject { ["folder"] = _f.Vorstand, ["title"] = "Lang",
            ["text"] = "# Lang\n\n" + new string('x', 60_000) + "\n\n| A | B |\n| --- | --- |\n| " + cell + " | b |\n\n```\n" + new string('y', 20_000) + "\n```" });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var pdf = await karl.GetAsync("/ablage/datei/" + doc["data"]!["id"]!.GetValue<long>() + "/pdf");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "PDF took " + watch.Elapsed);
        var body = Encoding.Latin1.GetString(await pdf.Content.ReadAsByteArrayAsync());
        var pages = int.Parse(Regex.Match(body, @"/Type /Pages /Kids \[[^\]]*\] /Count (\d+)").Groups[1].Value);
        Assert.True(pages >= 5, pages + " pages");
        Assert.DoesNotMatch(@" -\d+(\.\d+)? Td", body);                              // nothing drawn below the page

        // undo of an edit does not write into a file that went to the trash since
        var updated = await Run("doc.update", new JsonObject { ["id"] = slashId, ["text"] = "neu" });
        await Run("file.delete", new JsonObject { ["id"] = slashId });
        using var scope = _f.App.Services.CreateScope();
        var undo = (JsonObject)updated["undo"]!;
        var refused = (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
            .RunOperationAsync(scope.ServiceProvider, undo["name"]!.GetValue<string>(), (JsonObject)undo["args"]!.DeepClone(), default, true))!;
        Assert.Equal("failed", refused["status"]!.GetValue<string>());
    }
}
