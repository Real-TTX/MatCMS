using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The store (plugins/ablage) loaded from its built DLL into the whole application, next to the club plugin (plugins/verein) whose board role it uses
/// through the event <c>member.roles</c> — neither knows the other. Folders made in the back office, members who see only theirs, uploads with versions,
/// downloads that check the rights on every request, the trash, the operations.
/// </summary>
public sealed class AblageApp : IDisposable
{
    public AppFactory App { get; } = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, HttpClient> _clients = new();
    private bool _installed;

    public long Verein, Vorstand, Satzung;

    private static string Fixture(string path) => Path.Combine(AppContext.BaseDirectory, "fixtures", path);

    private static async Task InstallNativeAsync(IServiceProvider sp, string key, string name, string dll)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var env = sp.GetRequiredService<IWebHostEnvironment>();
        var src = StoragePaths.PluginSrc(env, key, "1.0");
        Directory.CreateDirectory(src);
        File.Copy(Fixture(key + "/" + dll), Path.Combine(src, dll), overwrite: true);
        var row = new Models.Plugin
        {
            Key = key, Name = name, Version = "1.0", Kind = PluginKind.Native, Entry = dll, Enabled = true,
            Sha256 = NativePluginHost.HashOf(Path.Combine(src, dll)), Api = typeof(IPlugin).Assembly.GetName().Version!.Major
        };
        db.Plugins.Add(row);
        await db.SaveChangesAsync();
        await sp.GetRequiredService<PluginRunner>().ReloadAsync(row.Id);
        var registry = sp.GetRequiredService<PluginRegistry>();
        Assert.True(registry.IsLoaded(key), key + " did not load: " + string.Join(" | ", registry.Errors.Values));
    }

    /// <summary>Both plugins, three accounts (Karl is the club's treasurer = board, Max an ordinary club member, Gerd has an account but is no club member),
    /// and the folders made through the back office's form.</summary>
    public async Task InstallAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_installed) return;
            using (var scope = App.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!db.SiteSettings.Any(s => s.Key == SettingKeys.AllowNativePlugins)) db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AllowNativePlugins, Value = "1" });
                await db.SaveChangesAsync();
                await InstallNativeAsync(scope.ServiceProvider, "verein", "Verein", "Verein.dll");
                await InstallNativeAsync(scope.ServiceProvider, "ablage", "Ablage", "Ablage.dll");
                var members = scope.ServiceProvider.GetRequiredService<MemberService>();
                foreach (var who in new[] { "karl", "max", "gerd" })
                {
                    var (status, _) = await members.CreateAsync(who + "@ablage.example", "correct horse", char.ToUpperInvariant(who[0]) + who[1..]);
                    Assert.Equal(MemberService.CreateStatus.Created, status);
                }
                var karl = await db.SiteMembers.FirstAsync(m => m.Email == "karl@ablage.example");
                var max = await db.SiteMembers.FirstAsync(m => m.Email == "max@ablage.example");
                // the club's people: Karl is treasurer (a board role in the club's default roles), Max an ordinary member
                db.Database.ExecuteSqlRaw("INSERT INTO p_verein_people (member_id, first, last, email, roles, active, child, note) VALUES ({0}, 'Karl', 'Kasse', 'karl@ablage.example', 'Kassierer/in', 1, 0, '')", karl.Id);
                db.Database.ExecuteSqlRaw("INSERT INTO p_verein_people (member_id, first, last, email, roles, active, child, note) VALUES ({0}, 'Max', 'Muster', 'max@ablage.example', 'Mitglied', 1, 0, '')", max.Id);
            }
            var admin = App.Browser();
            await AppFactory.LoginAsync(admin);
            _clients["admin"] = admin;
            Verein = await NewFolderAsync(admin, "Verein", 0, "roles", "mitglied", "roles", "vorstand");
            Vorstand = await NewFolderAsync(admin, "Vorstand", Verein, "roles", "vorstand", "", "");
            Satzung = await NewFolderAsync(admin, "Satzung", 0, "public", "", "", "");
            _installed = true;
        }
        finally { _gate.Release(); }
    }

    public static async Task<long> NewFolderAsync(HttpClient admin, string name, long parent, string read, string readRoles, string write, string writeRoles)
    {
        var url = "/admin/p/ablage/folders/0?parent=" + parent;
        var page = await admin.GetStringAsync(url);
        var res = await admin.PostAsync("/admin/p/ablage/folders/0", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "save", ["name"] = name, ["parent"] = parent.ToString(),
            ["description"] = "", ["read_mode"] = read, ["read_roles"] = readRoles, ["write_mode"] = write, ["write_roles"] = writeRoles
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var m = Regex.Match(res.Headers.Location!.ToString(), @"/folders/(\d+)");
        Assert.True(m.Success, res.Headers.Location!.ToString());
        return long.Parse(m.Groups[1].Value);
    }

    /// <summary>A signed-in browser per person ("guest" = signed out, "admin" = the back office).</summary>
    public async Task<HttpClient> AsAsync(string who)
    {
        await InstallAsync();
        await _gate.WaitAsync();
        try
        {
            if (_clients.TryGetValue(who, out var known)) return known;
            var c = App.Browser();
            if (who != "guest")
            {
                var page = await c.GetStringAsync("/anmelden");
                var res = await c.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["username"] = who + "@ablage.example", ["password"] = "correct horse", ["__RequestVerificationToken"] = AppFactory.Token(page)!
                }));
                Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            }
            return _clients[who] = c;
        }
        finally { _gate.Release(); }
    }

    public T Db<T>(Func<AppDbContext, T> f)
    {
        using var scope = App.Services.CreateScope();
        return f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public void Dispose() => App.Dispose();
}

public class AblageTests : IClassFixture<AblageApp>
{
    private readonly AblageApp _f;
    public AblageTests(AblageApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static readonly byte[] Pdf1 = Encoding.ASCII.GetBytes("%PDF-1.4\n% first\n%%EOF\n");
    private static readonly byte[] Pdf2 = Encoding.ASCII.GetBytes("%PDF-1.4\n% second version\n%%EOF\n");

    /// <summary>Uploads files the way the member area's form does: token from the page the form is on, multipart to /ablage/hochladen.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(HttpClient c, string formPage, IDictionary<string, string> fields, params (string Name, byte[] Bytes)[] files)
    {
        using var form = new MultipartFormDataContent { { new StringContent(await TokenAsync(c, formPage)), "__RequestVerificationToken" } };
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        foreach (var (name, bytes) in files)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "file", name);
        }
        return await c.PostAsync("/ablage/hochladen", form);
    }

    /// <summary>The token from the page the form is on — or, where that page has no form for this person (no right to write), from the second-factor page, which every
    /// signed-in member gets with its forms: the request must reach the handler to be refused THERE.</summary>
    private static async Task<string> TokenAsync(HttpClient c, string url) =>
        AppFactory.Token(await c.GetStringAsync(url)) ?? AppFactory.Token(await c.GetStringAsync("/anmelden/sicherheit"))!;

    private static async Task<HttpResponseMessage> PostAsync(HttpClient c, string url, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await TokenAsync(c, url);
        return await c.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    private long FileId(string name, long folder) =>
        _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_ablage_files WHERE folder_id = {0} AND name = {1}", folder, name).AsEnumerable().Single());

    [Fact]
    public async Task Every_visitor_sees_only_the_folders_they_may_read()
    {
        var guest = await _f.AsAsync("guest");
        var start = WebUtility.HtmlDecode(await guest.GetStringAsync("/ablage"));
        Assert.Contains("Satzung", start);
        Assert.DoesNotContain($"/ablage/ordner/{_f.Verein}\"", start);
        // a signed-out visitor following a link to a members' folder is asked to sign in, not told it does not exist
        var toMembers = await guest.GetAsync("/ablage/ordner/" + _f.Verein);
        Assert.Equal(HttpStatusCode.Redirect, toMembers.StatusCode);
        Assert.StartsWith("/anmelden?returnUrl=", toMembers.Headers.Location!.ToString());

        var max = await _f.AsAsync("max");
        var verein = WebUtility.HtmlDecode(await max.GetStringAsync("/ablage/ordner/" + _f.Verein));
        Assert.DoesNotContain($"/ablage/ordner/{_f.Vorstand}\"", verein);
        Assert.DoesNotContain("Dateien hochladen", verein);                      // Max reads, the board writes
        Assert.Equal(HttpStatusCode.NotFound, (await max.GetAsync("/ablage/ordner/" + _f.Vorstand)).StatusCode);

        // Gerd has an account but is no club member: the club role "mitglied" comes from the club plugin, so he sees nothing of the club
        var gerd = await _f.AsAsync("gerd");
        Assert.Equal(HttpStatusCode.NotFound, (await gerd.GetAsync("/ablage/ordner/" + _f.Verein)).StatusCode);

        // Karl is the treasurer: the club says "vorstand", the store lets him into the board's folder and lets him write
        var karl = await _f.AsAsync("karl");
        var board = WebUtility.HtmlDecode(await karl.GetStringAsync("/ablage/ordner/" + _f.Vorstand));
        Assert.Contains("Dateien hochladen", board);
    }

    [Fact]
    public async Task The_board_uploads_a_new_version_and_downloads_check_the_rights_every_time()
    {
        var karl = await _f.AsAsync("karl");
        var res = await UploadAsync(karl, "/ablage/ordner/" + _f.Vorstand, new Dictionary<string, string> { ["folder"] = _f.Vorstand.ToString() }, ("Protokoll März.pdf", Pdf1));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("m=uploaded", res.Headers.Location!.ToString());
        var id = FileId("Protokoll März.pdf", _f.Vorstand);

        var dl = await karl.GetAsync($"/ablage/datei/{id}/download");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal("application/pdf", dl.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Pdf1, await dl.Content.ReadAsByteArrayAsync());
        var disposition = string.Join(";", dl.Content.Headers.GetValues("Content-Disposition"));
        Assert.StartsWith("attachment", disposition);
        Assert.Contains("Protokoll%20M%C3%A4rz.pdf", disposition);
        Assert.Contains("no-store", dl.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", dl.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.StartsWith("inline", string.Join(";", (await karl.GetAsync($"/ablage/datei/{id}/download?inline=1")).Content.Headers.GetValues("Content-Disposition")));

        // not the board: no file (and no hint that there is one); signed out: sign in first
        Assert.Equal(HttpStatusCode.NotFound, (await (await _f.AsAsync("max")).GetAsync($"/ablage/datei/{id}/download")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await _f.AsAsync("max")).GetAsync($"/ablage/datei/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await (await _f.AsAsync("guest")).GetAsync($"/ablage/datei/{id}/download")).StatusCode);
        // Max may not write into the board's folder either
        var maxUpload = await UploadAsync(await _f.AsAsync("max"), "/ablage/ordner/" + _f.Verein, new Dictionary<string, string> { ["folder"] = _f.Vorstand.ToString() }, ("x.pdf", Pdf1));
        Assert.Equal(HttpStatusCode.NotFound, maxUpload.StatusCode);

        // the same name again = version 2; version 1 stays and can be fetched
        res = await UploadAsync(karl, "/ablage/ordner/" + _f.Vorstand, new Dictionary<string, string> { ["folder"] = _f.Vorstand.ToString() }, ("protokoll märz.pdf", Pdf2));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("v=1", res.Headers.Location!.ToString());                 // the message says it became a version
        Assert.Equal(id, FileId("Protokoll März.pdf", _f.Vorstand));
        Assert.Equal(Pdf2, await karl.GetByteArrayAsync($"/ablage/datei/{id}/download"));
        Assert.Equal(Pdf1, await karl.GetByteArrayAsync($"/ablage/datei/{id}/download?v=1"));
        var page = WebUtility.HtmlDecode(await karl.GetStringAsync($"/ablage/datei/{id}"));
        Assert.Contains("v2", page);
        Assert.Contains("<iframe", page);
        Assert.Contains("data-confirm=", page);
        Assert.Contains("showModal", page);                                    // the public site asks with its own dialog

        // restoring version 1 makes it version 3 — nothing is overwritten
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(karl, $"/ablage/datei/{id}", new() { ["action"] = "restoreVersion", ["v"] = "1" })).StatusCode);
        Assert.Equal(Pdf1, await karl.GetByteArrayAsync($"/ablage/datei/{id}/download"));
        Assert.Equal(Pdf2, await karl.GetByteArrayAsync($"/ablage/datei/{id}/download?v=2"));
        Assert.Contains("v3", WebUtility.HtmlDecode(await karl.GetStringAsync($"/ablage/datei/{id}")));
    }

    [Fact]
    public async Task What_is_no_document_is_refused_and_nothing_is_left_behind()
    {
        var karl = await _f.AsAsync("karl");
        var before = _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM p_ablage_files").AsEnumerable().Single());
        var res = await UploadAsync(karl, "/ablage/ordner/" + _f.Vorstand, new Dictionary<string, string> { ["folder"] = _f.Vorstand.ToString() },
            ("rechnung.pdf", Encoding.ASCII.GetBytes("<html><script>alert(1)</script>")), ("seite.html", Encoding.ASCII.GetBytes("<p>x</p>")), ("logo.svg", Encoding.ASCII.GetBytes("<svg/>")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        var text = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("rechnung.pdf", text);
        Assert.Contains("seite.html", text);
        Assert.DoesNotContain("<script>alert", await res.Content.ReadAsStringAsync());
        Assert.Equal(before, _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM p_ablage_files").AsEnumerable().Single()));
        // only versions that exist are on disk: every stored file has its row
        var stored = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT store AS Value FROM p_ablage_versions").ToList());
        var root = StoragePaths.PluginFilesDir(_f.App.Services.GetRequiredService<IWebHostEnvironment>(), "ablage");
        if (Directory.Exists(root))
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                Assert.Contains(Path.GetRelativePath(root, path).Replace('\\', '/'), stored);
    }

    [Fact]
    public async Task The_trash_hides_and_gives_back()
    {
        var karl = await _f.AsAsync("karl");
        await UploadAsync(karl, "/ablage/ordner/" + _f.Verein, new Dictionary<string, string> { ["folder"] = _f.Verein.ToString() }, ("Rundschreiben.pdf", Pdf1));
        var id = FileId("Rundschreiben.pdf", _f.Verein);
        var max = await _f.AsAsync("max");
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"/ablage/datei/{id}/download")).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(karl, $"/ablage/datei/{id}", new() { ["action"] = "trash" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await max.GetAsync($"/ablage/datei/{id}/download")).StatusCode);
        var trash = WebUtility.HtmlDecode(await karl.GetStringAsync("/ablage/papierkorb"));
        Assert.Contains("Rundschreiben.pdf", trash);
        // Max cannot write in "Verein": his trash does not show it, and he cannot take it back
        Assert.DoesNotContain("Rundschreiben.pdf", WebUtility.HtmlDecode(await max.GetStringAsync("/ablage/papierkorb")));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(max, "/ablage/papierkorb", new() { ["action"] = "restoreFile", ["id"] = id.ToString() })).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(karl, "/ablage/papierkorb", new() { ["action"] = "restoreFile", ["id"] = id.ToString() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"/ablage/datei/{id}/download")).StatusCode);

        // the log knows who did what
        var log = WebUtility.HtmlDecode(await (await _f.AsAsync("admin")).GetStringAsync("/admin/p/ablage/log"));
        Assert.Contains("Rundschreiben.pdf", log);
        Assert.Contains("Karl", log);
    }

    [Fact]
    public async Task The_back_office_uploads_into_a_public_folder_and_everybody_gets_it()
    {
        var admin = await _f.AsAsync("admin");
        var page = await admin.GetStringAsync("/admin/p/ablage/folders/" + _f.Satzung);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(AppFactory.Token(page)!), "__RequestVerificationToken" }, { new StringContent("upload"), "action" }
        };
        var part = new ByteArrayContent(Pdf1);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(part, "file", "Satzung 2026.pdf");
        var res = await admin.PostAsync("/admin/p/ablage/folders/" + _f.Satzung, form);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var id = FileId("Satzung 2026.pdf", _f.Satzung);
        var guest = await _f.AsAsync("guest");
        Assert.Equal(Pdf1, await guest.GetByteArrayAsync($"/ablage/datei/{id}/download"));
        Assert.Contains("Satzung 2026.pdf", WebUtility.HtmlDecode(await guest.GetStringAsync("/ablage/suche?q=satzung")));
        // the board's files are not found by a search of somebody who may not read them
        Assert.DoesNotContain("Protokoll", WebUtility.HtmlDecode(await guest.GetStringAsync("/ablage/suche?q=protokoll")).Replace("Protokoll, 2026", ""));
        // the back office's own pages
        Assert.Contains("Satzung 2026.pdf", WebUtility.HtmlDecode(await admin.GetStringAsync("/admin/p/ablage/folders/" + _f.Satzung)));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/p/ablage/files/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/p/ablage/folders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/p/ablage/trash")).StatusCode);
        Assert.Equal(Pdf1, await admin.GetByteArrayAsync($"/admin/p/ablage/files/{id}/download"));
    }

    [Fact]
    public async Task The_admin_pages_speak_English_too()
    {
        await _f.InstallAsync();
        var c = _f.App.Browser();
        await AppFactory.LoginAsync(c);
        await c.PostAsync("/set-language?culture=en", new StringContent(""));
        var en = WebUtility.HtmlDecode(await c.GetStringAsync("/admin/p/ablage/folders/" + _f.Vorstand));
        Assert.Contains("Who may read?", en);
        Assert.DoesNotContain("ablage.", en.Replace("/ablage", "").Replace("ablage.example", ""));
        await c.PostAsync("/set-language?culture=de", new StringContent(""));
        Assert.Contains("Wer darf lesen?", WebUtility.HtmlDecode(await c.GetStringAsync("/admin/p/ablage/folders/" + _f.Vorstand)));
    }

    [Fact]
    public async Task An_erased_account_leaves_its_name_nowhere()
    {
        await _f.InstallAsync();
        using (var scope = _f.App.Services.CreateScope())
        {
            var members = scope.ServiceProvider.GetRequiredService<MemberService>();
            var (_, m) = await members.CreateAsync("tina@ablage.example", "correct horse", "Tina Temp");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.ExecuteSqlRaw("INSERT INTO p_verein_people (member_id, first, last, email, roles, active, child, note) VALUES ({0}, 'Tina', 'Temp', 'tina@ablage.example', 'Schriftführer/in', 1, 0, '')", m!.Id);
        }
        var tina = _f.App.Browser();
        var signIn = await tina.GetStringAsync("/anmelden");
        await tina.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "tina@ablage.example", ["password"] = "correct horse", ["__RequestVerificationToken"] = AppFactory.Token(signIn)!
        }));
        var res = await UploadAsync(tina, "/ablage/ordner/" + _f.Vorstand, new Dictionary<string, string> { ["folder"] = _f.Vorstand.ToString() }, ("Tinas Notiz.pdf", Pdf1));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        using (var scope = _f.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var id = (await db.SiteMembers.FirstAsync(x => x.Email == "tina@ablage.example")).Id;
            Assert.True(await scope.ServiceProvider.GetRequiredService<MemberService>().DeleteAsync(id));
        }
        var names = _f.Db(db => db.Database.SqlQueryRaw<string>(
            "SELECT by_name AS Value FROM p_ablage_activity UNION ALL SELECT created_name FROM p_ablage_files UNION ALL SELECT updated_name FROM p_ablage_files UNION ALL SELECT created_name FROM p_ablage_versions").ToList());
        Assert.DoesNotContain(names, n => n is not null && n.Contains("Tina"));
        Assert.True(FileId("Tinas Notiz.pdf", _f.Vorstand) > 0);   // the file stays: it is the club's
    }
}

/// <summary>The store's operations for the AI assistant, the cloud and MCP: declared with their flags, folders and files go create → change → undo, files never reach the assistant.</summary>
public class AblageOpsTests : IClassFixture<AblageApp>
{
    private readonly AblageApp _f;
    public AblageOpsTests(AblageApp f) => _f = f;

    private async Task<JsonObject> RunAsync(string op, JsonObject args, bool allowInternal = false)
    {
        await _f.InstallAsync();
        using var scope = _f.App.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
            .RunOperationAsync(scope.ServiceProvider, "ablage." + op, args, default, allowInternal))!;
    }

    private async Task<JsonObject> UndoAsync(JsonObject answer)
    {
        var undo = (JsonObject)answer["undo"]!;
        return await RunAsync(undo["name"]!.GetValue<string>().Replace("ablage.", ""), (JsonObject)undo["args"]!.DeepClone(), allowInternal: true);
    }

    private static string Status(JsonObject a) => a["status"]!.GetValue<string>();

    [Fact]
    public async Task Folders_are_for_the_assistant_files_are_personal_data()
    {
        await _f.InstallAsync();
        var ops = _f.App.Services.GetRequiredService<PluginContributions>();
        var assistant = ops.AssistantOperations.Where(o => o.Owner == "ablage").Select(o => o.Name).ToHashSet();
        Assert.Contains("folder.list", assistant);
        Assert.Contains("folder.create", assistant);
        Assert.DoesNotContain("file.list", assistant);
        Assert.DoesNotContain("file.read", assistant);
        Assert.DoesNotContain("activity.list", assistant);
        Assert.DoesNotContain("folder.restore", assistant);
        var catalog = ops.Catalog().Where(o => o.Plugin == "ablage").ToDictionary(o => o.Name);
        Assert.True(catalog["ablage.file.read"].PersonalData);
        Assert.False(catalog["ablage.folder.list"].Writes);
        Assert.False(catalog.ContainsKey("ablage.file.remove"));
    }

    [Fact]
    public async Task A_folder_goes_create_change_undo()
    {
        var created = await RunAsync("folder.create", new JsonObject { ["name"] = "Kasse", ["parent"] = _f.Vorstand, ["write_mode"] = "roles", ["write_roles"] = "Kassierer/in" });
        Assert.Equal("applied", Status(created));
        var id = created["data"]!["id"]!.GetValue<long>();
        Assert.Equal("skipped-exists", Status(await RunAsync("folder.create", new JsonObject { ["name"] = "kasse", ["parent"] = _f.Vorstand })));
        Assert.Equal("failed", Status(await RunAsync("folder.update", new JsonObject { ["id"] = id, ["read_mode"] = "alle" })));
        Assert.Equal("failed", Status(await RunAsync("folder.update", new JsonObject { ["id"] = _f.Verein, ["parent"] = id })));   // a loop

        var changed = await RunAsync("folder.update", new JsonObject { ["id"] = id, ["name"] = "Kasse 2026", ["read_mode"] = "public" });
        Assert.Equal("applied", Status(changed));
        var list = (JsonArray)(await RunAsync("folder.list", new JsonObject()))["data"]!["folders"]!;
        var row = list.Single(f => f!["id"]!.GetValue<long>() == id)!;
        Assert.Equal("Kasse 2026", row["name"]!.GetValue<string>());
        Assert.Equal("public", row["read"]!["mode"]!.GetValue<string>());
        Assert.Equal("roles", row["write"]!["mode"]!.GetValue<string>());

        Assert.Equal("applied", Status(await UndoAsync(changed)));
        row = ((JsonArray)(await RunAsync("folder.list", new JsonObject()))["data"]!["folders"]!).Single(f => f!["id"]!.GetValue<long>() == id)!;
        Assert.Equal("Kasse", row["name"]!.GetValue<string>());
        Assert.Equal("", row["read_mode"]!.GetValue<string>());
        Assert.Equal("applied", Status(await UndoAsync(created)));
        Assert.DoesNotContain((JsonArray)(await RunAsync("folder.list", new JsonObject()))["data"]!["folders"]!, f => f!["id"]!.GetValue<long>() == id);
    }

    [Fact]
    public async Task A_file_goes_create_read_change_trash_undo()
    {
        var content = Convert.ToBase64String(Encoding.UTF8.GetBytes("# Notizen\n\nTagesordnung"));
        var created = await RunAsync("file.create", new JsonObject { ["folder"] = _f.Verein, ["name"] = "Notizen.md", ["content_base64"] = content, ["tags"] = "Sitzung" });
        Assert.Equal("applied", Status(created));
        var id = created["data"]!["id"]!.GetValue<long>();
        Assert.Equal("failed", Status(await RunAsync("file.create", new JsonObject { ["folder"] = _f.Verein, ["name"] = "x.exe", ["content_base64"] = content })));
        Assert.Equal("failed", Status(await RunAsync("file.create", new JsonObject { ["folder"] = _f.Verein, ["name"] = "x.pdf", ["content_base64"] = content })));

        var read = (JsonObject)(await RunAsync("file.read", new JsonObject { ["id"] = id }))["data"]!;
        Assert.Equal("Sitzung", read["tags"]!.GetValue<string>());
        Assert.Single((JsonArray)read["versions"]!);

        var changed = await RunAsync("file.update", new JsonObject { ["id"] = id, ["name"] = "Sitzungsnotizen.txt", ["folder"] = _f.Vorstand });
        Assert.Equal("applied", Status(changed));
        read = (JsonObject)(await RunAsync("file.read", new JsonObject { ["id"] = id }))["data"]!;
        Assert.Equal("Sitzungsnotizen.md", read["name"]!.GetValue<string>());     // the extension stays
        Assert.Equal(_f.Vorstand, read["folder"]!.GetValue<long>());
        Assert.Equal("applied", Status(await UndoAsync(changed)));

        var trashed = await RunAsync("file.delete", new JsonObject { ["id"] = id });
        Assert.True(((JsonObject)(await RunAsync("file.read", new JsonObject { ["id"] = id }))["data"]!)["trashed"]!.GetValue<bool>());
        Assert.Equal("applied", Status(await UndoAsync(trashed)));
        read = (JsonObject)(await RunAsync("file.read", new JsonObject { ["id"] = id }))["data"]!;
        Assert.False(read["trashed"]!.GetValue<bool>());
        Assert.Equal("Notizen.md", read["name"]!.GetValue<string>());
        Assert.Equal(_f.Verein, read["folder"]!.GetValue<long>());

        var found = (JsonArray)(await RunAsync("file.list", new JsonObject { ["tag"] = "sitzung" }))["data"]!["files"]!;
        Assert.Contains(found, f => f!["id"]!.GetValue<long>() == id);
        Assert.NotEmpty((JsonArray)(await RunAsync("activity.list", new JsonObject { ["file"] = id }))["data"]!["activity"]!);

        Assert.Equal("applied", Status(await UndoAsync(created)));
        Assert.Equal("failed", Status(await RunAsync("file.read", new JsonObject { ["id"] = id })));
    }
}
