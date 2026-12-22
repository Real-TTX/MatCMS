using MatCMS.Shared.Web;
using MatCMS.Data;
using MatCMS.Plugin;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Services;

/// <summary>
/// "Braucht Aufmerksamkeit": what on this site needs a look — setup, maintenance mode, backups, mail delivery, unread
/// submissions, an update, the cloud sync, recent errors. ONE list for the dashboard card and its full page
/// (Admin/Attention), so the two cannot disagree. Each line says where it is dealt with and, where there is one, what
/// it comes down to (<see cref="Item.Detail"/>) and the newest error behind it (<see cref="Item.LastError"/>).
/// </summary>
public sealed class AttentionService
{
    private readonly AppDbContext _db;
    private readonly CloudState _cloud;
    private readonly BackupManager _backups;
    private readonly EmailService _mail;
    private readonly VersionService _version;
    private readonly Localizer _t;
    private readonly LinkGenerator _links;
    private readonly Plugins.PluginContributions _contributions;
    private readonly IServiceProvider _services;

    public AttentionService(AppDbContext db, CloudState cloud, BackupManager backups, EmailService mail, VersionService version,
        Localizer t, LinkGenerator links, Plugins.PluginContributions contributions, IServiceProvider services)
    {
        _db = db; _cloud = cloud; _backups = backups; _mail = mail; _version = version; _t = t; _links = links;
        _contributions = contributions; _services = services;
    }

    /// <param name="Level">err | warn | info.</param>
    /// <param name="Kind">What it is about (backupStale, errors, …) — the filter of the full page.</param>
    public sealed record Item(string Level, string Kind, string Icon, string Title, string Text, string Url, string? Detail = null, string? LastError = null);

    /// <summary>A scheduled backup that has not run for this long is worth a line.</summary>
    public static readonly TimeSpan StaleBackup = TimeSpan.FromDays(7);

    public async Task<List<Item>> BuildAsync(CancellationToken ct = default)
    {
        var settings = await _db.SiteSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        string? Get(string k) => settings.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        string Page(string page, object? values = null) => _links.GetPathByPage(page, values: values) ?? page;
        string Settings(string tab) => Page("/Admin/Settings/Index", new { tab });
        string D(string key, params object[] args) => args.Length == 0 ? _t["attention.detail." + key] : _t["attention.detail." + key, args];
        static string Local(DateTime utc) => utc.ToDisplayTime().ToString("dd.MM.yyyy HH:mm");

        var a = new List<Item>();
        // Worded through the localizer like every other string — the admin runs in German or English.
        void Add(string level, string icon, string key, string url, string? detail, string? lastError, params object[] args) =>
            a.Add(new(level, key, icon, _t["dashboard.attn." + key + ".title"],
                args.Length == 0 ? _t["dashboard.attn." + key] : _t["dashboard.attn." + key, args], url, detail, lastError));

        if (!SettingKeys.IsSetupDone(Get)) Add("info", "ti-compass", "setup", Page("/Admin/Setup/Index"), null, null);
        if (Get(SettingKeys.MaintenanceEnabled) == "1")
            Add("warn", "ti-barrier-block", "maintenance", Settings("maintenance"),
                string.Join(" · ", new[] { Get(SettingKeys.MaintenanceTitle) is { Length: > 0 } mt ? D("maintenanceTitle", mt) : null,
                    Get(SettingKeys.MaintenanceNote) is { Length: > 0 } mn ? D("maintenanceNote", mn.Trim()) : null }.Where(x => x is not null)) is { Length: > 0 } md ? md : null, null);
        // the admins' note is what the dashboard's line says (it shows the text, not the detail) — that is where the others read it
        if (Get(SettingKeys.MaintenanceEnabled) == "1" && Get(SettingKeys.MaintenanceNote) is { Length: > 0 } note)
            a[^1] = a[^1] with { Text = D("maintenanceNote", note.Trim()) };

        var cfg = await _backups.GetConfigAsync();
        var stored = _backups.ListStored();
        var last = stored.OrderByDescending(b => b.ModifiedUtc).FirstOrDefault();
        if (!cfg.Enabled && last is null) Add("warn", "ti-device-floppy", "backupNone", Page("/Admin/Backup/Index"), D("backupOff"), null);
        else if (last is not null && DateTime.UtcNow - last.ModifiedUtc > StaleBackup)
            Add("warn", "ti-device-floppy", "backupStale", Page("/Admin/Backup/Index"),
                D("lastBackup", Local(last.ModifiedUtc), last.Name) + (cfg.Enabled ? "" : " · " + D("backupOff")), null,
                (int)(DateTime.UtcNow - last.ModifiedUtc).TotalDays);

        if (!await _mail.IsConfiguredAsync()) Add("warn", "ti-mail", "mail", Settings("smtp"), D("mail"), null);

        var unread = await _db.FormSubmissions.CountAsync(s => !s.IsRead, ct);
        if (unread > 0)
        {
            var newest = await _db.FormSubmissions.AsNoTracking().Include(s => s.Form).Where(s => !s.IsRead)
                .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);
            Add("info", "ti-inbox", "unread", Page("/Admin/Forms/Inbox", new { filter = "unread" }),
                newest is null ? null : D("newestSubmission", newest.Form?.Name ?? "—", Local(newest.CreatedAt)), null, unread);
        }

        if (_cloud.Connected && _cloud.UpdateAvailable)
            Add("info", "ti-arrow-up-circle", "update", Settings("cloud"), D("updateViaCloud"), null, _cloud.LatestVersion ?? "", _version.Current);
        // Plugins with a newer version in the MatCMS Store — from what the site last heard (MatcmsStoreUpdates), never a remote call here.
        if (_services.GetService<MatcmsStoreClient>() is { } store && await store.UpdatesAsync(ct) is { Count: > 0 } updates)
        {
            var keys = updates.Keys.ToList();
            var names = await _db.Plugins.AsNoTracking().Where(p => keys.Contains(p.Key)).Select(p => p.Name).ToListAsync(ct);
            Add("info", "ti-download", "pluginUpdates", Page("/Admin/Plugins/Index"), string.Join(", ", names.OrderBy(n => n)), null, updates.Count);
        }
        if (_cloud.Connected && !string.IsNullOrWhiteSpace(_cloud.SyncError))
            a.Add(new("err", "syncError", "ti-cloud", _t["dashboard.attn.syncError.title"], _cloud.SyncError!, Settings("cloud"),
                D("sync", _cloud.LastSyncUtc is DateTime ls ? Local(ls) : "—", _cloud.AppliedRevision, _cloud.ConfigRevision)));
        else if (_cloud.OutOfSync)
            Add("info", "ti-cloud", "syncPending", Settings("cloud"), D("sync", _cloud.LastSyncUtc is DateTime ls2 ? Local(ls2) : "—", _cloud.AppliedRevision, _cloud.ConfigRevision), null);

        var from = DateTime.UtcNow.AddDays(-7);
        var errors = await _db.Logs.CountAsync(l => l.Level == "Error" && l.CreatedAt >= from, ct);
        if (errors > 0)
        {
            var e = await _db.Logs.AsNoTracking().Where(l => l.Level == "Error").OrderByDescending(l => l.Id).FirstAsync(ct);
            var today = await _db.Logs.CountAsync(l => l.Level == "Error" && l.CreatedAt >= DateTime.UtcNow.Date, ct);
            Add("warn", "ti-bug", "errors", Page("/Admin/Logs/Index", new { level = "Error" }), D("errorsToday", today),
                _t["attention.detail.lastError", Local(e.CreatedAt), (e.StatusCode is int sc ? sc + " " : "") + (string.IsNullOrEmpty(e.Path) ? "" : e.Path + " · ") + e.Message],
                errors);
        }

        foreach (var n in await _contributions.AttentionAsync(_services, ct))
            a.Add(new(n.Tone switch { UiTone.Error => "err", UiTone.Warning => "warn", _ => "info" }, "plugin", n.Icon, n.Title, n.Text, n.Url));

        return a.OrderBy(x => x.Level switch { "err" => 0, "warn" => 1, _ => 2 }).ToList();
    }
}
