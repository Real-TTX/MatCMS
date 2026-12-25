using Microsoft.AspNetCore.HttpOverrides;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using System.Globalization;
using System.Threading.RateLimiting;
using MatCMS.Content;
using MatCMS.Data;
using MatCMS.Services;
using MatCMS.Shared;
using MatPlatform;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
var builder = WebApplication.CreateBuilder(args);

// ImageSharp keeps a pool of buffers by default; a gallery view (dozens of decodes) leaves tens of MB
// HELD after the burst — it never shrinks back and reads like a leak. Cap the pool so a low-traffic CMS
// instance returns the memory. Measured ~40 MB lower working set per instance after image processing; the
// price is re-allocating buffers on the next image op, negligible for occasional thumbnailing.
SixLabors.ImageSharp.Configuration.Default.MemoryAllocator =
    SixLabors.ImageSharp.Memory.MemoryAllocator.Create(
        new SixLabors.ImageSharp.Memory.MemoryAllocatorOptions { MaximumPoolSizeMegabytes = 8 });

// --- Localization ---------------------------------------------------------
// The CONTENT culture universe: public "/{culture}/…" routes, the active-languages setting and every
// page/menu locale. Adding a content language = add the code to Localizer.SupportedCultures.
// The ADMIN-UI language is a SECOND, smaller list (Localizer.AdminUiCultures, currently de/en) —
// the back-office switcher and /set-language read that one. Keep them apart: they were one list once,
// and then "offer fewer admin languages" would have deleted the /hr/ and /sk/ pages of a live site.
string[] supportedCultures = Localizer.SupportedCultures;

// --- Storage locations (persisted via Docker volume at /app/appdata) ---
// NOTE: folder is "appdata" (not "data") to avoid clashing with the source "Data/" folder
// in .dockerignore on case-insensitive (Windows) build hosts.
var dataDir = Path.Combine(builder.Environment.ContentRootPath, "appdata");
Directory.CreateDirectory(dataDir);

// Legacy DB rename: earlier versions named the SQLite file "feusys.db". Rename on the way up so
// existing volumes keep working without a manual step. Only runs when the new name doesn't exist
// yet — never overwrites current data. Journals (-shm/-wal/-journal) travel with it.
{
    var oldDb = Path.Combine(dataDir, "feusys.db");
    var newDb = Path.Combine(dataDir, "matcms.db");
    if (!File.Exists(newDb) && File.Exists(oldDb))
    {
        try
        {
            File.Move(oldDb, newDb);
            foreach (var suffix in new[] { "-shm", "-wal", "-journal" })
            {
                var oldSide = oldDb + suffix;
                var newSide = newDb + suffix;
                if (File.Exists(oldSide) && !File.Exists(newSide)) File.Move(oldSide, newSide);
            }
        }
        catch { /* If the rename fails (locked / permissions), EnsureCreated will create a fresh
                   matcms.db and no data is lost — the old file stays put until the operator fixes it. */ }
    }
}

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Data Source=appdata/matcms.db";

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));

// Apply the per-site DEFAULT (root) content language BEFORE routing/localization are configured
// (both capture Localizer.DefaultCulture at startup). Read directly from the settings table; a missing
// DB/table/row leaves the built-in "de". An env var wins (handy for containers). A change needs a restart.
{
    var configuredDefault = Environment.GetEnvironmentVariable("MATCMS_DEFAULT_LANG");
    string? rootRoute = null;
    try
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
        using var probe = new AppDbContext(opts);
        if (string.IsNullOrWhiteSpace(configuredDefault))
            configuredDefault = probe.SiteSettings.AsNoTracking()
                .FirstOrDefault(s => s.Key == SettingKeys.DefaultLanguage)?.Value;
        rootRoute = probe.SiteSettings.AsNoTracking().FirstOrDefault(s => s.Key == SettingKeys.DefaultAtRoot)?.Value;
    }
    catch { /* fresh DB / not migrated yet → keep the built-in default */ }
    Localizer.SetDefaultCulture(configuredDefault);
    Localizer.SetDefaultAtRoot(rootRoute);
}

// Persist data-protection keys so auth cookies survive container restarts.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("MatCMS");

// When this instance is meant to be logged into INSIDE the cloud admin's iframe, its login lives in
// a CROSS-ORIGIN frame. A SameSite=Lax cookie is neither sent nor set there, so the auth AND the
// antiforgery cookie have to be SameSite=None; Secure to survive — otherwise the login POST looks
// like it does nothing and the frame stays blank. None demands Secure, so it REQUIRES the instance to
// be served over HTTPS; turning it on for a plain-http/local site would break login instead of fixing
// it. Off = the previous Lax behaviour, unchanged.
// Read from the SETTINGS TABLE (roll-out-able from a cloud profile — no container env var, which is the
// whole point: the cloud that manages these instances can turn it on for a fleet). The env var
// MatCms:EmbedAuth stays as an optional override that wins when present. Read here at startup, exactly
// like the default language above, because the cookie options are built now; a change needs a restart,
// which the cloud can trigger for the instances it created.
bool embedAuth;
if (bool.TryParse(builder.Configuration["MatCms:EmbedAuth"], out var embedAuthEnv))
    embedAuth = embedAuthEnv;
else
{
    var v = "";
    try
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
        using var probe = new AppDbContext(opts);
        v = probe.SiteSettings.AsNoTracking().FirstOrDefault(s => s.Key == SettingKeys.EmbedAuth)?.Value ?? "";
    }
    catch { /* fresh DB / not migrated yet → default off */ }
    embedAuth = v.Trim().ToLowerInvariant() is "1" or "true" or "on" or "yes";
}

// --- The Mat platform (MatDesign docs/PLATFORM.md), both parts OPTIONAL -----------------------------
// A broker such as MatOS injects these variables when it binds a capability; they are runtime environment, not site settings (no
// MatCms:* key, nothing in the database, so no backup or rollout carries them). Without them the site is exactly what it was:
//  - mail.smtp      MATSMTP_*             → EmailService sends through MatSMTP (after the cloud relay, before the site's own SMTP).
//  - identity.oidc  MATIDENTITY_AUTHORITY → back-office admins sign in through MatIdentity (members stay local); /login?local=1 always stays.
// MatPlatform/ is a COPY of MatDesign's src/MatPlatform (tools/matplatform-copy.js), never edited here. Only these two parts of it are
// used: the platform's /api is not mapped (the site's own /api/… routes, and the catalog entry describes MatCMS instead).
var platform = MatPlatform.MatPlatformSettings.From(builder.Configuration, MatCMS.Services.SiteIdentityUsers.AppId);
builder.Services.AddSingleton(platform);
builder.Services.AddSingleton(MatPlatform.MatSmtpSettings.From(builder.Configuration));

// --- Authentication: cookie based, login via /login; with MATIDENTITY_AUTHORITY also through MatIdentity ---
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
        options.Cookie.Name = "matcms.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = embedAuth ? SameSiteMode.None : SameSiteMode.Lax;
        if (embedAuth) options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        MatCMS.Services.RelativeAuthRedirects.Apply(options);   // behind the edge the Host is the node's address, not the browser's
        // A session that came through MatIdentity ends when MatIdentity ends it (back-channel logout). A local or cloud-SSO session is
        // not looked at, so without MatIdentity this costs nothing.
        options.Events.OnValidatePrincipal = MatCMS.Services.AuthService.ValidatePrincipalAsync;
    })
    // Sign-in of back-office admins through MatIdentity — only when MATIDENTITY_AUTHORITY is set (otherwise this adds no scheme at all).
    .AddMatIdentitySignIn<MatCMS.Services.SiteIdentityUsers>(platform, o =>
    {
        o.CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/login?local=1&denied=1";
    })
    // A SECOND, independent scheme for public-site visitors (the "guest area" login). Its own cookie
    // and login path, kept apart from the admin one so the two audiences never bleed into each other.
    // A visitor is accessing the site directly (not through the cloud iframe), so this stays Lax.
    .AddCookie(MatCMS.Services.MemberService.Scheme, options =>
    {
        options.LoginPath = "/anmelden";
        options.LogoutPath = "/anmelden";
        options.AccessDeniedPath = "/anmelden";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.Name = "matcms.member";
        // A new password ends the sessions opened with the old one (SiteMember.SessionStamp); a deleted or switched-off account is out at once.
        options.Events.OnValidatePrincipal = MatCMS.Services.MemberService.ValidatePrincipalAsync;
        MatCMS.Services.RelativeAuthRedirects.Apply(options);
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
});

builder.Services.AddScoped<MatCMS.Services.MemberService>();

builder.Services.AddLocalization();
builder.Services.AddSingleton<Localizer>();

// Let Razor emit non-ASCII characters (umlauts, en-dash, ellipsis) literally instead of as HTML
// numeric entities. The entity form is fine in HTML body text but shows up raw when a localized
// string is placed into a <script> and assigned to element.textContent (e.g. the update check).
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
    options.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    // Build CultureInfos defensively: under some runtime globalization modes a specific culture may
    // not be creatable — skip those rather than failing startup (the default must always work).
    var cultures = supportedCultures
        .Select(c => { try { return new CultureInfo(c); } catch { return null; } })
        .Where(c => c is not null).Select(c => c!).ToList();
    if (cultures.Count == 0) cultures.Add(new CultureInfo(Localizer.ResourceFallbackCulture));
    // UI default = the resource-authoring language (admin chrome), independent of the site's content
    // root language (Localizer.DefaultCulture) — a cookie / Accept-Language still overrides per request.
    options.DefaultRequestCulture = new RequestCulture(Localizer.ResourceFallbackCulture);
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    // Our provider decides first (admin → English default + cookie override; public → content locale
    // from the URL). It always yields a result; cookie/Accept-Language remain as harmless fallbacks.
    options.RequestCultureProviders =
    [
        new MatCMS.Services.MatCmsCultureProvider(),
        new CookieRequestCultureProvider(),
        new AcceptLanguageHeaderRequestCultureProvider()
    ];
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<TwoFactorService>();
builder.Services.AddScoped<MemberTwoFactorService>();
builder.Services.AddScoped<BlockRegistry>();
builder.Services.AddScoped<MatCMS.Services.MediaFocus>();
builder.Services.AddScoped<SiteContext>();
builder.Services.AddScoped<PublicContentService>();
builder.Services.AddScoped<ContentTransferService>();
builder.Services.AddScoped<BackupManager>();
builder.Services.AddScoped<CleanupService>();
builder.Services.AddScoped<CloudBackupService>();
builder.Services.AddHostedService<BackupSchedulerService>();
builder.Services.AddHostedService<LogRetentionService>();
// Visitor statistics: counted in memory per request, written once a minute (Admin → Statistik).
builder.Services.AddSingleton<StatsCollector>();
builder.Services.AddScoped<StatsService>();
builder.Services.AddScoped<AttentionService>();
builder.Services.AddScoped<MaintenanceNotice>();
builder.Services.AddHostedService<StatsFlushService>();
builder.Services.AddHttpClient();
// "Beitrag aus Link": its own client, because the URL comes from a person — the handler refuses
// internal addresses at connect time (see PostImportService.CreateHandler).
builder.Services.AddHttpClient(PostImportService.HttpClientName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(25);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("MatCMS-Import/1.0 (+https://github.com/real-ttx/matcms)");
    c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE,de;q=0.9,en;q=0.6");
}).ConfigurePrimaryHttpMessageHandler(PostImportService.CreateHandler);
builder.Services.AddScoped<PostImportService>();
// Stateless apart from the file cache it manages, so one instance for the whole app.
builder.Services.AddSingleton<ThumbnailService>();
builder.Services.AddSingleton<SitePreview>();
builder.Services.AddScoped<MediaEditor>();
builder.Services.AddScoped<VersionService>();
builder.Services.AddScoped<EmailService>();
// Self-hosted form anti-spam (honeypot + signed timing + PoW + captcha). Stateless apart from the
// per-IP rate-limit counter it keeps in the shared memory cache, so one instance for the whole app.
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<FormGuard>();
builder.Services.AddSingleton<MaintenanceAccess>();
builder.Services.AddScoped<TranslationService>();
// AI: the site's own connection (API key or ChatGPT account, Einstellungen → KI) or the cloud relay. The ChatGPT login state is
// ONE per process: a refresh token may be used by one caller at a time.
builder.Services.AddScoped<OwnAi>();
builder.Services.AddSingleton<MatCMS.Shared.Ai.ChatGptLoginStates>();
builder.Services.AddScoped<SiteChatGptAccounts>();
builder.Services.AddScoped<IAiTransport, SiteAiTransport>();
builder.Services.AddScoped<AiService>();
builder.Services.AddScoped<BlockGenerator>();
// The AI assistant (Admin → KI-Assistent): the runner is ONE instance — it holds the queue and the running runs — and
// also the hosted service that works the queue; everything a run uses is scoped to that run.
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantBlocks>();
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantTools>();
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantUndo>();
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantFiles>();
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantAgent>();
builder.Services.AddScoped<MatCMS.Services.Assistant.AssistantService>();
builder.Services.AddSingleton<MatCMS.Services.Assistant.AssistantRunner>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatCMS.Services.Assistant.AssistantRunner>());
// The site's own MCP server (/mcp) on the assistant's tools — off until the admin switches it on (Admin → API-Schlüssel).
MatCMS.Services.Mcp.SiteMcpServer.AddTo(builder.Services);
builder.Services.AddSingleton<PluginRegistry>();
builder.Services.AddSingleton<AdminNav>();
builder.Services.AddSingleton<MatCMS.Services.Plugins.PluginDataService>();
builder.Services.AddSingleton<MatCMS.Services.Plugins.PluginContributions>();
builder.Services.AddScoped<RazorPartialRenderer>();
builder.Services.AddScoped<MatCMS.Services.Plugins.PluginPageService>();
builder.Services.AddSingleton<MatCMS.Services.Plugins.PluginJobService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatCMS.Services.Plugins.PluginJobService>());
builder.Services.AddScoped<PluginRunner>();
// The one dynamic endpoint behind which every public plugin route lives (see PluginRouteTransformer).
builder.Services.AddSingleton<MatCMS.Services.Plugins.PluginRouteTransformer>();
// Native plugins: collectible load contexts, one per plugin, alive as long as the plugin is loaded.
builder.Services.AddSingleton<MatCMS.Services.Plugins.NativePluginHost>();

// MatCMS.Cloud link: state is a singleton (the admin UI reads the last result), the worker sends an
// outbound heartbeat once a minute. Unconfigured = the service does nothing at all.
builder.Services.AddSingleton<CloudState>();
builder.Services.AddScoped<CloudService>();
builder.Services.AddScoped<CloudSyncService>();
builder.Services.AddScoped<CloudCatalogService>();
builder.Services.AddScoped<MatcmsStoreClient>();
builder.Services.AddSingleton<MatcmsStoreUpdates>();
builder.Services.AddHostedService<MatcmsStoreUpdateService>();
builder.Services.AddScoped<SiteApiKeyService>();
// Applies cloud-offered content operations (AI changes via the MCP server) through the site's own
// validated writers. Resolved on demand by CloudService while handling a heartbeat response.
builder.Services.AddScoped<ContentOpApplier>();
builder.Services.AddHostedService<CloudConnectionService>();
// Meldet sich selbst an, wenn MatCms:Cloud:Url und :JoinCode gesetzt sind — der Weg, auf dem eine
// aus der Cloud erzeugte Instanz ohne Zutun in ihr Profil findet.
builder.Services.AddHostedService<CloudAutoEnrollService>();

// Basic brute-force protection for the login endpoint (per client IP).
// Behind a reverse proxy, enable ForwardedHeaders so the real client IP is used.
// ASP.NET hängt an jede Antwort, die ein Antiforgery-Token rendert, ein X-Frame-Options: SAMEORIGIN.
// Gedacht gegen Clickjacking, hier aber ein Rundumschlag: er verbietet AUCH der eigenen Cloud, die
// Website zu zeigen — und zwar genau auf den Seiten mit Formular, allen voran der Anmeldeseite.
// Abgeschaltet und weiter unten durch eine Regel ersetzt, die dieselbe Gefahr abwehrt, aber die
// eine erlaubte Einbettung benennt.
builder.Services.AddAntiforgery(o =>
{
    o.SuppressXFrameOptionsHeader = true;
    // Same reason as the auth cookie above: inside the cloud's cross-origin iframe a Lax antiforgery
    // cookie is never set, so the login form's token check would fail there. Kept in step with it.
    if (embedAuth)
    {
        o.Cookie.SameSite = SameSiteMode.None;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    }
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // On rejection, report 429 where possible. (A body-bearing POST rejected before its body is read
    // can still surface as 400 from Kestrel; the request is rejected either way, so abuse stays bounded.)
    options.OnRejected = (context, _) =>
    {
        if (!context.HttpContext.Response.HasStarted)
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("login", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Anonymous public plugin endpoints (/plugin/{key}) — throttle per client IP so a visitor-facing
    // write endpoint (e.g. review submission) can't be hammered to bloat storage.
    // Cloud-initiated adoption (/api/cloud/link) takes admin credentials, so it is a login endpoint
    // in all but name and gets the same treatment: a tight per-IP budget.
    options.AddPolicy("cloudLink", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("publicPlugin", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddRazorPages(options =>
{
    // Everything under /Admin requires the Admin role.
    options.Conventions.AuthorizeFolder("/Admin", "Admin");

    // Multilingual content routing: the page's own "/{slug?}" route answers the prefix-less URLs, a second route on
    // the same View page answers "/{culture}/{slug?}" (/en, /en/about) — for EVERY supported culture, the default one
    // included: with the "Standardroute" off the default language lives at /de/…, with it on /de/… is a redirect to the
    // prefix-less URL (View.OnGetAsync decides, live, from Localizer.DefaultAtRoot). Constrained to the culture codes, so
    // it never shadows a page slug.
    {
        var pattern = string.Join("|", Localizer.SupportedCultures
            .Select(System.Text.RegularExpressions.Regex.Escape));
        options.Conventions.AddPageRoute("/View", $"{{culture:regex(^({pattern})$)}}/{{slug?}}");
    }
});

var app = builder.Build();
// The thumbnail versions read the uploads folder; resolved once here so the first page already links versioned thumbnails.
app.Services.GetRequiredService<ThumbnailService>();

// --- Behind a reverse proxy ------------------------------------------------
// Without this the app only ever sees what the proxy speaks to it: http, the proxy's own address,
// and the internal host name. Three things then go quietly wrong — the rate limit on /login counts
// every visitor as the same client, and the base URL the site reports about itself comes out as
// http://, which the cloud stores, links to and FRAMES, so an https admin refuses to show it as
// mixed content.
//
// Trusting these headers is only safe from a proxy nobody can bypass, which is why the default stays
// ASP.NET's: loopback only. In Docker the proxy is a different container with a private address, so
// it has to be named — either a specific one via MatCms:Proxy:Known, or the whole private
// network by setting MatCms:Proxy:TrustAll. Trust-all belongs to a container that is
// reachable ONLY through its proxy: anywhere else, a client could set the headers itself and claim
// any address it likes.
var fwd = new ForwardedHeadersOptions
{
    // The SCHEME by default, and nothing else. Getting it wrong is what makes an app behind a proxy
    // build http:// links on an https site — links a browser then refuses — and nobody should have to
    // configure their way out of that. Faking it costs an attacker a wrong link; faking the client IP
    // (XForwardedFor) would hand them the login rate limit, so that one stays opt-in below.
    ForwardedHeaders = ForwardedHeaders.XForwardedProto
};

// Trusted from private address space, which is exactly where a reverse proxy in Docker sits. A
// request arriving straight from the internet carries a public source address and is NOT trusted, so
// this cannot be used from outside to fake the scheme. Without these the default is loopback only —
// and a proxy in another container is not loopback, which is why forwarded headers appear to do
// nothing in every Docker setup until somebody configures them.
foreach (var net in new[]
{
    new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("10.0.0.0"), 8),
    new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("172.16.0.0"), 12),
    new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("192.168.0.0"), 16),
    new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("fc00::"), 7),
})
{
    fwd.KnownNetworks.Add(net);
}
var knownProxy = (builder.Configuration["MatCms:Proxy:Known"] ?? "").Trim();
if (bool.TryParse(builder.Configuration["MatCms:Proxy:TrustAll"], out var trustAll) && trustAll)
{
    // Only now the client address and host as well — that is the part worth a deliberate switch.
    fwd.ForwardedHeaders |= ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost;
    // Clearing both lists is what makes the headers count from ANY hop — see the warning above.
    fwd.KnownNetworks.Clear();
    fwd.KnownProxies.Clear();
    // Two hops: behind the cloud's edge the chain is visitor → edge → host proxy, and the host proxy (trusting the
    // edge) forwards "visitor, edge". With the default of one hop the edge would be taken for the visitor. Not a
    // new exposure: the host proxy replaces an X-Forwarded-For from anybody it does not trust, and trust-all could
    // already be faked by whoever reaches the container directly — the warning above stands.
    fwd.ForwardLimit = 2;
}
else if (knownProxy.Length > 0)
{
    fwd.ForwardedHeaders |= ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost;
    foreach (var one in knownProxy.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        if (System.Net.IPAddress.TryParse(one, out var ip)) fwd.KnownProxies.Add(ip);
}
app.UseForwardedHeaders(fwd);

// Is it alive? Asked by whoever runs the container — first, because everything below needs the database.
app.UseSiteHealth();

// Der Ersatz: frame-ancestors erlaubt die eigene Herkunft und, falls verbunden, die Cloud. Das ist
// dieselbe Abwehr wie X-Frame-Options, nur benennt sie den einen Fall, den es geben soll, statt
// pauschal alles zu verbieten. Ohne Cloud-Verbindung bleibt es bei 'self' — also beim alten Schutz.
app.Use(async (ctx, next) =>
{
    var site = ctx.RequestServices.GetRequiredService<MatCMS.Services.SiteContext>();
    // BEIDE Wege zur Cloud: der, über den diese Website sie erreicht, und der, unter dem ein
    // Betreiber sie im Browser aufruft. Die beiden sind nicht immer dieselbe Herkunft — eine Instanz
    // im Docker-Netz erreicht die Cloud vielleicht als http://cloud:8080, während der Browser
    // https://cloud.example.com öffnet. Nur die zweite Adresse entscheidet über die Einbettung, und
    // nur die Cloud kennt sie; sie meldet sie im Herzschlag.
    string? Origin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : null;
    var allowed = new[]
    {
        Origin(site.Get(MatCMS.Services.SettingKeys.CloudUrl)),
        Origin(site.Get(MatCMS.Services.SettingKeys.CloudPublicUrl)),
    }.Where(o => o is not null).Distinct().ToList();
    ctx.Response.Headers["Content-Security-Policy"] =
        allowed.Count == 0 ? "frame-ancestors 'self'" : $"frame-ancestors 'self' {string.Join(" ", allowed)}";

    // EmbedAuth ZUR LAUFZEIT: im Cloud-iFrame müssen Auth- und Antiforgery-Cookie SameSite=None; Secure
    // sein, sonst werden sie im fremd-origin Rahmen nie gesetzt und die Anmeldung tut scheinbar nichts.
    // Bewusst hier per Response-Rewrite statt beim Start (Cookie-Optionen), denn ein Startup-Wert bräuchte
    // nach dem Ausrollen der Einstellung einen Instanz-Neustart — den die Cloud kaum gezielt auslösen kann.
    // So genügt die ausgerollte Einstellung site.embedAuth; sie greift ab dem nächsten Request.
    var embed = site.Get(MatCMS.Services.SettingKeys.EmbedAuth).Trim().ToLowerInvariant()
        is "1" or "true" or "on" or "yes";
    if (embed)
    {
        // None OHNE Secure lehnt der Browser ab → immer beides. Vorhandenes samesite=… ersetzen.
        static string CrossSite(string c)
        {
            c = System.Text.RegularExpressions.Regex.Replace(c, @";\s*samesite=[^;]*", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!System.Text.RegularExpressions.Regex.IsMatch(c, @";\s*secure(\s*;|\s*$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                c += "; secure";
            // Partitioned (CHIPS): lets the cookie survive in the cloud's cross-site iframe on a browser
            // that blocks third-party cookies (e.g. Brave strict). Ignored by browsers without CHIPS, so
            // it safely degrades to plain SameSite=None. Needed for the in-iframe SSO flow to complete.
            if (!System.Text.RegularExpressions.Regex.IsMatch(c, @";\s*partitioned(\s*;|\s*$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                c += "; partitioned";
            return c + "; samesite=none";
        }
        ctx.Response.OnStarting(() =>
        {
            var sc = ctx.Response.Headers.SetCookie;
            if (sc.Count > 0)
            {
                var outv = new string[sc.Count];
                for (var i = 0; i < sc.Count; i++)
                {
                    var c = sc[i] ?? "";
                    // matcms.ssoflow carries the PKCE verifier/state of an in-progress SSO login. Without
                    // it here it stayed SameSite=Lax and was DROPPED in the cross-site iframe, so /sso/
                    // callback found no state and the whole login failed — the in-iframe SSO bug.
                    outv[i] = (c.StartsWith("matcms.auth=", StringComparison.Ordinal)
                               || c.StartsWith("matcms.2fa=", StringComparison.Ordinal)
                               || c.StartsWith("matcms.ssoflow=", StringComparison.Ordinal)
                               || c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal))
                        ? CrossSite(c) : c;
                }
                ctx.Response.Headers.SetCookie = outv;
            }
            return Task.CompletedTask;
        });
    }
    await next();
});

// The same answer as a SETTING, for a site whose container cannot easily be given the variable —
// and, more to the point, so a cloud profile can roll it out to a whole fleet at once. Runs right
// after the forwarded headers and before anything that builds a URL: a redirect written with the
// wrong scheme is already wrong by the time a page renders.
// SiteContext is scoped and reads the settings once per request, so this costs no extra query — the
// page below was going to load them anyway.
app.Use(async (ctx, next) =>
{
    var site = ctx.RequestServices.GetRequiredService<MatCMS.Services.SiteContext>();
    if (site.Get(MatCMS.Services.SettingKeys.BehindHttpsProxy) == "1") ctx.Request.Scheme = "https";
    await next();
});

// --- Domain routing (Settings → Domains, DomainRoutes) -----------------------------------------------------
// A further domain shows ONE part of the site: docs.matmon.eu/x is served as /docs/x — rewritten here, before static files, localization and
// routing see the path, so everything after it (plugin routes, pages, the language) works as on the main address. The page that comes back has
// its links written for the domain; a GET of /docs/… there is sent to the short form; and at the main address a mapping with "umleiten" sends
// the part to its domain (not for a signed-in administrator, whose session lives on the main address — drafts stay reachable).
app.Use(async (ctx, next) =>
{
    var site = ctx.RequestServices.GetRequiredService<MatCMS.Services.SiteContext>();
    var routes = MatCMS.Services.DomainRoutes.Parse(site.Get(MatCMS.Services.SettingKeys.DomainRouting));
    if (routes.Count == 0) { await next(); return; }
    var path = ctx.Request.Path.Value ?? "/";
    var isRead = HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method);
    var route = MatCMS.Services.DomainRoutes.ForRequest(routes, ctx.Request.Host.Host, ctx.Request.Headers[MatCMS.Shared.CloudProtocol.EdgeHostHeader].ToString());

    if (route is null)
    {
        // The main address (or any other): the part of a redirecting mapping goes to its domain.
        if (isRead && !ctx.Request.Cookies.ContainsKey("matcms.auth") && !MatCMS.Services.DomainRoutes.IsSystemPath(path)
            && MatCMS.Services.DomainRoutes.Owning(routes, path) is { Redirect: true } owner
            && MatCMS.Services.DomainRoutes.Strip(owner, path) is { } shortPath)
        {
            ctx.Response.Redirect($"{ctx.Request.Scheme}://{owner.Host}{shortPath}{ctx.Request.QueryString}");   // 302 on purpose: a cached 301 would outlive taking the mapping back
            return;
        }
        await next();
        return;
    }

    if (MatCMS.Services.DomainRoutes.IsSystemPath(path)) { await next(); return; }
    // An address that names the prefix itself (a link written for the main address, a bookmark): the short form is the one address.
    if (isRead && MatCMS.Services.DomainRoutes.Strip(route, path) is { } own)
    {
        ctx.Response.Redirect(own + ctx.Request.QueryString);
        return;
    }
    ctx.Items[MatCMS.Services.DomainRoutes.ItemKey] = route;
    ctx.Request.Path = MatCMS.Services.DomainRoutes.Inbound(route, path);
    var main = MatCMS.Services.DomainRoutes.MainOrigin(site.Get(MatCMS.Services.SettingKeys.CanonicalUrl), route);

    ctx.Response.OnStarting(() =>
    {
        if (ctx.Response.Headers.Location.ToString() is { Length: > 0 } loc)
            ctx.Response.Headers.Location = MatCMS.Services.DomainRoutes.RewriteLocation(route, loc, main);
        return Task.CompletedTask;
    });

    // The page's links: only an HTML answer is read back and rewritten; anything else is passed through untouched.
    var original = ctx.Response.Body;
    using var buffer = new MemoryStream();
    ctx.Response.Body = buffer;
    try { await next(); }
    finally { ctx.Response.Body = original; }
    buffer.Position = 0;
    if (ctx.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true
        && !ctx.Response.Headers.ContainsKey("Content-Encoding"))
    {
        var html = await new StreamReader(buffer, System.Text.Encoding.UTF8).ReadToEndAsync();
        var bytes = System.Text.Encoding.UTF8.GetBytes(MatCMS.Services.DomainRoutes.RewriteHtml(html, route, ctx.Request.Scheme, main));
        ctx.Response.ContentLength = bytes.Length;
        await original.WriteAsync(bytes, ctx.RequestAborted);
    }
    else await buffer.CopyToAsync(original, ctx.RequestAborted);
});


// --- Create/upgrade schema + seed default data on startup ---
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await EnsureSchemaCurrentAsync(db, scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
    await DbSeeder.SeedAsync(scope.ServiceProvider);
    // Run enabled plugins once at startup so their registrations are available.
    await scope.ServiceProvider.GetRequiredService<PluginRunner>().RunAllAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
}

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
        ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff"
});

// Serve uploaded media from the persisted data volume (appdata/uploads) at /uploads, so a single
// volume mounted at /app/appdata holds everything. One-time migration from the legacy wwwroot/uploads.
var uploadsDir = MatCMS.Services.StoragePaths.Uploads(app.Environment);
Directory.CreateDirectory(uploadsDir);
var legacyUploads = Path.Combine(app.Environment.WebRootPath, "uploads");
if (Directory.Exists(legacyUploads) && !string.Equals(legacyUploads, uploadsDir, StringComparison.OrdinalIgnoreCase))
{
    foreach (var src in Directory.GetFiles(legacyUploads))
    {
        var dest = Path.Combine(uploadsDir, Path.GetFileName(src));
        if (!File.Exists(dest))
            try { File.Copy(src, dest); } catch { /* best-effort migration */ }
    }
}
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(uploadsDir),
    RequestPath = "/uploads",
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        // A picture can be edited IN PLACE (same address, new content): the browser must ask again (a cheap 304 when nothing
        // changed) instead of guessing a freshness from the file's age and showing the old picture for days.
        ctx.Context.Response.Headers.CacheControl = "no-cache";
        // An SVG opened at its own address is a document: no script, no outside fetches, whatever is in it (SafeSvg cleans it
        // on upload; this is the second wall).
        if (ctx.File.Name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            ctx.Context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";
    }
});

// Serve plugin asset files (uploaded JS/CSS libraries etc.) from appdata/plugin-assets at /plugin-assets.
var pluginAssetsDir = MatCMS.Services.StoragePaths.PluginAssets(app.Environment);
Directory.CreateDirectory(pluginAssetsDir);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(pluginAssetsDir),
    RequestPath = "/plugin-assets",
    OnPrepareResponse = ctx =>
        ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff"
});


// Set CultureInfo.Current(UI)Culture per request (cookie / Accept-Language / default "de").
app.UseRequestLocalization(app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<RequestLocalizationOptions>>().Value);

// 404 / server-error → admin-assigned page (Settings → Fehlerhandling) or a built-in fallback.
app.UseStatusCodePagesWithReExecute("/_status", "?code={0}");

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Record unhandled exceptions + 5xx responses to the log (Admin → Protokoll). Fail-safe; sits inside
// the app's exception handler so the normal error page still renders.
app.UseMiddleware<MatCMS.Services.RequestLogMiddleware>();
// Visitor statistics — after authentication (the site's own people are not counted) and inside the status-code
// re-execution, so a 404 is counted under its real path and its /_status re-run is skipped.
app.UseMiddleware<MatCMS.Services.StatsMiddleware>();

// --- Enforce "2FA required" (Settings → Sicherheit, cloud-rollable) ---------
// When the policy is on, a signed-in admin who has NOT set up 2FA is funnelled to the enrolment page —
// forced setup, NOT a lock-out: they reach the page, can still log out, and recover later. Scoped to
// /admin so the extra user lookup only happens while navigating the back office with the policy active.
// SSO logins are covered by the cloud that authenticated them; this catches local password users.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "/";
    if (p.StartsWith("/admin", StringComparison.OrdinalIgnoreCase)
        && ctx.User?.Identity?.IsAuthenticated == true
        && ctx.User.FindFirst("amr")?.Value != "sso"   // federated logins get their factor from the cloud
        && !MatCMS.Services.AuthService.IsIdentitySession(ctx.User)   // ... or from MatIdentity, which has its own second step
        && !p.StartsWith("/admin/account/twofactor", StringComparison.OrdinalIgnoreCase))
    {
        var site = ctx.RequestServices.GetRequiredService<SiteContext>();
        if (site.Get(SettingKeys.Require2fa) is "1" or "true" or "on" or "yes")
        {
            var idClaim = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (int.TryParse(idClaim, out var uid))
            {
                var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
                var enrolled = await db.Users.AsNoTracking()
                    .Where(u => u.Id == uid).Select(u => u.TwoFactorEnabled).FirstOrDefaultAsync();
                if (!enrolled)
                {
                    ctx.Response.Redirect("/admin/account/twofactor?enrol=true");
                    return;
                }
            }
        }
    }
    await next();
});

// Remember the address this site is actually reached at. A site with no canonical URL configured
// otherwise has no address to report to MatCMS.Cloud, which then cannot link to it or preview it.
// Cheap: an in-memory string, written only when it changes.
//
// ONLY from an authenticated admin request. Request.Host is whatever the client sent, and with
// AllowedHosts "*" that is anything at all — an anonymous visitor sending "Host: attacker.example"
// would otherwise become the URL the cloud stores, links to, and frames in its admin. Requiring an
// admin session means the value can only be set by someone who is already logged in here.
app.Use(async (ctx, next) =>
{
    if (ctx.User?.Identity?.IsAuthenticated == true)
    {
        var state = ctx.RequestServices.GetRequiredService<MatCMS.Services.CloudState>();
        var seen = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        if (state.ObservedBaseUrl != seen) state.ObservedBaseUrl = seen;
    }
    await next();
});

// --- Maintenance mode -----------------------------------------------------
// When enabled (Settings → Wartung), public visitors get a themed maintenance page (HTTP 503). Admins
// and the admin/login/status/language paths always pass through so the site stays manageable while
// "down". Static assets are already served by UseStaticFiles earlier, so they never reach here.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "/";
    var exempt =
        ctx.User?.IsInRole("Admin") == true ||
        p.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/logout", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/sso/", StringComparison.OrdinalIgnoreCase) ||     // "Mit der Cloud anmelden" on the sign-in page — was answered with the maintenance page
        p.StartsWith("/signin-oidc", StringComparison.OrdinalIgnoreCase) ||   // MatIdentity's callback and sign-out (only mapped with MATIDENTITY_AUTHORITY)
        p.StartsWith("/signout-", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/_status", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/set-language", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase) ||   // the maintenance page itself uses them
        p.StartsWith("/pwa/", StringComparison.OrdinalIgnoreCase) ||     // the back office's app files (manifest, worker, offline page)
        p.StartsWith("/api/v1", StringComparison.OrdinalIgnoreCase) ||   // other programs (an ERP) keep working while the site is prepared
        p.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase);        // an AI client working on the site while it is prepared (own key check)
    if (exempt)
    {
        await next();
        return;
    }

    var site = ctx.RequestServices.GetRequiredService<SiteContext>();
    // A plugin route that other servers fetch from (a store catalogue, a download) keeps answering — PublicRouteOptions.DuringMaintenance.
    if (!site.MaintenanceEnabled || MatCMS.Services.Plugins.PluginRouteTransformer.AnswersDuringMaintenance(ctx))
    {
        await next();
        return;
    }

    var t = ctx.RequestServices.GetRequiredService<Localizer>();

    // The way past for people the operator gave a PIN (MaintenanceAccess): a valid pass cookie lets the request through; the
    // page's form posts the PIN to the address the visitor is on, so the answer is in that address's language and leads back there.
    var pinHash = site.Get(SettingKeys.MaintenancePin);
    var unlock = "";
    var status = StatusCodes.Status503ServiceUnavailable;
    if (pinHash.Length > 0)
    {
        var access = ctx.RequestServices.GetRequiredService<MaintenanceAccess>();
        if (access.HasPass(ctx, pinHash))
        {
            await next();
            return;
        }
        var antiforgery = ctx.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
        string? notice = null;
        if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync();
            if (form.ContainsKey(MaintenanceAccess.PinField))
            {
                var client = MaintenanceAccess.ClientKey(ctx);
                if (access.IsLocked(client))
                {
                    notice = t["maintenance.unlock.locked"];
                    status = StatusCodes.Status429TooManyRequests;
                }
                else if (!await antiforgery.IsRequestValidAsync(ctx))
                    notice = t["maintenance.unlock.expired"];
                else if (MaintenanceAccess.Verify(form[MaintenanceAccess.PinField].ToString(), pinHash))
                {
                    access.Succeeded(client);
                    access.Grant(ctx, pinHash);
                    // 303: the browser fetches the same address again with GET, now carrying the pass.
                    ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
                    ctx.Response.Headers.Location = (ctx.Request.PathBase + ctx.Request.Path + ctx.Request.QueryString).ToString();
                    return;
                }
                else if (access.Fail(client))
                {
                    notice = t["maintenance.unlock.locked"];
                    status = StatusCodes.Status429TooManyRequests;
                }
                else notice = t["maintenance.unlock.wrong"];
            }
        }
        var token = antiforgery.GetAndStoreTokens(ctx);
        unlock = MaintenancePage.UnlockForm(t, token.FormFieldName, token.RequestToken ?? "", notice, digits: MaintenanceAccess.PinDigits(pinHash));
    }

    var html = MaintenancePage.Render(site, t, unlock);
    ctx.Response.StatusCode = status;
    ctx.Response.Headers["Retry-After"] = "3600";
    // Setting Content-Type here also stops the earlier StatusCodePages re-execute from hijacking the 503.
    ctx.Response.ContentType = "text/html; charset=utf-8";
    await ctx.Response.WriteAsync(html);
});

// Google Fonts from this server (LocalFonts): fetched once into appdata/fonts, no visitor ever contacts Google.
MatCMS.Shared.Web.LocalFonts.MapLocalFonts(app, StoragePaths.DataDir(app.Environment));
// The back office as an installable app (manifest, service worker, offline page under /pwa/). Its offline handling covers
// /admin and /login only: the public site is the visitors', and the worker never touches its pages.
MatCMS.Shared.Web.Pwa.MapPwa(app, ctx =>
{
    var name = ctx.RequestServices.GetRequiredService<SiteContext>().SiteName;
    var lang = System.Globalization.CultureInfo.CurrentUICulture.Name.Split('-')[0];
    return new MatCMS.Shared.Web.PwaInfo(name, MatCMS.Shared.Web.Pwa.ShortName(name), "matcms", "/admin", string.IsNullOrEmpty(lang) ? "de" : lang);
});
app.MapRazorPages();
// MatIdentity's back-channel logout (POST /signout-backchannel) — mapped only with MATIDENTITY_AUTHORITY, else nothing (404).
MatPlatform.MatIdentitySignIn.MapMatIdentityBackchannelLogout(app);

// Public plugin routes. ASP.NET cannot unregister an endpoint, so plugins do not get endpoints of their
// own: this ONE catch-all asks the plugin registry whether the path is theirs, and says "not mine" for
// everything else. The very low order puts it before the CMS's own "/{slug?}" page, so a plugin route
// like /shop/{slug} wins over a CMS page of the same path — but only for the fixed prefixes a plugin has
// registered, never for the host's reserved ones (see PluginRoutePattern.Reserved).
app.MapDynamicPageRoute<MatCMS.Services.Plugins.PluginRouteTransformer>("{**plugin}", null!, -100);
// The plugins' API for other programs (an ERP filling the shop): /api/v1/{plugin}/…, authenticated by the site's API keys, JSON only.
MatCMS.Services.Plugins.PluginApiEndpoint.Map(app);
// The site's own MCP server for AI clients (Claude, ChatGPT …): /mcp, the same keys with core rights, 404 while switched off.
MatCMS.Services.Mcp.SiteMcpServer.Map(app);

// Serves a file attached to a template (see TemplateAsset). Public and cacheable — these are static
// site assets (scripts, styles, fonts) a template brings with it, referenced via {{asset:name}}.
app.MapGet("/template-assets/{templateId:int}/{name}", async (
    int templateId, string name, MatCMS.Data.AppDbContext db) =>
{
    var asset = await db.TemplateAssets.AsNoTracking()
        .FirstOrDefaultAsync(a => a.TemplateId == templateId && a.Name == name);
    if (asset is null) return Results.NotFound();
    return Results.File(asset.Bytes, asset.ContentType, enableRangeProcessing: true);
});

// Admin-only preview of the maintenance page (admins bypass the middleware, so this lets them see it).
app.MapGet("/admin/maintenance/preview", (SiteContext site, Localizer t) =>
    Results.Content(MaintenancePage.Render(site, t, site.Get(SettingKeys.MaintenancePin).Length == 0 ? ""
        : MaintenancePage.UnlockForm(t, "", "", null, disabled: true, digits: MaintenanceAccess.PinDigits(site.Get(SettingKeys.MaintenancePin)))), "text/html; charset=utf-8"))
    .RequireAuthorization("Admin");

// Language switcher: sets the culture cookie and redirects back to a safe, local URL.
// Values arrive as form fields (posted by the switcher), read them directly to avoid
// minimal-API form-binding/antiforgery coupling.
// The cookie only ever steers the ADMIN UI (MatCmsCultureProvider takes the public site's locale from
// the URL), so the accepted values are Localizer.AdminUiCultures — not the content universe. Posting
// "hr" by hand no longer stores a language the back-office cannot render; public /hr/ is untouched.
app.MapPost("/set-language", async (HttpContext ctx) =>
{
    var form = ctx.Request.HasFormContentType ? await ctx.Request.ReadFormAsync() : null;
    var culture = form?["culture"].ToString() ?? ctx.Request.Query["culture"].ToString();
    var returnUrl = form?["returnUrl"].ToString() ?? ctx.Request.Query["returnUrl"].ToString();

    if (Localizer.IsAdminUiSupported(culture))
    {
        ctx.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax });
    }

    // Only ever redirect to a local path ("/..." but not "//...") to avoid open-redirect abuse.
    var target = !string.IsNullOrEmpty(returnUrl)
                 && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//")
                 && Uri.IsWellFormedUriString(returnUrl, UriKind.Relative)
        ? returnUrl
        : "/";
    return Results.LocalRedirect(target);
});

// Public plugin endpoints at /plugin/{key} — anonymous, for visitor-facing actions (e.g. submitting
// a review). Antiforgery is intentionally not required (public submission, no authenticated state);
// abuse is bounded by the "publicPlugin" rate limit + each plugin's own validation/caps. The handler
// runs with Form/Query/Method/Path populated; a POST then redirects (PRG) to the form's __return field
// when it is a safe local path, otherwise to "/".
app.MapMethods("/plugin/{key}", new[] { "GET", "POST" }, async (HttpContext ctx, string key, MatCMS.Services.PluginRegistry registry) =>
{
    // Thread-safe read: a plugin re-run (admin save) may be clearing/repopulating PublicPages concurrently.
    if (!registry.TryGetPublicPage(key, out var handler) || handler is null)
        return Results.NotFound();

    var form = new Dictionary<string, string>(StringComparer.Ordinal);
    if (ctx.Request.HasFormContentType)
        foreach (var kv in await ctx.Request.ReadFormAsync())
            form[kv.Key] = kv.Value.ToString();
    var query = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var kv in ctx.Request.Query)
        query[kv.Key] = kv.Value.ToString();

    var pr = new MatCMS.Services.PluginRequest
    {
        Services = ctx.RequestServices,
        Registry = registry,
        Method = ctx.Request.Method,
        Path = ctx.Request.Path.Value ?? "",
        Query = query,
        Form = form
    };

    string html;
    try { html = handler(pr) ?? ""; }
    catch (Exception ex)
    {
        registry.AddLog("Public-Endpoint '" + key + "' Fehler: " + ex.Message);
        html = "";
    }

    if (HttpMethods.IsPost(ctx.Request.Method))
    {
        // Only ever redirect to a local path ("/..." but not "//...") to avoid open-redirect abuse.
        var r = form.TryGetValue("__return", out var rv) ? rv : "";
        var ret = !string.IsNullOrEmpty(r) && r.StartsWith('/') && !r.StartsWith("//")
                  && Uri.IsWellFormedUriString(r, UriKind.Relative) ? r : "/";
        return Results.LocalRedirect(ret);
    }
    return Results.Content(html, "text/html; charset=utf-8");
}).RequireRateLimiting("publicPlugin");

// --- Cloud-initiated adoption ---------------------------------------------
// The ONE inbound call in the cloud link: a MatCMS.Cloud hands over the connection, authenticating
// with an ADMIN ACCOUNT OF THIS INSTANCE. The credentials are verified against our own user table
// exactly like a login, so this cannot be used to take over a site by anyone who isn't already an
// admin here. Anonymous by necessity (there is no cloud session yet), rate-limited like /login.
app.MapPost("/api/cloud/link", async (
    HttpContext ctx, MatCMS.Shared.LinkRequest request,
    MatCMS.Services.AuthService auth, MatCMS.Services.CloudService cloud) =>
{
    if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password)
        || string.IsNullOrWhiteSpace(request.CloudUrl) || string.IsNullOrWhiteSpace(request.InstanceId)
        || string.IsNullOrWhiteSpace(request.Token))
        return Results.BadRequest(new { error = "Unvollständige Anfrage." });

    var user = await auth.ValidateAsync(request.Username, request.Password);
    if (user is null || user.Role != "Admin")
        return Results.Unauthorized();

    await cloud.AcceptLinkAsync(request.CloudUrl, request.InstanceId, request.Token, ctx.RequestAborted);

    // Hand back what the cloud needs to label us straight away, so its instance list is populated
    // before our first scheduled heartbeat.
    var site = ctx.RequestServices.GetRequiredService<MatCMS.Services.SiteContext>();
    var version = ctx.RequestServices.GetRequiredService<MatCMS.Services.VersionService>();
    return Results.Ok(new
    {
        siteName = site.SiteName,
        version = version.Current,
        containerId = MatCMS.Services.ContainerIdentity.Current,
        url = site.CanonicalBaseUrl(ctx.Request)
    });
}).RequireRateLimiting("cloudLink");

// --- SSO: log in with a MatCMS.Cloud account ---------------------------------------------------
// /sso/start builds a PKCE authorize request and bounces the browser to the cloud; /sso/callback
// verifies state, redeems the code over the token-authenticated back-channel (CloudService), then
// JIT-provisions a local user and signs them in. Local login always stays available alongside this.
static string SsoB64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

// Where the SSO flow lives: the site's canonical address when one is set, else the address of the request. Behind the cloud's edge
// the request does NOT say where the browser is — the edge forwards a customer domain (matcms.de) to the host address with the Host
// rewritten, so the site saw "matcms.cloud2…", built that callback, and the cloud refused it ("Die Rücksprungadresse passt nicht zur
// Instanz"). The flow cookie must sit on the address the callback lands on, so /sso/start first sends the browser to the canonical
// address (once — the flag stops the loop the rewrite would otherwise cause) and runs from there.
static string SsoBase(HttpContext ctx, MatCMS.Services.SiteContext site)
{
    var canonical = (site.Get(MatCMS.Services.SettingKeys.CanonicalUrl) ?? "").Trim().TrimEnd('/');
    return Uri.TryCreate(canonical, UriKind.Absolute, out var c) && (c.Scheme == Uri.UriSchemeHttps || c.Scheme == Uri.UriSchemeHttp)
        ? c.GetLeftPart(UriPartial.Authority)
        : $"{ctx.Request.Scheme}://{ctx.Request.Host}";
}

app.MapGet("/sso/start", async (HttpContext ctx, MatCMS.Services.SiteContext site, MatCMS.Services.CloudService cloud,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider dp, string? returnUrl, string? via, string? here) =>
{
    var enabled = site.Get(MatCMS.Services.SettingKeys.SsoEnabled) is "1" or "true" or "on" or "yes";
    var client = enabled ? await cloud.GetSsoClientAsync() : null;
    if (client is null) return Results.Redirect("/login");   // SSO off or not linked → normal login

    // On the canonical address first (see SsoBase): the flow cookie set below must be where the callback will arrive.
    var ssoBase = SsoBase(ctx, site);
    if (here != "1" && !string.Equals(ssoBase, $"{ctx.Request.Scheme}://{ctx.Request.Host}", StringComparison.OrdinalIgnoreCase))
        return Results.Redirect($"{ssoBase}/sso/start?here=1&returnUrl={Uri.EscapeDataString(returnUrl ?? "")}" + (via is null ? "" : $"&via={Uri.EscapeDataString(via)}"));

    var verifier = SsoB64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
    var challenge = SsoB64Url(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
    var state = SsoB64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    var redirectUri = $"{ssoBase}/sso/callback";
    var safeReturn = (!string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith("/") && !returnUrl.StartsWith("//")) ? returnUrl : "/admin";

    // c: started from the cloud's switcher — that session always gets the admin bar (the way back).
    var payload = System.Text.Json.JsonSerializer.Serialize(new { v = verifier, s = state, r = safeReturn, c = via == "cloud" });
    ctx.Response.Cookies.Append("matcms.ssoflow", dp.CreateProtector("MatCMS.SsoFlow").Protect(payload),
        new CookieOptions { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10), Path = "/sso" });

    var (cloudUrl, instanceId) = client.Value;
    var url = $"{cloudUrl}/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(instanceId)}"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&state={Uri.EscapeDataString(state)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256";
    return Results.Redirect(url);
}).RequireRateLimiting("login");

app.MapGet("/sso/callback", async (HttpContext ctx, MatCMS.Services.SiteContext site, MatCMS.Services.CloudService cloud, MatCMS.Services.AuthService auth,
    MatCMS.Data.AppDbContext db, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider dp, string? code, string? state, string? error) =>
{
    var raw = ctx.Request.Cookies["matcms.ssoflow"];
    ctx.Response.Cookies.Delete("matcms.ssoflow", new CookieOptions { Path = "/sso" });
    // The user clicked "Ablehnen" on the cloud consent screen → OAuth returns error=access_denied, not
    // a code. Show a "cancelled" message rather than a generic failure.
    if (!string.IsNullOrEmpty(error))
        return Results.Redirect("/login?sso=cancelled");
    if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) || string.IsNullOrEmpty(raw))
        return Results.Redirect("/login?sso=failed");

    string verifier, expectedState, returnUrl;
    var viaCloud = false;
    try
    {
        var json = System.Text.Json.JsonDocument.Parse(dp.CreateProtector("MatCMS.SsoFlow").Unprotect(raw)).RootElement;
        verifier = json.GetProperty("v").GetString() ?? "";
        expectedState = json.GetProperty("s").GetString() ?? "";
        returnUrl = json.GetProperty("r").GetString() ?? "/admin";
        viaCloud = json.TryGetProperty("c", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.True;
    }
    catch { return Results.Redirect("/login?sso=failed"); }

    if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(state), System.Text.Encoding.ASCII.GetBytes(expectedState)))
        return Results.Redirect("/login?sso=failed");

    var redirectUri = $"{SsoBase(ctx, site)}/sso/callback";   // the one /sso/start sent — the cloud compares them
    var claims = await cloud.ExchangeSsoCodeAsync(code, verifier, redirectUri, ctx.RequestAborted);
    if (claims is null) return Results.Redirect("/login?sso=failed");

    // JIT: match by e-mail or username (= e-mail on this instance) without regard to case, create as Admin if new (no local password).
    // It was `Username == email` exactly: "Max@Example.de" from the cloud next to an account "max@example.de" — or one whose address
    // only lives in Email — became a second admin account instead of the same person. The cloud has checked the address; this
    // trust is the SSO's own and unrelated to MatIdentity, which never links by address (SiteIdentityUsers).
    var email = (claims.Email ?? "").Trim();
    if (email.Length == 0) return Results.Redirect("/login?sso=failed");
    var user = await auth.FindByLoginAsync(email);
    if (user is null)
    {
        user = new MatCMS.Models.User
        {
            Username = email,
            Email = email,
            DisplayName = string.IsNullOrWhiteSpace(claims.Name) ? email : claims.Name,
            Role = "Admin",
            PasswordHash = auth.HashPassword(SsoB64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)))
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
    }
    // No instance-side 2FA challenge here on purpose: an SSO user was already authenticated by the
    // cloud, which enforces its own second factor. The "sso" marker tells the "2FA required" gate to
    // let this federated session through rather than force a redundant local TOTP enrolment — the
    // instance policy applies to LOCAL password logins (Login.cshtml.cs).
    await auth.SignInAsync(ctx, user, true, amr: "sso", via: viaCloud ? "cloud" : null);
    return Results.Redirect(returnUrl.StartsWith("/") && !returnUrl.StartsWith("//") ? returnUrl : "/admin");
}).RequireRateLimiting("login");

// Scaled copies of uploaded images: /thumb/{width}/{file}. PUBLIC, like /uploads itself — a
// thumbnail of a picture that anyone may fetch full size protects nothing by being harder to reach.
//
// Note what this route does NOT do: it never touches appdata/uploads. The original keeps its bytes
// and its /uploads/… URL, which is the URL sitting inside every stored page, block and backup on
// every customer instance. A thumbnail is a second file under a second URL, and if the whole
// appdata/thumbs folder is thrown away the site keeps working — the next request rebuilds it.
app.MapGet("/thumb/{width:int}/{file}", async (int width, string file,
    MatCMS.Services.ThumbnailService thumbs, IWebHostEnvironment env, HttpContext ctx) =>
{
    var path = await thumbs.GetOrCreateAsync(file, width, ctx.RequestAborted);
    if (path is not null)
    {
        // The upload names are GUIDs, so a given URL can never point at different bytes later.
        ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(path, "image/webp");
    }

    // Could not be scaled (unknown width, animated GIF, unreadable file). Fall back to the original
    // rather than to a broken image: slower is a performance problem, a hole in the page is a bug.
    var safe = Path.GetFileName(file ?? "");
    var original = Path.Combine(MatCMS.Services.StoragePaths.Uploads(env), safe);
    if (safe.Length == 0 || safe != file || !File.Exists(original)) return Results.NotFound();
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(original, Path.GetExtension(safe).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "image/jpeg"
    });
});

// Simple image upload endpoint used by the block editor / settings / media library (admin only).
app.MapPost("/admin/api/upload", async (HttpRequest request, IWebHostEnvironment env, MatCMS.Data.AppDbContext db, MatCMS.Services.ThumbnailService thumbs) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Ungültige Anfrage." });

    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "Keine Datei erhalten." });
    // The rules (types, sizes, SVG rebuilt by SafeSvg) live in MediaUpload — plugins put files into the library through the same code.
    var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
    var maxMb = MatCMS.Services.MediaUpload.ImageExtensions.Contains(ext) ? MatCMS.Services.MediaUpload.MaxImageMb : MatCMS.Services.MediaUpload.MaxDocumentMb;
    if (file.Length > maxMb * 1024L * 1024)
        return Results.BadRequest(new { error = $"Datei zu groß (max. {maxMb} MB)." });
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    var r = await MatCMS.Services.MediaUpload.SaveAsync(db, env, thumbs, file.FileName, ms.ToArray(), file.ContentType);
    return r.Ok ? Results.Ok(new { url = r.Url }) : Results.BadRequest(new { error = r.Error });
}).RequireAuthorization("Admin");

// Cropping, rotating and resizing are the media library's image editor now (Pages/Admin/Media, Services/MediaEditor.cs).

// Media library listing (admin only) — used by the image picker.
app.MapGet("/admin/api/media", async (MatCMS.Data.AppDbContext db) =>
{
    var items = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
        db.Media.AsNoTracking().OrderByDescending(m => m.Id)
            .Select(m => new { url = m.Url, name = m.FileName, tags = m.Tags }));
    return Results.Ok(items);
}).RequireAuthorization("Admin");

// The site's picture of its home page (SitePreview): shown by the admin's switcher and the cloud's tiles and site picker instead of the live
// site in a frame. Public — it shows the public home page — and revalidated on every use (no-cache + ETag), so a new picture is seen at once.
app.MapGet("/_preview.webp", (HttpContext http, SitePreview preview) =>
{
    if (!preview.Exists) return Results.NotFound();
    var at = File.GetLastWriteTimeUtc(preview.ImagePath);
    http.Response.Headers.CacheControl = "no-cache";
    return Results.File(preview.ImagePath, "image/webp", lastModified: at,
        entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + at.Ticks.ToString("x") + "\""));
});

// The admin's browser hands in a new picture (admin-shell.js takes it when the layout says it is due). The body is the image itself.
app.MapPost("/admin/api/site-preview", async (HttpContext http, SitePreview preview, MatCMS.Data.AppDbContext db,
    Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
{
    try { await antiforgery.ValidateRequestAsync(http); }
    catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { return Results.BadRequest(new { error = "Sicherheits-Token fehlt." }); }
    if (http.Request.ContentLength is null or > 6 * 1024 * 1024) return Results.BadRequest(new { error = "Bild fehlt oder ist zu groß." });
    using var buffer = new MemoryStream();
    await http.Request.Body.CopyToAsync(buffer, http.RequestAborted);
    if (buffer.Length > 6 * 1024 * 1024) return Results.BadRequest(new { error = "Bild zu groß." });
    buffer.Position = 0;
    return await preview.SaveAsync(buffer, db, http.RequestAborted)
        ? Results.Ok(new { ok = true, url = "/_preview.webp?v=" + preview.Version })
        : Results.BadRequest(new { error = "Kein lesbares Bild." });
}).RequireAuthorization("Admin");

// Published pages (admin only) — used by the internal link picker for URL fields.
app.MapGet("/admin/api/pages", async (MatCMS.Data.AppDbContext db) =>
{
    var items = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
        db.Pages.AsNoTracking().Where(p => p.IsPublished && p.OwnerPlugin == null)
            .OrderBy(p => p.Locale).ThenBy(p => p.Title)
            .Select(p => new { title = p.Title, url = SiteContext.LocalizedUrl(p.Locale, p.Slug), locale = p.Locale }));
    return Results.Ok(items);
}).RequireAuthorization("Admin");

// Every place a link can point at (admin only), grouped: the published pages, then what loaded plugins offer (blog posts, shop categories and products …), and — for the menu form
// only (?elements=true) — the plugin elements a menu item can stand for. The link picker shows the groups with a search box.
app.MapGet("/admin/api/link-targets", async (HttpContext http, MatCMS.Data.AppDbContext db, MatCMS.Services.Plugins.PluginContributions plugins, MatCMS.Services.Localizer t, bool? elements) =>
{
    var groups = new List<object>();
    var pages = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
        db.Pages.AsNoTracking().Where(p => p.IsPublished && p.OwnerPlugin == null).OrderBy(p => p.Locale).ThenBy(p => p.Title)
            .Select(p => new { title = p.Title, url = SiteContext.LocalizedUrl(p.Locale, p.Slug) }));
    if (pages.Count > 0) groups.Add(new { group = t["nav.pages"].ToString(), items = pages });
    foreach (var g in await plugins.LinkTargetsAsync(http.RequestServices, http.RequestAborted))
        groups.Add(new { group = g.Group, items = g.Items.Select(i => new { title = i.Label, url = i.Url }).ToList() });
    if (elements == true && plugins.MenuElementChoices() is { Count: > 0 } els)
        groups.Add(new { group = t["menus.elements"].ToString(), items = els.Select(e => new { title = e.Label, url = e.Value }).ToList() });
    return Results.Ok(groups);
}).RequireAuthorization("Admin");

// --- SEO: XML sitemap + robots.txt (both served only when "sitemap.enabled" is on) ---
app.MapGet("/sitemap.xml", async (HttpContext ctx, MatCMS.Data.AppDbContext db, MatCMS.Services.SiteContext site) =>
{
    if (!site.SitemapEnabled) return Results.NotFound();

    // Only the site's ACTIVE content languages (admin setting) — so the sitemap never advertises a
    // /{locale}/… URL for a language that isn't turned on.
    var supported = site.ActiveLocales.ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The pages assigned as the 404 / server-error page must never be indexed — drop them.
    var errorSlugs = (await db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == MatCMS.Services.SettingKeys.NotFoundPage
                     || s.Key == MatCMS.Services.SettingKeys.ErrorPage)
            .Select(s => s.Value).ToListAsync())
        .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim())
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    var pages = (await db.Pages.AsNoTracking()
        .Where(p => p.IsPublished && p.OwnerPlugin == null && supported.Contains(p.Locale))
        .OrderBy(p => p.Locale).ThenBy(p => p.NavOrder).ThenBy(p => p.Title)
        .Select(p => new { p.Slug, p.Locale, p.UpdatedAt })
        .ToListAsync())
        .Where(p => !errorSlugs.Contains(p.Slug))
        .ToList();

    var baseUrl = site.CanonicalBaseUrl(ctx.Request);
    // Domain routing: a sitemap names the addresses of ITS host. On a mapped domain only that domain's part, written short; at the main address
    // everything else — a part that is sent to its own domain is listed there, not here.
    var routes = MatCMS.Services.DomainRoutes.Parse(site.Get(MatCMS.Services.SettingKeys.DomainRouting));
    var mapped = MatCMS.Services.DomainRoutes.ForRequest(routes, ctx.Request.Host.Host, ctx.Request.Headers[MatCMS.Shared.CloudProtocol.EdgeHostHeader].ToString());
    if (mapped is not null) baseUrl = $"{ctx.Request.Scheme}://{mapped.Host}";
    string? Loc(string path)
    {
        if (mapped is not null) return MatCMS.Services.DomainRoutes.Strip(mapped, path) is { } own ? baseUrl + own : null;
        return MatCMS.Services.DomainRoutes.Owning(routes, path) is { Redirect: true } ? null : baseUrl + path;
    }
    var pluginEntries = await ctx.RequestServices.GetRequiredService<MatCMS.Services.Plugins.PluginContributions>()
        .SitemapAsync(ctx.RequestServices, ctx.RequestAborted);
    var sb = new System.Text.StringBuilder();
    sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
    sb.Append("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
    foreach (var p in pages)
    {
        var loc = Loc(MatCMS.Services.SiteContext.LocalizedUrl(p.Locale, p.Slug));
        if (loc is null) continue;
        sb.Append("  <url><loc>").Append(System.Security.SecurityElement.Escape(loc)).Append("</loc>")
          .Append("<lastmod>").Append(p.UpdatedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append("</lastmod></url>\n");
    }
    // What loaded plugins add (the blog's posts, a shop's products). A plugin hands in a path or an address.
    foreach (var e in pluginEntries)
    {
        var u = e.Url ?? "";
        var loc = u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? (mapped is null ? u : null) : u.StartsWith('/') && !u.StartsWith("//") ? Loc(u) : null;
        if (string.IsNullOrEmpty(loc)) continue;
        sb.Append("  <url><loc>").Append(System.Security.SecurityElement.Escape(loc)).Append("</loc>");
        if (e.LastModifiedUtc is { } lm) sb.Append("<lastmod>").Append(lm.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append("</lastmod>");
        sb.Append("</url>\n");
    }
    sb.Append("</urlset>\n");
    return Results.Content(sb.ToString(), "application/xml", System.Text.Encoding.UTF8);
});

app.MapGet("/robots.txt", (HttpContext ctx, MatCMS.Services.SiteContext site) =>
{
    if (!site.SitemapEnabled) return Results.NotFound();
    var mapped = MatCMS.Services.DomainRoutes.ForRequest(MatCMS.Services.DomainRoutes.Parse(site.Get(MatCMS.Services.SettingKeys.DomainRouting)), ctx.Request.Host.Host, ctx.Request.Headers[MatCMS.Shared.CloudProtocol.EdgeHostHeader].ToString());
    var origin = mapped is null ? site.CanonicalBaseUrl(ctx.Request) : $"{ctx.Request.Scheme}://{mapped.Host}";
    var body = $"User-agent: *\nDisallow: /admin/\n\nSitemap: {origin}/sitemap.xml\n";
    return Results.Text(body, "text/plain", System.Text.Encoding.UTF8);
});

app.Run();

/// <summary>
/// Brings the schema up to date with EF migrations — including databases created by the earlier
/// <c>EnsureCreated()</c>, which have no <c>__EFMigrationsHistory</c> table at all.
/// <para>Those are <b>baselined</b>: the history table is created and the initial migration is
/// recorded as applied WITHOUT running it, because the tables it would create are already there.
/// Running it would fail on "table already exists" and leave a live site down. Only migrations added
/// after the switch then actually execute.</para>
/// <para>This is what ends the old "a model change needs <c>docker compose down -v</c>" rule, which
/// on a CMS meant throwing away the customer's content to add a column.</para>
/// </summary>
static async Task EnsureSchemaCurrentAsync(AppDbContext db, ILoggerFactory loggerFactory)
{
    var log = loggerFactory.CreateLogger("Schema");
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();

    if (applied.Count == 0)
    {
        // "Has tables" distinguishes a pre-migrations database from a genuinely empty one. Only the
        // former needs the baseline; the latter is created by Migrate() below in the normal way.
        var creator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>(db.Database);
        if (await creator.HasTablesAsync())
        {
            var initial = db.Database.GetMigrations().FirstOrDefault();
            if (initial is not null)
            {
                var history = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository>(db.Database);
                await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
                await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(
                    new Microsoft.EntityFrameworkCore.Migrations.HistoryRow(
                        initial, Microsoft.EntityFrameworkCore.Infrastructure.ProductInfo.GetVersion())));
                log.LogInformation("Existing database baselined at migration {Migration}.", initial);
            }
        }
    }

    var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
    if (pending.Count > 0)
        log.LogInformation("Applying {Count} migration(s): {Migrations}", pending.Count, string.Join(", ", pending));

    await db.Database.MigrateAsync();
}

// Lets the integration tests (tests/MatCMS.Plugins.Tests) start the whole application in memory.
public partial class Program { }
