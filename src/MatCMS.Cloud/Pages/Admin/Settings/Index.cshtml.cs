using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Pages.Admin.Settings;

/// <summary>
/// The cloud's own settings: general + security, SMTP, AI, API keys, log. Each form saves ONLY its own keys.
/// Everything about hosts and containers is under Hosting — the old tabs here redirect there.
/// </summary>
// A configuration backup carries the store's plugin bundles — the default 30 MB request limit would cut an upload off.
[RequestSizeLimit(256L * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 256L * 1024 * 1024)]
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly CloudContext _cloud;
    private readonly EmailService _mail;
    private readonly SecretProtector _secrets;
    private readonly CloudConfigBackupService _config;
    private readonly ChatGptAuthService _chatgpt;
    private readonly Localizer _t;

    public IndexModel(AppDbContext db, CloudContext cloud, EmailService mail, SecretProtector secrets, CloudConfigBackupService config, ChatGptAuthService chatgpt, Localizer t)
    {
        _chatgpt = chatgpt;
        _db = db;
        _cloud = cloud;
        _mail = mail;
        _secrets = secrets;
        _config = config;
        _t = t;
    }

    /// <summary>MatSMTP sets the mail (MATSMTP_*): the SMTP fields are fixed, only the sender name is the cloud's.</summary>
    public bool MailRelayed => _mail.IsRelayed;

    /// <summary>Where the mail goes while <see cref="MailRelayed"/>.</summary>
    public string? MailRelay => _mail.RelayDescription;

    // ---- Sicherung: backups of this cloud's configuration (CloudConfigBackupService — the same as REST and MCP) ----

    public List<CloudConfigBackupService.Info> ConfigBackups { get; private set; } = new();
    public string? ConfigReportTitle { get; private set; }
    public List<string> ConfigReport { get; private set; } = new();

    private IActionResult BackToConfig() => RedirectToPage(new { tab = "config" });

    public async Task<IActionResult> OnPostConfigCreateAsync(string[]? sections, string? passphrase, string? note)
    {
        var (info, error) = await _config.CreateAsync(sections, passphrase, note, HttpContext.RequestAborted);
        TempData[info is null ? "FlashError" : "Flash"] = info is null ? error
            : info.HasSecrets ? _t["cfgbackup.createdSecrets", info.Id] : _t["cfgbackup.createdPlain", info.Id];
        return BackToConfig();
    }

    public IActionResult OnGetConfigDownload(string id) =>
        _config.FilePath(id) is { } p ? PhysicalFile(p, "application/zip", id) : NotFound();

    public async Task<IActionResult> OnPostConfigUploadAsync(IFormFile? file)
    {
        if (file is null || file.Length == 0) { TempData["FlashError"] = _t["cfgbackup.errFile"]; return BackToConfig(); }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, HttpContext.RequestAborted);
        var (info, error) = _config.Upload(ms.ToArray(), file.FileName);
        TempData[info is null ? "FlashError" : "Flash"] = info is null ? error : _t["cfgbackup.uploaded", info.Id];
        return BackToConfig();
    }

    /// <summary>"Vorschau" (apply = false) reports what would change; "Wiederherstellen" applies it.</summary>
    public async Task<IActionResult> OnPostConfigRestoreAsync(string id, string[]? sections, string? passphrase, bool apply)
    {
        var r = await _config.RestoreAsync(id, sections, passphrase, dryRun: !apply, HttpContext.RequestAborted);
        TempData["ConfigReportTitle"] = !r.Ok ? _t["cfgbackup.reportFailed"] : apply ? _t["cfgbackup.reportRestored", id] : _t["cfgbackup.reportPreview", id];
        TempData["ConfigReport"] = string.Join("\n", r.Lines);
        if (r.Ok && apply) TempData["Flash"] = _t["cfgbackup.restored"];
        return BackToConfig();
    }

    public IActionResult OnPostConfigDelete(string id)
    {
        var ok = _config.Delete(id);
        TempData[ok ? "Flash" : "FlashError"] = ok ? _t["cfgbackup.deleted", id] : _t["cfgbackup.errNotFound"];
        return BackToConfig();
    }

    public string Get(string key) => _cloud.Get(key) ?? "";
    /// <summary>The address that holds while the field is empty, given by whoever runs the container (MatOS, MatHosting). Null: nobody gave one.</summary>
    public string? GivenUrl => _cloud.GivenUrl;
    public bool Flag(string key) => _cloud.Flag(key);

    /// <summary>The API tab: the operator keys (list + the one-time display of a just-created key).</summary>
    public Pages.Admin.ApiKeys.ApiKeyListView ApiKeys { get; private set; } = null!;

    // --- AI usage this month (cloud-wide + per instance), from the AiUsage ledger ---
    public record AiUsageRow(string Instance, int Tokens, int Calls);
    public string AiPeriod { get; private set; } = "";
    public List<AiUsageRow> AiUsage { get; private set; } = new();
    public long AiTokensTotal { get; private set; }
    public int AiCallsTotal { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? tab)
    {
        // These tabs moved to Hosting; old links and bookmarks land where the thing is now.
        if (tab == "hosting") return RedirectToPage("/Admin/Hosting/Settings");
        if (tab == "docker") return RedirectToPage("/Admin/Hosting/Nodes/Details", new { tab = "docker" });
        // Backup quota and retention are a profile matter now; the default profile holds the fallback.
        if (tab == "backup")
        {
            var def = await _db.Profiles.AsNoTracking().Where(p => p.IsDefault).Select(p => (int?)p.Id).FirstOrDefaultAsync();
            return def is int pid ? RedirectToPage("/Admin/Profiles/Edit", new { id = pid }) : RedirectToPage("/Admin/Profiles/Index");
        }
        ConfigBackups = _config.List();
        ConfigReportTitle = TempData["ConfigReportTitle"] as string;
        if (TempData["ConfigReport"] is string rep) ConfigReport = rep.Split('\n').ToList();
        ApiKeys = new Pages.Admin.ApiKeys.ApiKeyListView(
            await _db.ApiKeys.Include(k => k.Instances).AsNoTracking().OrderByDescending(k => k.CreatedAt).ToListAsync(),
            TempData["NewApiKey"] as string);

        AiPeriod = DateTime.UtcNow.ToString("yyyy-MM");
        AiUsage = await (from u in _db.AiUsages.AsNoTracking()
                         where u.Period == AiPeriod
                         join i in _db.Instances on u.InstanceId equals i.Id
                         orderby u.Tokens descending
                         select new AiUsageRow(i.Name, u.Tokens, u.Calls)).ToListAsync();
        AiTokensTotal = AiUsage.Sum(r => (long)r.Tokens);
        AiCallsTotal = AiUsage.Sum(r => r.Calls);
        AiProfiles = HttpContext.RequestServices.GetRequiredService<AiProfileService>().Get();
        AiLive = await HttpContext.RequestServices.GetRequiredService<AiService>().GetConfigAsync();
        var accounts = HttpContext.RequestServices.GetRequiredService<ChatGptAccounts>();
        foreach (var p in AiProfiles.Profiles.Where(p => p.Kind == "chatgpt"))
            if (await accounts.For(AiProfileService.AccountOf(p)).GetStatusAsync(poll: false, HttpContext.RequestAborted) is { Connected: true } st)
                AiAccounts[p.Id] = st.Email ?? st.AccountId ?? "✓";
        return Page();
    }

    /// <summary>"KI testen": one short call with the saved provider, answered as a flash message.</summary>
    public async Task<IActionResult> OnPostAiTestAsync([FromServices] AiService ai)
    {
        var r = await ai.TestAsync(HttpContext.RequestAborted);
        if (r.Ok) TempData["Flash"] = _t["settings.aiTestOk", r.PromptTokens + r.CompletionTokens, r.Text ?? ""];
        else TempData["FlashError"] = _t["settings.aiTestFailed", r.Error ?? ""];
        return RedirectToPage(new { tab = "ai" });
    }

    public async Task<IActionResult> OnPostGeneralAsync(string? cloudName, string? canonicalUrl, bool forceHttps)
    {
        await _cloud.SaveAsync(new Dictionary<string, string?>
        {
            [SettingKeys.CloudName] = cloudName?.Trim(),
            [SettingKeys.CanonicalUrl] = canonicalUrl?.Trim().TrimEnd('/'),
            [SettingKeys.ForceHttpsUrls] = forceHttps ? "1" : "0"
        });
        TempData["Flash"] = _t["settings.saved"];
        return RedirectToPage(new { tab = "general" });
    }

    /// <summary>Security policy card. Its own form, so saving it never touches the other settings.</summary>
    public async Task<IActionResult> OnPostSecurityAsync(bool require2fa)
    {
        await _cloud.SaveAsync(new Dictionary<string, string?>
        {
            [SettingKeys.Require2fa] = require2fa ? "1" : "0"
        });
        TempData["Flash"] = require2fa
            ? _t["settings.require2faOn"]
            : _t["settings.securitySaved"];
        return RedirectToPage(new { tab = "general" });
    }

    public async Task<IActionResult> OnPostSmtpAsync(
        string? host, string? port, string? user, string? password, bool clearPassword,
        string? fromEmail, string? fromName, bool ssl)
    {
        // Fixed while MatSMTP sets the mail: only the sender name may change (the stored server settings stay as they are).
        if (_mail.IsRelayed)
        {
            await _cloud.SaveAsync(new Dictionary<string, string?> { [SettingKeys.SmtpFromName] = fromName?.Trim() });
            TempData["Flash"] = _t["settings.smtpFromNameSaved"];
            return RedirectToPage(new { tab = "smtp" });
        }

        await _cloud.SaveAsync(new Dictionary<string, string?>
        {
            [SettingKeys.SmtpHost] = host?.Trim(),
            [SettingKeys.SmtpPort] = port?.Trim(),
            [SettingKeys.SmtpUser] = user?.Trim(),
            // An empty password field keeps the stored one VERBATIM — so saving the form neither
            // wipes the secret because the browser rendered it blank, nor encrypts an already
            // encrypted value a second time. Only a newly entered password is protected, and only
            // the explicit "remove" tick can empty it (a blank field alone must not, or a careless
            // save of the other fields would silently break sending).
            [SettingKeys.SmtpPassword] = clearPassword ? ""
                : string.IsNullOrEmpty(password) ? Get(SettingKeys.SmtpPassword)
                : _secrets.Protect(password),
            [SettingKeys.SmtpFromEmail] = fromEmail?.Trim(),
            [SettingKeys.SmtpFromName] = fromName?.Trim(),
            [SettingKeys.SmtpSsl] = ssl ? "1" : "0"
        });
        TempData["Flash"] = _t["settings.smtpSaved"];
        return RedirectToPage(new { tab = "smtp" });
    }

    // ---- AI profiles (KI tab): the list, activating and deleting; one profile is edited on Settings/AiProfile ----

    public AiProfileService.ProfileSet AiProfiles { get; private set; } = new(new(), "");
    public AiService.AiConfig AiLive { get; private set; } = new("", "", "", "");
    /// <summary>Who each ChatGPT profile is signed in as (profile id → e-mail; absent = not signed in).</summary>
    public Dictionary<string, string> AiAccounts { get; } = new();

    public async Task<IActionResult> OnPostAiActivateAsync([FromServices] AiProfileService profiles, string id)
    {
        var p = await profiles.ActivateAsync(id);
        TempData[p is null ? "FlashError" : "Flash"] = p is null ? _t["aiprof.errNotFound"] : _t["aiprof.activated", p.Name];
        return RedirectToPage(new { tab = "ai" });
    }

    public async Task<IActionResult> OnPostAiDeleteAsync([FromServices] AiProfileService profiles, string id)
    {
        var ok = await profiles.DeleteAsync(id);
        TempData[ok ? "Flash" : "FlashError"] = ok ? _t["aiprof.deleted"] : _t["aiprof.errDeleteActive"];
        return RedirectToPage(new { tab = "ai" });
    }

    public int Days(string key, int fallback) => int.TryParse(Get(key), out var d) && d >= 0 ? d : fallback;

    /// <summary>What the cloud records in its own log and how long it keeps it. The log page only shows.</summary>
    public async Task<IActionResult> OnPostLogsAsync(bool requestsOn, int errorsDays, int requestsDays)
    {
        await _cloud.SaveAsync(new Dictionary<string, string?>
        {
            [SettingKeys.LogRequests] = requestsOn ? "on" : "off",
            [SettingKeys.LogRetentionErrorsDays] = Math.Clamp(errorsDays, 0, 3650).ToString(),
            [SettingKeys.LogRetentionRequestsDays] = Math.Clamp(requestsDays, 0, 3650).ToString(),
        });
        TempData["Flash"] = _t["settings.logsSaved"];
        return RedirectToPage(new { tab = "logs" });
    }

    public async Task<IActionResult> OnPostSmtpTestAsync(string? testTo)
    {
        if (string.IsNullOrWhiteSpace(testTo))
        {
            TempData["FlashError"] = _t["settings.errSmtpTestTo"];
        return RedirectToPage(new { tab = "smtp" });
        }

        var cfg = await _mail.GetConfigAsync();
        var (ok, error) = await _mail.SendTestAsync(cfg, testTo.Trim());
        if (ok) TempData["Flash"] = _t["settings.smtpTestSent", testTo];
        else TempData["FlashError"] = _t["settings.smtpTestFailed", error ?? ""];
        return RedirectToPage(new { tab = "smtp" });
    }
}
