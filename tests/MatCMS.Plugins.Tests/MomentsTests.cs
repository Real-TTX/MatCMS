using System.Net;
using System.Text;
using System.Text.Json.Nodes;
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
/// The guest area of a private event (plugins/moments) — NATIVE, loaded from its built DLL into the whole application: a household signs in with its code
/// (no mail, an account nobody can write to), an upload waits for the hosts' release and is invisible to everybody else until then, the original's location is
/// removed, and tags, hearts and comments work and are encoded.
/// </summary>
public sealed class MomentsApp : IDisposable
{
    public AppFactory App { get; } = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _installed;
    private HttpClient? _admin;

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
            var src = StoragePaths.PluginSrc(env, "moments", "1.0");
            Directory.CreateDirectory(src);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "moments", "Moments.dll"), Path.Combine(src, "Moments.dll"), overwrite: true);
            var row = new Models.Plugin
            {
                Key = "moments", Name = "Moments", Version = "1.0", Kind = PluginKind.Native, Entry = "Moments.dll", Enabled = true,
                Sha256 = NativePluginHost.HashOf(Path.Combine(src, "Moments.dll")), Api = typeof(IPlugin).Assembly.GetName().Version!.Major
            };
            db.Plugins.Add(row);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<PluginRunner>().ReloadAsync(row.Id);
            var registry = scope.ServiceProvider.GetRequiredService<PluginRegistry>();
            Assert.True(registry.IsLoaded("moments"), "moments did not load: " + string.Join(" | ", registry.Errors.Values));
            _installed = true;
        }
        finally { _gate.Release(); }
    }

    public async Task<HttpClient> AdminAsync()
    {
        await InstallAsync();
        await _gate.WaitAsync();
        try
        {
            if (_admin is not null) return _admin;
            var c = App.Browser();
            await AppFactory.LoginAsync(c);
            return _admin = c;
        }
        finally { _gate.Release(); }
    }

    public T Db<T>(Func<AppDbContext, T> f)
    {
        using var scope = App.Services.CreateScope();
        return f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public void Dispose() { _admin?.Dispose(); App.Dispose(); }
}

public class MomentsTests : IClassFixture<MomentsApp>
{
    private readonly MomentsApp _app;
    public MomentsTests(MomentsApp app) => _app = app;

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    /// <summary>Posts a form of a page the way a browser does (with that page's antiforgery token).</summary>
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient c, string pageUrl, Dictionary<string, string> fields, string? postUrl = null)
    {
        var html = await c.GetStringAsync(pageUrl);
        fields["__RequestVerificationToken"] = AppFactory.Token(html) ?? throw new InvalidOperationException("no token on " + pageUrl);
        return await c.PostAsync(postUrl ?? pageUrl, new FormUrlEncodedContent(fields));
    }

    /// <summary>A household through Admin → Moments → Gäste → Neu; answers its id and code.</summary>
    private async Task<(long Id, string Code)> GuestAsync(string name, string people, string table = "")
    {
        var admin = await _app.AdminAsync();
        var res = await PostFormAsync(admin, "/admin/p/moments/guests/new", new Dictionary<string, string> { ["action"] = "save", ["name"] = name, ["people"] = people, ["table"] = table });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var id = long.Parse(res.Headers.Location!.OriginalString.Split('/').Last().Split('?')[0]);
        var code = _app.Db(db => db.Database.SqlQueryRaw<string>("select code as Value from p_moments_guests where id = {0}", id).AsEnumerable().Single());
        return (id, code);
    }

    /// <summary>A browser signed in with the household's code (through the form of /moments).</summary>
    private async Task<HttpClient> SignedInAsync(string code)
    {
        var c = _app.App.Browser();
        var page = await c.GetStringAsync("/moments");
        Assert.Contains("action=\"/moments/anmelden\"", page);
        var res = await c.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code[..4].ToLowerInvariant() + "-" + code[4..] }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/moments?willkommen=1", res.Headers.Location!.OriginalString);
        return c;
    }

    /// <summary>A small JPEG header with an EXIF block: DateTimeOriginal 2026:10:09 16:42:05 and a GPS latitude 48°51'12.34" N — no image data (the server never decodes).</summary>
    internal static byte[] Jpeg(bool gps = true)
    {
        var tiff = new List<byte>();
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(int v) { U16(v & 0xFFFF); U16(v >> 16); }
        void Entry(int tag, int type, int count, int value) { U16(tag); U16(type); U32(count); U32(value); }
        // header + IFD0 (2 entries) at 8: 8 + 2 + 2*12 + 4 = 38 → Exif IFD at 38 (1 entry): 38 + 2 + 12 + 4 = 56 → GPS IFD at 56 (2 entries): 56 + 2 + 24 + 4 = 86
        // → date string at 86 (20 bytes) → latitude rationals at 106 (24 bytes)
        tiff.AddRange("II"u8.ToArray()); U16(42); U32(8);
        U16(2); Entry(0x8769, 4, 1, 38); Entry(0x8825, 4, 1, gps ? 56 : 0); U32(0);
        U16(1); Entry(0x9003, 2, 20, 86); U32(0);
        U16(2); Entry(0x0001, 2, 2, 'N'); Entry(0x0002, 5, 3, 106); U32(0);
        tiff.AddRange(Encoding.ASCII.GetBytes("2026:10:09 16:42:05\0"));
        U32(48); U32(1); U32(51); U32(1); U32(1234); U32(100);
        var app1 = new List<byte>(Encoding.ASCII.GetBytes("Exif\0\0"));
        app1.AddRange(tiff);
        var b = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)((app1.Count + 2) >> 8), (byte)((app1.Count + 2) & 0xFF) };
        b.AddRange(app1);
        // a frame header: 8 bit, 600 × 900, 1 component — enough for the size reader
        b.AddRange(new byte[] { 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x03, 0x84, 0x02, 0x58, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9 });
        return b.ToArray();
    }

    private static readonly byte[] Seconds = { 0xD2, 0x04, 0x00, 0x00, 0x64, 0x00, 0x00, 0x00 };   // 1234/100 as stored

    private static bool Contains(byte[] hay, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        return false;
    }

    /// <summary>Uploads a photo as the page's script does without a view (ajax, one file) and answers the JSON.</summary>
    private static async Task<JsonObject> UploadAsync(HttpClient c, byte[] jpeg, string name = "IMG_0001.jpg", byte[]? view = null, long album = -1)
    {
        var page = await c.GetStringAsync("/moments/hochladen");
        Assert.Contains("data-mo-up", page);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(AppFactory.Token(page)!), "__RequestVerificationToken" }, { new StringContent("upload"), "action" }, { new StringContent("1"), "ajax" },
            { new ByteArrayContent(jpeg), "file", name }
        };
        if (album >= 0) form.Add(new StringContent(album.ToString()), "album");
        if (view is not null)
        {
            form.Add(new ByteArrayContent(view), "view", "view.jpg");
            form.Add(new ByteArrayContent(view), "thumb", "thumb.jpg");
        }
        var res = await c.PostAsync("/moments/hochladen", form);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();
    }

    private long LastPhoto() => _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_photos order by id desc limit 1").AsEnumerable().Single());

    [Fact]
    public async Task A_sign_in_posted_from_another_site_is_refused_and_the_same_site_still_gets_in()
    {
        var (_, code) = await GuestAsync("Lea & Tom", "Lea, Tom");
        async Task<HttpResponseMessage> PostAsync(params (string Name, string Value)[] headers)
        {
            var c = _app.App.Browser();
            var req = new HttpRequestMessage(HttpMethod.Post, "/moments/anmelden") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code }) };
            foreach (var (n, v) in headers) req.Headers.TryAddWithoutValidation(n, v);
            return await c.SendAsync(req);
        }
        // a stranger's page posting its own code: modern browsers say cross-site (or same-site for a sibling under the same cloud domain)
        foreach (var fetch in new[] { "cross-site", "same-site" })
        {
            var res = await PostAsync(("Sec-Fetch-Site", fetch));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);   // the sign-in page again, nobody signed in
            Assert.Contains("von einer anderen Seite", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));
            Assert.DoesNotContain(res.Headers, h => h.Key == "Set-Cookie" && h.Value.Any(v => v.StartsWith("matcms.member=", StringComparison.Ordinal)));
        }
        // an older browser without Sec-Fetch-Site: the Origin decides
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(("Origin", "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(("Origin", "null"))).StatusCode);
        // the site's own form: same-origin, its own Origin, or no header at all — the code works
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(("Sec-Fetch-Site", "same-origin"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(("Origin", "http://localhost"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync()).StatusCode);
    }

    [Fact]
    public async Task A_household_signs_in_with_its_code_or_link_and_gets_an_account_that_receives_no_mail()
    {
        var (id, code) = await GuestAsync("Zoe & Fabian", "Zoe, Fabian", "Startlinie");
        Assert.Matches("^[2-9A-HJ-NP-Z]{8}$", code);

        // a stranger: the code form, no photos, no picture
        var stranger = _app.App.Browser();
        var login = await stranger.GetStringAsync("/moments");
        Assert.Contains("name=\"code\"", login);
        Assert.DoesNotContain("Zoe", login);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync("/moments/bild/1/t")).StatusCode);
        var wrong = await stranger.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "ZZZZ-ZZZZ" }));
        Assert.Contains("kennen wir leider nicht", Text(await wrong.Content.ReadAsStringAsync()));

        // the code (typed in lower case with a dash) signs in and greets the household by name
        var c = await SignedInAsync(code);
        var home = Text(await c.GetStringAsync("/moments?willkommen=1"));
        Assert.Contains("Willkommen, Zoe & Fabian!", home);
        // the site's menu has the gallery for this visitor
        Assert.Contains("href=\"/moments/hochladen\"", await c.GetStringAsync("/"));

        // the account: made on the first sign-in, at an address that can never receive mail, and remembered
        var account = _app.Db(db => db.Database.SqlQueryRaw<string>("select account as Value from p_moments_guests where id = {0}", id).AsEnumerable().Single());
        Assert.EndsWith("@moments.invalid", account);
        Assert.Equal("Zoe & Fabian", _app.Db(db => db.SiteMembers.Single(m => m.Email == account).DisplayName));

        // the personal link of the card signs in a second phone into the same account — through the small form it answers with (sent by its script)
        var phone = _app.App.Browser();
        var res = await ViaLinkAsync(phone, code);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("Zoe & Fabian", Text(await phone.GetStringAsync("/moments")));
        Assert.Equal(1, _app.Db(db => db.SiteMembers.Count(m => m.Email == account)));
        // scanned again on the signed-in phone: straight to the photos
        Assert.Equal(HttpStatusCode.Redirect, (await phone.GetAsync("/moments/z/" + code)).StatusCode);

        // a new code throws the old phones out and makes the old link useless
        var admin = await _app.AdminAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(admin, "/admin/p/moments/guests/" + id, new Dictionary<string, string> { ["action"] = "newcode" })).StatusCode);
        Assert.Contains("name=\"code\"", await phone.GetStringAsync("/moments"));
        Assert.Contains("gilt nicht", Text(await (await ViaLinkAsync(_app.App.Browser(), code)).Content.ReadAsStringAsync()));
    }

    /// <summary>Opens the card's personal link and sends the form it answers with, as its script does.</summary>
    private static async Task<HttpResponseMessage> ViaLinkAsync(HttpClient c, string code)
    {
        var page = await c.GetStringAsync("/moments/z/" + code);
        Assert.Contains("data-mo-link", page);
        var sent = System.Text.RegularExpressions.Regex.Match(page, "name=\"code\" value=\"([^\"]*)\"").Groups[1].Value;
        return await c.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = sent, ["link"] = "1" }));
    }

    private long Visits(long guestId) => _app.Db(db => db.Database.SqlQueryRaw<long>("select visits as Value from p_moments_guests where id = {0}", guestId).AsEnumerable().Single());

    [Fact]
    public async Task Opening_the_link_alone_signs_nobody_in_so_a_messengers_preview_is_no_visit()
    {
        var (id, code) = await GuestAsync("Pia & Paul", "Pia, Paul");
        // what WhatsApp does for the preview of the message the hosts send: a plain GET of the link
        var preview = _app.App.Browser();
        var page = await preview.GetAsync("/moments/z/" + code);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("Pia", Text(await page.Content.ReadAsStringAsync()));
        Assert.Equal(0, Visits(id));
        Assert.True(string.IsNullOrEmpty(_app.Db(db => db.Database.SqlQueryRaw<string>("select account as Value from p_moments_guests where id = {0}", id).AsEnumerable().Single())));
        Assert.Contains("name=\"code\"", await preview.GetStringAsync("/moments"));                    // still outside
        // the guest's phone sends the form: in, one visit
        Assert.Equal(HttpStatusCode.Redirect, (await ViaLinkAsync(_app.App.Browser(), code)).StatusCode);
        Assert.Equal(1, Visits(id));
    }

    [Fact]
    public async Task A_blocked_household_is_out_everywhere_at_once()
    {
        var (id, code) = await GuestAsync("Gesperrt & Co", "Gesperrt");
        var guest = await SignedInAsync(code);
        var admin = await _app.AdminAsync();
        await UploadAsync(admin, Jpeg(), "gastgeber.jpg");
        var photo = LastPhoto();
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/moments/bild/" + photo + "/t")).StatusCode);
        var account = _app.Db(db => db.Database.SqlQueryRaw<string>("select account as Value from p_moments_guests where id = {0}", id).AsEnumerable().Single());

        // the hosts untick "aktiv": the phone is out — gallery, pictures, the parts loaded while scrolling, the menu — and the account is gone
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(admin, "/admin/p/moments/guests/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["name"] = "Gesperrt & Co", ["people"] = "Gesperrt"
        })).StatusCode);
        Assert.Contains("name=\"code\"", await guest.GetStringAsync("/moments"));
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/moments/bild/" + photo + "/t")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/moments?alle=1&teil=1")).StatusCode);
        Assert.DoesNotContain("/moments/abmelden", await guest.GetStringAsync("/"));
        Assert.Equal(0, _app.Db(db => db.SiteMembers.Count(m => m.Email == account)));
        // and the code no longer opens anything
        var again = await _app.App.Browser().PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code }));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("name=\"code\"", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_keyword_only_on_a_waiting_photo_is_nobodys_business_yet()
    {
        var (_, aCode) = await GuestAsync("Heimlich & Co", "Heimlich");
        var (_, bCode) = await GuestAsync("Neugierig", "Neugierig");
        var a = await SignedInAsync(aCode);
        var b = await SignedInAsync(bCode);
        // one released photo, so the gallery has its bar and chips
        var admin = await _app.AdminAsync();
        await UploadAsync(admin, Jpeg(), "offen.jpg");
        // A uploads (waiting for release) and marks the photo with a keyword nobody else has seen
        await UploadAsync(a, Jpeg());
        var waiting = LastPhoto();
        await PostFormAsync(a, "/moments/foto/" + waiting, new Dictionary<string, string> { ["action"] = "tag", ["tag"] = "Überraschungsgast", ["q"] = "" });
        Assert.Contains("Überraschungsgast", Text(await a.GetStringAsync("/moments/foto/" + waiting)));   // the uploader sees the own mark
        var gallery = Text(await b.GetStringAsync("/moments?alle=1"));
        Assert.DoesNotContain("Überraschungsgast", gallery);
        // where the photos wait is said on the start page — they are in no gallery view
        Assert.Contains("Meine Fotos", Text(await a.GetStringAsync("/moments")));
        Assert.Contains("href=\"/moments/meine\"", await a.GetStringAsync("/moments/foto/" + waiting));
    }

    /// <summary>A 1×1 PNG with an eXIf chunk (holding the GPS marker bytes) and an XMP text chunk.</summary>
    private static byte[] PngWithLocation()
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var b = new List<byte> { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
            b.AddRange(Encoding.ASCII.GetBytes(type));
            b.AddRange(data);
            b.AddRange(new byte[4]);   // CRC — never checked by the server
            return b.ToArray();
        }
        var png = new List<byte> { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A };
        png.AddRange(Chunk("IHDR", new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0 }));
        png.AddRange(Chunk("eXIf", Seconds));
        png.AddRange(Chunk("iTXt", Encoding.Latin1.GetBytes("XML:com.adobe.xmp\0\0\0\0\0<x:xmpmeta exif:GPSLatitude=\"48,51.2N\"/>")));
        png.AddRange(Chunk("IDAT", new byte[] { 0x78, 0x9C, 0x63, 0, 0, 0, 1, 0, 1 }));
        png.AddRange(Chunk("IEND", Array.Empty<byte>()));
        return png.ToArray();
    }

    [Fact]
    public async Task A_png_original_loses_its_location_and_pictures_answer_not_modified()
    {
        var (_, code) = await GuestAsync("Pixel & Co", "Pixel");
        var c = await SignedInAsync(code);
        var answer = await UploadAsync(c, PngWithLocation(), "screenshot.png");
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var id = LastPhoto();
        var original = await c.GetByteArrayAsync("/moments/download/" + id);
        Assert.False(Contains(original, Seconds), "the eXIf chunk is still in the original");
        Assert.False(Contains(original, Encoding.ASCII.GetBytes("GPSLatitude")), "the XMP chunk is still in the original");
        Assert.True(Contains(original, Encoding.ASCII.GetBytes("IDAT")));

        // a picture never changes under its name: asked again with its tag, the answer is "not modified" without a byte
        var first = await c.GetAsync("/moments/bild/" + id + "/t");
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);
        using var again = new HttpRequestMessage(HttpMethod.Get, "/moments/bild/" + id + "/t");
        again.Headers.IfNoneMatch.Add(etag!);
        Assert.Equal(HttpStatusCode.NotModified, (await c.SendAsync(again)).StatusCode);
        // without access, the tag opens nothing
        using var stranger = new HttpRequestMessage(HttpMethod.Get, "/moments/bild/" + id + "/t");
        stranger.Headers.IfNoneMatch.Add(etag!);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.App.Browser().SendAsync(stranger)).StatusCode);

        // an original stored before 1.11 (the PNG as it came, location and all) is cleaned by the job, once, under the same name
        var file = _app.Db(db => db.Database.SqlQueryRaw<string>("select file as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single());
        using (var scope = _app.App.Services.CreateScope())
        {
            var dir = StoragePaths.PluginFilesDir(scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>(), "moments");
            await File.WriteAllBytesAsync(Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar)), PngWithLocation());
        }
        Assert.True(Contains(await c.GetByteArrayAsync("/moments/download/" + id), Seconds));
        _app.Db(db => db.Database.ExecuteSqlRaw("delete from p_moments_meta where name = 'strip.v2'"));
        using (var scope = _app.App.Services.CreateScope())
            for (var run = 0; run < 20 && _app.Db(db => db.Database.SqlQueryRaw<string>("select value as Value from p_moments_meta where name = 'strip.v2'").AsEnumerable().SingleOrDefault()) != "done"; run++)
                Assert.True(await scope.ServiceProvider.GetRequiredService<PluginJobService>().RunNowAsync("moments", "strip-v2"));
        var cleaned = await c.GetByteArrayAsync("/moments/download/" + id);
        Assert.False(Contains(cleaned, Seconds), "the job left the eXIf chunk in the stored original");
        Assert.True(Contains(cleaned, Encoding.ASCII.GetBytes("IDAT")));
    }

    [Fact]
    public async Task An_upload_waits_for_release_and_nobody_else_sees_it_until_then()
    {
        var (_, uploaderCode) = await GuestAsync("Sina & Stratis", "Sina, Stratis");
        var (_, otherCode) = await GuestAsync("Leon", "Leon");
        var uploader = await SignedInAsync(uploaderCode);
        var other = await SignedInAsync(otherCode);

        var answer = await UploadAsync(uploader, Jpeg());
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["pending"]!.GetValue<bool>());
        var id = LastPhoto();

        // the uploader sees it among the own photos; another guest gets nothing — not the page, not the picture
        Assert.Contains("wartet auf Freigabe", Text(await uploader.GetStringAsync("/moments/meine")));
        Assert.Equal(HttpStatusCode.OK, (await uploader.GetAsync("/moments/bild/" + id + "/t")).StatusCode);
        Assert.DoesNotContain("/moments/foto/" + id, await other.GetStringAsync("/moments"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/moments/foto/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/moments/bild/" + id + "/v")).StatusCode);

        // the hosts release it in Admin → Moments → Freigabe
        var admin = await _app.AdminAsync();
        var review = await admin.GetStringAsync("/admin/p/moments/review");
        Assert.Contains("/moments/bild/" + id + "/t", review);
        var res = await PostFormAsync(admin, "/admin/p/moments/review", new Dictionary<string, string> { ["action"] = "approve", ["id"] = id.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("/moments/foto/" + id, await other.GetStringAsync("/moments"));
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/moments/bild/" + id + "/v")).StatusCode);

        // hidden again: gone for the others
        await PostFormAsync(admin, "/admin/p/moments/photos", new Dictionary<string, string> { ["action"] = "hide", ["id"] = id.ToString() });
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/moments/foto/" + id)).StatusCode);
    }

    [Fact]
    public async Task The_review_groups_the_waiting_photos_by_guest_with_small_pictures_and_releases_one_guest_at_once()
    {
        var (_, manyCode) = await GuestAsync("Familie Vielfoto", "Vera, Viktor");
        var (_, oneCode) = await GuestAsync("Einzelfoto", "Ella");
        var many = await SignedInAsync(manyCode);
        var one = await SignedInAsync(oneCode);
        await UploadAsync(many, Jpeg(), "A.jpg"); var a1 = LastPhoto();
        await UploadAsync(one, Jpeg(), "B.jpg"); var b1 = LastPhoto();
        await UploadAsync(many, Jpeg(), "C.jpg"); var a2 = LastPhoto();

        var admin = await _app.AdminAsync();
        var review = Text(await admin.GetStringAsync("/admin/p/moments/review"));
        // one card per guest, the guest with more photos first, its photos together although B was uploaded between them
        var manyHead = review.IndexOf("<h2>Familie Vielfoto · 2 ", StringComparison.Ordinal);   // "Fotos" / "photos" by the admin's language
        var oneHead = review.IndexOf("<h2>Einzelfoto · 1 ", StringComparison.Ordinal);
        Assert.True(manyHead >= 0 && oneHead > manyHead, "groups missing or out of order: " + string.Join(" | ", System.Text.RegularExpressions.Regex.Matches(review, "<h2[^>]*>.*?</h2>").Select(m => m.Value)));
        var manyCard = review[manyHead..oneHead];
        Assert.Contains("/moments/bild/" + a1 + "/t", manyCard);
        Assert.Contains("/moments/bild/" + a2 + "/t", manyCard);
        Assert.DoesNotContain("/moments/bild/" + b1 + "/t", manyCard);
        // small square pictures, not the card's full width
        Assert.Matches("<img src=\"/moments/bild/" + a1 + "/t\"[^>]*width=\"140\"", review);

        // "Alle 2 freigeben" releases exactly that guest's photos
        var res = await PostFormAsync(admin, "/admin/p/moments/review", new Dictionary<string, string> { ["action"] = "approveguest", ["guest"] = GuestOf(a1).ToString() });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("approved", StatusOf(a1));
        Assert.Equal("approved", StatusOf(a2));
        Assert.Equal("pending", StatusOf(b1));
        Assert.DoesNotContain("Familie Vielfoto · ", Text(await admin.GetStringAsync("/admin/p/moments/review")));
    }

    [Fact]
    public async Task The_review_opens_a_waiting_photo_large_and_plays_a_waiting_video_on_the_page()
    {
        var admin = await _app.AdminAsync();
        await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupFiles", new Dictionary<string, string>
        {
            ["action"] = "save-settings", ["s_guestUpload"] = "true", ["s_maxUploadMb"] = "25", ["s_videos"] = "true", ["s_maxVideoMb"] = "500", ["s_downloads"] = "original",
            ["s_uploadTags.count"] = "0", ["s_uploadTagsLabel"] = ""
        });
        var (_, code) = await GuestAsync("Familie Film", "Fiona");
        var guest = await SignedInAsync(code);
        await UploadAsync(guest, Jpeg(), "Foto.jpg"); var photo = LastPhoto();
        Assert.True((await UploadVideoAsync(guest, Film(2000), "IMG_9789.mov"))["ok"]!.GetValue<bool>()); var video = LastPhoto();
        Assert.Equal("pending", StatusOf(video));

        var review = await admin.GetStringAsync("/admin/p/moments/review");
        // the square picture is the way into the large view (and, without the script, still a link to the guests' page)
        Assert.Matches("<a class=\"mo-rv\" href=\"/moments/foto/" + photo + "\"[^>]*data-mo-lb=\"" + photo + "\" data-kind=\"photo\" data-large=\"/moments/bild/" + photo + "/v\"", review);
        Assert.Matches("data-mo-lb=\"" + video + "\" data-kind=\"video\" data-large=\"/moments/bild/" + video + "/v\" data-video=\"/moments/video/" + video + "\"", review);
        Assert.Contains("data-mo-lb-open=\"" + video + "\"", review);
        Assert.Contains("mo-rv-play", review);                     // a video shows that it is one
        Assert.Contains("<div data-mo-lb-root", review);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(review, "<div data-mo-lb-root").Count);
        Assert.DoesNotMatch("<a class=\"btn[^\"]*\" href=\"/moments/foto/[0-9]+\" target=\"_blank\"", review);   // no more zoom button off to the guests' page in another tab
        // the background POST says it is one: a session that ran out then answers 401 instead of a redirect the browser follows to the
        // sign-in page (which a fetch would read as "done" and drop the tile although nothing happened)
        Assert.Contains("'X-Requested-With':'XMLHttpRequest'", review);
        using var stranger = _app.App.Browser();
        using (var expired = new HttpRequestMessage(HttpMethod.Post, "/admin/p/moments/review") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["action"] = "approve", ["id"] = video.ToString() }) })
        {
            expired.Headers.Add("X-Requested-With", "XMLHttpRequest");
            // 401 (no session) or 400 (the antiforgery check, which runs first) — never a redirect a fetch would follow, never a success
            var answer = (int)(await stranger.SendAsync(expired)).StatusCode;
            Assert.True(answer is 400 or 401, "expected 400/401, got " + answer);
        }
        Assert.Equal("pending", StatusOf(video));
        // the large view's buttons send the tile's own forms — they must be there with action + id
        Assert.Matches("name=\"action\" value=\"approve\" /><input type=\"hidden\" name=\"id\" value=\"" + video + "\"", review);

        // what the large view loads is served to the admin although nobody approved it yet
        var large = await admin.GetAsync("/moments/bild/" + photo + "/v");
        Assert.Equal(HttpStatusCode.OK, large.StatusCode);
        Assert.Equal("image/jpeg", large.Content.Headers.ContentType?.MediaType);
        var film = await admin.GetAsync("/moments/video/" + video);
        Assert.True(film.IsSuccessStatusCode, "video " + film.StatusCode);

        // approving from the large view is the tile's form posted in the background: same handler, the video is out of the list
        var res = await PostFormAsync(admin, "/admin/p/moments/review", new Dictionary<string, string> { ["action"] = "approve", ["id"] = video.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("approved", StatusOf(video));
        var after = await admin.GetStringAsync("/admin/p/moments/review");
        Assert.DoesNotContain("data-mo-lb=\"" + video + "\"", after);
        Assert.Contains("data-mo-lb=\"" + photo + "\"", after);
    }

    private long GuestOf(long photo) => _app.Db(db => db.Database.SqlQueryRaw<long>("select guest_id as Value from p_moments_photos where id = {0}", photo).AsEnumerable().Single());
    private string StatusOf(long photo) => _app.Db(db => db.Database.SqlQueryRaw<string>("select status as Value from p_moments_photos where id = {0}", photo).AsEnumerable().Single());

    [Fact]
    public async Task The_original_loses_its_location_and_keeps_its_date()
    {
        var (_, code) = await GuestAsync("Ramona & Reiner", "Ramona, Reiner");
        var c = await SignedInAsync(code);
        var jpeg = Jpeg();
        Assert.True(Contains(jpeg, Seconds));
        var answer = await UploadAsync(c, jpeg, view: Jpeg(gps: false));
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var id = LastPhoto();

        Assert.Equal("2026-10-09T16:42:05", _app.Db(db => db.Database.SqlQueryRaw<string>("select taken as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        Assert.Equal(600, _app.Db(db => db.Database.SqlQueryRaw<long>("select width as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        // three files: the original, the view and the tile the browser made
        var files = _app.Db(db => db.Database.SqlQueryRaw<string>("select file || '|' || view || '|' || thumb as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()).Split('|');
        Assert.Equal(3, files.Distinct().Count());

        var original = await c.GetByteArrayAsync("/moments/download/" + id);
        Assert.Equal(jpeg.Length, original.Length);
        Assert.False(Contains(original, Seconds), "the GPS position is still in the original");
        Assert.True(Contains(original, Encoding.ASCII.GetBytes("2026:10:09 16:42:05")));
        var res = await c.GetAsync("/moments/download/" + id);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);

        // something that only claims to be a photo is refused
        var fake = await UploadAsync(c, Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "boese.jpg");
        Assert.False(fake["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Guests_mark_people_heart_and_comment_and_what_they_type_stays_text()
    {
        var (_, aCode) = await GuestAsync("Alice & Jens", "Alice, Jens");
        var (_, bCode) = await GuestAsync("Bianca & Sven", "Bianca, Sven");
        var a = await SignedInAsync(aCode);
        var bb = await SignedInAsync(bCode);
        await UploadAsync(a, Jpeg());
        var id = LastPhoto();
        var admin = await _app.AdminAsync();
        await PostFormAsync(admin, "/admin/p/moments/review", new Dictionary<string, string> { ["action"] = "approve", ["id"] = id.ToString() });

        var page = "/moments/foto/" + id;
        // a name from the guest list becomes a PERSON, anything else a keyword
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(bb, page, new Dictionary<string, string> { ["action"] = "tag", ["tag"] = "alice", ["q"] = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(bb, page, new Dictionary<string, string> { ["action"] = "tag", ["tag"] = "Tanzfläche", ["q"] = "" })).StatusCode);
        Assert.Equal("person", _app.Db(db => db.Database.SqlQueryRaw<string>("select kind as Value from p_moments_tags where name = 'Alice'").AsEnumerable().Single()));
        Assert.Equal("topic", _app.Db(db => db.Database.SqlQueryRaw<string>("select kind as Value from p_moments_tags where name = 'Tanzfläche'").AsEnumerable().Single()));
        var tagId = _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_tags where name = 'Alice'").AsEnumerable().Single());
        Assert.Contains("/moments/foto/" + id, await a.GetStringAsync("/moments?tag=" + tagId));

        // a comment is text, never markup
        await PostFormAsync(bb, page, new Dictionary<string, string> { ["action"] = "comment", ["text"] = "Wie schön! <script>alert('x')</script>", ["q"] = "" });
        var html = await a.GetStringAsync(page);
        Assert.Contains("&lt;script&gt;alert(", html);
        Assert.Contains("Wie schön!", Text(html));
        Assert.DoesNotContain("<script>alert('x')", html);

        // the heart from the page's script answers in place
        var token = AppFactory.Token(await a.GetStringAsync(page))!;
        var heart = await a.PostAsync(page, new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["action"] = "heart", ["ajax"] = "1", ["q"] = "" }));
        var json = JsonNode.Parse(await heart.Content.ReadAsStringAsync())!;
        Assert.True(json["on"]!.GetValue<bool>());
        Assert.Equal(1, json["count"]!.GetValue<int>());
        // "Meine Herzen" is offered to whoever gave one — not to a guest without any (the chip led to an empty page)
        Assert.Contains("herzen=1", await a.GetStringAsync("/moments"));
        Assert.DoesNotContain("herzen=1", await bb.GetStringAsync("/moments"));

        // a caption keeps its commas (1.5 dropped them); a NAME never has one — it travels in comma-separated lists
        await PostFormAsync(a, page, new Dictionary<string, string> { ["action"] = "caption", ["caption"] = "Am See, kurz nach Sonnenuntergang", ["q"] = "" });
        Assert.Equal("Am See, kurz nach Sonnenuntergang", _app.Db(db => db.Database.SqlQueryRaw<string>("select caption as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        await PostFormAsync(bb, page, new Dictionary<string, string> { ["action"] = "tag", ["tag"] = "Tanz, Musik", ["q"] = "" });
        Assert.Equal(1, _app.Db(db => db.Database.SqlQueryRaw<int>("select count(*) as Value from p_moments_tags where name = 'Tanz Musik'").AsEnumerable().Single()));

        // B cannot delete A's photo, nor A's... the hosts can remove the comment in the back office
        var del = await PostFormAsync(bb, page, new Dictionary<string, string> { ["action"] = "delete", ["q"] = "" });
        var delText = Text(await del.Content.ReadAsStringAsync());
        Assert.True(delText.Contains("Nur wer das Foto hochgeladen hat"), del.StatusCode + " " + del.Headers.Location + " " + delText[..Math.Min(400, delText.Length)]);
        var commentId = _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_comments where photo_id = {0}", id).AsEnumerable().Single());
        await PostFormAsync(admin, "/admin/p/moments/comments", new Dictionary<string, string> { ["action"] = "hide", ["id"] = commentId.ToString() });
        Assert.DoesNotContain("Wie schön!", Text(await a.GetStringAsync(page)));
    }

    [Fact]
    public async Task Many_households_at_once_and_printable_cards_for_the_hosts_only()
    {
        var admin = await _app.AdminAsync();
        var res = await PostFormAsync(admin, "/admin/p/moments/guests", new Dictionary<string, string>
        {
            ["action"] = "bulk", ["lines"] = "Tine & Tobi | Tine, Tobi | Laufglück\nHelga\nUte | Ute | Endspurt\nHelga"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var list = Text(await admin.GetStringAsync("/admin/p/moments/guests"));
        Assert.Contains("Tine & Tobi", list);
        Assert.Contains("Laufglück", list);
        Assert.Equal(1, _app.Db(db => db.Database.SqlQueryRaw<long>("select count(*) as Value from p_moments_guests where name = 'Helga'").AsEnumerable().Single()));

        var cards = await admin.GetStringAsync("/moments/karten");
        Assert.Contains("Tine &amp; Tobi", cards);
        Assert.Contains("/moments/z/", cards);
        Assert.Contains("qrcode.min.js", cards);
        Assert.Contains("Mit der Handykamera scannen", cards);
        // every card also leaves on its own: a picture, a PDF, a WhatsApp message with the personal link
        Assert.Contains("data-png", cards);
        Assert.Contains("data-pdf", cards);
        // a long address must never run under the QR code: the printed card may break it after the host, the picture fits it to the left column
        // (measured in a real browser for a 45-character host when 1.10 was made — this only keeps the pieces from going missing)
        Assert.Matches("<p class=\"url( long)?\">[^<]+<wbr>/moments</p>", cards);
        Assert.Contains("overflow-wrap:anywhere", cards);
        Assert.Contains("y=address(c,d.url||'',x,y,col)", cards);
        var tine = _app.Db(db => db.Database.SqlQueryRaw<string>("select code as Value from p_moments_guests where name = 'Tine & Tobi'").AsEnumerable().Single());
        var wa = System.Text.RegularExpressions.Regex.Matches(cards, "href=\"(https://wa\\.me/\\?text=[^\"]+)\"").Select(m => Uri.UnescapeDataString(WebUtility.HtmlDecode(m.Groups[1].Value)))
            .Single(t => t.Contains("Hallo Tine & Tobi!"));
        Assert.Contains("/moments/z/" + tine, wa);
        // nobody else gets the codes
        Assert.Equal(HttpStatusCode.NotFound, (await _app.App.Browser().GetAsync("/moments/karten")).StatusCode);
        var (_, code) = await GuestAsync("Frank & Katja", "Frank, Katja");
        Assert.Equal(HttpStatusCode.NotFound, (await (await SignedInAsync(code)).GetAsync("/moments/karten")).StatusCode);
    }

    [Fact]
    public async Task The_entrance_block_and_the_admin_pages_render()
    {
        var admin = await _app.AdminAsync();
        foreach (var page in new[] { "overview", "review", "photos", "comments", "guests", "guests/new", "tags", "_settings?group=moments.set.groupGeneral" })
        {
            var r = await admin.GetAsync("/admin/p/moments/" + page);
            Assert.True(r.StatusCode == HttpStatusCode.OK, page + ": " + r.StatusCode + " " + r.Headers.Location);
        }

        using (var scope = _app.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var p = new Page { Title = "Gästebereich", Slug = "gaeste-test", IsPublished = true, Locale = "de" };
            db.Pages.Add(p);
            await db.SaveChangesAsync();
            db.ContentBlocks.Add(new ContentBlock { PageId = p.Id, BlockType = "moments_access", SortOrder = 1, DataJson = "{\"heading\":\"Anmelden\"}" });
            await db.SaveChangesAsync();
        }
        var anonymous = await _app.App.Browser().GetStringAsync("/gaeste-test");
        Assert.Contains("action=\"/moments/anmelden\"", anonymous);
        var (_, code) = await GuestAsync("Cüneyt & Vicky", "Cüneyt, Vicky");
        var guest = await SignedInAsync(code);
        Assert.Contains("Hallo Cüneyt & Vicky!", Text(await guest.GetStringAsync("/gaeste-test")));

        // signed in, the header has the gallery with its pages AND "Abmelden" as an entry of its own after it (the far right), not inside the sub-menu
        var header = await guest.GetStringAsync("/");
        Assert.Contains("href=\"/moments/abmelden\"", header);
        var sub = header.IndexOf("class=\"mat-sub\"", StringComparison.Ordinal);
        Assert.True(sub > 0, "no sub-menu");
        var subEnd = header.IndexOf("</span>", sub, StringComparison.Ordinal);
        Assert.DoesNotContain("/moments/abmelden", header[sub..subEnd]);
        Assert.True(header.IndexOf("href=\"/moments/abmelden\"", StringComparison.Ordinal) > subEnd);
        // the code form says how the card's QR code works — with the phone's own camera, not on this page
        Assert.Contains("Kamera eures Handys", Text(await _app.App.Browser().GetStringAsync("/moments")));
    }

    private long MemberOf(long guestId) =>
        _app.Db(db => db.Database.SqlQueryRaw<long>("select member_id as Value from p_moments_guests where id = {0}", guestId).AsEnumerable().Single());

    [Fact]
    public async Task A_stale_account_number_never_opens_another_households_area()
    {
        // B first, so B has the lower id — the household whose stale number used to win the lookup
        var (bId, bCode) = await GuestAsync("Sophie & Ben", "Sophie, Ben");
        var (_, aCode) = await GuestAsync("Tobias Lang", "Tobias");
        var a = await SignedInAsync(aCode);
        var aGuest = _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_guests where name = 'Tobias Lang'").AsEnumerable().Single());
        var aMember = MemberOf(aGuest);
        Assert.True(aMember > 0);

        // as after a restore into another site (backups carry no accounts): B still holds a number — the one A's new account got here — and the
        // address of its old account
        _app.Db(db => db.Database.ExecuteSqlRaw("update p_moments_guests set member_id = {0}, account = 'gast-alt0001@moments.invalid' where id = {1}", aMember, bId));
        var page = Text(await a.GetStringAsync("/moments"));
        Assert.Contains("Hallo Tobias Lang!", page);
        Assert.DoesNotContain("Sophie & Ben", page);

        // B signs in with its code: an account of its own, never A's — and A stays A
        var b = await SignedInAsync(bCode);
        Assert.Contains("Willkommen, Sophie & Ben!", Text(await b.GetStringAsync("/moments?willkommen=1")));
        Assert.NotEqual(aMember, MemberOf(bId));
        Assert.Contains("Hallo Tobias Lang!", Text(await a.GetStringAsync("/moments")));

        // on start, a number that names no account (or another household's) is let go
        _app.Db(db => db.Database.ExecuteSqlRaw("update p_moments_guests set member_id = {0} where id = {1}", aMember, bId));
        using (var scope = _app.App.Services.CreateScope())
        {
            var plugin = scope.ServiceProvider.GetRequiredService<AppDbContext>().Plugins.Single(p => p.Key == "moments");
            await scope.ServiceProvider.GetRequiredService<PluginRunner>().ReloadAsync(plugin.Id);
        }
        Assert.Equal(0, MemberOf(bId));
        Assert.Equal(aMember, MemberOf(aGuest));
    }

    /// <summary>Tiles per part of the gallery stream (MomentsPublic.PageSize — the plugin is loaded as a file here, not referenced).</summary>
    private const int StreamPart = 48;

    private long AlbumId(string name) =>
        _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_albums where name = {0}", name).AsEnumerable().Single());

    [Fact]
    public async Task Albums_come_first_guests_land_in_theirs_and_the_stream_loads_while_scrolling()
    {
        var admin = await _app.AdminAsync();
        var ids = new List<long>();
        try
        {
            Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(admin, "/admin/p/moments/albums", new Dictionary<string, string> { ["action"] = "add", ["name"] = "Fotograf" })).StatusCode);
            await PostFormAsync(admin, "/admin/p/moments/albums", new Dictionary<string, string> { ["action"] = "add", ["name"] = "Gästebilder", ["guests"] = "true" });
            long photographer = AlbumId("Fotograf"), guestsAlbum = AlbumId("Gästebilder");

            // the hosts upload into the album they choose — released at once; a guest's photo lands in the guests' album by itself
            for (var i = 0; i < StreamPart + 1; i++)
            {
                var up = await UploadAsync(admin, Jpeg(), "DSC_" + i + ".jpg", album: photographer);
                Assert.True(up["ok"]!.GetValue<bool>(), up.ToJsonString());
                ids.Add(LastPhoto());
            }
            Assert.Equal(photographer, _app.Db(db => db.Database.SqlQueryRaw<long>("select album_id as Value from p_moments_photos where id = {0}", ids[0]).AsEnumerable().Single()));
            var (_, code) = await GuestAsync("Anja & Holger", "Anja, Holger");
            var guest = await SignedInAsync(code);
            await UploadAsync(guest, Jpeg(), "gast.jpg", album: photographer);   // a guest cannot choose
            var guestPhoto = LastPhoto();
            ids.Add(guestPhoto);
            Assert.Equal(guestsAlbum, _app.Db(db => db.Database.SqlQueryRaw<long>("select album_id as Value from p_moments_photos where id = {0}", guestPhoto).AsEnumerable().Single()));
            await PostFormAsync(admin, "/admin/p/moments/review", new Dictionary<string, string> { ["action"] = "approve", ["id"] = guestPhoto.ToString() });

            // the start page: the albums in the hosts' order, then "Alle Fotos" — no stream of photos
            var start = await guest.GetStringAsync("/moments");
            var pos = (string a) => start.IndexOf("href=\"/moments?album=" + a + "\"", StringComparison.Ordinal);
            Assert.True(pos(photographer.ToString()) > 0 && pos(photographer.ToString()) < pos(guestsAlbum.ToString()), "albums not in order");
            Assert.Contains("href=\"/moments?alle=1\"", start);
            Assert.DoesNotContain("data-mo-grid", start);
            await PostFormAsync(admin, "/admin/p/moments/albums", new Dictionary<string, string> { ["action"] = "up", ["id"] = guestsAlbum.ToString() });
            start = await guest.GetStringAsync("/moments");
            Assert.True(pos(guestsAlbum.ToString()) < pos(photographer.ToString()), "moving up did not change the order");

            // one album: its photos only, the first part now, the rest while scrolling
            var album = await guest.GetStringAsync("/moments?album=" + photographer);
            Assert.DoesNotContain("/moments/foto/" + guestPhoto + "?", album);
            Assert.Equal(StreamPart, System.Text.RegularExpressions.Regex.Matches(album, "class=\"mo-tile\"").Count);
            var more = System.Text.RegularExpressions.Regex.Match(album, "data-mo-more=\"([^\"]+)\"");
            Assert.True(more.Success, "no stream marker");
            var next = WebUtility.HtmlDecode(more.Groups[1].Value);
            Assert.Contains("teil=1", next);
            var part = JsonNode.Parse(await guest.GetStringAsync(next))!;
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(part["html"]!.GetValue<string>(), "class=\"mo-tile\""));
            Assert.DoesNotContain("mo-hour", part["html"]!.GetValue<string>());   // the same hour goes on, no second heading
            Assert.Equal("", part["next"]!.GetValue<string>());
            // the photo page names its album and steps inside it
            Assert.Contains("?album=" + photographer, await guest.GetStringAsync("/moments/foto/" + ids[0] + "?album=" + photographer));
        }
        finally
        {
            // leave the shared app as the other tests expect it: no albums, none of these photos
            foreach (var id in ids) _app.Db(db => db.Database.ExecuteSqlRaw("delete from p_moments_photos where id = {0}", id));
            _app.Db(db => db.Database.ExecuteSqlRaw("delete from p_moments_albums"));
        }
    }

    /// <summary>Saves the sign-in settings (Admin → Moments → Einstellungen → Anmeldung).</summary>
    private async Task SignInSettingsAsync(string mode, string chars = "mixed", int length = 8)
    {
        var admin = await _app.AdminAsync();
        var res = await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupLogin", new Dictionary<string, string>
        {
            ["action"] = "save-settings", ["s_loginMode"] = mode, ["s_codeChars"] = chars, ["s_codeLength"] = length.ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
    }

    private string Column(string column, string name) =>
        _app.Db(db => db.Database.SqlQueryRaw<string>("select " + column + " as Value from p_moments_guests where name = {0}", name).AsEnumerable().Single());

    [Fact]
    public async Task Codes_can_be_shorter_digits_only_or_typed_by_the_hosts()
    {
        await SignInSettingsAsync("code", "digits", 6);
        try
        {
            var (_, digits) = await GuestAsync("Heidi & Michael", "Heidi, Michael");
            Assert.Matches("^[0-9]{6}$", digits);
            await SignedInAsync(digits);

            // a code the hosts typed: dashes, spaces and case do not matter
            var admin = await _app.AdminAsync();
            var res = await PostFormAsync(admin, "/admin/p/moments/guests/new", new Dictionary<string, string> { ["action"] = "save", ["name"] = "Franzi & Eduard", ["code"] = "start-12345" });
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("START12345", Column("code", "Franzi & Eduard"));
            var c = _app.App.Browser();
            var signIn = await c.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "Start 12345" }));
            Assert.Equal("/moments?willkommen=1", signIn.Headers.Location?.OriginalString);

            // taken, too short, or not only letters and digits: refused, nothing stored
            await PostFormAsync(admin, "/admin/p/moments/guests/new", new Dictionary<string, string> { ["action"] = "save", ["name"] = "Martina & Andi", ["code"] = "START12345" });
            await PostFormAsync(admin, "/admin/p/moments/guests/new", new Dictionary<string, string> { ["action"] = "save", ["name"] = "Steffen M.", ["code"] = "ab12" });
            await PostFormAsync(admin, "/admin/p/moments/guests/new", new Dictionary<string, string> { ["action"] = "save", ["name"] = "Kathrin & Marko", ["code"] = "Grüße1234" });
            Assert.Equal(0, _app.Db(db => db.Database.SqlQueryRaw<long>("select count(*) as Value from p_moments_guests where name in ('Martina & Andi', 'Steffen M.', 'Kathrin & Marko')").AsEnumerable().Single()));

            // changing a household's code ends the sign-ins made with the old one
            var id = _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_guests where name = 'Franzi & Eduard'").AsEnumerable().Single());
            await PostFormAsync(admin, "/admin/p/moments/guests/" + id, new Dictionary<string, string> { ["action"] = "save", ["name"] = "Franzi & Eduard", ["code"] = "ZIEL-2026", ["active"] = "true" });
            Assert.Equal("ZIEL2026", Column("code", "Franzi & Eduard"));
            Assert.Contains("name=\"code\"", await c.GetStringAsync("/moments"));
        }
        finally { await SignInSettingsAsync("code"); }
    }

    [Fact]
    public async Task User_name_and_password_as_the_other_way_in()
    {
        await SignInSettingsAsync("both");
        try
        {
            var admin = await _app.AdminAsync();
            await PostFormAsync(admin, "/admin/p/moments/guests", new Dictionary<string, string> { ["action"] = "bulk", ["lines"] = "Markus & Ulla | Markus, Ulla | | Markus | Start12345" });
            // only the hash is stored
            var stored = Column("password", "Markus & Ulla");
            Assert.StartsWith("v1$", stored);
            Assert.DoesNotContain("Start12345", stored);
            Assert.Equal("Markus", Column("login", "Markus & Ulla"));

            // both ways are offered; a wrong password is refused, the user name is not case-sensitive
            var c = _app.App.Browser();
            var page = await c.GetStringAsync("/moments");
            Assert.Contains("name=\"code\"", page);
            Assert.Contains("name=\"benutzer\"", page);
            var wrong = await c.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["benutzer"] = "markus", ["passwort"] = "falsch1234" }));
            Assert.Contains("stimmt nicht", Text(await wrong.Content.ReadAsStringAsync()));
            var ok = await c.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["benutzer"] = "MARKUS", ["passwort"] = "Start12345" }));
            Assert.Equal("/moments?willkommen=1", ok.Headers.Location?.OriginalString);
            Assert.Contains("Willkommen, Markus & Ulla!", Text(await c.GetStringAsync("/moments?willkommen=1")));

            // password only: no code field, the card's link is no way in, the card carries the user name and a line for the password
            await SignInSettingsAsync("password");
            var stranger = _app.App.Browser();
            Assert.DoesNotContain("name=\"code\"", await stranger.GetStringAsync("/moments"));
            Assert.Contains("Benutzernamen und Passwort", Text(await stranger.GetStringAsync("/moments/z/" + Column("code", "Markus & Ulla"))));
            var cards = Text(await admin.GetStringAsync("/moments/karten"));
            Assert.Contains("Benutzername", cards);
            Assert.Contains("Passwort", cards);
            Assert.DoesNotContain("Start12345", cards);

            // a new password ends the sign-ins made with the old one
            var id = _app.Db(db => db.Database.SqlQueryRaw<long>("select id as Value from p_moments_guests where name = 'Markus & Ulla'").AsEnumerable().Single());
            await PostFormAsync(admin, "/admin/p/moments/guests/" + id, new Dictionary<string, string>
            {
                ["action"] = "save", ["name"] = "Markus & Ulla", ["login"] = "Markus", ["password"] = "Ziel2026!", ["active"] = "true"
            });
            Assert.Contains("name=\"benutzer\"", await c.GetStringAsync("/moments"));
        }
        finally { await SignInSettingsAsync("code"); }
    }

    [Fact]
    public async Task A_guest_picks_one_of_the_offered_keywords_while_uploading_and_every_photo_carries_it()
    {
        var admin = await _app.AdminAsync();
        // the hosts offer the tables (Einstellungen → Dateien → Stichworte zur Auswahl beim Hochladen)
        var res = await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupFiles", new Dictionary<string, string>
        {
            ["action"] = "save-settings", ["s_guestUpload"] = "true", ["s_maxUploadMb"] = "25", ["s_videos"] = "true", ["s_maxVideoMb"] = "500", ["s_downloads"] = "original",
            ["s_uploadTags.count"] = "3", ["s_uploadTags.0.v"] = "Startlinie", ["s_uploadTags.1.v"] = "Zieleinlauf", ["s_uploadTags.2.v"] = "Kids-Staffel",
            ["s_uploadTagsLabel"] = "An welchem Tisch habt ihr gesessen?"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        try
        {
            var (_, code) = await GuestAsync("Tisch-Test", "Tina");
            var guest = await SignedInAsync(code);
            var page = await guest.GetStringAsync("/moments/hochladen");
            Assert.Contains("An welchem Tisch habt ihr gesessen?", page);
            Assert.Contains("<option>Zieleinlauf</option>", page);
            Assert.Contains("data-mo-tag", page);

            // a chosen table marks the photo (compared without case, stored as the hosts wrote it)
            await UploadTaggedAsync(guest, "zieleinlauf");
            var photo = LastPhoto();
            Assert.Equal("Zieleinlauf", _app.Db(db => db.Database.SqlQueryRaw<string>(
                "select t.name as Value from p_moments_photo_tags pt join p_moments_tags t on t.id = pt.tag_id where pt.photo_id = {0}", photo).AsEnumerable().Single()));

            // something the hosts did not offer is no keyword at all
            await UploadTaggedAsync(guest, "Erfunden");
            var other = LastPhoto();
            Assert.Equal(0, _app.Db(db => db.Database.SqlQueryRaw<int>("select count(*) as Value from p_moments_photo_tags where photo_id = {0}", other).AsEnumerable().Single()));
            Assert.Equal(0, _app.Db(db => db.Database.SqlQueryRaw<int>("select count(*) as Value from p_moments_tags where name = 'Erfunden'").AsEnumerable().Single()));
        }
        finally
        {
            await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupFiles", new Dictionary<string, string>
            {
                ["action"] = "save-settings", ["s_guestUpload"] = "true", ["s_maxUploadMb"] = "25", ["s_videos"] = "true", ["s_maxVideoMb"] = "500", ["s_downloads"] = "original", ["s_uploadTags.count"] = "0", ["s_uploadTagsLabel"] = ""
            });
        }
    }

    /// <summary>
    /// A small ISO film: ftyp, a moov with mvhd (recorded 2026-10-09 18:30 UTC, 42 s) and a phone's location (©xyz), then <paramref name="body"/> bytes of
    /// "picture" — enough for the server, which never decodes a film.
    /// </summary>
    internal static byte[] Film(int body)
    {
        static byte[] Box(string type, params byte[][] content)
        {
            var len = 8 + content.Sum(c => c.Length);
            var b = new List<byte> { (byte)(len >> 24), (byte)(len >> 16), (byte)(len >> 8), (byte)len };
            b.AddRange(Encoding.Latin1.GetBytes(type));
            foreach (var c in content) b.AddRange(c);
            return b.ToArray();
        }
        static byte[] U32(long v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        var created = (long)(new DateTime(2026, 10, 9, 18, 30, 0, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        var mvhd = Box("mvhd", new byte[4], U32(created), U32(created), U32(1000), U32(42_000), new byte[80]);
        var xyz = Box("©xyz", new byte[] { 0, 18, 0x15, 0xC7 }, Encoding.ASCII.GetBytes("+48.8577+002.2950/"));
        var moov = Box("moov", mvhd, Box("udta", xyz));
        var data = new byte[body];
        for (var i = 0; i < body; i++) data[i] = (byte)(i * 7 + 3);
        return [.. Box("ftyp", Encoding.ASCII.GetBytes("isom"), U32(512), Encoding.ASCII.GetBytes("isomiso2mp41")), .. moov, .. Box("mdat", data)];
    }

    private static async Task<JsonObject> PostVideoAsync(HttpClient c, string token, string action, Action<MultipartFormDataContent> fill)
    {
        using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(action), "action" }, { new StringContent("1"), "ajax" } };
        fill(form);
        var res = await c.PostAsync("/moments/hochladen", form);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();
    }

    /// <summary>Uploads a film the way the page's script does: start, pieces in order, done with the poster. Answers the last answer.</summary>
    private static async Task<JsonObject> UploadVideoAsync(HttpClient c, byte[] film, string name = "VID_0001.mp4", byte[]? poster = null)
    {
        var token = AppFactory.Token(await c.GetStringAsync("/moments/hochladen"))!;
        var start = await PostVideoAsync(c, token, "vstart", f => { f.Add(new StringContent(name), "name"); f.Add(new StringContent(film.Length.ToString()), "size"); });
        if (start["ok"]!.GetValue<bool>() != true) return start;
        var id = start["id"]!.GetValue<string>();
        var chunk = start["chunk"]!.GetValue<int>();
        for (var n = 0; n * chunk < film.Length; n++)
        {
            var piece = film.AsSpan(n * chunk, Math.Min(chunk, film.Length - n * chunk)).ToArray();
            var r = await PostVideoAsync(c, token, "vpart", f => { f.Add(new StringContent(id), "id"); f.Add(new StringContent(n.ToString()), "n"); f.Add(new ByteArrayContent(piece), "part", "part"); });
            Assert.True(r["ok"]!.GetValue<bool>(), r.ToJsonString());
        }
        return await PostVideoAsync(c, token, "vdone", f =>
        {
            f.Add(new StringContent(id), "id");
            f.Add(new StringContent("1920"), "w"); f.Add(new StringContent("1080"), "h");
            if (poster is not null) { f.Add(new ByteArrayContent(poster), "view", "view.jpg"); f.Add(new ByteArrayContent(poster), "thumb", "thumb.jpg"); }
        });
    }

    [Fact]
    public async Task A_video_goes_up_in_pieces_loses_its_location_plays_with_seeking_and_stays_private_until_released()
    {
        var admin = await _app.AdminAsync();
        await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupFiles", new Dictionary<string, string>
        {
            ["action"] = "save-settings", ["s_guestUpload"] = "true", ["s_maxUploadMb"] = "25", ["s_videos"] = "true", ["s_maxVideoMb"] = "500", ["s_downloads"] = "original",
            ["s_uploadTags.count"] = "0", ["s_uploadTagsLabel"] = ""
        });
        var (_, code) = await GuestAsync("Video Familie", "Ina");
        var (_, otherCode) = await GuestAsync("Video Nachbarn", "Olaf");
        var guest = await SignedInAsync(code);
        var other = await SignedInAsync(otherCode);
        Assert.Contains("accept=\"image/*,video/*\"", await guest.GetStringAsync("/moments/hochladen"));

        // 13 MB: three pieces
        var film = Film(13 * 1024 * 1024);
        var done = await UploadVideoAsync(guest, film, poster: Jpeg(gps: false));
        Assert.True(done["ok"]!.GetValue<bool>(), done.ToJsonString());
        Assert.True(done["pending"]!.GetValue<bool>());
        var id = LastPhoto();
        Assert.Equal("video", _app.Db(db => db.Database.SqlQueryRaw<string>("select kind as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        Assert.Equal(42, _app.Db(db => db.Database.SqlQueryRaw<int>("select duration as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        Assert.StartsWith("2026-10-09T20:30", _app.Db(db => db.Database.SqlQueryRaw<string>("select taken as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        Assert.Equal(0, _app.Db(db => db.Database.SqlQueryRaw<int>("select count(*) as Value from p_moments_meta where name like 'up:%'").AsEnumerable().Single()));   // the pieces are gone

        // the owner plays it: whole, the location zeroed, everything else byte for byte; and with seeking (range)
        var whole = await guest.GetByteArrayAsync("/moments/video/" + id);
        Assert.Equal(film.Length, whole.Length);
        Assert.False(Contains(whole, Encoding.ASCII.GetBytes("48.8577")));
        Assert.True(Contains(whole, Encoding.ASCII.GetBytes("+00.0000+000.0000/")));
        var differ = Enumerable.Range(0, film.Length).Count(i => film[i] != whole[i]);
        Assert.Equal(10, differ);   // the ten digits of the location, nothing else
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/moments/video/" + id))
        {
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(film.Length - 100, film.Length - 1);
            var res = await guest.SendAsync(req);
            Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
            Assert.Equal("video/mp4", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal(film[^100..], await res.Content.ReadAsByteArrayAsync());
        }
        var page = await guest.GetStringAsync("/moments/foto/" + id);
        Assert.Contains("<video controls playsinline", page);
        Assert.Contains("src=\"/moments/video/" + id + "\"", page);

        // another household sees nothing of it before the release, then the player and a tile with the length
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/moments/video/" + id)).StatusCode);
        await PostFormAsync(admin, "/moments/foto/" + id, new Dictionary<string, string> { ["action"] = "approve", ["q"] = "" });
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/moments/video/" + id)).StatusCode);
        Assert.Contains("0:42", await other.GetStringAsync("/moments?alle=1"));
        var download = await other.GetAsync("/moments/download/" + id);
        Assert.Equal(".mp4", Path.GetExtension(download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"')));

        // a video without a poster shows the placeholder picture, never the film under a picture's name
        Assert.True((await UploadVideoAsync(guest, Film(1000), "ohne.mov"))["ok"]!.GetValue<bool>());
        var bare = LastPhoto();
        var thumb = await guest.GetAsync($"/moments/bild/{bare}/t");
        Assert.Equal("image/svg+xml", thumb.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/moments/bild/{bare}/o")).StatusCode);

        // refused: something that is no film, a film too large, and pieces sent into another household's upload
        var fake = await UploadVideoAsync(guest, Encoding.ASCII.GetBytes("this is no film at all, just text"), "fake.mp4");
        Assert.False(fake["ok"]!.GetValue<bool>());
        var token = AppFactory.Token(await guest.GetStringAsync("/moments/hochladen"))!;
        var big = await PostVideoAsync(guest, token, "vstart", f => { f.Add(new StringContent("riesig.mp4"), "name"); f.Add(new StringContent((600L * 1024 * 1024).ToString()), "size"); });
        Assert.False(big["ok"]!.GetValue<bool>());
        var mine = await PostVideoAsync(guest, token, "vstart", f => { f.Add(new StringContent("halb.mp4"), "name"); f.Add(new StringContent("100"), "size"); });
        var otherToken = AppFactory.Token(await other.GetStringAsync("/moments/hochladen"))!;
        var foreign = await PostVideoAsync(other, otherToken, "vpart", f => { f.Add(new StringContent(mine["id"]!.GetValue<string>()), "id"); f.Add(new StringContent("0"), "n"); f.Add(new ByteArrayContent(new byte[100]), "part", "part"); });
        Assert.False(foreign["ok"]!.GetValue<bool>());
    }

    /// <summary>1.13 — IMG_9789.mov came from an iPhone without a poster: the back office showed the placeholder (a play sign) as a picture that did
    /// nothing. Now it plays the film there, and the hosts take a frame as the poster, which replaces the placeholder everywhere.</summary>
    [Fact]
    public async Task The_back_office_plays_a_video_and_gives_one_without_a_poster_a_picture_of_it()
    {
        var admin = await _app.AdminAsync();
        await PostFormAsync(admin, "/admin/p/moments/_settings?group=moments.set.groupFiles", new Dictionary<string, string>
        {
            ["action"] = "save-settings", ["s_guestUpload"] = "true", ["s_maxUploadMb"] = "25", ["s_videos"] = "true", ["s_maxVideoMb"] = "500", ["s_downloads"] = "original",
            ["s_uploadTags.count"] = "0", ["s_uploadTagsLabel"] = ""
        });
        var (_, code) = await GuestAsync("iPhone Familie", "Ivo");
        var guest = await SignedInAsync(code);
        Assert.True((await UploadVideoAsync(guest, Film(2000), "IMG_9789.mov"))["ok"]!.GetValue<bool>());
        var id = LastPhoto();
        var placeholder = await guest.GetAsync($"/moments/bild/{id}/t");
        Assert.Equal("image/svg+xml", placeholder.Content.Headers.ContentType?.MediaType);
        Assert.True(placeholder.Headers.CacheControl?.NoCache);   // a poster may come later — the placeholder is not kept

        // the back office: a real player, the note that the picture is missing, the button that takes one
        var page = await admin.GetStringAsync("/admin/p/moments/photos/" + id);
        Assert.Contains("<video controls playsinline", page);
        Assert.Contains("src=\"/moments/video/" + id + "\"", page);
        Assert.Contains("data-mo-poster-take", page);
        Assert.Contains("data-mo-poster-state", page);
        Assert.True(page.Contains("no preview picture") || page.Contains("fehlt das Vorschaubild"));

        async Task<HttpResponseMessage> Poster(byte[]? picture)
        {
            var token = AppFactory.Token(await admin.GetStringAsync("/admin/p/moments/photos/" + id))!;
            using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent("poster"), "action" },
                { new StringContent("2160"), "w" }, { new StringContent("3840"), "h" } };
            if (picture is not null) { form.Add(new ByteArrayContent(picture), "view", "poster.jpg"); form.Add(new ByteArrayContent(picture), "thumb", "poster-t.jpg"); }
            return await admin.PostAsync("/admin/p/moments/photos/" + id, form);
        }

        // nothing that is a picture: refused, nothing changed
        Assert.Equal(HttpStatusCode.Redirect, (await Poster(Encoding.ASCII.GetBytes("no picture"))).StatusCode);
        Assert.Equal("", _app.Db(db => db.Database.SqlQueryRaw<string>("select view as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));

        // a frame: stored as view + tile, with the film's size, served to the guests instead of the placeholder
        Assert.Equal(HttpStatusCode.Redirect, (await Poster(Jpeg(gps: false))).StatusCode);
        var view = _app.Db(db => db.Database.SqlQueryRaw<string>("select view as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single());
        Assert.StartsWith("p/", view);
        Assert.Equal(3840, _app.Db(db => db.Database.SqlQueryRaw<int>("select height as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
        Assert.Equal("image/jpeg", (await guest.GetAsync($"/moments/bild/{id}/t")).Content.Headers.ContentType?.MediaType);
        Assert.Equal("image/jpeg", (await guest.GetAsync($"/moments/bild/{id}/v")).Content.Headers.ContentType?.MediaType);
        var after = await admin.GetStringAsync("/admin/p/moments/photos/" + id);
        Assert.DoesNotContain("no preview picture", after);
        Assert.Contains("/v?r=" + Path.GetFileNameWithoutExtension(view), after);

        // a second frame replaces the first under a fresh name; the old files are gone
        Assert.Equal(HttpStatusCode.Redirect, (await Poster(Jpeg(gps: false))).StatusCode);
        var second = _app.Db(db => db.Database.SqlQueryRaw<string>("select view as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single());
        Assert.NotEqual(view, second);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync($"/moments/bild/{id}/v")).StatusCode);

        // a guest cannot do this (the back office is the admin's)
        var refused = await guest.PostAsync("/admin/p/moments/photos/" + id, new FormUrlEncodedContent(new Dictionary<string, string> { ["action"] = "poster" }));
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        Assert.Equal(second, _app.Db(db => db.Database.SqlQueryRaw<string>("select view as Value from p_moments_photos where id = {0}", id).AsEnumerable().Single()));
    }

    private static async Task UploadTaggedAsync(HttpClient c, string tag)
    {
        var page = await c.GetStringAsync("/moments/hochladen");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(AppFactory.Token(page)!), "__RequestVerificationToken" }, { new StringContent("upload"), "action" }, { new StringContent("1"), "ajax" },
            { new StringContent(tag), "tag" }, { new ByteArrayContent(Jpeg()), "file", "tisch.jpg" }
        };
        var res = await c.PostAsync("/moments/hochladen", form);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(JsonNode.Parse(await res.Content.ReadAsStringAsync())!["ok"]!.GetValue<bool>());
    }
}

/// <summary>
/// The guess limit (plugins/moments, Throttle) in an application of its own: the limit is the plugin's memory, and the misses counted here must not
/// reach the other Moments tests, which all come from the same test address.
/// </summary>
public class MomentsThrottleTests : IClassFixture<MomentsApp>
{
    private readonly MomentsApp _app;
    public MomentsThrottleTests(MomentsApp app) => _app = app;

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    private async Task<string> GuestAsync(string name)
    {
        var admin = await _app.AdminAsync();
        var html = await admin.GetStringAsync("/admin/p/moments/guests/new");
        var res = await admin.PostAsync("/admin/p/moments/guests/new", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(html)!, ["action"] = "save", ["name"] = name, ["people"] = name
        }));
        var id = long.Parse(res.Headers.Location!.OriginalString.Split('/').Last().Split('?')[0]);
        return _app.Db(db => db.Database.SqlQueryRaw<string>("select code as Value from p_moments_guests where id = {0}", id).AsEnumerable().Single());
    }

    [Fact]
    public async Task Typos_of_a_whole_venue_do_not_lock_out_the_others_but_a_guessing_phone_is_stopped()
    {
        // every phone of a party comes from the venue's one address — here the test address
        {
            var code = await GuestAsync("Saal & WLAN");
            // one phone guesses: after 12 misses it is refused even with the right code
            var guesser = _app.App.Browser();
            guesser.DefaultRequestHeaders.UserAgent.ParseAdd("Rater/1.0");
            for (var i = 0; i < 12; i++)
                await guesser.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "ZZZZ-ZZ" + (char)('A' + i) + "Z" }));
            var refused = await guesser.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code }));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("Zu viele", Text(await refused.Content.ReadAsStringAsync()));
            // another phone on the same Wi-Fi (the same address) still gets in — long codes are the only way in
            var other = _app.App.Browser();
            other.DefaultRequestHeaders.UserAgent.ParseAdd("Gast/2.0");
            var ok = await other.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code }));
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            // the code stays in the field after a typo
            var typo = await other.PostAsync("/moments/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "abcd-efgh" }));
            Assert.Contains("value=\"abcd-efgh\"", await typo.Content.ReadAsStringAsync());
        }
    }

}
