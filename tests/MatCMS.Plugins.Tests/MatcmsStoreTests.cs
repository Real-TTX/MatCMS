using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using MatCMS.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The whole application with the MatCMS Store server (plugins/matcms-store) loaded as a native plugin, and a signing key for the tests.</summary>
public sealed class StoreServerApp : IDisposable
{
    public AppFactory App { get; } = new();
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string KeyId { get; }
    public string PublicKey { get; }
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _installed;

    public StoreServerApp()
    {
        var spki = Key.ExportSubjectPublicKeyInfo();
        KeyId = StoreSignature.KeyId(spki);
        PublicKey = Convert.ToBase64String(spki);
    }

    public IReadOnlyDictionary<string, string> Keys => new Dictionary<string, string> { [KeyId] = PublicKey };

    public async Task InstallAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_installed) return;
            using var scope = App.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!db.SiteSettings.Any(s => s.Key == SettingKeys.AllowNativePlugins)) db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AllowNativePlugins, Value = "1" });
            var env = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
            var src = StoragePaths.PluginSrc(env, "matcms-store", "0.1");
            Directory.CreateDirectory(src);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "matcms-store", "MatcmsStore.dll"), Path.Combine(src, "MatcmsStore.dll"), overwrite: true);
            var row = new Models.Plugin
            {
                Key = "matcms-store", Name = "MatCMS Store", Version = "0.1", Kind = PluginKind.Native, Entry = "MatcmsStore.dll", Enabled = true,
                Sha256 = NativePluginHost.HashOf(Path.Combine(src, "MatcmsStore.dll")), Api = typeof(IPlugin).Assembly.GetName().Version!.Major,
                // the test key instead of the real store key; no 2FA for the test publishers; no mail address
                ConfigJson = new JsonObject { ["requireTwoFactor"] = "false", ["signingKeys"] = KeyId + "=" + PublicKey, ["notifyEmail"] = "" }.ToJsonString()
            };
            db.Plugins.Add(row);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<PluginRunner>().ReloadAsync(row.Id);
            var registry = scope.ServiceProvider.GetRequiredService<PluginRegistry>();
            Assert.True(registry.IsLoaded("matcms-store"), "store did not load: " + string.Join(" | ", registry.Errors.Values));
            _installed = true;
        }
        finally { _gate.Release(); }
    }

    private HttpClient? _admin;

    /// <summary>One signed-in operator for every test of the class: each sign-in counts against the site's login limit for the address.
    /// </summary>
    public async Task<HttpClient> AdminAsync()
    {
        if (_admin is not null) return _admin;
        var admin = App.Browser();
        await AppFactory.LoginAsync(admin);
        return _admin = admin;
    }

    public void Dispose() { Key.Dispose(); App.Dispose(); }
}

public class MatcmsStoreTests : IClassFixture<StoreServerApp>
{
    private readonly StoreServerApp _s;
    public MatcmsStoreTests(StoreServerApp s) { _s = s; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }   // one address for every test of the class

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>A script package as MatCMS exports one: a zip with plugin.json.</summary>
    private static byte[] Package(string key, string version, string name = "Hallo")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("plugin.json").Open(), Encoding.UTF8);
            w.Write(new JsonObject { ["Format"] = 1, ["Key"] = key, ["Name"] = name, ["Version"] = version, ["Description"] = "Sagt Hallo.", ["Code"] = "// hallo" }.ToJsonString());
        }
        return ms.ToArray();
    }

    private static async Task<string> TokenOf(HttpClient c, string url) => AppFactory.Token(await c.GetStringAsync(url)) ?? throw new InvalidOperationException("no token on " + url);

    /// <summary>A visitor registers as a publisher through the store's own page and is signed in afterwards.</summary>
    private static async Task<HttpClient> PublisherAsync(StoreServerApp s, string name, string email)
    {
        var c = s.App.Browser();
        var res = await c.PostAsync("/store/registrieren", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = name, ["email"] = email, ["password"] = "correct horse battery", ["password2"] = "correct horse battery", ["terms"] = "1",
            ["__RequestVerificationToken"] = await TokenOf(c, "/store/registrieren")
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/store/konto?ok=welcome", res.Headers.Location?.OriginalString);
        return c;
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient c, byte[] package, string notes = "Erste Fassung.", bool picture = false)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(await TokenOf(c, "/store/konto/hochladen")), "__RequestVerificationToken" },
            { new ByteArrayContent(package), "package", "plugin.zip" },
            { new StringContent(notes), "notes" },
            { new StringContent("Ein Gruß auf jeder Seite."), "summary" },
            { new StringContent("Sagt Hallo.\n\nUnd sonst nichts."), "description" },
            { new StringContent("Demo, Gruß"), "tags" }
        };
        if (picture) form.Add(new ByteArrayContent(Png), "pictures", "shot.png");
        return await c.PostAsync("/store/konto/hochladen", form);
    }

    private static async Task<string> ErrorOfAsync(HttpResponseMessage r)
    {
        var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        var m = Regex.Match(html, "mst-notice mst-err\">([^<]*)");
        return m.Success ? m.Groups[1].Value : ((int)r.StatusCode) + " " + html[..Math.Min(html.Length, 300)];
    }

    private async Task<HttpResponseMessage> DecideAsync(HttpClient admin, long versionId, string action, string signature = "", string reason = "")
    {
        var url = "/admin/p/matcms-store/review/" + versionId;
        return await admin.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["action"] = action, ["signature"] = signature, ["reason"] = reason, ["__RequestVerificationToken"] = await TokenOf(admin, url)
        }));
    }

    private static long VersionIdIn(string reviewPage, string name) =>
        long.Parse(Regex.Match(reviewPage, "href=\"/admin/p/matcms-store/review/(\\d+)\"[^>]*>" + Regex.Escape(name)).Groups[1].Value);

    [Fact]
    public async Task A_publisher_uploads_and_the_version_is_public_only_after_the_operator_approved_it_with_a_valid_signature()
    {
        await _s.InstallAsync();
        var guest = _s.App.Browser();
        Assert.DoesNotContain("acme-hello", await guest.GetStringAsync("/store"));                 // (other tests of this class may have published a template)

        var pub = await PublisherAsync(_s, "Acme Plugins", "acme@store.example");
        Assert.Contains("Acme Plugins", await pub.GetStringAsync("/store/konto"));

        var package = Package("acme-hello", "1.0");
        var sha = StoreSignature.Sha256Hex(package);
        var up = await UploadAsync(pub, package, picture: true);
        Assert.True(up.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(up));
        Assert.Equal("/store/konto/eintrag/acme-hello?ok=submitted", up.Headers.Location?.OriginalString);
        var own = await pub.GetStringAsync("/store/konto/eintrag/acme-hello");
        Assert.Contains("in Prüfung", WebUtility.HtmlDecode(own));

        // nothing is public before the review
        Assert.DoesNotContain("acme-hello", await guest.GetStringAsync("/store"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/acme-hello")).StatusCode);
        Assert.DoesNotContain(JsonNode.Parse(await guest.GetStringAsync("/store/api/catalog"))!["plugins"]!.AsArray(), p => (string?)p!["key"] == "acme-hello");

        var admin = await _s.AdminAsync();
        var queue = await admin.GetStringAsync("/admin/p/matcms-store/review");
        var vid = VersionIdIn(queue, "Hallo 1.0");
        var review = await admin.GetStringAsync("/admin/p/matcms-store/review/" + vid);
        Assert.Contains("sign script acme-hello 1.0 " + sha, review);                       // the command for the operator's machine

        // a signature that is not for exactly this package is refused
        var wrong = StoreSignature.Sign(StoreSignature.Text("script", "acme-hello", "1.1", sha), _s.Key);
        var refused = await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + wrong);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Matches("passt nicht|does not match", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));

        // signed with the SHARED code (what sites and clouds check), accepted by the plugin's own copy
        var sig = StoreSignature.Sign(StoreSignature.Text("script", "acme-hello", "1.0", sha), _s.Key);
        var ok = await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig);
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);

        // public now: the catalogue, the page, the package, the picture
        var store = await guest.GetStringAsync("/store");
        Assert.Contains("Hallo", store);
        Assert.Contains("Acme Plugins", store);
        Assert.DoesNotMatch(new Regex("store\\.[a-z]+\\.[a-z]"), store);                     // no raw text keys
        var page = await guest.GetStringAsync("/store/acme-hello");
        Assert.Contains("Und sonst nichts.", WebUtility.HtmlDecode(page));
        Assert.Contains("data-lightbox", page);

        var catalog = JsonNode.Parse(await guest.GetStringAsync("/store/api/catalog"))!;
        var entry = catalog["plugins"]!.AsArray().OfType<JsonObject>().Single(p => (string?)p["key"] == "acme-hello");
        Assert.Equal(("acme-hello", "1.0", "script", sha, _s.KeyId, sig), ((string?)entry["key"], (string?)entry["version"], (string?)entry["kind"],
            (string?)entry["sha256"], (string?)entry["keyId"], (string?)entry["signature"]));
        Assert.Equal("Acme Plugins", (string?)entry["publisher"]);
        var bundle = await guest.GetByteArrayAsync((string)entry["download"]!);
        Assert.Equal(package, bundle);
        Assert.Equal(package, await guest.GetByteArrayAsync((string)entry["download"]!));          // the same address again the same day: counted once
        Assert.True(StoreSignature.VerifyPackage(bundle, "script", "acme-hello", "1.0", sha, sig, _s.KeyId, _s.Keys));   // what a site will check
        var pic = await guest.GetAsync((string)entry["images"]![0]!["url"]!);
        Assert.Equal("image/png", pic.Content.Headers.ContentType?.MediaType);

        var item = JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/acme-hello"))!;
        Assert.Equal(1, (int)item["downloads"]!);
        Assert.Single(item["versions"]!.AsArray());
    }

    private static async Task<HttpResponseMessage> UploadJsonAsync(HttpClient c, byte[] json, string version)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(await TokenOf(c, "/store/konto/hochladen")), "__RequestVerificationToken" },
            { new ByteArrayContent(json), "package", "template.json" },
            { new StringContent(version), "version" },
            { new StringContent("Ein frisches Design."), "summary" }
        };
        return await c.PostAsync("/store/konto/hochladen", form);
    }

    [Fact]
    public async Task Templates_and_components_are_json_files_signed_like_plugins_and_listed_in_their_own_arrays()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Design Studio", "design@store.example");
        var template = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["Name"] = "Grüne Wiese 2", ["AccentColor"] = "#22aa77", ["HeadingFont"] = "Inter", ["LayoutHtml"] = "<main>{{content}}</main>", ["CustomJs"] = ""
        }.ToJsonString());
        var key = StoreItemPackage.Key("Grüne Wiese 2");                                   // the SHARED rule, what sites and clouds check
        Assert.Equal("gruene-wiese-2", key);

        Assert.Contains("Version", await ErrorOfAsync(await UploadJsonAsync(pub, template, "")));   // a JSON file names no version itself
        var up = await UploadJsonAsync(pub, template, "1.0");
        Assert.True(up.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(up));
        Assert.Equal("/store/konto/eintrag/" + key + "?ok=submitted", up.Headers.Location?.OriginalString);
        // the key is a template's now: a plugin under it is refused
        Assert.Matches("andere|another", await ErrorOfAsync(await UploadAsync(pub, Package(key, "2.0"))));

        var admin = await _s.AdminAsync();
        var vid = VersionIdIn(await admin.GetStringAsync("/admin/p/matcms-store/review"), "Grüne Wiese 2 1.0");
        var sha = StoreSignature.Sha256Hex(template);
        Assert.Contains("sign template " + key + " 1.0 " + sha, await admin.GetStringAsync("/admin/p/matcms-store/review/" + vid));
        var sig = StoreSignature.Sign(StoreSignature.Text("template", key, "1.0", sha), _s.Key);
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig)).StatusCode);

        var guest = _s.App.Browser();
        var catalog = JsonNode.Parse(await guest.GetStringAsync("/store/api/catalog"))!;
        Assert.DoesNotContain(catalog["plugins"]!.AsArray(), p => (string?)p!["key"] == key);
        var entry = catalog["templates"]!.AsArray().OfType<JsonObject>().Single(t => (string?)t["key"] == key);
        Assert.Equal(("template", "#22aa77", "/store/api/items/" + key + "/1.0/package"), ((string?)entry["kind"], (string?)entry["accentColor"], (string?)entry["download"]));
        var file = await guest.GetByteArrayAsync((string)entry["download"]!);
        Assert.Equal(template, file);
        Assert.True(StoreSignature.VerifyPackage(file, "template", key, "1.0", sha, (string?)entry["signature"], _s.KeyId, _s.Keys));
        Assert.Contains("Grüne Wiese 2", WebUtility.HtmlDecode(await guest.GetStringAsync("/store?art=template")));
        Assert.DoesNotContain("Grüne Wiese 2", WebUtility.HtmlDecode(await guest.GetStringAsync("/store?art=component")));
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient c, string page, string url, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await TokenOf(c, page);
        return await c.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    [Fact]
    public async Task Accounts_review_published_entries_the_publisher_answers_anybody_reports_and_the_operator_hides()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Review Labs", "labs@store.example");
        var package = Package("labs-rated", "1.0", "Bewertbar");
        Assert.Equal(HttpStatusCode.Redirect, (await UploadAsync(pub, package)).StatusCode);
        var admin = await _s.AdminAsync();
        var vid = VersionIdIn(await admin.GetStringAsync("/admin/p/matcms-store/review"), "Bewertbar 1.0");
        var sig = StoreSignature.Sign(StoreSignature.Text("script", "labs-rated", "1.0", StoreSignature.Sha256Hex(package)), _s.Key);
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig)).StatusCode);

        // a guest is asked to sign in; the publisher cannot rate the own entry
        var guest = _s.App.Browser();
        Assert.Contains("/anmelden?returnUrl=", await guest.GetStringAsync("/store/labs-rated"));
        // (the publisher sees no form on the own entry; the token comes from another page of the same session)
        var own = await PostFormAsync(pub, "/store/konto/hochladen", "/store/labs-rated/bewerten", new() { ["stars"] = "5", ["name"] = "Ich", ["action"] = "save" });
        Assert.Contains("rev=own", own.Headers.Location?.OriginalString);

        // another account rates (and changes its mind — one review per account)
        var fan = await PublisherAsync(_s, "Fan Account", "fan@store.example");
        Assert.Contains("rev=invalid", (await PostFormAsync(fan, "/store/labs-rated", "/store/labs-rated/bewerten", new() { ["stars"] = "9", ["name"] = "Fan", ["action"] = "save" })).Headers.Location?.OriginalString);
        await PostFormAsync(fan, "/store/labs-rated", "/store/labs-rated/bewerten", new() { ["stars"] = "2", ["name"] = "Fan", ["text"] = "<b>geht so</b>", ["action"] = "save" });
        await PostFormAsync(fan, "/store/labs-rated", "/store/labs-rated/bewerten", new() { ["stars"] = "4", ["name"] = "Fan", ["text"] = "<b>doch gut</b>", ["action"] = "save" });
        var page = await guest.GetStringAsync("/store/labs-rated");
        Assert.Contains("&lt;b&gt;doch gut&lt;/b&gt;", page);                                                   // text, never markup
        Assert.DoesNotContain("geht so", page);
        var item = JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/labs-rated"))!;
        Assert.Equal((4.0, 1), ((double)item["rating"]!["average"]!, (int)item["rating"]!["count"]!));

        // the publisher answers from the account page
        var account = await pub.GetStringAsync("/store/konto/eintrag/labs-rated");
        var reviewId = Regex.Match(account, "name=\"id\" value=\"(\\d+)\"><label for=\"st-ans-").Groups[1].Value;
        Assert.NotEmpty(reviewId);
        await PostFormAsync(pub, "/store/konto/eintrag/labs-rated", "/store/konto/eintrag/labs-rated", new() { ["action"] = "answer", ["id"] = reviewId, ["answer"] = "Danke!" });
        Assert.Contains("Danke!", await guest.GetStringAsync("/store/labs-rated"));

        // a visitor reports it, the operator sees it in the badge and hides it
        Assert.Contains("rev=reported", (await PostFormAsync(guest, "/store/labs-rated", "/store/labs-rated/melden", new() { ["id"] = reviewId })).Headers.Location?.OriginalString);
        var list = await admin.GetStringAsync("/admin/p/matcms-store/reviews");
        Assert.Contains("doch gut", WebUtility.HtmlDecode(list));
        await admin.PostAsync("/admin/p/matcms-store/reviews", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["action"] = "hide", ["id"] = reviewId, ["__RequestVerificationToken"] = AppFactory.Token(list)! }));
        Assert.DoesNotContain("doch gut", await guest.GetStringAsync("/store/labs-rated"));
        Assert.Equal(0, (int)JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/labs-rated"))!["rating"]!["count"]!);
    }

    [Fact]
    public async Task An_entry_has_english_texts_shown_on_the_english_store_and_carried_in_the_catalogue()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Lingua", "lingua@store.example");
        var package = Package("lingua-hello", "1.0", "Grüßer");
        Assert.Equal(HttpStatusCode.Redirect, (await UploadAsync(pub, package)).StatusCode);
        var save = await PostFormAsync(pub, "/store/konto/eintrag/lingua-hello", "/store/konto/eintrag/lingua-hello", new()
        {
            ["action"] = "save", ["name"] = "Grüßer", ["summary"] = "Ein Gruß auf jeder Seite.", ["description"] = "Sagt Hallo.",
            ["name_en"] = "Greeter", ["summary_en"] = "A greeting on every page.", ["description_en"] = ""   // an empty field falls back to German
        });
        Assert.Equal("/store/konto/eintrag/lingua-hello?ok=saved", save.Headers.Location?.OriginalString);
        Assert.Contains("value=\"Greeter\"", await pub.GetStringAsync("/store/konto/eintrag/lingua-hello"));
        var admin = await _s.AdminAsync();
        var vid = VersionIdIn(await admin.GetStringAsync("/admin/p/matcms-store/review"), "Grüßer 1.0");
        var sig = StoreSignature.Sign(StoreSignature.Text("script", "lingua-hello", "1.0", StoreSignature.Sha256Hex(package)), _s.Key);
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig)).StatusCode);

        var guest = _s.App.Browser();
        var de = WebUtility.HtmlDecode(await guest.GetStringAsync("/store"));
        Assert.Contains("Grüßer", de);
        Assert.DoesNotContain("Greeter", de);
        var en = WebUtility.HtmlDecode(await guest.GetStringAsync("/en/store"));
        Assert.Contains("Greeter", en);
        Assert.Contains("A greeting on every page.", en);
        Assert.Contains("Plugins for MatCMS – reviewed and signed.", en);           // the unchanged default introduction follows the language
        Assert.DoesNotContain("geprüft und signiert", en);
        Assert.Contains("Plugins für MatCMS – geprüft und signiert.", de);
        Assert.Contains("href=\"/en/store/lingua-hello\"", en);                       // the visitor stays in English
        Assert.DoesNotContain("href=\"/en/store/api/", en);                          // packages and pictures keep one address
        var page = WebUtility.HtmlDecode(await guest.GetStringAsync("/en/store/lingua-hello"));
        Assert.Contains("<h1>Greeter</h1>", page);
        Assert.Contains("Sagt Hallo.", page);                                        // no English description: the German one
        Assert.Contains("Grüßer", WebUtility.HtmlDecode(await guest.GetStringAsync("/store?q=greeting")));    // found by its English words too

        var entry = JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/lingua-hello"))!;
        Assert.Equal("Grüßer", (string?)entry["name"]);                               // the catalogue keeps German as the base …
        Assert.Equal(("Greeter", "A greeting on every page.", ""), ((string?)entry["translations"]!["en"]!["name"],
            (string?)entry["translations"]!["en"]!["summary"], (string?)entry["translations"]!["en"]!["description"]));   // … and carries English beside it
    }

    [Fact]
    public async Task A_key_belongs_to_its_publisher_versions_only_go_up_and_reserved_keys_need_a_verified_publisher()
    {
        await _s.InstallAsync();
        var first = await PublisherAsync(_s, "Erster", "first@store.example");
        var firstUp = await UploadAsync(first, Package("shared-key", "2.0"));
        Assert.True(firstUp.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(firstUp));

        var second = await PublisherAsync(_s, "Zweiter", "second@store.example");
        var taken = await UploadAsync(second, Package("shared-key", "3.0"));
        Assert.Equal(422, (int)taken.StatusCode);
        Assert.Contains("gehört schon einem anderen Herausgeber", WebUtility.HtmlDecode(await taken.Content.ReadAsStringAsync()));

        var lower = await UploadAsync(first, Package("shared-key", "1.9"));
        Assert.Contains("muss höher sein", WebUtility.HtmlDecode(await lower.Content.ReadAsStringAsync()));
        var higher = await UploadAsync(first, Package("shared-key", "2.10"));                                       // 2.10 is higher than 2.0
        Assert.True(higher.StatusCode == HttpStatusCode.Redirect, Regex.Match(WebUtility.HtmlDecode(await higher.Content.ReadAsStringAsync()), "mst-notice mst-err\">([^<]*)").Groups[1].Value);

        var reserved = await UploadAsync(second, Package("forum", "9.0"));
        Assert.Contains("reserviert", WebUtility.HtmlDecode(await reserved.Content.ReadAsStringAsync()));
        var notZip = await UploadAsync(second, "not a zip"u8.ToArray());
        Assert.Contains("kein lesbares ZIP", WebUtility.HtmlDecode(await notZip.Content.ReadAsStringAsync()));

        // a visitor without an account is sent to sign in before anything is read
        var post = await _s.App.Browser().PostAsync("/store/konto/hochladen", new FormUrlEncodedContent(new Dictionary<string, string> { ["x"] = "1" }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.StartsWith("/anmelden", post.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_catalogue_keeps_answering_in_maintenance_mode_while_the_pages_do_not()
    {
        await _s.InstallAsync();
        using (var scope = _s.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.MaintenanceEnabled, Value = "1" });
            await db.SaveChangesAsync();
        }
        try
        {
            var guest = _s.App.Browser();
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/store/api/catalog")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await guest.GetAsync("/store")).StatusCode);
        }
        finally
        {
            using var scope = _s.App.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SiteSettings.RemoveRange(db.SiteSettings.Where(s => s.Key == SettingKeys.MaintenanceEnabled));
            await db.SaveChangesAsync();
        }
    }

    // ---- the polish of 0.9 -------------------------------------------------------------------------------------------

    private Task<HttpClient> AdminAsync() => _s.AdminAsync();

    /// <summary>Uploads a package with the publisher's client and has the operator approve it with a valid signature.</summary>
    private async Task PublishAsync(HttpClient pub, HttpClient admin, string key, string version, string name)
    {
        var package = Package(key, version, name);
        var up = await UploadAsync(pub, package);
        Assert.True(up.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(up));
        var vid = VersionIdIn(await admin.GetStringAsync("/admin/p/matcms-store/review"), name + " " + version);
        var sig = StoreSignature.Sign(StoreSignature.Text("script", key, version, StoreSignature.Sha256Hex(package)), _s.Key);
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig)).StatusCode);
    }

    private static async Task<HttpResponseMessage> AdminPostAsync(HttpClient admin, string url, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await TokenOf(admin, url);
        return await admin.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    [Fact]
    public async Task A_withdrawn_version_carries_the_reason_the_operator_gave_and_the_entry_falls_back_to_the_version_before()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Rueckzug", "rueckzug@store.example");
        var admin = await AdminAsync();
        await PublishAsync(pub, admin, "pull-back", "1.0", "Zurueck");
        await PublishAsync(pub, admin, "pull-back", "1.1", "Zurueck");
        var guest = _s.App.Browser();
        Assert.Equal("1.1", (string?)JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/pull-back"))!["version"]);

        var itemPage = "/admin/p/matcms-store/items/" + Regex.Match(await admin.GetStringAsync("/admin/p/matcms-store/items"), "href=\"/admin/p/matcms-store/items/(\\d+)\"[^>]*>Zurueck").Groups[1].Value;
        var page = await admin.GetStringAsync(itemPage);
        var v11 = Regex.Match(page, "id=\"withdraw-(\\d+)\"").Groups[1].Value;                       // the dialog that asks for the reason
        Assert.NotEmpty(v11);
        // without a reason nothing happens
        await AdminPostAsync(admin, itemPage, new() { ["action"] = "withdraw-version", ["id"] = v11, ["reason"] = "" });
        Assert.Equal("1.1", (string?)JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/pull-back"))!["version"]);
        Assert.Equal(HttpStatusCode.Redirect, (await AdminPostAsync(admin, itemPage, new() { ["action"] = "withdraw-version", ["id"] = v11, ["reason"] = "Speichert nicht." })).StatusCode);

        var entry = JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/pull-back"))!;
        Assert.Equal("1.0", (string?)entry["version"]);                                               // the catalogue offers the version before
        var withdrawn = entry["versions"]!.AsArray().OfType<JsonObject>().Single(v => (string?)v["version"] == "1.1");
        Assert.Equal(("withdrawn", "Speichert nicht.", "", ""), ((string?)withdrawn["status"], (string?)withdrawn["reason"], (string?)withdrawn["download"], (string?)withdrawn["signature"]));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/api/plugins/pull-back/1.1/bundle")).StatusCode);
        Assert.Contains("Speichert nicht.", WebUtility.HtmlDecode(await guest.GetStringAsync("/store/pull-back")));
    }

    private async Task<long> PublisherIdAsync(string name)
    {
        using var scope = _s.App.Services.CreateScope();
        var c = scope.ServiceProvider.GetRequiredService<PluginContributions>();
        var answer = (JsonObject)(await c.RunOperationAsync(scope.ServiceProvider, "matcms-store.publisher.list", new JsonObject { ["search"] = name }, default, false))!;
        return answer["data"]!.AsArray().OfType<JsonObject>().Single()["id"]!.GetValue<long>();
    }

    [Fact]
    public async Task A_blocked_publisher_is_gone_from_every_public_path_and_comes_back_when_unblocked()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Gesperrt Labs", "blocked@store.example");
        var admin = await AdminAsync();
        var package = Package("blocked-one", "1.0", "Sperrbar");
        Assert.Equal(HttpStatusCode.Redirect, (await UploadAsync(pub, package, picture: true)).StatusCode);
        var vid = VersionIdIn(await admin.GetStringAsync("/admin/p/matcms-store/review"), "Sperrbar 1.0");
        var sig = StoreSignature.Sign(StoreSignature.Text("script", "blocked-one", "1.0", StoreSignature.Sha256Hex(package)), _s.Key);
        Assert.Equal(HttpStatusCode.Redirect, (await DecideAsync(admin, vid, "approve", _s.KeyId + ":" + sig)).StatusCode);
        var guest = _s.App.Browser();
        var image = (string)JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/blocked-one"))!["images"]![0]!["url"]!;
        var bundle = "/store/api/plugins/blocked-one/1.0/bundle";
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(bundle)).StatusCode);
        Assert.Contains("/store/herausgeber/gesperrt-labs<", await guest.GetStringAsync("/sitemap.xml"));

        var id = (await PublisherIdAsync("Gesperrt Labs")).ToString();
        await AdminPostAsync(admin, "/admin/p/matcms-store/publishers", new() { ["action"] = "block", ["id"] = id });
        Assert.DoesNotContain("blocked-one", await guest.GetStringAsync("/store"));
        Assert.DoesNotContain(JsonNode.Parse(await guest.GetStringAsync("/store/api/catalog"))!["plugins"]!.AsArray(), p => (string?)p!["key"] == "blocked-one");
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/blocked-one")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/api/plugins/blocked-one")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(bundle)).StatusCode);              // the package too (it used to be delivered)
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(image)).StatusCode);               // and its pictures
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/herausgeber/gesperrt-labs")).StatusCode);
        Assert.DoesNotContain("/store/herausgeber/gesperrt-labs<", await guest.GetStringAsync("/sitemap.xml"));

        await AdminPostAsync(admin, "/admin/p/matcms-store/publishers", new() { ["action"] = "unblock", ["id"] = id });
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(bundle)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/store/blocked-one")).StatusCode);
    }

    [Fact]
    public async Task The_catalogue_answers_a_reader_that_has_it_already_with_a_bodiless_304()
    {
        await _s.InstallAsync();
        var guest = _s.App.Browser();
        var first = await guest.GetAsync("/store/api/catalog");
        var etag = first.Headers.ETag?.Tag;
        Assert.False(string.IsNullOrEmpty(etag));
        var again = new HttpRequestMessage(HttpMethod.Get, "/store/api/catalog");
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var res = await guest.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, res.StatusCode);
        Assert.Empty(await res.Content.ReadAsByteArrayAsync());
        var other = new HttpRequestMessage(HttpMethod.Get, "/store/api/catalog");
        other.Headers.TryAddWithoutValidation("If-None-Match", "\"0000\"");
        Assert.Equal(HttpStatusCode.OK, (await guest.SendAsync(other)).StatusCode);
    }

    [Fact]
    public async Task A_pre_release_comes_before_its_release_and_never_after_it()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Vorab", "vorab@store.example");
        Assert.Equal(HttpStatusCode.Redirect, (await UploadAsync(pub, Package("pre-release", "1.0.0-beta", "Vorabversion"))).StatusCode);
        var release = await UploadAsync(pub, Package("pre-release", "1.0.0", "Vorabversion"));                          // was refused as "lower" before 0.9
        Assert.True(release.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(release));
        Assert.Contains("muss höher sein", await ErrorOfAsync(await UploadAsync(pub, Package("pre-release", "1.0.0-rc1", "Vorabversion"))));   // was accepted as "higher"
        var patch = await UploadAsync(pub, Package("pre-release", "1.0.1", "Vorabversion"));
        Assert.True(patch.StatusCode == HttpStatusCode.Redirect, await ErrorOfAsync(patch));
    }

    [Fact]
    public async Task A_deleted_account_takes_its_reviews_and_its_publisher_profile_out_of_the_store_and_the_export_lists_both()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Vergessen GmbH", "forget@store.example");
        var admin = await AdminAsync();
        await PublishAsync(pub, admin, "forget-me", "1.0", "Vergesslich");
        await PostFormAsync(pub, "/store/konto", "/store/konto", new() { ["action"] = "profile", ["website_url"] = "https://forget.example", ["about"] = "Über uns." });
        var fan = await PublisherAsync(_s, "Vergessen Fan", "forgetfan@store.example");
        await PostFormAsync(fan, "/store/forget-me", "/store/forget-me/bewerten", new() { ["stars"] = "5", ["name"] = "Fan", ["text"] = "Gut.", ["action"] = "save" });

        using var scope = _s.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var members = scope.ServiceProvider.GetRequiredService<MemberService>();
        var export = (await members.ExportAsync(await db.SiteMembers.SingleAsync(m => m.Email == "forget@store.example"))).ToJsonString();
        Assert.Contains("forget-me", export);
        Assert.Contains("https://forget.example", export);
        Assert.Contains("Gut.", (await members.ExportAsync(await db.SiteMembers.SingleAsync(m => m.Email == "forgetfan@store.example"))).ToJsonString());

        Assert.True(await members.DeleteAsync((await db.SiteMembers.SingleAsync(m => m.Email == "forgetfan@store.example")).Id));
        var guest = _s.App.Browser();
        Assert.Equal(0, (int)JsonNode.Parse(await guest.GetStringAsync("/store/api/plugins/forget-me"))!["rating"]!["count"]!);

        Assert.True(await members.DeleteAsync((await db.SiteMembers.SingleAsync(m => m.Email == "forget@store.example")).Id));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/herausgeber/vergessen-gmbh")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/store/forget-me")).StatusCode);
        var listed = (JsonArray)((JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
            .RunOperationAsync(scope.ServiceProvider, "matcms-store.publisher.list", new JsonObject { ["search"] = "Vergessen GmbH" }, default, false))!)["data"]!;
        var row = Assert.Single(listed.OfType<JsonObject>());
        Assert.Equal((true, ""), (row["blocked"]!.GetValue<bool>(), row["website"]!.GetValue<string>()));
    }

    [Fact]
    public async Task English_pages_write_days_the_English_way_and_a_guest_is_sent_to_register()
    {
        await _s.InstallAsync();
        var pub = await PublisherAsync(_s, "Datum", "datum@store.example");
        await PublishAsync(pub, await AdminAsync(), "dated-one", "1.0", "Datiert");
        var guest = _s.App.Browser();
        var today = DateTime.UtcNow;
        var de = WebUtility.HtmlDecode(await guest.GetStringAsync("/store/dated-one"));
        var en = WebUtility.HtmlDecode(await guest.GetStringAsync("/en/store/dated-one"));
        Assert.Contains(today.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), de);
        Assert.Contains(today.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), en);
        Assert.DoesNotContain(today.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), en);

        // "Submit" leads a guest to the store's own registration (the site's sign-in offers none while self-registration is off)
        Assert.Contains("href=\"/store/registrieren\"", await guest.GetStringAsync("/store"));
        Assert.Contains("href=\"/store/konto\"", await pub.GetStringAsync("/store"));
        // the review form of a signed-in account never pre-fills its e-mail address as the public name
        var fan = await PublisherAsync(_s, "Datum Fan", "datumfan@store.example");
        Assert.DoesNotContain("value=\"datumfan@store.example\"", await fan.GetStringAsync("/store/dated-one"));
    }
}
