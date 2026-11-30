using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Docs;
using MatCMS.Services.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The renderer's edges found in the 1.6 pass: each of these drew a broken page, or none at all.</summary>
public class DocsRendererEdgeTests
{
    private static readonly DocsMarkdown.Options Opts = new() { ResolveDoc = p => p == "fehlt" ? null : "/docs/" + p, AlertTitle = k => k };
    private static string H(string md) => DocsMarkdown.Render(md, Opts).Html;

    [Fact]
    public void A_link_text_with_code_a_picture_or_an_escape_is_drawn_and_never_throws()
    {
        // each of these threw (the link text was read against an empty list of the outer call's pieces): a 500 for the page, and the search of
        // its whole language broke with it, since the search draws every page
        Assert.Contains("<a href=\"/docs/x\"><code>docker run</code> starten</a>", H("[`docker run` starten](doc:x)"));
        Assert.Contains("<a href=\"/x\"><img src=\"/b.png\" alt=\"badge\" loading=\"lazy\"></a>", H("[![badge](/b.png)](/x)"));
        Assert.Contains("<a href=\"/x\">a*b</a>", H("[a\\*b](/x)"));
        Assert.Contains("alt=\"a\"", H("![`a`](/x.png)"));                                   // an alt text is text, never markup
        // the renderer's own markers never come from the text (compared by ordinal: a culture comparison ignores control characters)
        Assert.Equal("<p>a 0 b <a href=\"/y\">x 1</a></p>", H("a \u00010\u0002 b [x \u00011\u0002](/y)"));
        Assert.Equal(2, DocsMarkdown.ToEditor("[`a`](doc:x)\n\n[![b](/b.png)](/c)", Opts).Blocks.Count);
    }

    [Fact]
    public void An_address_as_link_text_is_one_link_and_underscores_in_addresses_stay()
    {
        Assert.Single(Regex.Matches(H("[https://example.com](https://example.com)"), "<a "));
        var bare = H("Siehe https://example.com/_priv_/x hier.");
        Assert.Contains("<a href=\"https://example.com/_priv_/x\" rel=\"noopener\">https://example.com/_priv_/x</a>", bare);
        Assert.DoesNotContain("<em>", bare);
        Assert.Contains("<a href=\"https://x.com/a_b\"", H("[x](https://x.com/a\\_b)"));          // an escape in an address is its character (the link was dropped)
    }

    [Fact]
    public void Bold_italic_nests_a_rule_ends_a_list_and_tabs_stay_in_code()
    {
        Assert.Contains("<strong><em>beides</em></strong>", H("***beides***"));
        Assert.Contains("<li>a</li></ul><hr>", H("- a\n---"));
        const string make = "```make\nall:\n\tgo build\n```\n";
        Assert.Contains("all:\n\tgo build", H(make));                                           // a Makefile copied from the page keeps its tab
        Assert.Contains("\tgo build", DocsVisual.ToMarkdown(DocsMarkdown.ToEditor(make, Opts).Blocks[0].Html));   // and so does a block written back
        Assert.Contains("<code>    eingerückt</code>", H("- Punkt\n\n  ```\n  \teingerückt\n  ```").Replace("\n", ""));   // nested: as before
    }

    [Fact]
    public void Character_references_never_become_markup_and_typed_text_in_alt_and_title_stays_as_typed()
    {
        // "&#1;0&#2;" decoded is one of the renderer's own markers: an alt text or a title must never carry a slot's HTML into its attribute
        foreach (var md in new[]
                 {
                     "![&#x1;1&#x2;](nope.png) [y](https://x/&#32;onerror=alert&#40;1&#41;//)", "![x](nope.png \"&#1;1&#2;\") [y](https://x/)",
                     "[y](https://x/&#1;0&#2;)", "![&#1;0&#2;](/a.png)"
                 })
        {
            foreach (var html in new[] { H(md), string.Concat(DocsMarkdown.ToEditor(md, Opts).Blocks.Select(b => b.Html)) })
            {
                Assert.False(html.Contains('\u0001') || html.Contains('\u0002'), html);
                Assert.DoesNotMatch("=\"[^\"]*<a", html);                                       // no tag inside an attribute
                Assert.DoesNotContain(" onerror", html);
            }
        }
        // in the editor a doc: link keeps its address as typed — as text, never nesting a slot
        Assert.Contains("href=\"doc:&amp;#1;0&amp;#2;\"", string.Concat(DocsMarkdown.ToEditor("[y](doc:&#1;0&#2;)", Opts).Blocks.Select(b => b.Html)));
        var typed = H("![Pfeil <-> Doppelpfeil](x.png) [t](https://x.com \"a <b> c\")");
        Assert.Contains("alt=\"Pfeil &lt;-&gt; Doppelpfeil\"", typed);
        Assert.Contains("title=\"a &lt;b&gt; c\"", typed);
    }

    [Fact]
    public void An_autolink_never_takes_in_a_piece_already_drawn()
    {
        // (as old as the renderer) "<https://x![a](…)>" put the picture's HTML, quotes and all, into the autolink's href: an attribute of its own
        foreach (var md in new[] { "<https://x![a](onmouseover=onerror=alert;throw/1///)>", "<https://x[a](onmouseover=onerror=alert;throw/1///)>", "<https://x`a`>" })
            foreach (var html in new[] { H(md), string.Concat(DocsMarkdown.ToEditor(md, Opts).Blocks.Select(b => b.Html)) })
                Assert.DoesNotMatch("=\"[^\"]*<", html);
        // written back from the editor, an address with "[" in it is no "<…>" (a link read inside it ate the ">")
        var block = DocsMarkdown.ToEditor("https://e.com/[x] [l](onmouseover=onerror=alert;throw/1///)>", Opts).Blocks[0];
        Assert.DoesNotMatch("=\"[^\"]*<", H(DocsVisual.ToMarkdown(block.Html)));
        // a bare address stops before an encoded "<": no half entity, no stray ";"
        Assert.Contains("<a href=\"https://unsplash.com/photos/\" rel=\"noopener\">https://unsplash.com/photos/</a>&lt;page&gt;)",
            H("Seite (`page` → https://unsplash.com/photos/<page>)"));
        // the code of a block never carries the inline pass's marker characters
        Assert.False(H("```\n\u00010\u0002\n```").Contains('\u0001'));
    }

    [Fact]
    public void A_line_starting_with_an_equals_sign_survives_the_visual_mode()
    {
        // the writer escapes it ("\="), and the reader now takes that as an escape (CommonMark does): no backslash on the page
        const string md = "Neues Mitglied im Admin\n= **Einladung**: eine Mail.";
        var block = DocsMarkdown.ToEditor(md, Opts).Blocks[0];
        Assert.Equal(H(md), H(DocsVisual.ToMarkdown(block.Html)));
        Assert.DoesNotContain("\\=", H(DocsVisual.ToMarkdown(block.Html)));
    }

    [Fact]
    public void A_bold_or_emphasised_bare_address_keeps_its_markers_out_of_the_link()
    {
        Assert.Contains("<strong><a href=\"http://localhost:9101\" rel=\"noopener\">http://localhost:9101</a></strong> und", H("Öffne **http://localhost:9101** und"));
        Assert.Contains("<em><a href=\"https://docs.matmon.eu\" rel=\"noopener\">https://docs.matmon.eu</a></em>", H("_https://docs.matmon.eu_"));
        Assert.Contains("<del><a href=\"https://alt.example.com\"", H("~~https://alt.example.com~~"));
        Assert.Contains("<strong><em><a href=\"https://x.de\"", H("***https://x.de***"));
        var two = H("a **http://localhost:9100** b\nc **http://localhost:9100/login** d");
        Assert.DoesNotContain("<em>", two);
        Assert.Contains("<strong><a href=\"http://localhost:9100/login\"", two);
    }

    [Fact]
    public void A_doc_link_to_an_anchor_only_stays_on_the_page()
    {
        Assert.Contains("<a href=\"#setup\">hier</a>", H("[hier](doc:#setup)"));
        Assert.Contains("<a href=\"/docs/a#b\">x</a>", H("[x](doc:a#b)"));
    }

    [Fact]
    public void A_paragraph_full_of_markers_is_drawn_in_time()
    {
        // The emphasis patterns are quadratic on such a paragraph (16 KB took 3.5 s, this one about half a minute), and a page is drawn for visitors: every step has a budget.
        var md = string.Concat(Enumerable.Repeat("**a _b [c ", 5000));
        var watch = Stopwatch.StartNew();
        var html = DocsMarkdown.Render(md).Html;
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), watch.Elapsed.ToString());
        Assert.StartsWith("<p>", html);
    }

    [Fact]
    public void The_longer_search_term_is_marked_where_two_start()
    {
        Assert.Equal("<mark>docker</mark> run", DocsPublic.Mark("docker run", new[] { "do", "docker" }));
    }

    [Fact]
    public void Written_back_a_bang_before_a_link_a_word_with_emphasis_inside_and_a_break_in_bold_keep_their_meaning()
    {
        var bang = DocsMarkdown.Render(DocsVisual.ToMarkdown("<p>Wow!<a href=\"https://x.de/i.png\">hier</a></p>")).Html;
        Assert.DoesNotContain("<img", bang);                                                     // "Wow![hier](…)" was a picture
        Assert.Contains("Wow!<a href=\"https://x.de/i.png\"", bang);
        Assert.Equal("foobarbaz", DocsVisual.ToMarkdown("<p>foo<em>bar</em>baz</p>"));             // not "foo_bar_baz", which shows its underscores
        Assert.Contains("<strong>fett</strong><br>", DocsMarkdown.Render(DocsVisual.ToMarkdown("<p><b>fett<br></b>weiter</p>")).Html);
        // a double-click selects the word with its space: that emphasis is not inside a word, and stays
        Assert.Equal("Ein _Wort_ und mehr", DocsVisual.ToMarkdown("<p>Ein <em>Wort </em>und mehr</p>"));
        Assert.Equal("Ein _Wort_ und", DocsVisual.ToMarkdown("<p>Ein<em> Wort</em> und</p>"));
        Assert.Equal("Ein _Wort_ und", DocsVisual.ToMarkdown("<p>Ein <i>Wort&nbsp;</i>und</p>"));
    }
}

/// <summary>Deleting, moving and undoing in the 1.6 pass: no page may end up unreachable, doubled or deeper than the docs allow.</summary>
public class DocsTreeEdgeTests : IClassFixture<DocsApp>
{
    private readonly DocsApp _f;
    public DocsTreeEdgeTests(DocsApp f) => _f = f;

    private string Op(string name) => _f.App.Services.GetRequiredService<PluginContributions>().HasOperation("docs." + name) ? "docs." + name : name;

    private async Task<JsonObject> RunAsync(string op, JsonObject args, bool allowInternal = false)
    {
        await _f.InstallAsync();
        using var scope = _f.App.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>().RunOperationAsync(scope.ServiceProvider, Op(op), args, default, allowInternal))!;
    }

    private async Task<JsonObject> UndoAsync(JsonObject answer)
    {
        var undo = Assert.IsType<JsonObject>(answer["undo"]);
        return await RunAsync(undo["name"]!.GetValue<string>(), (JsonObject)undo["args"]!.DeepClone(), allowInternal: true);
    }

    private async Task<JsonObject> UpsertAsync(string path, string title, string body = "")
    {
        var r = await RunAsync("page.upsert", new JsonObject { ["path"] = path, ["title"] = title, ["body"] = body, ["locale"] = "de" });
        Assert.Equal("applied", r["status"]!.GetValue<string>());
        return r;
    }

    private async Task<JsonObject?> PageAsync(string path)
    {
        var read = await RunAsync("page.read", new JsonObject { ["path"] = path, ["locale"] = "de" });
        return read["status"]!.GetValue<string>() == "applied" ? (JsonObject)read["data"]! : null;
    }

    private async Task<List<string>> PathsAsync(string prefix) =>
        ((JsonArray)(await RunAsync("page.list", new JsonObject { ["locale"] = "de" }))["data"]!["pages"]!).OfType<JsonObject>()
            .Select(p => p["path"]!.GetValue<string>()).Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task A_sub_page_that_moves_up_onto_a_taken_slug_gets_a_free_one_and_its_own_back_with_the_undo()
    {
        await UpsertAsync("edgeclash", "Bereich");
        await UpsertAsync("edgeclash/doppelt", "Oben");
        await UpsertAsync("edgeclash/mitte", "Mitte");
        await UpsertAsync("edgeclash/mitte/doppelt", "Unten");

        var deleted = await RunAsync("page.delete", new JsonObject { ["path"] = "edgeclash/mitte", ["locale"] = "de" });
        Assert.Equal("Oben", (await PageAsync("edgeclash/doppelt"))!["title"]!.GetValue<string>());
        Assert.Equal("Unten", (await PageAsync("edgeclash/doppelt-2"))!["title"]!.GetValue<string>());   // reachable, not behind its new sibling

        await UndoAsync(deleted);
        Assert.Equal("Unten", (await PageAsync("edgeclash/mitte/doppelt"))!["title"]!.GetValue<string>());
        Assert.Null(await PageAsync("edgeclash/doppelt-2"));

        // at the top a slug of the docs' own addresses is taken too: a section "suche" would be hidden behind the search
        await UpsertAsync("edgeres", "Bereich");
        await UpsertAsync("edgeres/suche", "Suchen lernen");
        await RunAsync("page.delete", new JsonObject { ["path"] = "edgeres", ["locale"] = "de" });
        Assert.Equal("Suchen lernen", (await PageAsync("suche-2"))!["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await _f.App.Browser().GetAsync("/docs/suche-2")).StatusCode);
    }

    [Fact]
    public async Task Undoing_a_deletion_and_then_the_change_before_it_leaves_one_page()
    {
        await UpsertAsync("edgetwice", "Zweimal", "eins");
        var changed = await UpsertAsync("edgetwice", "Zweimal", "zwei");
        var deleted = await RunAsync("page.delete", new JsonObject { ["path"] = "edgetwice", ["locale"] = "de" });
        await UndoAsync(deleted);                                                                  // back, under a new id
        await UndoAsync(changed);                                                                  // finds it by its place, not by the old id
        Assert.Equal("eins", (await PageAsync("edgetwice"))!["body"]!.GetValue<string>());
        Assert.Equal(new[] { "edgetwice" }, await PathsAsync("edgetwice"));

        var made = await UpsertAsync("edgenew", "Neu");
        await UndoAsync(await RunAsync("page.delete", new JsonObject { ["path"] = "edgenew", ["locale"] = "de" }));
        await UndoAsync(made);                                                                     // the creation's undo still removes it
        Assert.Empty(await PathsAsync("edgenew"));
    }

    [Fact]
    public async Task An_undo_never_overwrites_or_deletes_another_page_that_took_the_place()
    {
        // a change's undo, after the page was deleted outside the journal and a sub-page of the same name moved up into its place
        await UpsertAsync("edgeplace", "Install", "Oben");
        await UpsertAsync("edgeplace/edgeplace", "Install innen", "Innen");
        var changed = await UpsertAsync("edgeplace", "Install", "Oben neu");
        var admin = await _f.AdminAsync();                                                          // deleted in the back office: no undo journal
        var id = (await PageAsync("edgeplace"))!["id"]!.GetValue<long>();
        var list = await admin.GetStringAsync("/admin/p/docs/pages");
        await admin.PostAsync("/admin/p/docs/pages", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(list)!, ["action"] = "delete", ["id"] = id.ToString(), ["lang"] = "de"
        }));
        Assert.Equal("Innen", (await PageAsync("edgeplace"))!["body"]!.GetValue<string>());       // the sub-page moved up into the place
        await UndoAsync(changed);
        Assert.Equal("Innen", (await PageAsync("edgeplace"))!["body"]!.GetValue<string>());       // and keeps its own text

        // a creation's undo, after the page was deleted and another one made under the same path
        var made = await UpsertAsync("edgefresh", "Erst", "eins");
        await RunAsync("page.delete", new JsonObject { ["path"] = "edgefresh", ["locale"] = "de" });
        await UpsertAsync("edgefresh", "Danach", "zwei");
        await UndoAsync(made);
        Assert.Equal("zwei", (await PageAsync("edgefresh"))!["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_branch_moved_in_the_editor_must_still_fit_and_rich_text_becomes_markdown_with_its_structure()
    {
        // a branch of three levels below a page at level four would reach level seven
        await UpsertAsync("edgedeep", "Tief");
        await UpsertAsync("edgedeep/a", "A");
        await UpsertAsync("edgedeep/a/b", "B");
        await UpsertAsync("edgedeep/a/b/c", "C");
        await UpsertAsync("edgebranch", "Ast");
        await UpsertAsync("edgebranch/x", "X");
        await UpsertAsync("edgebranch/x/y", "Y");
        var target = (await PageAsync("edgedeep/a/b/c"))!["id"]!.GetValue<long>();
        var branch = (await PageAsync("edgebranch"))!["id"]!.GetValue<long>();

        var admin = await _f.AdminAsync();
        await admin.PostAsync("/set-language?culture=de", new StringContent(""));
        var form = await admin.GetStringAsync("/admin/p/docs/pages/" + branch);
        var res = await admin.PostAsync("/admin/p/docs/pages/" + branch, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "save", ["title"] = "Ast", ["slug"] = "edgebranch", ["summary"] = "",
            ["body"] = "", ["format"] = "md", ["parent"] = target.ToString(), ["sort"] = "", ["icon"] = "", ["published"] = "on", ["lang"] = "de", ["v"] = ""
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                                          // the form again, with the error
        Assert.Contains("Höchstens 6 Ebenen", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));
        Assert.NotNull(await PageAsync("edgebranch/x/y"));

        // formatted text switched to Markdown keeps headings, links and lists (it became one line of plain text)
        var rich = await RunAsync("page.upsert", new JsonObject
        {
            ["path"] = "edgerich", ["title"] = "Reich", ["format"] = "html", ["locale"] = "de",
            ["body"] = "<h2>Start</h2><p>Siehe <a href=\"https://example.com\">hier</a>.</p><ul><li>eins</li><li>zwei</li></ul>"
        });
        var id = rich["data"]!["id"]!.GetValue<long>();
        form = await admin.GetStringAsync("/admin/p/docs/pages/" + id);
        res = await admin.PostAsync("/admin/p/docs/pages/" + id, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "save", ["title"] = "Reich", ["slug"] = "edgerich", ["summary"] = "",
            ["body_html"] = "<h2>Start</h2><p>Siehe <a href=\"https://example.com\">hier</a>.</p><ul><li>eins</li><li>zwei</li></ul>",
            ["format"] = "md", ["parent"] = "0", ["sort"] = "", ["icon"] = "", ["published"] = "on", ["lang"] = "de", ["v"] = ""
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var md = (await PageAsync("edgerich"))!;
        Assert.Equal("md", md["format"]!.GetValue<string>());
        Assert.Equal("## Start\n\nSiehe [hier](https://example.com).\n\n- eins\n- zwei\n", md["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_made_up_version_is_a_404()
    {
        await UpsertAsync("edgever", "Version");
        var guest = _f.App.Browser();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/docs/v/" + new string('x', 60) + "/edgever")).StatusCode);
    }
}
