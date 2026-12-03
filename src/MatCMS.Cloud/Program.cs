using Microsoft.AspNetCore.HttpOverrides;
using System.Globalization;
using System.Threading.RateLimiting;
using MatCMS.Cloud.Data;
using MatCMS.Cloud.Mcp;
using MatCMS.Cloud.Platform;
using MatPlatform;
using MatCMS.Cloud.Services;
using MatCMS.Shared;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

// --- Self-update helper mode ---
// "dotnet MatCMS.Cloud.dll --self-update <cloudContainerId>" is the one-shot helper container that replaces
// the cloud's own container (see CloudUpdaterService / DockerHostService.SelfUpdateAsync). It must leave
// BEFORE the web app is built: the helper shares the data volume with the cloud it is replacing and must
// never run migrations, start hosted services or open that database.
if (args.Length >= 2 && args[0] == "--self-update")
{
    Environment.ExitCode = await SelfUpdateRunner.RunAsync(args[1]);
    return;
}

// --- Container-update helper mode ---
// "dotnet MatCMS.Cloud.dll --update-container <id>" is the one-shot helper a node-agent starts to update ITSELF
// (it cannot replace the container it runs in): pull, recreate, and roll back unless the new container keeps
// running. No web app, no database — like the self-update helper.
if (args.Length >= 2 && args[0] == "--update-container")
{
    var helperConfig = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["MatCmsCloud:Docker:Endpoint"] = "unix:///var/run/docker.sock" })
        .AddEnvironmentVariables().Build();
    using var helperLogs = LoggerFactory.Create(b => b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; }));
    using var helperDocker = new DockerHostService(helperConfig, helperLogs.CreateLogger<DockerHostService>());
    var r = await helperDocker.UpdateContainerAsync(args[1], mustStayUp: TimeSpan.FromSeconds(20));
    Console.WriteLine((r.Ok ? "OK: " : "FEHLER: ") + r.Message);
    Environment.ExitCode = r.Ok ? 0 : 1;
    return;
}

// --- Node-agent mode (Hosting increment 4) ---
// "dotnet MatCMS.Cloud.dll --node-agent" runs this image as the agent of ANOTHER Docker host: no web app, no
// database — only the engine, its own daemon and an outbound connection to the cloud (NodeAgentRunner).
if (args.Length >= 1 && args[0] == "--node-agent")
{
    using var stopAgent = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopAgent.Cancel(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => stopAgent.Cancel();   // docker stop = SIGTERM
    Environment.ExitCode = await MatCMS.Cloud.Services.Nodes.NodeAgentRunner.RunAsync(stopAgent.Token);
    return;
}

var builder = WebApplication.CreateBuilder(args);

// --- Storage locations (persisted via Docker volume at /app/appdata) ---
// NOTE: folder is "appdata" (not "data") to avoid clashing with the source "Data/" folder
// in .dockerignore on case-insensitive (Windows) build hosts.
var dataDir = StoragePaths.Root(builder.Environment);
Directory.CreateDirectory(dataDir);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Data Source=appdata/matcmscloud.db";

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));

// Persist data-protection keys so auth cookies survive container restarts.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("MatCMS.Cloud");

// --- The Mat platform contract (MatDesign docs/PLATFORM.md, contract 2) -------------------------------
// /api, /api/health, /api/state with MAT_API_KEY or a token of MatIdentity; what the cloud provides (cms.cloud: a MatCMS site that a broker
// such as MatOS binds gets a key and enrols itself, Platform/BindingRegistration) and consumes (identity.oidc, mail.smtp). MatPlatform is a copy
// (MatPlatform/, never edited here). Without any of its variables the cloud runs exactly as before.
var platform = builder.AddMatPlatform<MatCMS.Cloud.Platform.CloudPlatform>(MatCMS.Cloud.Platform.CloudPlatform.Describe, o =>
{
    o.DefaultLanguage = "de";
    o.DataDirectory = dataDir;
    o.ConnectionsAccess = http => Task.FromResult(http.User.IsInRole("Admin"));
});

// The mail through MatSMTP (MATSMTP_*): set = every mail of the cloud goes through it, its own SMTP settings are shown as fixed.
builder.Services.AddSingleton(MatPlatform.MatSmtpSettings.From(builder.Configuration));

// --- Authentication: cookie based, login via /login; with MATIDENTITY_AUTHORITY through MatIdentity ---
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
        options.Cookie.Name = "matcmscloud.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // A session that came through MatIdentity ends when MatIdentity ends it (back-channel logout).
        options.Events.OnValidatePrincipal = AuthService.ValidatePrincipalAsync;
    })
    // Sign-in through MatIdentity, only when MATIDENTITY_AUTHORITY is set (nothing changes without it); with it also the back-channel logout.
    .AddMatIdentitySignIn<MatCMS.Cloud.Platform.CloudIdentityUsers>(platform, o =>
    {
        o.CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/login?local=1&denied=1";
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
    // The shared admin shell (dashboard + instances) is open to both roles; the Admin-only areas are
    // re-locked to "Admin" via AuthorizeFolder below. An Operator is scoped to its instances at the
    // data level (OperatorScope), not just by which pages it may open.
    options.AddPolicy("AdminOrOperator", policy => policy.RequireRole("Admin", "Operator"));
});

// --- Localization ---------------------------------------------------------
// Only ONE culture axis here (the admin UI language) — this app has no public content.
// Adding a language = drop Resources/<culture>.json and add the code to Localizer.SupportedCultures.
builder.Services.AddLocalization();
builder.Services.AddSingleton<Localizer>();

// Let Razor emit non-ASCII characters (umlauts, en-dash, ellipsis) literally instead of as HTML
// numeric entities — the entity form shows up raw when a localized string is assigned to
// element.textContent from a <script>.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
    options.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    // Build CultureInfos defensively: under some runtime globalization modes a specific culture may
    // not be creatable — skip those rather than failing startup (the default must always work).
    var cultures = Localizer.SupportedCultures
        .Select(c => { try { return new CultureInfo(c); } catch { return null; } })
        .Where(c => c is not null).Select(c => c!).ToList();
    if (cultures.Count == 0) cultures.Add(new CultureInfo(Localizer.FallbackCulture));
    options.DefaultRequestCulture = new RequestCulture(Localizer.FallbackCulture);
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();

builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<TwoFactorService>();
builder.Services.AddScoped<CloudContext>();
builder.Services.AddScoped<MatCMS.Cloud.Services.Nodes.HostLabels>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<AiService>();
builder.Services.AddScoped<AiProfileService>();
// "Mit ChatGPT anmelden": the endpoints and the running login outlive a request (one process = one refresh-token user at a time).
builder.Services.AddSingleton(sp => ChatGptEndpointsConfig.From(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<MatCMS.Shared.Ai.ChatGptLoginStates>();
builder.Services.AddScoped<ChatGptAccounts>();
builder.Services.AddScoped<ChatGptAuthService>();
builder.Services.AddScoped<InstanceService>();
builder.Services.AddScoped<StatsService>();
builder.Services.AddScoped<PluginOperationService>();
builder.Services.AddScoped<HostImagesService>();
builder.Services.AddScoped<ProfileOpsService>();
builder.Services.AddScoped<SiteKeyService>();
builder.Services.AddScoped<AttentionService>();
builder.Services.AddScoped<SyncHistoryService>();
builder.Services.AddScoped<ProfileService>();
builder.Services.AddScoped<StoreService>();
builder.Services.AddScoped<MatcmsStoreService>();
builder.Services.AddScoped<HostingActionsService>();
builder.Services.AddScoped<CloudUpdaterService>();
builder.Services.AddScoped<HostingOverviewService>();
builder.Services.AddScoped<HostDiskService>();
builder.Services.AddScoped<InstanceUpdatesService>();
builder.Services.AddScoped<MatCMS.Cloud.Services.Proxy.ProxyService>();
builder.Services.AddScoped<MatCMS.Cloud.Services.Proxy.MatcadAdminService>();
builder.Services.AddScoped<MatCMS.Cloud.Services.CloudConfigBackupService>();
builder.Services.AddScoped<MatCMS.Cloud.Services.Nodes.NodeService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddSingleton<MatCMS.Cloud.Services.Nodes.NodeSignal>();
builder.Services.AddScoped<MatCMS.Cloud.Services.Nodes.MigrationService>();
builder.Services.AddSingleton<MatCMS.Cloud.Services.Nodes.MigrationQueue>();
builder.Services.AddHostedService<MatCMS.Cloud.Services.Nodes.MigrationWorker>();
builder.Services.AddScoped<MailSpool>();
builder.Services.AddScoped<BackupStore>();
// Used by the confirmation page AND by the watchdog that completes a delayed removal — which is
// exactly why it is a service and not page code.
builder.Services.AddScoped<InstanceRemovalService>();
// The top-bar switcher needs its list on every admin page, so the layout asks for it directly.
builder.Services.AddScoped<ContextSwitcher>();
builder.Services.AddScoped<HostingService>();
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddScoped<AdoptionService>();
builder.Services.AddScoped<VersionService>();
builder.Services.AddScoped<ApiKeyService>();
builder.Services.AddScoped<OperatorScope>();
// OAuth 2.0 Authorization Code connector clients (native "Sign in", e.g. a ChatGPT custom GPT).
builder.Services.AddScoped<OAuthClientService>();

// Remote MCP server (/mcp): exposes the operator API as tools for a connected AI client (ChatGPT, Claude).
// HTTP (streamable) transport; tools discovered from this assembly (Mcp/*Tools.cs). Every request is
// authenticated by an operator key in the /mcp middleware below; McpContext hands the resolved key to tools.
builder.Services.AddMcpServer().WithHttpTransport().WithToolsFromAssembly();
builder.Services.AddScoped<McpContext>();

// SSO: short-lived authorization codes live in memory (see OAuthCodes).
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<OAuthCodes>();

// Singletons: one registry poll and one Docker client for the whole process.
builder.Services.AddSingleton<GhcrClient>();
builder.Services.AddSingleton<ReleaseWatcher>();
builder.Services.AddSingleton<DockerHostService>();
builder.Services.AddSingleton<BulkUpdateService>();
builder.Services.AddHostedService<ReleaseWatcherService>();
builder.Services.AddHostedService<InstanceMonitorService>();
builder.Services.AddHostedService<MailSpoolService>();
builder.Services.AddHostedService<LogRetentionService>();

// Basic brute-force protection for the login endpoint (per client IP).
// Behind a reverse proxy, enable ForwardedHeaders so the real client IP is used.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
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

    // The instance API is token-authenticated but anonymous at the transport level, so it gets its
    // own generous per-IP budget: a 60s heartbeat needs ~1/min, several instances may share one NAT.
    options.AddPolicy("instanceApi", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // AI relay (/api/instances/{id}/ai): token-authenticated but anonymous at the transport level. Its
    // OWN budget (not the instanceApi one) because each call spends real money on the central key — a
    // tighter per-IP cap bounds a runaway or compromised instance. Cost is also bounded per instance by
    // the profile's monthly token budget, enforced in the endpoint.
    options.AddPolicy("aiApi", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // The operator API (/api/v1) is key-authenticated but anonymous at the transport level, like the
    // instance API — so it gets its own per-IP budget rather than sharing the login one. Generous
    // because a backup cycle is a burst of list/request/download/upload/restore calls, not a trickle.
    options.AddPolicy("operatorApi", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Node-agent heartbeats (/api/nodes/...): token-authenticated, anonymous at the transport level. An idle
    // agent long-polls (~2/min), but every finished job triggers an immediate beat, so a burst of container
    // actions needs headroom — its own budget, not the instances'.
    options.AddPolicy("nodeApi", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddRazorPages(options =>
{
    // /Admin is open to Admins AND Operators (the dashboard + the Instances area are shared).
    options.Conventions.AuthorizeFolder("/Admin", "AdminOrOperator");
    // …but these areas are Admin-only. An Operator manages instances, nothing fleet-wide.
    options.Conventions.AuthorizeFolder("/Admin/Profiles", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Store", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Users", "Admin");
    // Managing OAuth connector clients mints Admin-level access, like API keys — Admin-only.
    options.Conventions.AuthorizeFolder("/Admin/OAuthClients", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Settings", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/ApiKeys", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Backups", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Mail", "Admin");
    // Fleet-wide pages: they list and act on EVERY instance, not only an Operator's assigned ones, so an
    // Operator (scoped to its instances) must not reach them by URL. The nav already hid them; the
    // folder lock is what actually enforces it.
    options.Conventions.AuthorizeFolder("/Admin/Cleanup", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Logs", "Admin");
    options.Conventions.AuthorizeFolder("/Admin/Hosting", "Admin");
    // The notification matrix decides who hears about the WHOLE fleet — Admin-only like the other fleet pages.
    options.Conventions.AuthorizeFolder("/Admin/Notifications", "Admin");
    // Creating and removing instances stays with admins; an Operator only runs its assigned ones.
    options.Conventions.AuthorizePage("/Admin/Instances/New", "Admin");
    options.Conventions.AuthorizePage("/Admin/Instances/Create", "Admin");
    options.Conventions.AuthorizePage("/Admin/Instances/Delete", "Admin");
    // The thumbnail renderers of the (Admin-only) Profile and Store pages — they read profile/store content by id,
    // which an Operator has no business browsing.
    options.Conventions.AuthorizePage("/Admin/ComponentPreview", "Admin");
    options.Conventions.AuthorizePage("/Admin/TemplatePreview", "Admin");
});

var app = builder.Build();

// --- Behind a reverse proxy ------------------------------------------------
// Without this the app only ever sees what the proxy speaks to it: http, the proxy's own address,
// and the internal host name. Three things then go quietly wrong — the rate limit on /login counts
// every visitor as the same client, and the base URL the site reports about itself comes out as
// http://, which the cloud stores, links to and FRAMES, so an https admin refuses to show it as
// mixed content.
//
// Trusting these headers is only safe from a proxy nobody can bypass, which is why the default stays
// ASP.NET's: loopback only. In Docker the proxy is a different container with a private address, so
// it has to be named — either a specific one via MatCmsCloud:Proxy:Known, or the whole private
// network by setting MatCmsCloud:Proxy:TrustAll. Trust-all belongs to a container that is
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
var knownProxy = (builder.Configuration["MatCmsCloud:Proxy:Known"] ?? "").Trim();
if (bool.TryParse(builder.Configuration["MatCmsCloud:Proxy:TrustAll"], out var trustAll) && trustAll)
{
    // Only now the client address and host as well — that is the part worth a deliberate switch.
    fwd.ForwardedHeaders |= ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost;
    // Clearing both lists is what makes the headers count from ANY hop — see the warning above.
    fwd.KnownNetworks.Clear();
    fwd.KnownProxies.Clear();
}
else if (knownProxy.Length > 0)
{
    fwd.ForwardedHeaders |= ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost;
    foreach (var one in knownProxy.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        if (System.Net.IPAddress.TryParse(one, out var ip)) fwd.KnownProxies.Add(ip);
}
app.UseForwardedHeaders(fwd);


// --- Bring the schema up to date + seed default data on startup ---
// EF MIGRATIONS, deliberately unlike MatCMS. The cloud stores instance links: a schema change that
// drops the database costs every connected site its token and forces a re-enrol. That happened four
// times while this was built on EnsureCreated — with real customer sites it is not an option.
// Adding a table now means `dotnet ef migrations add <Name>` and nothing else.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
    await DbSeeder.SeedAsync(scope.ServiceProvider);
    // The catalogue starter set. Separate because it is CONTENT: each entry offered once, never
    // updated — an operator who changed an entry must not find it reset, one who deleted it not back.
    await StoreSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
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

app.UseRequestLocalization(app.Services
    .GetRequiredService<Microsoft.Extensions.Options.IOptions<RequestLocalizationOptions>>().Value);

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Record unhandled exceptions + 5xx responses to the log (Admin → Protokoll). Fail-safe; sits inside
// the app's exception handler so the normal error page still renders.
app.UseMiddleware<MatCMS.Cloud.Services.RequestLogMiddleware>();

// --- Enforce "2FA required" for cloud accounts (Einstellungen → Sicherheit) ---
// When the policy is on, a signed-in account (Admin or Operator) that has NOT set up 2FA is funnelled
// to the enrolment page — forced setup, not a lock-out. Scoped to /admin so the user lookup only
// happens while navigating the back office with the policy active. The OAuth authorize step trusts the
// finished login cookie, so gating the login (above) plus this covers SSO into instances too.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "/";
    if (p.StartsWith("/admin", StringComparison.OrdinalIgnoreCase)
        && ctx.User?.Identity?.IsAuthenticated == true
        && !p.StartsWith("/admin/account/twofactor", StringComparison.OrdinalIgnoreCase)
        // MatIdentity has its own second step: a person who came through it is not sent to the cloud's enrolment.
        && !AuthService.IsIdentitySession(ctx.User))
    {
        var cloud = ctx.RequestServices.GetRequiredService<CloudContext>();
        if (cloud.Flag(SettingKeys.Require2fa))
        {
            var idClaim = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (int.TryParse(idClaim, out var uid))
            {
                var enrolled = await ctx.RequestServices.GetRequiredService<TwoFactorService>().IsEnabledAsync(uid);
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

// --- While the cloud updates itself, the back office is closed ---
// Every /admin request (page or form post) lands on the full-screen update page instead: an action taken now
// would either be cut off by the restart or run against the container that is about to be replaced. The state
// is the helper's FILE, read at most every 2 s. A run that started more than 15 minutes ago no longer locks —
// a helper that died without writing its result must not close the admin for good (the update page itself
// then reports the run as failed).
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "/";
    if (p.StartsWith("/admin", StringComparison.OrdinalIgnoreCase)
        && !p.StartsWith("/admin/cloudupdate", StringComparison.OrdinalIgnoreCase)
        && ctx.User?.Identity?.IsAuthenticated == true
        && MatCMS.Cloud.Services.SelfUpdateLock.IsLocked(Path.Combine(app.Environment.ContentRootPath, "appdata")))
    {
        ctx.Response.Redirect("/admin/cloudupdate");
        return;
    }
    await next();
});

// Google Fonts from this server (LocalFonts) — the admin's own fonts too: no browser contacts Google.
MatCMS.Shared.Web.LocalFonts.MapLocalFonts(app, Path.Combine(app.Environment.ContentRootPath, "appdata"));
// The cloud as an installable app (manifest, service worker, offline page under /pwa/) — all of it is back office.
MatCMS.Shared.Web.Pwa.MapPwa(app, ctx =>
{
    var name = ctx.RequestServices.GetRequiredService<CloudContext>().CloudName;
    var lang = CultureInfo.CurrentUICulture.Name.Split('-')[0];
    return new MatCMS.Shared.Web.PwaInfo(name, MatCMS.Shared.Web.Pwa.ShortName(name), "cloud", "/", string.IsNullOrEmpty(lang) ? "de" : lang);
});
app.MapRazorPages();

// The platform contract (/api, /api/health, /api/state, /api/bindings, /api/connections, POST /signout-backchannel with MatIdentity) and what the
// cloud does for the consumers of cms.cloud.
app.MapMatPlatform();
app.MapCmsCloudProvider();

// --- Remote MCP server (/mcp) ---------------------------------------------
// Key-authenticated like /api/v1, but anonymous at the transport level: an AI client (ChatGPT, Claude)
// sends Authorization: Bearer <operator key>. This branch validates it on EVERY /mcp request and stashes
// the resolved key for the tools (McpContext reads it); an invalid/missing key gets a 401 before any tool
// runs. UseWhen rejoins the main pipeline, so the request then reaches the mapped MCP endpoint below.
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/mcp"), branch =>
    branch.Use(async (ctx, next) =>
    {
        var keys = ctx.RequestServices.GetRequiredService<ApiKeyService>();
        var key = await keys.AuthenticateAsync(ctx.Request.Headers.Authorization.ToString(), ctx.RequestAborted);
        if (key is null)
        {
            // Point OAuth-capable clients (e.g. ChatGPT) at the connector auth server we already run.
            ctx.Response.Headers.WWWAuthenticate =
                $"Bearer resource_metadata=\"{ctx.Request.Scheme}://{ctx.Request.Host}/.well-known/oauth-protected-resource\"";
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "invalid_token", error_description = "Ungültiger oder fehlender Operator-Schlüssel." });
            return;
        }
        ctx.Items[MatCMS.Cloud.Mcp.McpContext.ItemKey] = key;
        await next();
    }));

// OAuth Protected Resource Metadata (RFC 9728): tells an MCP client which authorization server to use, so
// ChatGPT's connector can run the OAuth flow against the endpoints /.well-known/oauth-authorization-server
// already advertises. Public, read-only.
app.MapGet("/.well-known/oauth-protected-resource", (HttpContext ctx) =>
{
    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    return Results.Ok(new
    {
        resource = $"{baseUrl}/mcp",
        authorization_servers = new[] { baseUrl },
        bearer_methods_supported = new[] { "header" },
    });
});

app.MapMcp("/mcp").RequireRateLimiting("operatorApi");

// --- Instance API ---------------------------------------------------------
// Anonymous at the transport level; every call is authenticated by the instance token. The instance
// always calls US, so a site behind NAT needs no inbound port.

// Enrollment. The instance presents a profile's join code and receives its id + token. No
// authentication yet by definition — the join code IS the credential, which is why an unknown code
// is refused outright instead of creating a record.
app.MapPost("/api/instances/register", async (
    HttpContext ctx, RegisterRequest request, InstanceService instances) =>
{
    var result = await instances.RegisterAsync(request, ctx.RequestAborted);
    if (result.Instance is null || result.Token is null)
        return Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(new RegisterResponse
    {
        InstanceId = result.Instance.PublicId,
        Token = result.Token,
        Status = result.Instance.Status.ToString(),
        ProfileName = result.Instance.Profile?.Name,
        DisplayName = result.Instance.Name
    });
}).RequireRateLimiting("instanceApi");

app.MapPost("/api/instances/{publicId}/heartbeat", async (
    HttpContext ctx, string publicId, HeartbeatRequest beat, InstanceService instances) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    // A rejected instance is told so explicitly rather than being left to time out, so it can stop
    // beating and show its operator why.
    if (instance.Status == MatCMS.Cloud.Models.InstanceStatus.Rejected)
        return Results.Json(new { error = "Diese Instanz wurde abgelehnt." }, statusCode: StatusCodes.Status403Forbidden);

    var response = await instances.RecordHeartbeatAsync(instance, beat, ctx.RequestAborted);
    return Results.Ok(response);
}).RequireRateLimiting("instanceApi");

// The configuration an approved instance applies. Pending/rejected instances get nothing — that is
// the whole point of the approval gate.
app.MapGet("/api/instances/{publicId}/config", async (
    HttpContext ctx, string publicId, InstanceService instances, ProfileService profiles) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    if (instance.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status403Forbidden);
    if (instance.Profile is null)
        return Results.Ok(new InstanceConfig { Revision = 0 });

    // Profile (with what it inherits) + this site's own decisions (native plugins, sender name).
    return Results.Ok(await profiles.BuildConfigForAsync(instance, ctx.RequestAborted));
}).RequireRateLimiting("instanceApi");

// The full log an instance uploads on demand (Variante B). Authenticated by the instance token like the
// heartbeat; the instance posts here after the beat offered it a PendingLogFetch. A stale/zero request id
// is rejected inside StoreFullLogAsync so an offline site returning late cannot overwrite a fresh mirror.
app.MapPost("/api/instances/{publicId}/logs", async (
    HttpContext ctx, string publicId, LogUpload upload, InstanceService instances) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    if (instance.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status403Forbidden);

    var stored = await instances.StoreFullLogAsync(instance, upload, ctx.RequestAborted);
    return Results.Ok(new { ok = stored });
}).RequireRateLimiting("instanceApi");

// One plugin bundle, fetched only when the instance's installed version differs. Kept out of the
// config payload so a profile with many plugins doesn't make every sync a multi-megabyte download.
app.MapGet("/api/instances/{publicId}/plugin/{key}", async (
    HttpContext ctx, string publicId, string key, InstanceService instances, ProfileService profiles) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    if (instance.Status != MatCMS.Cloud.Models.InstanceStatus.Approved || instance.Profile is null)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status403Forbidden);

    // Same precedence as the config itself (the profile's own plugin overrides the store entry it selected).
    var bundle = await profiles.FindPluginBundleAsync(instance.Profile.Id, key);

    if (bundle is null || bundle.Length == 0) return Results.NotFound();

    return Results.File(bundle, "application/zip", $"{key}.zip");
}).RequireRateLimiting("instanceApi");

// A deliberate disconnect on the instance side: mark it offline NOW instead of waiting out the
// 150s dead-man timeout, and suppress the offline mail (this outage is intentional).
app.MapPost("/api/instances/{publicId}/disconnect", async (
    HttpContext ctx, string publicId, InstanceService instances) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();

    await instances.DisconnectAsync(instance);
    return Results.Ok();
}).RequireRateLimiting("instanceApi");

// --- Mail relay -----------------------------------------------------------
// A profile can decide that its instances do not send mail themselves but hand it here. The cloud
// SPOOLS every message and a worker delivers it: the instance is never left waiting on a foreign
// SMTP server while a visitor's form submission hangs, and a delivery that fails at 3am is
// something to retry rather than something lost.
//
// There is no sender field in the request on purpose — the cloud sends with its own address, so no
// instance can claim to be somebody else and the cloud domain's SPF/DKIM always match.
app.MapPost("/api/instances/{publicId}/mail", async (
    HttpContext ctx, string publicId, MailRequest req, InstanceService instances, MailSpool spool) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    if (instance.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status403Forbidden);

    var result = await spool.EnqueueAsync(instance, req, ctx.RequestAborted);
    // A refusal is a 200 with Queued=false, not an error status: the instance has to TELL its
    // operator why the mail did not go out, and a bare 4xx gives it nothing to say.
    return Results.Ok(new MailResponse { Queued = result.Queued, Error = result.Error });
}).RequireRateLimiting("instanceApi");

// --- AI relay -------------------------------------------------------------
// An instance relays each model call here; the cloud calls the provider with ITS central key (the key
// never reaches the site) and returns the completion SYNCHRONOUSLY — unlike mail, which spools. Gated
// like /mail (token + Approved + the profile's SyncAi switch re-checked server-side), plus a monthly
// per-instance token budget so one site cannot drain the central credit. Returns 200 with Ok=false +
// a reason on a refusal, so the instance can tell its operator why.
app.MapPost("/api/instances/{publicId}/ai", async (
    HttpContext ctx, string publicId, AiRequest req, InstanceService instances, AiService ai) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();

    // Approval, the profile's AI switch and the monthly token budget are checked by the service.
    return Results.Ok(await ai.RelayAsync(instance, req, ctx.RequestAborted));
}).RequireRateLimiting("aiApi");

// --- Backups --------------------------------------------------------------
// An instance uploads its own backups here and fetches them back when an operator asks for a
// restore. The cloud stores and hands out bytes; it never restores anything itself, because it
// cannot reach into a site — the instance does the work and reports what happened.

// Uploaded as the raw request body rather than multipart: there is exactly one file, and multipart
// would buffer it to a temp file first to give us back the stream we already had.
app.MapPost("/api/instances/{publicId}/backups", async (
    HttpContext ctx, string publicId, InstanceService instances, BackupStore store) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();
    if (instance.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status403Forbidden);

    // Kestrel caps a request body at 30 MB by default, which a site with media passes long before
    // it is interesting. The real limit is BackupStore.MaxUploadBytes, enforced while streaming —
    // one that says WHY it refused instead of dropping the connection mid-upload.
    var sizeFeature = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = null;

    var name = ctx.Request.Headers["X-MatCMS-Backup-Name"].ToString();
    var origin = ctx.Request.Headers["X-MatCMS-Backup-Origin"].ToString();
    var createdRaw = ctx.Request.Headers["X-MatCMS-Backup-Created"].ToString();
    _ = DateTime.TryParse(createdRaw, System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
        out var created);

    // Which request this upload answers, if any. Read here and stored on the row, because this is
    // the ONLY moment the two facts — "these bytes arrived" and "they are the ones we asked for" —
    // are known together.
    _ = int.TryParse(ctx.Request.Headers[CloudProtocol.BackupRequestHeader].ToString(), out var requestId);

    var result = await store.StoreAsync(instance, name, origin, created, ctx.Request.Body,
        ctx.RequestAborted, requestId);
    if (result.Ok && requestId > 0)
    {
        await instances.LogAndSaveAsync(instance, MatCMS.Cloud.Models.InstanceEventKind.BackupRequested,
            $"Angefordertes Backup \"{result.Backup?.FileName}\" ist eingetroffen.");
    }
    // A refusal comes back as 200 with Ok=false so the instance can TELL its operator why the
    // backup did not make it — a bare 4xx gives it nothing to say.
    return Results.Ok(new { ok = result.Ok, error = result.Error, id = result.Backup?.Id });
}).RequireRateLimiting("instanceApi").DisableAntiforgery();

// The instance fetching ITS OWN backup back. Scoped to the caller on purpose: the id alone must
// never be enough to read another site's data.
app.MapGet("/api/instances/{publicId}/backups/{id:int}", async (
    HttpContext ctx, string publicId, int id, InstanceService instances, BackupStore store) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();

    var row = await store.FindAsync(instance.Id, id, track: false);
    if (row is null) return Results.NotFound();

    var path = store.PathFor(row);
    if (!File.Exists(path)) return Results.NotFound();
    // Streamed from disk; enableRangeProcessing so a dropped download can resume instead of
    // starting a few hundred megabytes over.
    return Results.File(path, "application/zip", row.FileName, enableRangeProcessing: true);
}).RequireRateLimiting("instanceApi");

// What the instance made of a restore it was asked for. Recorded, never derived: only the site
// knows whether its own restore worked.
app.MapPost("/api/instances/{publicId}/backups/restored", async (
    HttpContext ctx, string publicId, RestoreReport report, InstanceService instances) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();

    return await instances.RecordRestoreReportAsync(instance, report) ? Results.Ok() : Results.NotFound();
}).RequireRateLimiting("instanceApi");

// What the instance made of a BACKUP it was asked for. Recorded so an operator can read why nothing
// arrived — never as the thing that decides whether one did. That question is answered by the file,
// and only by the file (InstanceService.ArrivedBackupAsync).
app.MapPost("/api/instances/{publicId}/backups/taken", async (
    HttpContext ctx, string publicId, BackupReport report, InstanceService instances) =>
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    if (instance is null) return Results.Unauthorized();

    await instances.RecordBackupReportAsync(instance, report);
    return Results.Ok();
}).RequireRateLimiting("instanceApi");

// --- SSO / OAuth (a MatCMS instance logs a user in with their cloud account) --------------------
// authorize (front-channel): the CONSENT SCREEN lives in Pages/OauthAuthorize.cshtml (a Razor Page at
// /oauth/authorize). The cloud user must be logged in AND allowed for the target instance, and must
// explicitly click "Zulassen" before a short PKCE-bound code is issued — no silent auto-login. That
// page also carries the 2FA-required gate (this path is outside /admin) and the redirect_uri check.
// token (back-channel, below): authenticated by the instance token like the heartbeat, redeems the code
// and returns the user's identity. No JWT — a direct, token-authenticated TLS call.

// OAuth Authorization Server Metadata (RFC 8414) — lets a connector discover the authorize + token
// endpoints instead of hard-coding them. Public, read-only, advertises only what this cloud implements.
app.MapGet("/.well-known/oauth-authorization-server", (HttpContext ctx) =>
{
    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    return Results.Ok(new
    {
        issuer = baseUrl,
        // The connector authorize endpoint (external "Sign in" clients). The instance-SSO /oauth/authorize
        // is internal and hardcoded by instances, so it is deliberately not advertised here.
        authorization_endpoint = $"{baseUrl}/oauth/c/authorize",
        token_endpoint = $"{baseUrl}/oauth/token",
        grant_types_supported = new[] { "authorization_code" },
        code_challenge_methods_supported = new[] { "S256" },
        // No "none": the token endpoint refuses a client without its secret, so advertising it sent such clients into a dead end.
        token_endpoint_auth_methods_supported = new[] { "client_secret_post", "client_secret_basic" },
    });
});

app.MapPost("/oauth/token", async (HttpContext ctx, AuthService auth, InstanceService instances, OAuthCodes codes,
    ApiKeyService apiKeys, OAuthClientService clients, AppDbContext tokenDb) =>
{
    var form = await ctx.Request.ReadFormAsync();

    // Authorization Code branch for a registered connector client (a native "Sign in", e.g. a ChatGPT GPT).
    // Authenticated by the CLIENT's own id+secret (client_secret_post or HTTP Basic), then the code minted at
    // /oauth/c/authorize is redeemed and a full-access operator key is returned. Kept separate from the
    // instance-SSO code exchange below (that one authenticates by instance token and returns userinfo).
    // The instance ALSO sends grant_type=authorization_code (it is a standard code exchange), so the grant
    // type alone cannot tell the two apart: dispatching on it sent every instance into this branch, where it
    // is no registered client → 401 → "sso=failed" on every site. The instance token header is what marks
    // the instance exchange; a connector never has one.
    var instanceToken = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    if (form["grant_type"].ToString() == "authorization_code" && string.IsNullOrEmpty(instanceToken))
    {
        // Credentials: HTTP Basic (RFC 6749 §2.3.1, form-url-encoded then base64) or client_secret_post.
        var (cid, csecret) = (form["client_id"].ToString(), form["client_secret"].ToString());
        var authz = ctx.Request.Headers.Authorization.ToString();
        if (authz.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(authz["Basic ".Length..].Trim()));
                var sep = raw.IndexOf(':');
                if (sep > 0) { cid = Uri.UnescapeDataString(raw[..sep]); csecret = Uri.UnescapeDataString(raw[(sep + 1)..]); }
            }
            catch { /* malformed Basic header → falls through to invalid_client below */ }
        }

        var client = await clients.AuthenticateAsync(cid, csecret, ctx.RequestAborted);
        if (client is null) return Results.Json(new { error = "invalid_client" }, statusCode: StatusCodes.Status401Unauthorized);

        var cgrant = codes.RedeemConnector(form["code"].ToString());
        if (cgrant is null || cgrant.ClientId != client.ClientId
            || cgrant.RedirectUri != form["redirect_uri"].ToString()
            || (cgrant.CodeChallenge is not null && !OAuthCodes.VerifyPkce(cgrant.CodeChallenge, form["code_verifier"].ToString())))
            return Results.Json(new { error = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);

        // The key names who approved it (the consent page is Admin-only) and remembers its client, so revoking the
        // connector revokes what it minted (OAuthClients page).
        var approver = await tokenDb.Users.AsNoTracking().Where(u => u.Id == cgrant.UserId).Select(u => u.Username).FirstOrDefaultAsync(ctx.RequestAborted) ?? "?";
        var minted = await apiKeys.CreateAsync(
            name: $"Connector: {client.Name} · {approver} · {DateTime.UtcNow:yyyy-MM-dd}",
            canRestore: true, allInstances: true, instanceIds: Array.Empty<int>(), ctx.RequestAborted, oauthClientId: client.Id);
        return Results.Ok(new { access_token = minted.RawKey, token_type = "Bearer", scope = "operator" });
    }

    var inst = await instances.AuthenticateAsync(form["client_id"].ToString(), instanceToken);
    if (inst is null) return Results.Json(new { error = "invalid_client" }, statusCode: StatusCodes.Status401Unauthorized);

    var grant = codes.Redeem(form["code"].ToString());
    if (grant is null || grant.InstancePublicId != inst.PublicId
        || grant.RedirectUri != form["redirect_uri"].ToString()
        || !OAuthCodes.VerifyPkce(grant.CodeChallenge, form["code_verifier"].ToString()))
        return Results.Json(new { error = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);

    var user = await auth.FindUserAsync(grant.UserId);
    if (user is null) return Results.Json(new { error = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);

    return Results.Ok(new
    {
        sub = user.Id.ToString(),
        // Empty, not only null: an account saved with a blank e-mail field sent "" here, and the instance
        // rejects an empty address (sso=failed) — the username is still a usable identity.
        email = string.IsNullOrWhiteSpace(user.Email) ? user.Username : user.Email,
        name = user.DisplayName ?? user.Username,
        username = user.Username,
    });
}).RequireRateLimiting("instanceApi");

// --- Operator API (/api/v1) -----------------------------------------------
// A KEY-authenticated surface for the backup cycle: list instances, ask for a fresh backup, pull it,
// upload an edited one, and — only with the restore right on the key — put it back live. Everything
// here goes through the SAME BackupStore / InstanceService the admin UI uses; there is no second
// implementation and no second format. The cloud still never reaches into a site: a restore is
// MARKED, and the instance downloads and applies it on its next heartbeat, exactly as from the UI.

// Resolves the caller's key from the Authorization header, or the 401 to return.
static async Task<(MatCMS.Cloud.Models.ApiKey? key, IResult? error)> ApiCallerAsync(
    HttpContext ctx, ApiKeyService keys)
{
    var key = await keys.AuthenticateAsync(ctx.Request.Headers.Authorization.ToString(), ctx.RequestAborted);
    return key is null
        ? (null, Results.Json(new { error = "Ungültiger oder fehlender API-Schlüssel." }, statusCode: StatusCodes.Status401Unauthorized))
        : (key, null);
}

// Resolves the target instance for a key. A missing instance and one outside the key's scope give
// the SAME 404 on purpose: otherwise a scoped key could enumerate which instances exist by watching
// for 404 vs 403.
static async Task<(MatCMS.Cloud.Models.Instance? instance, IResult? error)> ApiInstanceAsync(
    InstanceService instances, MatCMS.Cloud.Models.ApiKey key, string publicId)
{
    var instance = await instances.FindForKeyAsync(publicId, key);
    if (instance is null)
        return (null, Results.Json(new { error = "Instanz nicht gefunden." }, statusCode: StatusCodes.Status404NotFound));
    return (instance, null);
}

// List the instances this key may act on.
app.MapGet("/api/v1/instances", async (HttpContext ctx, ApiKeyService keys, InstanceService instances) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;

    var list = (await instances.ListForKeyAsync(key!)).Select(i => new
    {
        id = i.PublicId,
        name = i.Name,
        status = i.Status.ToString(),
        hosting = i.Hosting.ToString(),
        version = i.Version,
        url = i.Url,
        lastHeartbeatUtc = i.LastHeartbeatUtc
    });

    return Results.Ok(new { canRestore = key.CanRestore, instances = list });
}).RequireRateLimiting("operatorApi");

// Ask the instance for a fresh backup. Returns the request id to correlate the arriving file with.
app.MapPost("/api/v1/instances/{publicId}/backups/request", async (
    HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;
    var (instance, ierr) = await ApiInstanceAsync(instances, key!, publicId);
    if (ierr is not null) return ierr;
    if (instance!.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status409Conflict);

    await instances.RequestBackupAsync(instance, "Backup über die API angefordert.", ctx.RequestAborted);
    return Results.Ok(new { requestId = instance.BackupRequestId });
}).RequireRateLimiting("operatorApi");

// List this instance's backups, newest first, with the fields a client needs to pick one and to
// poll a restore: requestId ties a file to a request above, the restore flags to a restore below.
app.MapGet("/api/v1/instances/{publicId}/backups", async (
    HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances, BackupStore store) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;
    var (instance, ierr) = await ApiInstanceAsync(instances, key!, publicId);
    if (ierr is not null) return ierr;

    var rows = await store.ListForInstanceAsync(instance!.Id);
    return Results.Ok(new { backups = rows });
}).RequireRateLimiting("operatorApi");

// Pull one backup's bytes. Streamed with range support so a dropped download can resume.
app.MapGet("/api/v1/instances/{publicId}/backups/{id:int}/download", async (
    HttpContext ctx, string publicId, int id, ApiKeyService keys, BackupStore store, InstanceService instances) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;
    var (instance, ierr) = await ApiInstanceAsync(instances, key!, publicId);
    if (ierr is not null) return ierr;

    var row = await store.FindAsync(instance!.Id, id, track: false);
    if (row is null) return Results.NotFound();
    var path = store.PathFor(row);
    if (!File.Exists(path)) return Results.NotFound();
    return Results.File(path, "application/zip", row.FileName, enableRangeProcessing: true);
}).RequireRateLimiting("operatorApi");

// Upload an (edited) backup as the raw request body — one file, so no multipart. Stored exactly like
// an instance-pushed one; the file name rides in X-MatCMS-Backup-Name (must end in .zip).
app.MapPost("/api/v1/instances/{publicId}/backups", async (
    HttpContext ctx, string publicId, ApiKeyService keys, BackupStore store, InstanceService instances) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;
    var (instance, ierr) = await ApiInstanceAsync(instances, key!, publicId);
    if (ierr is not null) return ierr;

    // Lift Kestrel's 30 MB body cap for this call; the real ceiling is the streaming guard in
    // StoreAsync (BackupStore.MaxUploadBytes), which refuses WITH a reason instead of dropping.
    var sizeFeature = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = null;

    var name = ctx.Request.Headers["X-MatCMS-Backup-Name"].ToString();
    if (string.IsNullOrWhiteSpace(name)) name = $"api-upload-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";

    var result = await store.StoreAsync(instance!, name, "api", DateTime.UtcNow, ctx.Request.Body, ctx.RequestAborted);
    if (!result.Ok || result.Backup is null)
        return Results.Json(new { ok = false, error = result.Error }, statusCode: StatusCodes.Status400BadRequest);

    await instances.LogAndSaveAsync(instance!, MatCMS.Cloud.Models.InstanceEventKind.BackupUploaded,
        $"Backup \"{result.Backup.FileName}\" über die API hochgeladen.");
    return Results.Ok(new { ok = true, id = result.Backup.Id, fileName = result.Backup.FileName, sha256 = result.Backup.Sha256 });
}).RequireRateLimiting("operatorApi").DisableAntiforgery();

// Put a backup back LIVE — the one destructive action, gated on the key's restore right. The cloud
// only MARKS it; the instance downloads and applies it on its next beat and reports the outcome,
// which the backups list above then shows.
app.MapPost("/api/v1/instances/{publicId}/backups/{id:int}/restore", async (
    HttpContext ctx, string publicId, int id, ApiKeyService keys, BackupStore store, InstanceService instances) =>
{
    var (key, error) = await ApiCallerAsync(ctx, keys);
    if (error is not null) return error;
    if (!key!.CanRestore)
        return Results.Json(new { error = "Dieser Schlüssel darf nicht wiederherstellen." }, statusCode: StatusCodes.Status403Forbidden);
    var (instance, ierr) = await ApiInstanceAsync(instances, key, publicId);
    if (ierr is not null) return ierr;
    if (instance!.Status != MatCMS.Cloud.Models.InstanceStatus.Approved)
        return Results.Json(new { error = "Instanz ist nicht freigegeben." }, statusCode: StatusCodes.Status409Conflict);

    var row = await store.FindAsync(instance.Id, id);
    if (row is null) return Results.NotFound();

    instances.Log(instance, MatCMS.Cloud.Models.InstanceEventKind.RestoreRequested, $"Wiederherstellung von Backup {row.Id} angefordert von api:{key!.Name}.");
    await store.RequestRestoreAsync(row, ctx.RequestAborted);
    return Results.Ok(new { ok = true, id = row.Id, message = "Wiederherstellung vorgemerkt — die Instanz spielt sie beim nächsten Kontakt ein." });
}).RequireRateLimiting("operatorApi");

// Profile management over the operator API (list/read profiles, edit every payload, assign instances).
// Lives in its own file to keep this one readable; same key auth + "operatorApi" rate limit.
MatCMS.Cloud.Api.ProfileApi.MapProfileApi(app);

// Store management over the operator API (the cloud-wide catalogue of templates/plugins/components/
// mail-templates). Same key auth + "operatorApi" rate limit; writes need the CanManageStore right and
// bump every profile that selected the changed entry.
MatCMS.Cloud.Api.StoreApi.MapStoreApi(app);

// Hosting over the operator API: module switch, container status/actions/logs per instance, and the
// cloud's own self-update — everything the Hosting UI can do, so an AI agent can do it too.
MatCMS.Cloud.Api.HostingApi.MapHostingApi(app);
MatCMS.Cloud.Api.NodeApi.MapNodeApi(app);
MatCMS.Cloud.Api.NotificationApi.MapNotificationApi(app);
MatCMS.Cloud.Api.CloudConfigApi.MapCloudConfigApi(app);
MatCMS.Cloud.Api.StatsApi.MapStatsApi(app);
MatCMS.Cloud.Api.PluginOperationsApi.MapPluginOperationsApi(app);
MatCMS.Cloud.Api.OverviewApi.MapOverviewApi(app);
MatCMS.Cloud.Api.BackupUsersApi.MapBackupUsersApi(app);

// --- Catalogue ------------------------------------------------------------
// The store, browsable by an approved instance itself ("Weiter durchsuchen…" in MatCMS). This is the
// direct Store → instance path, with no profile involved: a site can pull a plugin, template or
// component on demand. Users and settings are deliberately NOT here — they are shared configuration,
// and listing accounts to every connected site would be indefensible.

// Resolves and authorises the caller for every catalogue route.
static async Task<MatCMS.Cloud.Models.Instance?> CatalogCallerAsync(
    HttpContext ctx, string publicId, InstanceService instances)
{
    var token = ctx.Request.Headers[CloudProtocol.TokenHeader].ToString();
    var instance = await instances.AuthenticateAsync(publicId, token);
    return instance?.Status == MatCMS.Cloud.Models.InstanceStatus.Approved ? instance : null;
}

// The store's shop window for the PUBLIC — no key, no instance: what the "Store-Einblick" plugin shows on a website. Read only, only what the
// catalogue says about each entry (StoreService.PublicCatalogAsync), kept five minutes so a busy page does not turn into a query per visitor.
app.MapGet("/api/public/store", async (HttpContext ctx, StoreService store, Microsoft.Extensions.Caching.Memory.IMemoryCache cache) =>
{
    var json = await Microsoft.Extensions.Caching.Memory.CacheExtensions.GetOrCreateAsync(cache, "public-store", async e =>
    {
        e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
        return (await store.PublicCatalogAsync(ctx.RequestAborted)).ToJsonString();
    });
    ctx.Response.Headers.CacheControl = "public, max-age=300";
    return Results.Text(json!, "application/json; charset=utf-8");
}).RequireRateLimiting("instanceApi");

// One picture of a store plugin for the PUBLIC, named in the public catalogue — what a website's store showcase passes on. Only
// pictures of a plugin that is in the store (the key must match the id), so an id alone does not walk the table. Screenshots are
// shop-window material, but the bytes came from an upload: sniffing off, a sandbox CSP, and a long cache (an id is never reused).
app.MapGet("/api/public/store/plugins/{key}/image/{id:int}", async (HttpContext ctx, string key, int id, StoreService store) =>
{
    var img = await store.GetPublicPluginImageAsync(key, id, ctx.RequestAborted);
    if (img is null) return Results.NotFound();
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
    ctx.Response.Headers.CacheControl = "public, max-age=86400, immutable";
    return Results.File(img.Data, img.ContentType);
}).RequireRateLimiting("instanceApi");

app.MapGet("/api/store/{publicId}/catalog", async (
    HttpContext ctx, string publicId, InstanceService instances, StoreService store) =>
{
    if (await CatalogCallerAsync(ctx, publicId, instances) is null) return Results.Unauthorized();

    return Results.Ok(await store.CatalogAsync());
}).RequireRateLimiting("instanceApi");

// A store plugin's picture, for the site's store dialog. Same caller check as the catalogue; the bytes were type-checked on upload and
// go out with that type, nosniff and a sandbox, so even a picture that is something else underneath is never run as a page.
app.MapGet("/api/store/{publicId}/image/{id:int}", async (
    HttpContext ctx, string publicId, int id, InstanceService instances, StoreService store) =>
{
    if (await CatalogCallerAsync(ctx, publicId, instances) is null) return Results.Unauthorized();

    var img = await store.GetPluginImageAsync(id);
    if (img is null) return Results.NotFound();
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
    // An id is never reused and a picture is never changed in place (a new one is a new row), so the answer may be kept.
    ctx.Response.Headers.CacheControl = "private, max-age=86400, immutable";
    return Results.File(img.Data, img.ContentType);
}).RequireRateLimiting("instanceApi");

app.MapGet("/api/store/{publicId}/plugin/{key}", async (
    HttpContext ctx, string publicId, string key, InstanceService instances, StoreService store) =>
{
    if (await CatalogCallerAsync(ctx, publicId, instances) is null) return Results.Unauthorized();

    var plugin = await store.GetPluginAsync(key);
    return plugin is null || plugin.Bundle.Length == 0
        ? Results.NotFound()
        : Results.File(plugin.Bundle, "application/zip", $"{plugin.Key}.zip");
}).RequireRateLimiting("instanceApi");

app.MapGet("/api/store/{publicId}/template/{name}", async (
    HttpContext ctx, string publicId, string name, InstanceService instances, StoreService store) =>
{
    if (await CatalogCallerAsync(ctx, publicId, instances) is null) return Results.Unauthorized();

    var t = await store.GetTemplateAsync(name);
    if (t is null) return Results.NotFound();

    // Same shape the profile sync delivers, so the instance applies it through one code path.
    return Results.Ok(new ConfigTemplate
    {
        Name = t.Name,
        AccentColor = t.AccentColor, SecondaryColor = t.SecondaryColor,
        HeadingFont = t.HeadingFont, BodyFont = t.BodyFont, ButtonStyle = t.ButtonStyle,
        HeadingColor = t.HeadingColor, TextColor = t.TextColor,
        BackgroundColor = t.BackgroundColor, AltBackground = t.AltBackground,
        ContainerWidth = t.ContainerWidth, ButtonRadius = t.ButtonRadius,
        HeaderBackground = t.HeaderBackground, HeaderTextColor = t.HeaderTextColor,
        HeaderPadding = t.HeaderPadding, CustomCss = t.CustomCss, CustomJs = t.CustomJs,
        LayoutHtml = t.LayoutHtml, MenuMapJson = t.MenuMapJson,
        ParametersJson = t.ParametersJson, ParamValuesJson = t.ParamValuesJson,
        SchemaVersion = t.SchemaVersion, PartsJson = t.PartsJson
    });
}).RequireRateLimiting("instanceApi");

app.MapGet("/api/store/{publicId}/component/{type}", async (
    HttpContext ctx, string publicId, string type, InstanceService instances, StoreService store) =>
{
    if (await CatalogCallerAsync(ctx, publicId, instances) is null) return Results.Unauthorized();

    var c = await store.GetComponentExactAsync(type);
    return c is null
        ? Results.NotFound()
        : Results.Ok(new ConfigComponent
        {
            Type = c.Type, Name = c.Name, Description = c.Description,
            Icon = c.Icon, FieldsJson = c.FieldsJson, TemplateHtml = c.TemplateHtml
        });
}).RequireRateLimiting("instanceApi");

// Language switcher: sets the culture cookie and redirects back to a safe, local URL.
app.MapPost("/set-language", async (HttpContext ctx) =>
{
    var form = ctx.Request.HasFormContentType ? await ctx.Request.ReadFormAsync() : null;
    var culture = form?["culture"].ToString() ?? ctx.Request.Query["culture"].ToString();
    var returnUrl = form?["returnUrl"].ToString() ?? ctx.Request.Query["returnUrl"].ToString();

    if (!string.IsNullOrEmpty(culture) && Localizer.SupportedCultures.Contains(culture))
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
        : "/admin";
    return Results.LocalRedirect(target);
});

// This app is admin-only — there is no public front end to land on.
app.MapGet("/", () => Results.Redirect("/admin"));

InstanceService.StartedUtc = DateTime.UtcNow;   // the grace after the cloud's own restart counts from here
app.Run();
