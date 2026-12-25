using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
namespace MatCMS.Services;

/// <summary>
/// Applies the configuration a MatCMS.Cloud profile hands out: settings, users, components and
/// plugins. Pull-based — the cloud only ever tells us a revision changed, we decide when to fetch
/// and apply.
/// <para>Three rules hold across every payload, and they are the difference between a sync you can
/// trust and one that eats a customer's site:</para>
/// <list type="bullet">
/// <item><b>Users are add-only.</b> Never updated, never deleted — an operator must not be able to
/// lock themselves out of their own site through a cloud setting.</item>
/// <item><b>Nothing is deleted</b> that the profile no longer contains. Removing a plugin from a
/// profile stops future rollouts; it does not rip it out of running sites.</item>
/// <item><b>A section that is null is untouched.</b> "Profile doesn't sync this" and "profile syncs
/// an empty list" must never look the same.</item>
/// </list>
/// </summary>
public class CloudSyncService
{
    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<CloudSyncService> _log;
    private readonly IServiceProvider? _services;

    public CloudSyncService(AppDbContext db, IWebHostEnvironment env, ILogger<CloudSyncService> log, IServiceProvider? services = null)
    {
        _db = db;
        _env = env;
        _log = log;
        _services = services;
    }

    public sealed record SyncResult(bool Ok, int Revision, string? Error, List<string> Applied,
        List<SyncItemReport> Report);

    /// <summary>What this apply did, item by item. Collected while applying and reported to the cloud
    /// on the next heartbeat — the cloud derives nothing, it only keeps the record.</summary>
    private readonly List<SyncItemReport> _report = new();

    /// <summary>
    /// Set for the duration of a preview run. Every write in this class is guarded by it, so the
    /// preview and the real apply take the exact same decisions through the exact same code — the
    /// only difference is whether anything is persisted. Safe as instance state because the service
    /// is scoped and one run never overlaps another on the same <c>DbContext</c>.
    /// </summary>
    private bool _dryRun;

    private void Report(string kind, string id, string outcome, string? detail = null) =>
        _report.Add(new SyncItemReport { Kind = kind, Id = id, Outcome = outcome, Detail = detail });

    /// <summary>Names the payloads carry in the seed mark. Stable strings, not enum numbers — the
    /// mark outlives builds.</summary>
    private const string PayloadSettings = "settings";
    private const string PayloadUsers = "users";
    private const string PayloadComponents = "components";
    private const string PayloadTemplates = "templates";
    private const string PayloadMailTemplates = "mailtemplates";

    /// <summary>
    /// Report kind for "make this the live design". Deliberately NOT "template": rolling a theme out
    /// and switching the site to it are two separate decisions, and while they shared a kind they
    /// also shared a <c>kind:id</c> key — so unticking the activation in a preview could not stop it,
    /// because the rollout row of the same template re-selected it.
    /// </summary>
    private const string PayloadActivate = "activate";
    private const string PayloadPlugins = "plugins";

    /// <summary>What to do with one payload this time round.</summary>
    /// <param name="Run">False = skip it entirely (a "once" payload already seeded here).</param>
    /// <param name="Overwrite">Make existing items match the profile, instead of only adding.</param>
    /// <param name="Seed">Record the payload as seeded once it has been applied without error.</param>
    private readonly record struct PayloadPlan(bool Run, bool Overwrite, bool Seed);

    /// <summary>
    /// Turns a profile's mode for one payload into a decision. "once" is the interesting one: the
    /// FIRST apply is a full rollout — seeding a site with half a configuration because something
    /// happened to exist there already would be useless — and every apply after it does nothing at
    /// all. Anything unrecognised is read as "add": a mode this build does not know must not be
    /// allowed to overwrite a live site.
    /// </summary>
    private static PayloadPlan Plan(string payload, string? mode, HashSet<string> seeded) =>
        (mode ?? "").Trim().ToLowerInvariant() switch
        {
            "once" => seeded.Contains(payload) ? new(false, false, false) : new(true, true, true),
            "keep" => new(true, true, false),
            _ => new(true, false, false)
        };

    /// <summary>Lists everything a skipped "once" payload would have contained. The cloud asked what
    /// happened — "nothing, and here is exactly what that covers" is an answer, silence is not.</summary>
    private void ReportSkippedOnce(string kind, IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            Report(kind, id.Trim(), "skipped-once", "Einmalige Übernahme ist bereits erfolgt.");
        }
    }

    /// <summary>
    /// Applies a whole configuration. <paramref name="fetchPlugin"/> downloads one plugin bundle by
    /// key — passed in so this class stays free of HTTP and can be reasoned about (and tested)
    /// without a cloud.
    /// </summary>
    public Task<SyncResult> ApplyAsync(
        InstanceConfig config, Func<string, CancellationToken, Task<byte[]?>> fetchPlugin,
        CancellationToken ct = default) => RunAsync(config, fetchPlugin, dryRun: false, ct);

    /// <summary>
    /// Works out what an apply WOULD do, without touching anything. Runs the exact same code with
    /// every write suppressed — a separate "what would change" implementation would drift from the
    /// real one, and a preview that lies is worse than no preview.
    /// <para>Plugin bundles are not downloaded here: the decision only needs the installed version
    /// against the offered one, and a preview must not pull megabytes.</para>
    /// </summary>
    public Task<SyncResult> PreviewAsync(InstanceConfig config, CancellationToken ct = default) =>
        RunAsync(config, (_, _) => Task.FromResult<byte[]?>(null), dryRun: true, ct);

    /// <summary>
    /// Applies a configuration that has already been narrowed down to the items an operator picked
    /// out of a preview. Same code as a full apply, with two deliberate differences:
    /// <list type="bullet">
    /// <item>The applied revision is <b>not</b> advanced. Only part of the profile arrived, so
    /// claiming to be on that revision would stop the rest from ever being pulled — the instance
    /// stays "abweichend" and the next heartbeat brings the remainder, which is the honest state.</item>
    /// <item>Nothing is marked as seeded. A "once" payload that was applied in part must not be
    /// frozen; the items left out would never arrive.</item>
    /// </list>
    /// </summary>
    public Task<SyncResult> ApplySelectionAsync(
        InstanceConfig config, Func<string, CancellationToken, Task<byte[]?>> fetchPlugin,
        CancellationToken ct = default) => RunAsync(config, fetchPlugin, dryRun: false, ct, partial: true);

    private async Task<SyncResult> RunAsync(
        InstanceConfig config, Func<string, CancellationToken, Task<byte[]?>> fetchPlugin,
        bool dryRun, CancellationToken ct, bool partial = false)
    {
        var applied = new List<string>();
        _report.Clear();
        _dryRun = dryRun;
        try
        {
            var seeded = await LoadSeededAsync(config.ProfileId, ct);

            // Marked the moment a payload has gone through, NOT at the end of the run. Deferring it
            // meant a later payload throwing (a plugin bundle that will not download, say) discarded
            // the marks of the payloads that had already succeeded — so the next attempt ran their
            // FIRST-apply path again and a "once" payload overwrote the site's own values, every 60 s,
            // for as long as the failure lasted.
            async Task MarkSeededAsync(string payload)
            {
                // "partial" too: a payload applied only in part must not be frozen — the items
                // left out of the selection would then never arrive.
                if (_dryRun || partial) return;
                seeded.Add(payload);
                await SetSeededAsync(config.ProfileId, seeded, ct);
            }

            if (config.Settings is not null)
            {
                var plan = Plan(PayloadSettings, config.SettingsMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplySettingsAsync(config.Settings, plan.Overwrite, ct)} Einstellungen");
                    if (plan.Seed) await MarkSeededAsync(PayloadSettings);
                }
                else ReportSkippedOnce("setting", config.Settings.Keys);
            }

            // How this site sends mail is not one of the free settings and does not follow their
            // mode: it is a decision about delivery, and applying it late or partially would mean
            // notifications going out the old way without anybody saying so.
            //
            // Unlike every other payload this one IS reset when the profile stops deciding — the
            // config then says "smtp" and the site sends for itself again. That looks like a
            // violation of "nothing is removed because the profile no longer lists it", and it is
            // the deliberate exception: a site left pointing at a relay that no longer accepts it
            // would fail every mail with a message only the cloud can explain, whereas falling back
            // to its own SMTP leaves it in a state its own operator can see and fix. Both stop mail
            // if nothing is configured; only one of them says so on the site itself.
            {
                var transport = string.Equals(config.MailTransport, "cloud", StringComparison.OrdinalIgnoreCase)
                    ? "cloud" : "smtp";
                var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.MailTransport, ct);
                if (row is null)
                {
                    if (!_dryRun) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.MailTransport, Value = transport });
                    Report("setting", SettingKeys.MailTransport, "installed", transport);
                }
                else if (row.Value != transport)
                {
                    if (!_dryRun) row.Value = transport;
                    Report("setting", SettingKeys.MailTransport, "updated", transport);
                }
                await SaveAsync(ct);
            }

            // AI transport, same shape and same "reset when the profile stops deciding" exception as
            // mail: "cloud" = relay model calls through the cloud, otherwise "off" (no AI). The provider
            // credential is never rolled out — only this flag.
            {
                var ai = string.Equals(config.AiTransport, "cloud", StringComparison.OrdinalIgnoreCase)
                    ? "cloud" : "off";
                var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.AiTransport, ct);
                if (row is null)
                {
                    if (!_dryRun) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AiTransport, Value = ai });
                    Report("setting", SettingKeys.AiTransport, "installed", ai);
                }
                else if (row.Value != ai)
                {
                    if (!_dryRun) row.Value = ai;
                    Report("setting", SettingKeys.AiTransport, "updated", ai);
                }
                await SaveAsync(ct);
            }

            // Global AI instruction: an always-on context prepended to every AI prompt on this site.
            // Rides with the AI group and resets when the profile stops deciding, exactly like the
            // transport flag above — empty when none, so a cleared instruction actually clears.
            {
                var instr = (config.AiInstruction ?? "").Trim();
                var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.AiInstruction, ct);
                if (row is null)
                {
                    if (instr.Length > 0)
                    {
                        if (!_dryRun) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AiInstruction, Value = instr });
                        Report("setting", SettingKeys.AiInstruction, "installed", instr);
                    }
                }
                else if (row.Value != instr)
                {
                    if (!_dryRun) row.Value = instr;
                    Report("setting", SettingKeys.AiInstruction, "updated", instr);
                }
                await SaveAsync(ct);
            }

            // Per-action AI guidance (JSON map purpose→text). Same ride-with-the-AI-group + reset-when-
            // cleared pattern as the global instruction above.
            {
                var guides = (config.AiActionGuidesJson ?? "").Trim();
                var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.AiActionGuides, ct);
                if (row is null)
                {
                    if (guides.Length > 0)
                    {
                        if (!_dryRun) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AiActionGuides, Value = guides });
                        Report("setting", SettingKeys.AiActionGuides, "installed", guides);
                    }
                }
                else if (row.Value != guides)
                {
                    if (!_dryRun) row.Value = guides;
                    Report("setting", SettingKeys.AiActionGuides, "updated", guides);
                }
                await SaveAsync(ct);
            }

            if (config.Users is not null)
            {
                var plan = Plan(PayloadUsers, config.UsersMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplyUsersAsync(config.Users, ct)} Benutzer");
                    if (plan.Seed) await MarkSeededAsync(PayloadUsers);
                }
                else ReportSkippedOnce("user", config.Users.Select(u => u.Username));
            }

            // Opt-in: shed the built-in default admin once the site has its own. Runs regardless of the
            // user rollout (a real admin may already exist), but only ever removes under two guards.
            if (config.RemoveDefaultAdmin)
                await RemoveDefaultAdminAsync(ct);

            if (config.Components is not null)
            {
                var plan = Plan(PayloadComponents, config.ComponentsMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplyComponentsAsync(config.Components, plan.Overwrite, ct)} Komponenten");
                    if (plan.Seed) await MarkSeededAsync(PayloadComponents);
                }
                else ReportSkippedOnce("component", config.Components.Select(c => c.Type));
            }

            if (config.Templates is not null)
            {
                var plan = Plan(PayloadTemplates, config.TemplatesMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplyTemplatesAsync(config.Templates, plan.Overwrite, config.ActivateTemplate, ct)} Templates");
                    if (plan.Seed) await MarkSeededAsync(PayloadTemplates);
                }
                else ReportSkippedOnce("template", config.Templates.Select(t => t.Name));
            }

            if (config.MailTemplates is not null)
            {
                var plan = Plan(PayloadMailTemplates, config.MailTemplatesMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplyMailTemplatesAsync(config.MailTemplates, plan.Overwrite, ct)} Mail-Vorlagen");
                    if (plan.Seed) await MarkSeededAsync(PayloadMailTemplates);
                }
                else ReportSkippedOnce("mailtemplate", config.MailTemplates.Select(m => m.Key));
            }

            if (config.Plugins is not null)
            {
                var plan = Plan(PayloadPlugins, config.PluginsMode, seeded);
                if (plan.Run)
                {
                    applied.Add($"{await ApplyPluginsAsync(config.Plugins, plan.Overwrite, fetchPlugin, ct)} Plugins");
                    if (plan.Seed) await MarkSeededAsync(PayloadPlugins);
                }
                else ReportSkippedOnce("plugin", config.Plugins.Select(p => p.Key));
            }

            // After the plugins, so a native plugin that arrived in this same run starts with the permission it needs.
            if (await ApplyNativePluginsAsync(config.NativePlugins, ct) is true) applied.Add("Native Plugins");
            if (await ApplyMatcmsStoreAsync(config.MatcmsStore, ct) is true) applied.Add("MatCMS Store");
            if (await ApplySiteMcpAsync(config.SiteMcp, ct) is true) applied.Add("MCP-Server");
            if (config.SiteApiKeys is not null && await ApplySiteApiKeysAsync(config.SiteApiKeys, ct) is > 0 and var keys) applied.Add($"{keys} API-Schlüssel");

            if (dryRun)
            {
                // Nothing was written, so there is no state to record — and the change tracker is
                // cleared because a preview must not leave modified entities behind for whatever
                // saves next on this scoped DbContext.
                _db.ChangeTracker.Clear();
                return new(true, config.Revision, null, applied, _report);
            }

            if (partial)
            {
                // Report and run stamp yes (the cloud must see what happened), applied revision no:
                // only a subset arrived, so the instance is genuinely still out of sync.
                //
                // The stored ERROR is cleared even so. It travels on the same heartbeat as the fresh
                // run stamp, and the cloud files a run under the error it reads there — so leaving an
                // older failure in place would record this successful partial apply as failed, and
                // flip the instance's own badge back to "Sync fehlgeschlagen" a minute later.
                await SetStateAsync(await AppliedRevisionAsync(ct), null, ct);
                await SetReportAsync(ct);
                _log.LogInformation("Selected items of revision {Revision} applied: {Applied}",
                    config.Revision, string.Join(", ", applied));
                return new(true, config.Revision, null, applied, _report);
            }

            await SetStateAsync(config.Revision, null, ct);
            _log.LogInformation("Cloud configuration revision {Revision} applied: {Applied}",
                config.Revision, string.Join(", ", applied));
            await SetReportAsync(ct);
            return new(true, config.Revision, null, applied, _report);
        }
        catch (Exception ex)
        {
            var message = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            if (dryRun)
            {
                _db.ChangeTracker.Clear();
                _log.LogInformation(ex, "Previewing the cloud configuration failed");
                return new(false, config.Revision, message, applied, _report);
            }

            // Keep the previously applied revision: a failed apply must not look like a successful
            // one, and the cloud shows the error verbatim.
            await SetStateAsync(await AppliedRevisionAsync(ct), message, ct);
            _log.LogWarning(ex, "Applying cloud configuration failed");
            await SetReportAsync(ct);
            return new(false, config.Revision, message, applied, _report);
        }
        finally
        {
            _dryRun = false;
        }
    }

    // --- Settings -----------------------------------------------------------

    /// <summary>Whether the site still has the footer that was made from its name, and the profile has one to put in its place. This happens once: the mark goes with it.</summary>
    private async Task<bool> TakesStartFooterAsync(SiteSetting row, string? value, CancellationToken ct)
    {
        if (row.Key != SettingKeys.FooterText || string.IsNullOrWhiteSpace(value)) return false;
        var offered = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.SeedOffered, ct);
        if (offered is null || !DbSeeder.IsStartFooter(row.Value, offered.Value)) return false;
        if (!_dryRun) offered.Value = DbSeeder.WithoutStartFooter(offered.Value);
        return true;
    }

    private async Task<int> ApplySettingsAsync(
        Dictionary<string, string?> settings, bool overwrite, CancellationToken ct)
    {
        // Guard: the cloud link keys live in the same table. Letting a profile push those would let
        // one instance's configuration hijack another's cloud connection.
        var count = 0;
        foreach (var (key, value) in settings)
        {
            if (string.IsNullOrWhiteSpace(key) || SettingKeys.IsProtected(key)) continue;

            var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null)
            {
                if (!_dryRun) _db.SiteSettings.Add(new SiteSetting { Key = key, Value = value ?? "" });
                Report("setting", key, "installed");
                count++;
            }
            else if (overwrite || string.IsNullOrEmpty(row.Value) || await TakesStartFooterAsync(row, value, ct))
            {
                // Only a real change counts — re-sending an identical value is not an update, and
                // reporting it as one would make every revision look like it touched the whole site.
                if (row.Value != (value ?? "")) { Report("setting", key, "updated"); count++; }
                else Report("setting", key, "skipped-exists", "Wert ist bereits gesetzt");
                if (!_dryRun) row.Value = value ?? "";
            }
            else
            {
                Report("setting", key, "skipped-exists", "Eigener Wert bleibt erhalten");
            }
        }

        await SaveAsync(ct);
        return count;
    }

    // --- Users --------------------------------------------------------------

    /// <summary>Add-only by design: an existing account is left exactly as it is, including its
    /// password. The cloud can hand out new logins, never take one over.</summary>
    private async Task<int> ApplyUsersAsync(List<ConfigUser> users, CancellationToken ct)
    {
        var count = 0;
        foreach (var u in users)
        {
            var name = (u.Username ?? "").Trim();
            if (name.Length == 0 || string.IsNullOrWhiteSpace(u.PasswordHash)) continue;

            if (await _db.Users.AnyAsync(x => x.Username == name, ct))
            {
                Report("user", name, "skipped-exists");
                continue;
            }

            if (!_dryRun)
            {
                _db.Users.Add(new User
                {
                    Username = name,
                    Email = u.Email,
                    DisplayName = u.DisplayName,
                    PasswordHash = u.PasswordHash,
                    Role = string.IsNullOrWhiteSpace(u.Role) ? "Admin" : u.Role
                });
            }
            Report("user", name, "installed");
            count++;
        }

        await SaveAsync(ct);
        return count;
    }

    /// <summary>Opt-in cleanup of the built-in default <c>admin</c>/<c>admin</c> login. Removes it ONLY
    /// when both guards hold, otherwise it does nothing and says why:
    /// <list type="number">
    /// <item>the account "admin" still carries the DEFAULT password (untouched) — a real admin who set
    ///   their own password, even under the name "admin", is never removed; and</item>
    /// <item>at least one OTHER Admin account remains afterwards — so this can never lock a site out,
    ///   the same invariant that makes the whole user sync add-only.</item>
    /// </list>
    /// Idempotent: once the default is gone (or was never the default), later applies are no-ops.</summary>
    /// <summary>
    /// The cloud operator's decision about compiled plugins (<see cref="InstanceConfig.NativePlugins"/>). The ONE outside path
    /// that may write <see cref="SettingKeys.AllowNativePlugins"/> — the free settings rows, content ops and restores still refuse
    /// it, so a package can never bring both the code and the permission. A change reloads the native plugins at once (off must
    /// mean off; on, the enabled ones start). Returns true when something changed (or would, in a preview).
    /// </summary>
    private async Task<bool> ApplyNativePluginsAsync(string? wanted, CancellationToken ct)
    {
        var policy = NativePluginsPolicy.Normalize(wanted);
        if (policy.Length == 0) return false;
        var value = policy == NativePluginsPolicy.Allow ? "1" : "0";
        var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.AllowNativePlugins, ct);
        var now = row?.Value is "1" or "true";
        if (now == (value == "1"))
        {
            Report("setting", SettingKeys.AllowNativePlugins, "skipped-exists", "Wert ist bereits gesetzt");
            return false;
        }
        Report("setting", SettingKeys.AllowNativePlugins, row is null ? "installed" : "updated", policy == NativePluginsPolicy.Allow ? "erlaubt" : "verboten");
        if (_dryRun) return true;
        if (row is null) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AllowNativePlugins, Value = value });
        else row.Value = value;
        await SaveAsync(ct);
        if (_services?.GetService<PluginRunner>() is { } runner)
            foreach (var id in await _db.Plugins.AsNoTracking().Where(p => p.Kind == PluginKind.Native).Select(p => p.Id).ToListAsync(ct))
                await runner.ReloadAsync(id);
        return true;
    }

    /// <summary>
    /// The cloud operator's word about installing from the MatCMS Store (<see cref="InstanceConfig.MatcmsStore"/>): the ONE path that writes
    /// <see cref="SettingKeys.MatcmsStoreCloud"/>. "allow" = "1", "deny" = "0", no word = untouched (and a value never written means "not
    /// allowed" while a cloud is connected). Returns true when something changed (or would, in a preview).
    /// </summary>
    private async Task<bool> ApplyMatcmsStoreAsync(string? wanted, CancellationToken ct)
    {
        var policy = NativePluginsPolicy.Normalize(wanted);
        if (policy.Length == 0) return false;
        var value = policy == NativePluginsPolicy.Allow ? "1" : "0";
        var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.MatcmsStoreCloud, ct);
        if ((row?.Value ?? "0") == value && row is not null)
        {
            Report("setting", SettingKeys.MatcmsStoreCloud, "skipped-exists", "Wert ist bereits gesetzt");
            return false;
        }
        Report("setting", SettingKeys.MatcmsStoreCloud, row is null ? "installed" : "updated", policy == NativePluginsPolicy.Allow ? "erlaubt" : "verboten");
        if (_dryRun) return true;
        if (row is null) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.MatcmsStoreCloud, Value = value });
        else row.Value = value;
        await SaveAsync(ct);
        return true;
    }

    /// <summary>
    /// The cloud operator's word about the site's MCP server (<see cref="InstanceConfig.SiteMcp"/>): the ONE outside path that writes
    /// <see cref="SettingKeys.McpEnabled"/> — free rows, content ops and restores still refuse it. "allow" = on, "deny" = off, no word = untouched.
    /// The middleware reads the setting on every request, so nothing needs reloading. Returns true when something changed (or would).
    /// </summary>
    private async Task<bool> ApplySiteMcpAsync(string? wanted, CancellationToken ct)
    {
        var policy = NativePluginsPolicy.Normalize(wanted);
        if (policy.Length == 0) return false;
        var value = policy == NativePluginsPolicy.Allow ? "1" : "0";
        var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.McpEnabled, ct);
        if ((row?.Value == "1") == (value == "1") && (row is not null || value == "0"))
        {
            Report("setting", SettingKeys.McpEnabled, "skipped-exists", "Wert ist bereits gesetzt");
            return false;
        }
        Report("setting", SettingKeys.McpEnabled, row is null ? "installed" : "updated", policy == NativePluginsPolicy.Allow ? "eingeschaltet" : "ausgeschaltet");
        if (_dryRun) return true;
        if (row is null) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.McpEnabled, Value = value });
        else row.Value = value;
        await SaveAsync(ct);
        return true;
    }

    /// <summary>
    /// The site API keys the cloud made for this site (<see cref="InstanceConfig.SiteApiKeys"/>, hash + rights only). Matched by the cloud's id:
    /// a missing one is added, a listed one gets the cloud's name, rights and expiry, a cloud key that is no longer listed is revoked. A key the
    /// admin revoked HERE stays revoked (the cloud's list never revives it), and the site's own keys (<see cref="SiteApiKey.CloudKeyId"/> null)
    /// are never touched. Returns how many keys changed.
    /// </summary>
    private async Task<int> ApplySiteApiKeysAsync(List<ConfigSiteApiKey> keys, CancellationToken ct)
    {
        var have = await _db.SiteApiKeys.Where(k => k.CloudKeyId != null).ToListAsync(ct);
        var changed = 0;
        var listed = new HashSet<int>();
        foreach (var k in keys)
        {
            var name = (k.Name ?? "").Trim() is { Length: > 0 } n ? (n.Length > 80 ? n[..80] : n) : "Cloud-Schlüssel";
            var hash = (k.Hash ?? "").Trim().ToLowerInvariant();
            if (k.CloudId <= 0 || !SiteKeyRights.IsHash(hash) || !listed.Add(k.CloudId))
            {
                Report("apikey", name, "failed", "ungültiger Schlüssel aus der Cloud");
                continue;
            }
            var rights = SiteKeyRights.Clean((k.Rights ?? "").Split(','));
            var prefix = (k.Prefix ?? "").Trim() is { Length: > 0 } p ? (p.Length > 12 ? p[..12] : p) : "msk_";
            var row = have.FirstOrDefault(x => x.CloudKeyId == k.CloudId);
            if (row is null)
            {
                // A hash the table already holds is the same key (a second delivery after a lost report, or a copy): never a second row.
                if (await _db.SiteApiKeys.AnyAsync(x => x.Hash == hash, ct)) { Report("apikey", name, "skipped-exists"); continue; }
                Report("apikey", name, "installed", rights);
                changed++;
                if (_dryRun) continue;
                _db.SiteApiKeys.Add(new SiteApiKey { Name = name, Prefix = prefix, Hash = hash, Rights = rights, ExpiresAt = k.ExpiresAt, CloudKeyId = k.CloudId });
                continue;
            }
            if (row.Hash != hash)
            {
                // The cloud never changes a key's secret under the same id — a different hash is a fault, not a new key to accept.
                Report("apikey", name, "failed", "Schlüssel passt nicht zur Cloud-Kennung");
                continue;
            }
            if (row.Name == name && row.Rights == rights && row.ExpiresAt == k.ExpiresAt) { Report("apikey", name, "skipped-exists"); continue; }
            Report("apikey", name, "updated", rights);
            changed++;
            if (_dryRun) continue;
            row.Name = name; row.Rights = rights; row.ExpiresAt = k.ExpiresAt;
        }
        foreach (var gone in have.Where(x => x.CloudKeyId is int id && !listed.Contains(id) && x.RevokedAt is null))
        {
            Report("apikey", gone.Name, "updated", "widerrufen");
            changed++;
            if (!_dryRun) gone.RevokedAt = DateTime.UtcNow;
        }
        if (changed > 0 && !_dryRun) await SaveAsync(ct);
        return changed;
    }

    private async Task RemoveDefaultAdminAsync(CancellationToken ct)
    {
        var admin = await _db.Users.FirstOrDefaultAsync(u => u.Username == "admin", ct);
        if (admin is null) return; // already removed, or this site never had it

        // Still the seeded default password? If the operator changed it, leave the account alone.
        var check = new PasswordHasher<User>().VerifyHashedPassword(admin, admin.PasswordHash, "admin");
        if (check is not (PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded))
        {
            Report("user", "admin", "skipped-changed");
            return;
        }

        // Never leave the site without an admin.
        var otherAdmins = await _db.Users.CountAsync(u => u.Role == "Admin" && u.Username != "admin", ct);
        if (otherAdmins == 0)
        {
            Report("user", "admin", "skipped-noalt");
            return;
        }

        if (!_dryRun)
        {
            _db.Users.Remove(admin);
            await SaveAsync(ct);
        }
        Report("user", "admin", "removed");
    }

    // --- Components ---------------------------------------------------------

    /// <summary>
    /// Applies rolled-out mail wording. The KEY is the identity — it is what the code asks for when
    /// it sends, so a same-key rollout has to replace the wording rather than add a second row.
    /// <para>A key this build does not know is stored anyway. Which mails a site can send is decided
    /// by its own code, so an unknown key is simply never used; refusing it instead would break
    /// rollout the moment the cloud and an instance differ by one release, which is the normal state
    /// of a fleet.</para>
    /// </summary>
    private async Task<int> ApplyMailTemplatesAsync(
        List<ConfigMailTemplate> mails, bool overwrite, CancellationToken ct)
    {
        var count = 0;
        foreach (var m in mails)
        {
            var key = (m.Key ?? "").Trim();
            if (key.Length == 0) continue;

            var row = await _db.MailTemplates.FirstOrDefaultAsync(x => x.Key == key, ct);
            if (row is null)
            {
                if (!_dryRun)
                {
                    _db.MailTemplates.Add(new MailTemplate
                    {
                        Key = key,
                        Name = m.Name,
                        Description = m.Description,
                        Subject = m.Subject,
                        Body = m.Body,
                        Enabled = m.Enabled,
                        IsHtml = m.IsHtml,
                    });
                }
                Report("mailtemplate", key, "installed");
                count++;
            }
            else if (overwrite)
            {
                if (!_dryRun)
                {
                    row.Name = m.Name;
                    row.Description = m.Description;
                    row.Subject = m.Subject;
                    row.Body = m.Body;
                    row.Enabled = m.Enabled;
                    row.IsHtml = m.IsHtml;
                    row.UpdatedAt = DateTime.UtcNow;
                }
                Report("mailtemplate", key, "updated");
                count++;
            }
            else
            {
                Report("mailtemplate", key, "skipped-exists", "Eigener Text bleibt erhalten");
            }
        }

        await SaveAsync(ct);
        return count;
    }

    private async Task<int> ApplyComponentsAsync(
        List<ConfigComponent> components, bool overwrite, CancellationToken ct)
    {
        var count = 0;
        foreach (var c in components)
        {
            var type = (c.Type ?? "").Trim().ToLowerInvariant();
            if (type.Length == 0) continue;

            var row = await _db.Components.FirstOrDefaultAsync(x => x.Type == type, ct);
            if (row is null)
            {
                if (!_dryRun)
                {
                    _db.Components.Add(new Component
                    {
                        Type = type,
                        Name = c.Name,
                        Description = c.Description,
                        Icon = c.Icon,
                        FieldsJson = string.IsNullOrWhiteSpace(c.FieldsJson) ? "[]" : c.FieldsJson,
                        TemplateHtml = c.TemplateHtml
                    });
                }
                Report("component", type, "installed");
                count++;
            }
            else if (overwrite)
            {
                if (!_dryRun)
                {
                    row.Name = c.Name;
                    row.Description = c.Description;
                    row.Icon = c.Icon;
                    row.FieldsJson = string.IsNullOrWhiteSpace(c.FieldsJson) ? "[]" : c.FieldsJson;
                    row.TemplateHtml = c.TemplateHtml;
                }
                Report("component", type, "updated");
                count++;
            }
            else
            {
                Report("component", type, "skipped-exists");
            }
        }

        await SaveAsync(ct);
        return count;
    }

    // --- Templates ----------------------------------------------------------

    /// <summary>
    /// Rolls out themes by <c>Name</c>. Two deliberate restraints:
    /// <list type="bullet">
    /// <item>The <b>active</b> template is only switched when the profile explicitly names one
    /// (<paramref name="activate"/>). Changing which design a live customer site runs must be a
    /// decision, not a side effect of a config sync.</item>
    /// <item><c>ParamValuesJson</c> — the values a site's own admin tuned on the published template
    /// parameters — is only taken over when the template is NEW here. Overwriting it would throw
    /// away per-site customisation on every revision bump.</item>
    /// </list>
    /// </summary>
    private async Task<int> ApplyTemplatesAsync(
        List<ConfigTemplate> templates, bool overwrite, string? activate, CancellationToken ct)
    {
        var count = 0;
        // Names this run puts on the instance. Needed for the activation check below: during a
        // preview nothing is written yet, so a template that WOULD be installed here must not be
        // reported as "missing" a few lines later.
        var rolledOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in templates)
        {
            var name = (t.Name ?? "").Trim();
            if (name.Length == 0) continue;

            var row = await _db.Templates.FirstOrDefaultAsync(x => x.Name == name, ct);
            var isNew = row is null;
            if (!isNew && !overwrite)
            {
                Report("template", name, "skipped-exists");
                continue;
            }

            if (!_dryRun)
            {
                if (row is null)
                {
                    row = new Template { Name = name };
                    _db.Templates.Add(row);
                }

                row.AccentColor = t.AccentColor;
                row.SecondaryColor = t.SecondaryColor;
                row.HeadingFont = t.HeadingFont;
                row.BodyFont = t.BodyFont;
                row.ButtonStyle = t.ButtonStyle;
                row.HeadingColor = t.HeadingColor;
                row.TextColor = t.TextColor;
                row.BackgroundColor = t.BackgroundColor;
                row.AltBackground = t.AltBackground;
                row.ContainerWidth = t.ContainerWidth;
                row.ButtonRadius = t.ButtonRadius;
                row.HeaderBackground = t.HeaderBackground;
                row.HeaderTextColor = t.HeaderTextColor;
                row.HeaderPadding = t.HeaderPadding;
                row.CustomCss = t.CustomCss;
                row.CustomJs = t.CustomJs;
                row.LayoutHtml = t.LayoutHtml;
                row.MenuMapJson = string.IsNullOrWhiteSpace(t.MenuMapJson) ? "{}" : t.MenuMapJson;
                row.ParametersJson = string.IsNullOrWhiteSpace(t.ParametersJson) ? "[]" : t.ParametersJson;
                row.SchemaVersion = t.SchemaVersion <= 0 ? 1 : t.SchemaVersion;
                row.PartsJson = string.IsNullOrWhiteSpace(t.PartsJson) ? "{}" : t.PartsJson;
                if (isNew)
                    row.ParamValuesJson = string.IsNullOrWhiteSpace(t.ParamValuesJson) ? "{}" : t.ParamValuesJson;
            }

            rolledOut.Add(name);
            Report("template", name, isNew ? "installed" : "updated");
            count++;
        }

        await SaveAsync(ct);

        // Activation is a separate step: exactly one template is active, so this both sets the named
        // one and clears the rest. An unknown name is reported rather than leaving the site with no
        // active design at all.
        var wanted = (activate ?? "").Trim();
        if (wanted.Length > 0)
        {
            var target = await _db.Templates.FirstOrDefaultAsync(x => x.Name == wanted, ct);
            if (target is null && !rolledOut.Contains(wanted))
                Report(PayloadActivate, wanted, "failed", "Soll aktiviert werden, ist hier aber nicht vorhanden.");
            else if (target is null)
            {
                // Preview only: it arrives with this very rollout, so activation would succeed.
                Report(PayloadActivate, wanted, "updated", "Als aktives Design gesetzt");
            }
            else if (!target.IsActive)
            {
                if (!_dryRun)
                {
                    foreach (var other in await _db.Templates.Where(x => x.IsActive).ToListAsync(ct))
                        other.IsActive = false;
                    target.IsActive = true;
                    await SaveAsync(ct);
                }
                Report(PayloadActivate, wanted, "updated", "Als aktives Design gesetzt");
            }
        }

        return count;
    }

    // --- Plugins ------------------------------------------------------------

    /// <summary>
    /// Downloads and imports a bundle only when the installed version differs — a profile with a
    /// dozen plugins otherwise re-imports everything on every revision bump.
    /// <para>A plugin NEW to the instance arrives DISABLED (<c>PluginPackager.ImportAsync</c>'s own rule): plugin code runs server-side, so it
    /// takes a human on the instance to switch it on. An UPDATE keeps the on/off the site had — the operator rolled the new version out
    /// on purpose, and a rollout that switches every site's plugin off is an outage, not caution.</para>
    /// </summary>
    private async Task<int> ApplyPluginsAsync(
        List<ConfigPlugin> plugins, bool overwrite,
        Func<string, CancellationToken, Task<byte[]?>> fetchPlugin, CancellationToken ct)
    {
        var count = 0;
        foreach (var p in plugins)
        {
            var key = (p.Key ?? "").Trim();
            if (key.Length == 0) continue;

            var installed = await _db.Plugins.FirstOrDefaultAsync(x => x.Key == key, ct);
            if (installed is not null)
            {
                if (!overwrite)
                {
                    Report("plugin", key, "skipped-exists", $"Version {installed.Version}");
                    continue;
                }
                if (string.Equals(installed.Version ?? "", p.Version ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    Report("plugin", key, "skipped-exists", $"Version {installed.Version} bereits installiert");
                    continue; // same version — nothing to do
                }
            }

            if (_dryRun)
            {
                // No download in a preview: the decision above already needed nothing but the two
                // version strings, and pulling megabytes to answer "what would change" is not on.
                Report("plugin", key, installed is null ? "installed" : "updated",
                    installed is null ? $"Version {p.Version}" : $"Version {installed.Version} → {p.Version}");
                count++;
                continue;
            }

            var bundle = await fetchPlugin(key, ct);
            if (bundle is null || bundle.Length == 0)
            {
                // Reported BEFORE the throw: the apply aborts here, and the report is what tells the
                // cloud which plugin broke it — the error message alone would only say that one did.
                Report("plugin", key, "failed", "Paket konnte nicht geladen werden.");
                throw new InvalidOperationException($"Plugin-Paket '{key}' konnte nicht geladen werden.");
            }

            // A plugin the cloud took over from the MatCMS Store carries the store's signature: the rollout checks it exactly like a store install,
            // against the keys in THIS image — neither the cloud nor anything on the way can hand over other bytes under the store's name.
            if (MatcmsStoreClient.CheckSignedPackage(bundle, key, p.Origin, p.Signature, p.SignatureKeyId) is { } refused)
            {
                Report("plugin", key, "failed", refused);
                throw new InvalidOperationException($"Plugin '{key}': {refused}");
            }

            using var ms = new MemoryStream(bundle);
            var (plugin, updated, error) = await PluginPackager.ImportAsync(ms, _env, _db, keepStateOnUpdate: true);
            if (plugin is null)
            {
                Report("plugin", key, "failed", error ?? "Import fehlgeschlagen.");
                throw new InvalidOperationException($"Plugin '{key}': {error ?? "Import fehlgeschlagen."}");
            }
            Report("plugin", key, updated ? "updated" : "installed", $"Version {plugin.Version}");
            // The running plugin is still the OLD version until it is loaded again — without this an update took effect only at the next
            // restart (Shop 2.2 reported "applied" on two live sites and kept serving 2.1). Right after its import, so a later plugin that
            // breaks the run does not leave this one half-applied. A new plugin is off, so this only clears what the registry had.
            if (_services?.GetService<PluginRunner>() is { } runner) await runner.ReloadAsync(plugin.Id);
            count++;
        }

        return count;
    }

    // --- Applied state ------------------------------------------------------

    public async Task<int> AppliedRevisionAsync(CancellationToken ct = default)
    {
        var raw = await _db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CloudAppliedRevision)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);
        return int.TryParse(raw, out var v) ? v : 0;
    }

    public async Task<string?> LastErrorAsync(CancellationToken ct = default)
    {
        var raw = await _db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CloudSyncError)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    /// <summary>Saves — unless this is a preview, where nothing was changed to begin with. Every
    /// write path in this class goes through here or through an explicit <c>_dryRun</c> check, which
    /// is what makes "preview" and "apply" the same code.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        if (_dryRun) return;
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Persists the report so the next heartbeat can carry it even if the apply happened
    /// minutes earlier or the container restarted in between.</summary>
    private async Task SetReportAsync(CancellationToken ct)
    {
        await UpsertAsync(SettingKeys.CloudSyncReport,
            System.Text.Json.JsonSerializer.Serialize(_report), ct);
        // Stamped per RUN, not per report: the same report rides on every heartbeat until the next
        // apply, so this is what lets the cloud tell a new run from a repeat — including a re-apply
        // that happened to produce exactly the same outcomes.
        await UpsertAsync(SettingKeys.CloudSyncRunAt, DateTime.UtcNow.ToString("O"), ct);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>When the last apply finished, for the heartbeat. Null when nothing ran yet.</summary>
    public async Task<DateTime?> LastRunAtAsync(CancellationToken ct = default)
    {
        var raw = await _db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CloudSyncRunAt)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);
        return DateTime.TryParse(raw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var v)
            ? v : null;
    }

    /// <summary>The stored report, for the heartbeat. Empty when nothing has been applied yet.</summary>
    public async Task<List<SyncItemReport>?> LastReportAsync(CancellationToken ct = default)
    {
        var raw = await _db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CloudSyncReport)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<List<SyncItemReport>>(raw); }
        catch { return null; }
    }

    /// <summary>
    /// Which payloads a "once" profile has already seeded here. Scoped to the profile: a mark written
    /// for profile 3 says nothing about profile 7, so moving this site to another profile lets that
    /// one seed as well instead of silently rolling out nothing.
    /// </summary>
    private async Task<HashSet<string>> LoadSeededAsync(int profileId, CancellationToken ct)
    {
        var raw = await _db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CloudSeeded)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);

        var parts = (raw ?? "").Split('|', 2);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var storedProfile) || storedProfile != profileId)
            return new(StringComparer.OrdinalIgnoreCase);

        return parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task SetSeededAsync(int profileId, IEnumerable<string> payloads, CancellationToken ct)
    {
        await UpsertAsync(SettingKeys.CloudSeeded, $"{profileId}|{string.Join(',', payloads)}", ct);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Persisted, not in-memory: the applied revision must survive a restart, otherwise
    /// every container restart re-applies the whole configuration.</summary>
    private async Task SetStateAsync(int revision, string? error, CancellationToken ct)
    {
        await UpsertAsync(SettingKeys.CloudAppliedRevision, revision.ToString(), ct);
        await UpsertAsync(SettingKeys.CloudSyncError, error ?? "", ct);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Clears the applied revision so the next heartbeat pulls and applies afresh. Used when
    /// the link changes — a new cloud or profile means the old revision number means nothing.</summary>
    public async Task ResetAsync(CancellationToken ct = default)
    {
        await UpsertAsync(SettingKeys.CloudAppliedRevision, "0", ct);
        await UpsertAsync(SettingKeys.CloudSyncError, "", ct);
        // The old report describes a configuration from a cloud or profile that no longer applies —
        // keeping it would show the new cloud a rollout it never made. Same for the seed marks: a
        // different cloud's profile ids mean nothing here.
        await UpsertAsync(SettingKeys.CloudSyncReport, "", ct);
        await UpsertAsync(SettingKeys.CloudSeeded, "", ct);
        await _db.SaveChangesAsync(ct);
    }

    private async Task UpsertAsync(string key, string value, CancellationToken ct)
    {
        var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) _db.SiteSettings.Add(new SiteSetting { Key = key, Value = value });
        else row.Value = value;
    }
}
