using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Shared;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
namespace MatCMS.Cloud.Pages.Admin.Instances;

// A backup ZIP with media runs to hundreds of megabytes, well past the framework's 128 MB
// multipart default and Kestrel's 30 MB body cap. Both are lifted to BackupStore.MaxUploadBytes so
// the manual upload below can accept the same size the streaming guard already enforces; the other
// handlers on this page post tiny forms, to which a higher ceiling makes no difference.
[RequestSizeLimit(BackupStore.MaxUploadBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = BackupStore.MaxUploadBytes)]
public class DetailsModel : PageModel, IAsyncPageFilter
{
    private readonly AppDbContext _db;
    private readonly InstanceService _instances;
    private readonly ReleaseWatcher _releases;
    private readonly HostingActionsService _hosting;
    private readonly BackupStore _backups;
    private readonly OperatorScope _scope;
    private readonly MatCMS.Cloud.Services.Proxy.ProxyService _proxy;

    public DetailsModel(AppDbContext db, InstanceService instances, ReleaseWatcher releases, HostingActionsService hosting, BackupStore backups, OperatorScope scope,
        MatCMS.Cloud.Services.Proxy.ProxyService proxy, MatCMS.Cloud.Services.Nodes.MigrationService migrations, DockerHostService docker,
        StatsService stats, MatCMS.Cloud.Services.Nodes.HostLabels hostLabels)
    {
        _stats = stats;
        _hostLabels = hostLabels;
        _db = db;
        _instances = instances;
        _releases = releases;
        _hosting = hosting;
        _backups = backups;
        _scope = scope;
        _proxy = proxy;
        _migrations = migrations;
        _docker = docker;
    }

    private readonly MatCMS.Cloud.Services.Nodes.MigrationService _migrations;
    private readonly DockerHostService _docker;
    private readonly StatsService _stats;
    private readonly MatCMS.Cloud.Services.Nodes.HostLabels _hostLabels;

    /// <summary>The Statistik tab: the site's visitor statistics for the chosen period (?days=).</summary>
    public StatsSummary Stats { get; private set; } = null!;
    public int StatsDays { get; private set; } = 30;
    /// <summary>An instance older than protocol 17 counts nothing the cloud could receive.</summary>
    public bool StatsUnsupported => Item.ProtocolVersion > 0 && Item.ProtocolVersion < 17;

    /// <summary>The instance's moves, newest first (the Hosting tab shows the last one with its log).</summary>
    public List<InstanceMigration> Migrations { get; private set; } = new();

    /// <summary>Where it could move: "Dieser Host" (value "local") and every node — except where it runs now.
    /// Unreachable ones are listed but disabled, so the operator sees why a target is missing.</summary>
    public List<(string Value, string Label, bool Ok)> MoveTargets { get; private set; } = new();

    private async Task LoadMoveAsync()
    {
        Migrations = await _migrations.HistoryAsync(Item.Id, 5, HttpContext.RequestAborted);
        MoveTargets.Clear();
        if (Item.NodeId is not null)
        {
            var ok = await _docker.IsReachableAsync(HttpContext.RequestAborted);
            MoveTargets.Add(("local", _hostLabels.Text(null, null) + (ok ? "" : " — Docker nicht erreichbar"), ok));
        }
        var now = DateTime.UtcNow;
        foreach (var n in await _db.Nodes.AsNoTracking().Where(n => !n.Revoked && n.Id != Item.NodeId).OrderBy(n => n.Name).ToListAsync())
        {
            var on = n.IsOnline(now);
            MoveTargets.Add((n.Id.ToString(), n.Name + (on ? "" : " — nicht verbunden"), on));
        }
    }

    /// <summary>Starts a move (runs in the background; the tab then follows its log).</summary>
    public async Task<IActionResult> OnPostMigrateAsync(int id, string? target, bool removeSource)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        Node? node = null;
        if (target != "local")
        {
            node = int.TryParse(target, out var nid) ? await _db.Nodes.FindAsync(nid) : null;
            if (node is null) { TempData["FlashError"] = "Bitte ein Ziel wählen."; return RedirectToPage(new { id, tab = "hosting" }); }
        }
        var (m, err) = await _migrations.StartAsync(item, node, removeSource, "ui:" + User.Identity?.Name, HttpContext.RequestAborted);
        TempData[m is null ? "FlashError" : "Flash"] = err ?? $"Umzug nach „{m!.ToName}“ gestartet — die Website ist dabei kurz offline.";
        return RedirectToPage(new { id, tab = "hosting" });
    }

    /// <summary>The configured proxy provider ("none" | "matcad" | "caddy") and whether it routes at all.</summary>
    public string ProxyKind => Item.Node is { } pn ? MatCMS.Cloud.Services.Proxy.ProxyKinds.Normalise(pn.ProxyKind) : _proxy.Settings.Kind;
    public bool ProxyRoutes => _proxy.ManagesRoutes(Item.Node);
    public bool EdgeEnabled => _proxy.EdgeEnabled;
    /// <summary>Further domains of the instance (www.…), shown under its main domain.</summary>
    public List<MatCMS.Cloud.Models.InstanceDomain> ExtraDomains { get; private set; } = new();
    /// <summary>The base domain of the host's automatic addresses, or null when switched off there.</summary>
    public string? HostAutoBase => HostingActionsService.CanAct(Item) ? _proxy.AutoBase(Item.Node) : null;

    /// <summary>The Hosting tab exists for an instance whose container this cloud can reach — independent of
    /// the Hosting module switch, because these actions predate it and must not vanish when it is off.</summary>
    public bool ShowHostingTab => HostingActionsService.CanAct(Item);

    /// <summary>Live container details for the Hosting tab (null when not local or the daemon is silent).</summary>
    public DockerHostService.ContainerDetails? Container { get; private set; }

    /// <summary>Admin-only, even on one's own instance: enrollment decisions, profile assignment and
    /// token rotation are fleet/operator-config matters, not day-to-day instance management.</summary>
    private static readonly string[] AdminOnlyHandlers =
        { "OnPostApproveAsync", "OnPostRejectAsync", "OnPostAssignProfileAsync", "OnPostResyncAsync", "OnPostRotateAsync", "OnPostNativePluginsAsync", "OnPostMatcmsStoreAsync",
          "OnPostSiteMcpAsync", "OnPostCreateSiteKeyAsync", "OnPostRevokeSiteKeyAsync" };

    /// <summary>Single security choke point for THIS page: every handler (GET and each POST) takes the
    /// instance <c>id</c>, so one filter can enforce both the per-instance access scope (an Operator
    /// may only touch assigned instances) and the admin-only handlers — no handler can be forgotten.</summary>
    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (context.HandlerArguments.TryGetValue("id", out var raw) && raw is int id)
        {
            if (!await _scope.CanAccessInstanceAsync(id)) { context.Result = RedirectToPage("Index"); return; }
            var method = context.HandlerMethod?.MethodInfo.Name ?? "";
            if (!_scope.IsAdmin && Array.IndexOf(AdminOnlyHandlers, method) >= 0) { context.Result = Forbid(); return; }
        }
        await next();
    }

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    /// <summary>Whether the current user is an Admin — the view hides admin-only actions for Operators.</summary>
    public bool IsAdmin => _scope.IsAdmin;

    /// <summary>What this instance occupies in the cloud, and what it is granted — formatted here
    /// rather than in the view so the page and the backup overview cannot disagree about a size.</summary>
    public string BackupUsed { get; private set; } = "0 B";
    public string BackupQuota { get; private set; } = "—";

    /// <summary>Name of the profile that raised the quota, or null when it is the cloud default.</summary>
    public string? BackupQuotaFromProfile { get; private set; }

    public int BackupPercent { get; private set; }

    /// <summary>This instance's backups, newest first.</summary>
    public List<CloudBackup> Backups { get; private set; } = new();

    /// <summary>The backup that answers the outstanding request, if one has arrived. Shown instead of
    /// "we asked", because those are two different facts and only one of them means the data is
    /// safe.</summary>
    public CloudBackup? RequestedBackup { get; private set; }

    public Instance Item { get; private set; } = new();
    public List<InstanceEvent> Events { get; private set; } = new();
    public List<Profile> Profiles { get; private set; } = new();

    /// <summary>What the instance said it did with the last configuration, item by item. The cloud
    /// derives nothing from it — an instance that predates the report simply sends none, which is why
    /// an empty list must read as "no information", not as "nothing was applied".</summary>
    public List<SyncItemReport> SyncReport { get; private set; } = new();

    /// <summary>The same report counted up, for the state badge.</summary>
    public InstanceService.SyncSummary Summary { get; private set; } = new(0, 0, 0, 0);

    /// <summary>Completed applies, newest first — one row per run as the instance reported it.</summary>
    public List<InstanceSyncRun> Runs { get; private set; } = new();

    /// <summary>What this instance handed to the cloud for delivery, newest first. Bodies are left
    /// in the database: the list wants subject, recipients and outcome, and a page that dragged
    /// every message body through memory to show none of them would be pure waste.</summary>
    public List<SpooledMail> Spool { get; private set; } = new();

    /// <summary>The site keys this cloud made for the instance (admins only — a list of who may write to the site).</summary>
    public List<InstanceSiteKey> SiteKeys { get; private set; } = new();

    /// <summary>True when this instance's profile actually routes mail through the cloud — the tab
    /// then explains itself instead of showing an empty table nobody asked for.</summary>
    public bool UsesRelay => EffectiveProfile is { SyncSmtp: true } p
        && MailSources.Delivered(p.MailSource, HttpContext.RequestServices.GetRequiredService<MatPlatform.MatSmtpSettings>().IsConfigured) == MailSources.Cloud;

    /// <summary>The instance's profile with what it inherits (null without a profile) — what the site actually gets.</summary>
    public Profile? EffectiveProfile { get; private set; }

    /// <summary>Whether this site's mail goes through something the profile decides (relay or rolled-out SMTP) — only then does a
    /// sender name set here reach its mails.</summary>
    public bool ProfileDecidesMail => EffectiveProfile is { SyncSmtp: true };


    public bool OutOfSync => InstanceService.IsOutOfSync(Item);

    /// <summary>Token shown once after a rotation (never stored in the clear).</summary>
    public string? NewToken { get; private set; }

    public string? LatestVersion => _releases.LatestVersion;
    public bool HasUpdate => _releases.IsUpdateAvailableFor(Item.Version);
    public bool Online => InstanceService.IsOnline(Item);
    public bool CanCloudUpdate => HostingActionsService.CanAct(Item);

    /// <summary>A LOCAL container the daemon says is not running. Authoritative over the heartbeat "online"
    /// (which lags ~150 s), so a site we just stopped reads "gestoppt" at once instead of a stale "online".</summary>
    public bool ContainerStopped =>
        (Item.Hosting is InstanceHosting.Local or InstanceHosting.Node) && !string.IsNullOrEmpty(Item.ContainerState)
        && !string.Equals(Item.ContainerState, "running", StringComparison.OrdinalIgnoreCase);

    public async Task<IActionResult> OnGetAsync(int id, int? days)
    {
        if (!await LoadAsync(id)) return RedirectToPage("Index");
        StatsDays = StatsService.NormalisePeriod(days);
        if (IsAdmin) SiteKeys = await _db.InstanceSiteKeys.AsNoTracking().Where(k => k.InstanceId == id).OrderByDescending(k => k.Id).ToListAsync();
        Stats = await _stats.SummaryAsync(id, StatsDays, HttpContext.RequestAborted);

        // Refresh hosting + container state LIVE from the daemon so the shown status and the
        // Start/Stop/Restart buttons reflect reality now — not the last heartbeat (which lags 150 s) nor a
        // value that went stale right after a change. Best effort: no daemon → keep the last known state.
        try { await _instances.ClassifyAsync(Item, HttpContext.RequestAborted); await _db.SaveChangesAsync(); }
        catch { /* keep last known state */ }

        if (ShowHostingTab)
        {
            Container = await _hosting.DetailsAsync(Item, HttpContext.RequestAborted);
            await LoadMoveAsync();
        }

        if (Item.BackupRequestId > 0)
            RequestedBackup = await _db.CloudBackups.AsNoTracking()
                .Where(b => b.InstanceId == Item.Id && b.RequestId == Item.BackupRequestId)
                .OrderByDescending(b => b.UploadedAt)
                .FirstOrDefaultAsync();

        Backups = await _db.CloudBackups.AsNoTracking()
            .Where(b => b.InstanceId == id)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();

        var used = Backups.Sum(b => b.SizeBytes);
        var quota = await _backups.QuotaBytesAsync(id);
        BackupUsed = Pages.Admin.Backups.IndexModel.Size(used);
        BackupQuota = Pages.Admin.Backups.IndexModel.Size(quota);
        BackupPercent = quota > 0 ? (int)Math.Min(100, used * 100 / quota) : 0;
        BackupQuotaFromProfile = Item.Profile?.BackupQuotaGb is > 0 ? Item.Profile.Name : null;
        EffectiveProfile = Item.Profile is null ? null : await Services.ProfileInheritance.EffectiveAsync(_db, Item.Profile);
        ExtraDomains = await _db.InstanceDomains.AsNoTracking().Where(d => d.InstanceId == id).OrderBy(d => d.Domain).ToListAsync();
        return Page();
    }

    private async Task<bool> LoadAsync(int id)
    {
        var item = await _db.Instances.Include(i => i.Profile).Include(i => i.Node).FirstOrDefaultAsync(i => i.Id == id);
        if (item is null) return false;
        Item = item;
        Events = await _db.InstanceEvents.AsNoTracking()
            .Where(e => e.InstanceId == id)
            .OrderByDescending(e => e.CreatedAt)
            .Take(50)
            .ToListAsync();
        Profiles = await _db.Profiles.AsNoTracking().OrderBy(p => p.Name).ToListAsync();
        Spool = await _db.SpooledMails.AsNoTracking()
            .Where(m => m.InstanceId == id)
            .OrderByDescending(m => m.Id)
            .Take(50)
            .Select(m => new SpooledMail
            {
                Id = m.Id, QueuedAt = m.QueuedAt, Recipients = m.Recipients, Subject = m.Subject,
                Status = m.Status, Attempts = m.Attempts, NextAttemptAt = m.NextAttemptAt,
                SentAt = m.SentAt, LastError = m.LastError
            })
            .ToListAsync();
        SyncReport = ParseReport(item.LastSyncReportJson);
        Summary = InstanceService.Summarise(item.LastSyncReportJson);
        // The report body is not loaded for the listing — the counts are denormalised on the row
        // precisely so a history of 50 runs does not drag 50 JSON blobs through memory.
        Runs = await _db.InstanceSyncRuns.AsNoTracking()
            .Where(r => r.InstanceId == id)
            .OrderByDescending(r => r.RanAt)
            .Select(r => new InstanceSyncRun
            {
                Id = r.Id, RanAt = r.RanAt, Revision = r.Revision, Error = r.Error,
                Installed = r.Installed, Updated = r.Updated, Skipped = r.Skipped, Failed = r.Failed
            })
            .ToListAsync();
        return true;
    }

    /// <summary>Never throws: the report is foreign input from an instance that may run a newer or
    /// broken build, and a malformed one must not take the whole details page down.</summary>
    private static List<SyncItemReport> ParseReport(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return System.Text.Json.JsonSerializer.Deserialize<List<SyncItemReport>>(json) ?? new(); }
        catch { return new(); }
    }

    // --- Backups ---------------------------------------------------------------------------------
    // The same three actions the backup list offers, on the instance itself. They call BackupStore
    // rather than repeating what a restore mark or a delete means: two pages, one implementation.
    // Each returns to THIS page's backup tab, because that is where the operator was standing.

    /// <summary>Looks the backup up WITHIN this instance. Taking the id on its own would let a wrong
    /// or crafted id act on another instance's backup from a page that claims to be about this one.</summary>
    /// <summary>
    /// Asks the instance for a fresh backup, here and now. Independent of any removal: the cloud
    /// holding the disk should be able to fetch a copy when it wants one, and the removal way is a
    /// USER of this rather than the only reason for it.
    /// <para>Nothing is removed, nothing is scheduled — the request stands on its own and the answer
    /// simply appears in the backup list.</para>
    /// </summary>
    public async Task<IActionResult> OnPostRequestBackupAsync(int id)
    {
        var item = await _db.Instances.FirstOrDefaultAsync(i => i.Id == id);
        if (item is null) return RedirectToPage("Index");

        if (item.Status != InstanceStatus.Approved)
        {
            TempData["FlashError"] = "Eine nicht freigegebene Instanz wird nicht um ein Backup gebeten.";
            return RedirectToPage(new { id });
        }
        // A request that is already outstanding is left alone. Bumping it would make the instance
        // start over, and the work already under way would answer an id nobody waits for any more.
        if (item.BackupRequestId > 0 && item.BackupRequestError is null && item.RemovalPending)
        {
            TempData["FlashError"] = "Für diese Instanz läuft bereits eine Anforderung.";
            return RedirectToPage(new { id });
        }

        await _instances.RequestBackupAsync(item);
        _instances.Log(item, InstanceEventKind.BackupRequested,
            "Backup in der Cloud angefordert — die Instanz holt es beim nächsten Kontakt.");
        await _db.SaveChangesAsync();
        TempData["Flash"] = "Backup angefordert. Es trifft beim nächsten Kontakt der Instanz ein.";
        return RedirectToPage(new { id });
    }

    /// <summary>
    /// Takes a backup ZIP the operator uploads from their own machine and stores it as one of THIS
    /// instance's backups — streamed to disk by <see cref="BackupStore.StoreAsync"/> exactly like an
    /// instance-pushed one, so it is restorable by the very same path and no second format exists.
    /// <para>With <paramref name="restoreNow"/> it is also marked for restore straight away: the
    /// instance downloads and applies it on its next heartbeat, keeping its own cloud link (the
    /// importer preserves the <c>cloud.*</c> keys), so uploading a foreign site's backup cannot hand
    /// this container another identity.</para>
    /// </summary>
    public async Task<IActionResult> OnPostUploadBackupAsync(int id, IFormFile? file, bool restoreNow)
    {
        var item = await _db.Instances.Include(i => i.Profile).FirstOrDefaultAsync(i => i.Id == id);
        if (item is null) return RedirectToPage("Index");

        if (file is null || file.Length == 0)
        {
            TempData["FlashError"] = "Keine Datei ausgewählt.";
            return RedirectToPage(new { id, tab = "backup" });
        }

        // The real size guard is in StoreAsync, which streams and stops at MaxUploadBytes rather than
        // trusting a Content-Length; the page attributes only stop the request being rejected earlier.
        await using var stream = file.OpenReadStream();
        var result = await _backups.StoreAsync(item, file.FileName, "upload", DateTime.UtcNow, stream,
            HttpContext.RequestAborted);

        if (!result.Ok || result.Backup is null)
        {
            TempData["FlashError"] = result.Error ?? "Upload fehlgeschlagen.";
            return RedirectToPage(new { id, tab = "backup" });
        }

        _instances.Log(item, InstanceEventKind.BackupUploaded,
            $"Backup \"{result.Backup.FileName}\" über die Cloud hochgeladen.");
        await _db.SaveChangesAsync();

        if (restoreNow)
        {
            // Marking a restore is offered to an Approved instance only — for any other status the
            // heartbeat never hands the pending restore out. The mark is harmless meanwhile and is
            // picked up once the instance is approved, so we set it and say so rather than refuse.
            await _backups.RequestRestoreAsync(result.Backup);
            TempData["Flash"] = item.Status == InstanceStatus.Approved
                ? $"„{result.Backup.FileName}“ hochgeladen und wird beim nächsten Kontakt der Instanz zurückgespielt."
                : $"„{result.Backup.FileName}“ hochgeladen und zum Einspielen vorgemerkt — es wird erst nach Freigabe der Instanz zurückgespielt.";
        }
        else
        {
            TempData["Flash"] = $"„{result.Backup.FileName}“ hochgeladen. Zum Einspielen „Zurückspielen“ in der Liste wählen.";
        }
        return RedirectToPage(new { id, tab = "backup" });
    }

    private Task<CloudBackup?> OwnBackupAsync(int instanceId, int backupId) =>
        _db.CloudBackups.FirstOrDefaultAsync(b => b.Id == backupId && b.InstanceId == instanceId);

    public async Task<IActionResult> OnPostRestoreAsync(int id, int backupId)
    {
        var row = await OwnBackupAsync(id, backupId);
        if (row is null) return RedirectToPage(new { id, tab = "backup" });

        await _backups.RequestRestoreAsync(row);
        TempData["Flash"] = $"„{row.FileName}“ wird beim nächsten Kontakt der Instanz zurückgespielt.";
        return RedirectToPage(new { id, tab = "backup" });
    }

    public async Task<IActionResult> OnPostCancelRestoreAsync(int id, int backupId)
    {
        var row = await OwnBackupAsync(id, backupId);
        if (row is null) return RedirectToPage(new { id, tab = "backup" });

        await _backups.CancelRestoreAsync(row);
        TempData["Flash"] = "Anforderung zurückgenommen.";
        return RedirectToPage(new { id, tab = "backup" });
    }

    public async Task<IActionResult> OnPostDeleteBackupAsync(int id, int backupId)
    {
        var row = await OwnBackupAsync(id, backupId);
        if (row is null) return RedirectToPage(new { id, tab = "backup" });

        await _backups.DeleteAsync(row);
        TempData["Flash"] = $"„{row.FileName}“ gelöscht.";
        return RedirectToPage(new { id, tab = "backup" });
    }

    public async Task<IActionResult> OnPostApproveAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");

        await _instances.SetStatusAsync(item, InstanceStatus.Approved);
        TempData["Flash"] = "Instanz freigegeben.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRejectAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");

        await _instances.SetStatusAsync(item, InstanceStatus.Rejected);
        TempData["Flash"] = "Instanz abgelehnt.";
        return RedirectToPage(new { id });
    }

    /// <summary>Moves the instance to another profile. The applied revision is reset so the instance
    /// pulls the new profile's configuration on its next beat even if the revision numbers happen to
    /// line up — two profiles' revisions are unrelated counters.</summary>
    public async Task<IActionResult> OnPostAssignProfileAsync(int id, int? profileId)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");

        if (item.ProfileId != profileId)
        {
            item.ProfileId = profileId;
            item.AppliedRevision = 0;
            item.LastSyncError = null;
            // Two profiles can stand at the same revision number; the instance compares only the
            // number, so without this a switched profile would never be applied.
            item.ResyncRequestedAt = profileId is null ? null : DateTime.UtcNow;
            var name = profileId is null
                ? null
                : (await _db.Profiles.FindAsync(profileId.Value))?.Name;
            _instances.Log(item, InstanceEventKind.SyncApplied,
                name is null ? "Profil entfernt — es wird keine Konfiguration mehr ausgerollt." : $"Profil \"{name}\" zugewiesen.",
                notified: true);
            await _db.SaveChangesAsync();
        }

        TempData["Flash"] = "Profil zugewiesen.";
        return RedirectToPage(new { id });
    }

    /// <summary>This site's own decision about native plugins (over its profile's); the work is ProfileOpsService's, shared with REST/MCP.</summary>
    public async Task<IActionResult> OnPostNativePluginsAsync(int id, string? nativePlugins, [FromServices] Services.ProfileOpsService ops)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        await ops.SetNativePluginsAsync(item, nativePlugins);
        TempData["Flash"] = (item.NativePlugins switch { "allow" => "Native Plugins erlaubt", "deny" => "Native Plugins verboten", _ => "Native Plugins wie im Profil" })
            + (item.ProfileId is null ? " — die Instanz hat noch kein Profil und bekommt den Wert erst mit einem." : " — die Instanz übernimmt das beim nächsten Kontakt.");
        return Redirect(Url.Page("Details", new { id }) + "?tab=config");
    }

    /// <summary>This site's own word about installing from the MatCMS Store (over its profile's); the work is ProfileOpsService's, shared with REST/MCP.</summary>
    public async Task<IActionResult> OnPostMatcmsStoreAsync(int id, string? matcmsStore, [FromServices] Services.ProfileOpsService ops)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        await ops.SetMatcmsStoreAsync(item, matcmsStore);
        TempData["Flash"] = (item.MatcmsStore switch { "allow" => "MatCMS Store erlaubt", "deny" => "MatCMS Store verboten", _ => "MatCMS Store wie im Profil" })
            + (item.ProfileId is null ? " — die Instanz hat noch kein Profil und bekommt den Wert erst mit einem." : " — die Instanz übernimmt das beim nächsten Kontakt.");
        return Redirect(Url.Page("Details", new { id }) + "?tab=config");
    }

    /// <summary>This site's own MCP server on or off (over its profile); the work is ProfileOpsService's, shared with REST/MCP.</summary>
    public async Task<IActionResult> OnPostSiteMcpAsync(int id, string? siteMcp, [FromServices] Services.ProfileOpsService ops)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        await ops.SetSiteMcpAsync(item, siteMcp);
        TempData["Flash"] = (item.SiteMcp switch { "allow" => "MCP-Server eingeschaltet", "deny" => "MCP-Server ausgeschaltet", _ => "MCP-Server wie im Profil" })
            + (item.ProfileId is null ? " — die Instanz hat noch kein Profil und bekommt den Wert erst mit einem." : " — die Instanz übernimmt das beim nächsten Kontakt.");
        return Redirect(Url.Page("Details", new { id }) + "?tab=config#site-mcp");
    }

    /// <summary>Makes a site key; the key in clear goes to TempData for ONE display and nowhere else.</summary>
    public async Task<IActionResult> OnPostCreateSiteKeyAsync(int id, string? name, string[]? rights, string? moreRights, DateTime? expiresAt, [FromServices] Services.SiteKeyService keys)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var all = (rights ?? []).Concat((moreRights ?? "").Split(',', ';', ' '));
        // A date picked in the form means "until the end of that day", in UTC — good enough for a key's expiry.
        var expiry = expiresAt is { } d ? DateTime.SpecifyKind(d.Date.AddDays(1), DateTimeKind.Utc) : (DateTime?)null;
        var (made, error) = await keys.CreateAsync(item, name, all.ToList(), expiry, User.Identity?.Name ?? "admin", HttpContext.RequestAborted);
        if (made is null) TempData["FlashError"] = error;
        else
        {
            TempData["SiteKey"] = made.Key;
            TempData["Flash"] = "Schlüssel angelegt — die Website übernimmt ihn beim nächsten Kontakt.";
        }
        return Redirect(Url.Page("Details", new { id }) + "?tab=config#site-mcp");
    }

    public async Task<IActionResult> OnPostRevokeSiteKeyAsync(int id, int keyId, [FromServices] Services.SiteKeyService keys)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        TempData[await keys.RevokeAsync(item, keyId, HttpContext.RequestAborted) ? "Flash" : "FlashError"] =
            "Schlüssel widerrufen — die Website übernimmt das beim nächsten Kontakt.";
        return Redirect(Url.Page("Details", new { id }) + "?tab=config#site-mcp");
    }

    /// <summary>The sender NAME of this site's mails (over its profile); the work is ProfileOpsService's, shared with REST/MCP.</summary>
    public async Task<IActionResult> OnPostMailSenderAsync(int id, string? mailFromName, [FromServices] Services.ProfileOpsService ops)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await ops.SetMailSenderAsync(item, mailFromName);
        if (r.Ok) TempData["Flash"] = item.MailFromName is null ? "Absendername wie im Profil." : $"Absendername „{item.MailFromName}“ gespeichert.";
        else TempData["FlashError"] = r.Error;
        return Redirect(Url.Page("Details", new { id }) + "?tab=config");
    }

    public async Task<IActionResult> OnPostResyncAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        if (item.ProfileId is null) return RedirectToPage(new { id });

        item.ResyncRequestedAt = DateTime.UtcNow;
        item.LastSyncError = null;
        await _db.SaveChangesAsync();
        TempData["Flash"] = "Neu-Synchronisierung angefordert — die Instanz wendet das Profil beim nächsten Kontakt erneut an.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostSaveAsync(int id, string name, string? url, string? notes)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");

        // Operator edits win: a name typed here is pinned so the heartbeat's reported site name can't
        // overwrite it. For the URL, a value pins it; clearing the field un-pins so the instance's
        // reported address takes over again on the next beat.
        // Pinned only when the name actually CHANGED. The field is prefilled and posted with every save,
        // so "pin whenever it is not empty" pinned the placeholder ("MatCMS") the moment someone saved
        // just the domain or a note — and the site's real name never arrived (N.S. Libera).
        if (!string.IsNullOrWhiteSpace(name) && name.Trim() != item.Name) { item.Name = name.Trim(); item.NamePinned = true; }
        if (string.IsNullOrWhiteSpace(url)) { item.Url = null; item.UrlPinned = false; }
        else { item.Url = url.Trim(); item.UrlPinned = true; }
        item.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        await _db.SaveChangesAsync();

        TempData["Flash"] = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRotateAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");

        NewToken = await _instances.RotateTokenAsync(item);
        await LoadAsync(id);
        TempData["FlashError"] = "Der alte Token gilt nicht mehr — die Instanz meldet sich erst wieder, wenn der neue eingetragen ist.";
        return Page();
    }

    // Container actions live in HostingActionsService now (shared with the operator API and the MCP tools,
    // so an AI agent can do exactly what this tab does). The handlers only translate the outcome into a
    // flash and land back on the Hosting tab.

    /// <summary>Pull + recreate a LOCAL instance's container. Blocking on purpose — the operator wants the outcome.</summary>
    public async Task<IActionResult> OnPostUpdateAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        return Flash(await _hosting.UpdateAsync(item, HttpContext.RequestAborted), id);
    }

    /// <summary>Start / stop / restart. Reversible, so only the "looks like MatCMS" guard applies, not the
    /// managed-label one that gates removal.</summary>
    public Task<IActionResult> OnPostStartAsync(int id) => PowerAsync(id, DockerHostService.PowerAction.Start);
    public Task<IActionResult> OnPostStopAsync(int id) => PowerAsync(id, DockerHostService.PowerAction.Stop);
    public Task<IActionResult> OnPostRestartAsync(int id) => PowerAsync(id, DockerHostService.PowerAction.Restart);

    private async Task<IActionResult> PowerAsync(int id, DockerHostService.PowerAction action)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        return Flash(await _hosting.PowerAsync(item, action, HttpContext.RequestAborted), id);
    }

    private IActionResult Flash(HostingActionsService.ActionResult r, int id)
    {
        TempData[r.Ok ? "Flash" : "FlashError"] = r.Message;
        return RedirectToPage(new { id, tab = "hosting" });
    }

    // ---- Domain on the reverse proxy (Hosting increment 3) — logic in ProxyService, shared with REST + MCP ----

    public async Task<IActionResult> OnPostPublishDomainAsync(int id, string? domain, bool pushCanonical, bool addWww)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.PublishAsync(item, domain, pushCanonical, HttpContext.RequestAborted, addWww);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    /// <summary>A further domain (www.…, an old domain) next to the main one — routed where the main one is.</summary>
    public async Task<IActionResult> OnPostAddExtraDomainAsync(int id, string? extraDomain, string? extraMode)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.AddExtraDomainAsync(item, extraDomain, extraMode, HttpContext.RequestAborted);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    public async Task<IActionResult> OnPostRemoveExtraDomainAsync(int id, string? extraDomain)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.RemoveExtraDomainAsync(item, extraDomain, HttpContext.RequestAborted);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    public async Task<IActionResult> OnPostPublishHostAddressAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.PublishHostAddressAsync(item, pushCanonical: true, ct: HttpContext.RequestAborted);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    public async Task<IActionResult> OnPostRemoveHostAddressAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.RemoveHostAddressAsync(item, pushCanonical: true, HttpContext.RequestAborted);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    public async Task<IActionResult> OnPostUnpublishDomainAsync(int id, bool pushCanonical)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var r = await _proxy.UnpublishAsync(item, pushCanonical, HttpContext.RequestAborted);
        return Flash(new HostingActionsService.ActionResult(r.Ok, r.Message), id);
    }

    /// <summary>Asks the provider whether the route still exists — it can have been removed by hand there.</summary>
    public async Task<IActionResult> OnPostCheckDomainAsync(int id)
    {
        var item = await _db.Instances.FindAsync(id);
        if (item is null) return RedirectToPage("Index");
        var s = await _proxy.StatusAsync(item, checkProvider: true, HttpContext.RequestAborted);
        var msg = s.RouteExists switch
        {
            true => $"Route für „{s.Domain}“ ist beim Proxy vorhanden.",
            false => $"Route für „{s.Domain}“ fehlt beim Proxy — bitte erneut veröffentlichen.",
            _ => s.RouteId is null ? "Kein Proxy-Routing (nur vermerkt) — nichts zu prüfen." : "Der Proxy konnte nicht befragt werden.",
        };
        return Flash(new HostingActionsService.ActionResult(s.RouteExists != false, msg), id);
    }

    /// <summary>Container logs for the Hosting tab, fetched on demand (a Docker call per page view would be
    /// waste). A GET handler taking <c>id</c>, so the page filter's scope check covers it like every POST.</summary>
    public async Task<IActionResult> OnGetLogsAsync(int id, int tail = 200)
    {
        var item = await _db.Instances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (item is null) return NotFound();
        var (ok, text) = await _hosting.LogsAsync(item, tail, HttpContext.RequestAborted);
        return Content(ok ? (text.Length == 0 ? "(keine Ausgabe)" : text) : "Fehler: " + text, "text/plain; charset=utf-8");
    }

    // Das frühere OnPostDelete ist absichtlich weg. Es löschte nur die Zeile — der Container lief
    // weiter, kannte seine Cloud noch und hinterließ Backup-Dateien ohne Datensatz. Vor allem aber
    // war es ein zweiter, ungefragter Löschweg neben dem, der die drei Ausgänge auseinanderhält.
    // Entfernen läuft ausschließlich über Instances/Delete.
    /// <summary>
    /// Puts given-up messages back in the queue. An operator who just fixed the mail server wants the
    /// backlog delivered, not a clean slate — so the attempt counter is reset and the worker picks
    /// them up on its next pass.
    /// </summary>
    public async Task<IActionResult> OnPostRetryMailAsync(int id, int? mailId)
    {
        var query = _db.SpooledMails.Where(m => m.InstanceId == id && m.Status == SpoolStatus.Failed);
        if (mailId is int one) query = query.Where(m => m.Id == one);

        var rows = await query.ToListAsync();
        foreach (var m in rows)
        {
            m.Status = SpoolStatus.Queued;
            m.Attempts = 0;
            m.NextAttemptAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();

        TempData["Flash"] = rows.Count == 0
            ? "Nichts erneut zu versuchen."
            : $"{rows.Count} Nachricht(en) zurück in die Warteschlange.";
        return RedirectToPage(new { id, tab = "mail" });
    }

}
