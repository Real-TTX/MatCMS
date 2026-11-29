using MatCMS.Shared;
using System.Text.Json;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Data;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Services;

/// <summary>
/// Profile management for machines — what <c>/api/v1/profiles</c> (Api/ProfileApi.cs) and the MCP profile tools
/// (Mcp/ProfileTools.cs) both call, so the two cannot drift. It mirrors the admin Profile pages and goes through the
/// same services: every write bumps <see cref="ProfileService.TouchAsync"/> (the sync trigger — a change that does
/// not bump the revision never arrives), user passwords are hashed and never stored in clear, SMTP/translation
/// secrets are encrypted, and a free setting refuses a group key. The RIGHTS are checked by the callers (they know
/// the key); this class only does the work and says what went wrong.
/// </summary>
public sealed class ProfileOpsService
{
    private readonly AppDbContext _db;
    private readonly ProfileService _profiles;
    private readonly AuthService _auth;
    private readonly SecretProtector _secrets;
    private readonly InstanceService _instances;

    public ProfileOpsService(AppDbContext db, ProfileService profiles, AuthService auth, SecretProtector secrets, InstanceService instances)
    {
        _db = db; _profiles = profiles; _auth = auth; _secrets = secrets; _instances = instances;
    }

    /// <summary>The outcome of one operation. <paramref name="Code"/> is the HTTP status REST answers with
    /// (200, 400 bad input, 404 not found); MCP turns a failure into an error message.</summary>
    public sealed record Result(bool Ok, int Code, string? Error, object? Data)
    {
        public static Result Done(object? data = null) => new(true, 200, null, data ?? new { ok = true });
        public static Result Bad(string error) => new(false, 400, error, null);
        public static Result NotFound(string error) => new(false, 404, error, null);
    }

    private static readonly Result NoProfile = Result.NotFound("Profil nicht gefunden.");
    private static readonly Result NoInstance = Result.NotFound("Instanz nicht gefunden.");

    public static SyncMode ParseMode(string? v, SyncMode fallback) => v?.Trim().ToLowerInvariant() switch
    {
        "keep" => SyncMode.Keep,
        "add" => SyncMode.Add,
        "once" => SyncMode.Once,
        _ => fallback
    };

    private static bool IsValidJson(string s)
    {
        try { using var _ = JsonDocument.Parse(s); return true; } catch { return false; }
    }

    private Task<bool> ExistsAsync(int id) => _db.Profiles.AnyAsync(x => x.Id == id);

    // ---- read -------------------------------------------------------------------------------------

    // ---- who may read what ------------------------------------------------------------------------
    // A profile's join code is an ENROLMENT secret: with AutoApprove (the default) whoever holds it registers a site that is
    // approved at once and receives the profile's whole configuration. So reading it takes the profile right, not just "any
    // valid key", and a key scoped to some instances sees only the profiles those instances use (and, in them, only those
    // instances). viewer == null is the admin UI and sees everything.

    private static bool SeesAllProfiles(ApiKey? viewer) => viewer is null || viewer.AllInstances || viewer.CanManageProfiles;
    private static bool SeesJoinCode(ApiKey? viewer) => viewer is null || viewer.CanManageProfiles;

    private async Task<List<int>> VisibleProfileIdsAsync(ApiKey viewer)
    {
        var scoped = viewer.Instances.Select(s => s.InstanceId).ToList();
        return await _db.Instances.AsNoTracking().Where(i => scoped.Contains(i.Id) && i.ProfileId != null)
            .Select(i => i.ProfileId!.Value).Distinct().ToListAsync();
    }

    /// <summary>Whether this key may read the profile at all (the same answer as "does not exist" when not). Public for the
    /// plugin download, which streams a bundle and so is not one of the reads above.</summary>
    public async Task<bool> MayReadAsync(int id, ApiKey? viewer) =>
        SeesAllProfiles(viewer) || (await VisibleProfileIdsAsync(viewer!)).Contains(id);

    public async Task<object> ListAsync(ApiKey? viewer = null)
    {
        var all = SeesAllProfiles(viewer);
        var visible = all ? new List<int>() : await VisibleProfileIdsAsync(viewer!);
        var showCode = SeesJoinCode(viewer);
        return await _db.Profiles.AsNoTracking().Where(p => all || visible.Contains(p.Id)).OrderBy(p => p.Name).Select(p => new
        {
            id = p.Id,
            name = p.Name,
            description = p.Description,
            isDefault = p.IsDefault,
            revision = p.Revision,
            joinCode = showCode ? p.JoinCode : null,
            parentId = p.ParentId,
            instanceCount = _db.Instances.Count(i => i.ProfileId == p.Id)
        }).ToListAsync();
    }

    public async Task<Result> GetAsync(int id, ApiKey? viewer = null)
    {
        if (!await MayReadAsync(id, viewer)) return NoProfile; // the same answer as "does not exist"
        var p = await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        var settings = await _db.ProfileSettings.AsNoTracking().Where(s => s.ProfileId == id)
            .Select(s => new { s.Key, value = s.IsSecret ? "***" : s.Value, s.IsSecret }).ToListAsync();
        var users = await _db.ProfileUsers.AsNoTracking().Where(u => u.ProfileId == id)
            .Select(u => new { u.Username, u.Email, u.DisplayName, u.Role }).ToListAsync();
        var plugins = await _db.ProfilePlugins.AsNoTracking().Where(x => x.ProfileId == id)
            .Select(x => new { x.Key, x.Name, x.Version, x.Description, sizeBytes = x.Bundle.Length }).ToListAsync();
        var components = await _db.ProfileComponents.AsNoTracking().Where(x => x.ProfileId == id)
            .Select(x => new { x.Type, x.Name, x.Description, x.Icon }).ToListAsync();
        var templates = await _db.ProfileTemplates.AsNoTracking().Where(x => x.ProfileId == id)
            .Select(x => new { x.Name, x.AccentColor, x.HeadingFont, x.BodyFont }).ToListAsync();
        var mailTemplates = await _db.ProfileMailTemplates.AsNoTracking().Where(x => x.ProfileId == id)
            .Select(x => new { x.Key, x.Name, x.Subject, x.Enabled, x.IsHtml }).ToListAsync();
        var everyInstance = SeesAllProfiles(viewer);
        var scope = everyInstance ? new List<int>() : viewer!.Instances.Select(s => s.InstanceId).ToList();
        var instances = await _db.Instances.AsNoTracking().Where(i => i.ProfileId == id && (everyInstance || scope.Contains(i.Id)))
            .Select(i => new { i.PublicId, i.Name, appliedRevision = i.AppliedRevision, nativePlugins = i.NativePlugins, matcmsStore = i.MatcmsStore, siteMcp = i.SiteMcp, mailFromName = i.MailFromName }).ToListAsync();
        var parentName = p.ParentId is int ppid ? await _db.Profiles.AsNoTracking().Where(x => x.Id == ppid).Select(x => x.Name).FirstOrDefaultAsync() : null;
        var children = await _profiles.ChildNamesAsync(id);
        return Result.Done(new
        {
            p.Id, p.Name, p.Description, JoinCode = SeesJoinCode(viewer) ? p.JoinCode : null, p.AutoApprove, p.IsDefault, p.Revision,
            p.ActivateTemplateName,
            // Inheritance: what it inherits from, and who inherits from it. The lists below are this profile's OWN items;
            // what its instances actually get (with the inherited ones) is GET …/effective.
            parentId = p.ParentId, parentName, children,
            nativePlugins = p.NativePlugins,
            matcmsStore = p.MatcmsStore,
            siteMcp = p.SiteMcp,
            sync = new { p.SyncSettings, p.SyncSmtp, p.SyncTranslation, p.SyncBackup, p.SyncUsers, p.SyncPlugins, p.SyncComponents, p.SyncTemplates, p.SyncMailTemplates, p.SyncAi },
            modes = new
            {
                settings = ProfileService.Wire(p.SettingsMode),
                users = ProfileService.Wire(p.UsersMode),
                plugins = ProfileService.Wire(p.PluginsMode),
                components = ProfileService.Wire(p.ComponentsMode),
                templates = ProfileService.Wire(p.TemplatesMode),
                mailTemplates = ProfileService.Wire(p.MailTemplatesMode)
            },
            ai = new { p.SyncAi, p.AiMonthlyTokenBudget, p.AiInstruction, p.BackupBeforeAiChange },
            mailSource = p.MailSource,
            mailFromSiteName = p.MailFromSiteName,
            settings, users, plugins, components, templates, mailTemplates, instances
        });
    }

    // ---- lifecycle --------------------------------------------------------------------------------

    public async Task<Result> CreateAsync(string? name, string? description)
    {
        if (string.IsNullOrWhiteSpace(name)) return Result.Bad("Name ist erforderlich.");
        var p = await _profiles.CreateAsync(name.Trim(), description);
        return Result.Done(new { id = p.Id, name = p.Name, joinCode = p.JoinCode });
    }

    public sealed record Patch(string? Name, string? Description, bool? AutoApprove, bool? AutoUpdateLocal,
        bool? NotifyOffline, bool? NotifyUpdate, string? NotifyRecipients, string? ActivateTemplateName,
        bool? SyncSettings, bool? SyncUsers, bool? SyncPlugins, bool? SyncComponents, bool? SyncTemplates, bool? SyncMailTemplates,
        bool? RemoveDefaultAdmin, string? SettingsMode, string? UsersMode, string? PluginsMode, string? ComponentsMode,
        string? TemplatesMode, string? MailTemplatesMode, string? NativePlugins = null, int? ParentId = null, string? MatcmsStore = null, string? SiteMcp = null);

    /// <summary>Only the fields given change.</summary>
    public async Task<Result> PatchAsync(int id, Patch b)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        if (b.Name is not null) p.Name = b.Name.Trim();
        if (b.Description is not null) p.Description = b.Description;
        if (b.AutoApprove is { } aa) p.AutoApprove = aa;
        if (b.AutoUpdateLocal is { } au) p.AutoUpdateLocal = au;
        if (b.NotifyOffline is { } no) p.NotifyOffline = no;
        if (b.NotifyUpdate is { } nu) p.NotifyUpdate = nu;
        if (b.NotifyRecipients is not null) p.NotifyRecipients = b.NotifyRecipients;
        if (b.ActivateTemplateName is not null) p.ActivateTemplateName = b.ActivateTemplateName;
        if (b.SyncSettings is { } ss) p.SyncSettings = ss;
        if (b.SyncUsers is { } su) p.SyncUsers = su;
        if (b.SyncPlugins is { } sp) p.SyncPlugins = sp;
        if (b.SyncComponents is { } sc) p.SyncComponents = sc;
        if (b.SyncTemplates is { } st) p.SyncTemplates = st;
        if (b.SyncMailTemplates is { } sm) p.SyncMailTemplates = sm;
        if (b.RemoveDefaultAdmin is { } rd) p.RemoveDefaultAdmin = rd;
        // "allow" | "deny" | "" (leave each site alone); anything unknown is "", never a guess.
        if (b.NativePlugins is not null) p.NativePlugins = NativePluginsPolicy.Normalize(b.NativePlugins);
        if (b.MatcmsStore is not null) p.MatcmsStore = NativePluginsPolicy.Normalize(b.MatcmsStore);
        if (b.SiteMcp is not null) p.SiteMcp = NativePluginsPolicy.Normalize(b.SiteMcp);
        if (b.SettingsMode is not null) p.SettingsMode = ParseMode(b.SettingsMode, p.SettingsMode);
        // Users never "keep": add-only is unconditional on the instance, so the profile must not promise more.
        if (b.UsersMode is not null) p.UsersMode = ParseMode(b.UsersMode, p.UsersMode) is var um && um == SyncMode.Keep ? SyncMode.Add : um;
        if (b.PluginsMode is not null) p.PluginsMode = ParseMode(b.PluginsMode, p.PluginsMode);
        if (b.ComponentsMode is not null) p.ComponentsMode = ParseMode(b.ComponentsMode, p.ComponentsMode);
        if (b.TemplatesMode is not null) p.TemplatesMode = ParseMode(b.TemplatesMode, p.TemplatesMode);
        if (b.MailTemplatesMode is not null) p.MailTemplatesMode = ParseMode(b.MailTemplatesMode, p.MailTemplatesMode);
        await _db.SaveChangesAsync();
        // 0 = inherit from nothing; a parent that would make a loop (or too deep a chain) is refused with the reason.
        if (b.ParentId is int parent && await _profiles.SetParentAsync(id, parent <= 0 ? null : parent) is { } problem)
            return Result.Bad(problem);
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    /// <summary>The backup group: saving it puts the policy into the profile (SyncBackup on) and rolls it out. One
    /// implementation for the profile page, REST and MCP. Interval and retention are clamped, not trusted.</summary>
    public async Task<Result> SetBackupAsync(int id, BackupSchedule schedule, bool toCloud)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncBackup = true;
        schedule.IntervalHours = Math.Clamp(schedule.IntervalHours, 1, 24 * 30);
        schedule.Retain = Math.Clamp(schedule.Retain, 1, 100);
        await UpsertSettingAsync(id, BackupSchedule.ScheduleKey, JsonSerializer.Serialize(schedule));
        await UpsertSettingAsync(id, BackupSchedule.ToCloudKey, toCloud ? "1" : "0");
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    /// <summary>Stops rolling the backup policy out; the stored values stay and nothing is switched off on the sites.</summary>
    public async Task<Result> RemoveBackupAsync(int id)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncBackup = false;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> SetAiAsync(int id, bool? syncAi, int? monthlyTokenBudget, string? instruction, bool? backupBeforeAiChange)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        if (syncAi is { } s) p.SyncAi = s;
        if (monthlyTokenBudget is { } tb) p.AiMonthlyTokenBudget = tb <= 0 ? null : tb;
        if (instruction is not null) p.AiInstruction = instruction;
        if (backupBeforeAiChange is { } bc) p.BackupBeforeAiChange = bc;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DeleteAsync(int id)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        // A parent cannot go: its children would silently lose everything they inherit.
        if (await _profiles.ChildNamesAsync(id) is { Count: > 0 } kids)
            return Result.Bad($"Von diesem Profil erben noch: {string.Join(", ", kids)}. Erst dort „Erbt von“ ändern.");
        // Detach any instances first so they fall back to the default profile rather than a dangling id.
        await _db.Instances.Where(i => i.ProfileId == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ProfileId, (int?)null));
        _db.Profiles.Remove(p);
        await _db.SaveChangesAsync();
        return Result.Done();
    }

    public async Task<Result> DuplicateAsync(int id)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        var copy = await _profiles.DuplicateAsync(id);
        return Result.Done(new { id = copy.Id, name = copy.Name, joinCode = copy.JoinCode });
    }

    public async Task<Result> MakeDefaultAsync(int id)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        await _profiles.SetDefaultAsync(id);
        return Result.Done();
    }

    public async Task<Result> RotateJoinCodeAsync(int id)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        return Result.Done(new { joinCode = await _profiles.RotateJoinCodeAsync(p) });
    }

    public async Task<Result> TouchAsync(int id)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    // ---- settings ---------------------------------------------------------------------------------

    public async Task<Result> RecommendedAsync(int id, ApiKey? viewer = null)
    {
        if (!await MayReadAsync(id, viewer) || !await ExistsAsync(id)) return NoProfile;
        var missing = await _profiles.MissingRecommendedAsync(id);
        return Result.Done(new
        {
            recommended = InstanceSettingCatalog.Recommended.Select(e => new { key = e.Key, value = e.Recommended, label = e.Label }),
            missing = missing.Select(e => e.Key),
        });
    }

    public async Task<Result> AddRecommendedAsync(int id)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        return Result.Done(new { added = await _profiles.AddRecommendedAsync(id) });
    }

    public async Task<Result> SetSettingAsync(int id, string? key, string? value)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        if (string.IsNullOrWhiteSpace(key)) return Result.Bad("Key ist erforderlich.");
        var k = key.Trim();
        // A group key as a free row would be skipped by the rollout unless that group happened to be on.
        if (ProfileService.IsGroupKey(k))
            return Result.Bad("Dieser Schlüssel gehört zu einer Gruppe (SMTP/Übersetzung/Backup/KI) und wird über den jeweiligen Gruppen-Endpunkt gesetzt.");
        var row = await _db.ProfileSettings.FirstOrDefaultAsync(s => s.ProfileId == id && s.Key == k);
        if (row is null) { row = new ProfileSetting { ProfileId = id, Key = k }; _db.ProfileSettings.Add(row); }
        row.Value = value;
        row.IsSecret = false;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DeleteSettingAsync(int id, string key)
    {
        var row = await _db.ProfileSettings.FirstOrDefaultAsync(s => s.ProfileId == id && s.Key == key);
        if (row is null) return Result.NotFound("Einstellung nicht gefunden.");
        _db.ProfileSettings.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    // ---- users (add-only on the instances; hashed here) -------------------------------------------

    public async Task<Result> UpsertUserAsync(int id, string? username, string? email, string? displayName, string? password, string? passwordHash, string? role)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        if (string.IsNullOrWhiteSpace(username)) return Result.Bad("Username ist erforderlich.");
        var uname = username.Trim();
        var row = await _db.ProfileUsers.FirstOrDefaultAsync(u => u.ProfileId == id && u.Username == uname);
        var isNew = row is null;
        if (isNew) { row = new ProfileUser { ProfileId = id, Username = uname }; _db.ProfileUsers.Add(row); }
        // A ready-made hash (import) or a plaintext password to hash here; plaintext is never stored.
        if (!string.IsNullOrWhiteSpace(passwordHash)) row!.PasswordHash = passwordHash!;
        else if (!string.IsNullOrWhiteSpace(password)) row!.PasswordHash = _auth.HashPassword(password!);
        else if (isNew) return Result.Bad("Für einen neuen Benutzer ist ein Passwort (oder passwordHash) erforderlich.");
        row!.Email = email ?? row.Email;
        row.DisplayName = displayName ?? row.DisplayName;
        row.Role = string.IsNullOrWhiteSpace(role) ? (row.Role ?? "Admin") : role!.Trim();
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done(new { ok = true, created = isNew });
    }

    public async Task<Result> DeleteUserAsync(int id, string username)
    {
        var row = await _db.ProfileUsers.FirstOrDefaultAsync(u => u.ProfileId == id && u.Username == username);
        if (row is null) return Result.NotFound("Benutzer nicht gefunden.");
        _db.ProfileUsers.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    // ---- components / templates / mail templates --------------------------------------------------

    public async Task<Result> UpsertComponentAsync(int id, string? type, string? name, string? description, string? icon, string? fieldsJson, string? templateHtml)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(name)) return Result.Bad("Type und Name sind erforderlich.");
        if (!string.IsNullOrWhiteSpace(fieldsJson) && !IsValidJson(fieldsJson!)) return Result.Bad("FieldsJson ist kein gültiges JSON.");
        var t = type.Trim().ToLowerInvariant();
        var row = await _db.ProfileComponents.FirstOrDefaultAsync(c => c.ProfileId == id && c.Type == t);
        if (row is null) { row = new ProfileComponent { ProfileId = id, Type = t }; _db.ProfileComponents.Add(row); }
        row.Name = name.Trim();
        row.Description = description;
        row.Icon = icon;
        row.FieldsJson = fieldsJson ?? row.FieldsJson;
        row.TemplateHtml = templateHtml ?? row.TemplateHtml;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DeleteComponentAsync(int id, string type)
    {
        var row = await _db.ProfileComponents.FirstOrDefaultAsync(c => c.ProfileId == id && c.Type == type.ToLowerInvariant());
        if (row is null) return Result.NotFound("Komponente nicht gefunden.");
        _db.ProfileComponents.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public sealed record Template(string Name, string? AccentColor, string? SecondaryColor, string? HeadingFont, string? BodyFont,
        string? ButtonStyle, string? HeadingColor, string? TextColor, string? BackgroundColor, string? CustomCss, string? CustomJs,
        string? LayoutHtml, string? MenuMapJson, string? ParametersJson, string? ParamValuesJson);

    public async Task<Result> UpsertTemplateAsync(int id, Template b)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        if (string.IsNullOrWhiteSpace(b.Name)) return Result.Bad("Name ist erforderlich.");
        if (b.MenuMapJson is { Length: > 0 } && !IsValidJson(b.MenuMapJson)) return Result.Bad("MenuMapJson ist kein gültiges JSON.");
        if (b.ParametersJson is { Length: > 0 } && !IsValidJson(b.ParametersJson)) return Result.Bad("ParametersJson ist kein gültiges JSON.");
        var name = b.Name.Trim();
        var row = await _db.ProfileTemplates.FirstOrDefaultAsync(t => t.ProfileId == id && t.Name == name);
        if (row is null) { row = new ProfileTemplate { ProfileId = id, Name = name }; _db.ProfileTemplates.Add(row); }
        row.AccentColor = b.AccentColor ?? row.AccentColor;
        row.SecondaryColor = b.SecondaryColor ?? row.SecondaryColor;
        row.HeadingFont = b.HeadingFont ?? row.HeadingFont;
        row.BodyFont = b.BodyFont ?? row.BodyFont;
        row.ButtonStyle = b.ButtonStyle ?? row.ButtonStyle;
        row.HeadingColor = b.HeadingColor ?? row.HeadingColor;
        row.TextColor = b.TextColor ?? row.TextColor;
        row.BackgroundColor = b.BackgroundColor ?? row.BackgroundColor;
        row.CustomCss = b.CustomCss ?? row.CustomCss;
        row.CustomJs = b.CustomJs ?? row.CustomJs;
        row.LayoutHtml = b.LayoutHtml ?? row.LayoutHtml;
        row.MenuMapJson = b.MenuMapJson ?? row.MenuMapJson;
        row.ParametersJson = b.ParametersJson ?? row.ParametersJson;
        row.ParamValuesJson = b.ParamValuesJson ?? row.ParamValuesJson;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DeleteTemplateAsync(int id, string name)
    {
        var row = await _db.ProfileTemplates.FirstOrDefaultAsync(t => t.ProfileId == id && t.Name == name);
        if (row is null) return Result.NotFound("Template nicht gefunden.");
        _db.ProfileTemplates.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> UpsertMailTemplateAsync(int id, string? key, string? name, string? description, string? subject, string? body, bool? enabled, bool? isHtml)
    {
        if (!await ExistsAsync(id)) return NoProfile;
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(subject)) return Result.Bad("Key und Subject sind erforderlich.");
        var mk = key.Trim();
        var row = await _db.ProfileMailTemplates.FirstOrDefaultAsync(m => m.ProfileId == id && m.Key == mk);
        if (row is null) { row = new ProfileMailTemplate { ProfileId = id, Key = mk }; _db.ProfileMailTemplates.Add(row); }
        row.Name = name ?? row.Name;
        row.Description = description ?? row.Description;
        row.Subject = subject;
        row.Body = body ?? row.Body;
        row.Enabled = enabled ?? row.Enabled;
        row.IsHtml = isHtml ?? row.IsHtml;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DeleteMailTemplateAsync(int id, string key)
    {
        var row = await _db.ProfileMailTemplates.FirstOrDefaultAsync(m => m.ProfileId == id && m.Key == key);
        if (row is null) return Result.NotFound("Mail-Template nicht gefunden.");
        _db.ProfileMailTemplates.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    // ---- groups: SMTP / translation ---------------------------------------------------------------

    public async Task<Result> SetSmtpAsync(int id, string? mailSource, string? host, int? port, string? user, string? password, string? fromEmail, string? fromName, bool? ssl, bool? fromSiteName = null)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncSmtp = true;
        if (fromSiteName is { } fsn) p.MailFromSiteName = fsn;
        p.MailSource = MailSources.Normalise(mailSource);
        if (p.MailSource == MailSources.Own)
        {
            await UpsertSettingAsync(id, "smtp.host", host);
            await UpsertSettingAsync(id, "smtp.port", port?.ToString());
            await UpsertSettingAsync(id, "smtp.user", user);
            await UpsertSettingAsync(id, "smtp.fromEmail", fromEmail);
            await UpsertSettingAsync(id, "smtp.fromName", fromName);
            await UpsertSettingAsync(id, "smtp.ssl", (ssl ?? false) ? "true" : "false");
            // Empty keeps the stored password; only a new one is encrypted and written.
            if (!string.IsNullOrWhiteSpace(password)) await UpsertSettingAsync(id, "smtp.password", _secrets.Protect(password), secret: true);
        }
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    /// <summary>Stops rolling the group out; the stored values survive so switching it on again restores them.</summary>
    public async Task<Result> DisableSmtpAsync(int id)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncSmtp = false;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> SetTranslationAsync(int id, string? provider, string? apiKey, string? url)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncTranslation = true;
        if (provider is not null) await UpsertSettingAsync(id, "translate.provider", provider);
        if (url is not null) await UpsertSettingAsync(id, "translate.url", url);
        if (!string.IsNullOrWhiteSpace(apiKey)) await UpsertSettingAsync(id, "translate.apiKey", _secrets.Protect(apiKey), secret: true);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    public async Task<Result> DisableTranslationAsync(int id)
    {
        var p = await _db.Profiles.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        p.SyncTranslation = false;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    private async Task UpsertSettingAsync(int profileId, string key, string? value, bool secret = false)
    {
        var row = await _db.ProfileSettings.FirstOrDefaultAsync(s => s.ProfileId == profileId && s.Key == key);
        if (row is null) { row = new ProfileSetting { ProfileId = profileId, Key = key }; _db.ProfileSettings.Add(row); }
        row.Value = value;
        row.IsSecret = secret;
    }

    // ---- plugins (upload stays REST: a raw ZIP is no chat payload) --------------------------------

    /// <summary>Whether a profile with this id exists.</summary>
    public Task<bool> ProfileExistsAsync(int id) => _db.Profiles.AnyAsync(x => x.Id == id);

    /// <summary>A profile's own plugin (with its bundle, the ZIP), or null. Read-only.</summary>
    public Task<ProfilePlugin?> GetPluginAsync(int id, string pluginKey) =>
        _db.ProfilePlugins.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == id && x.Key == pluginKey);

    /// <summary>Adds a plugin bundle to a profile or replaces the one with the same key, and rolls it out (the revision moves on).
    /// The ZIP is kept as it is: the instance still receives exactly what its own importer expects.</summary>
    public async Task<Result> UploadPluginAsync(int id, byte[] bundle)
    {
        var (pk, pname, pver, pdesc, mErr) = StoreService.ReadBundleMeta(bundle);
        if (mErr is not null) return Result.Bad(mErr);
        var row = await _db.ProfilePlugins.FirstOrDefaultAsync(x => x.ProfileId == id && x.Key == pk);
        if (row is null) { row = new ProfilePlugin { ProfileId = id, Key = pk! }; _db.ProfilePlugins.Add(row); }
        row.Name = pname ?? pk!;
        row.Version = pver ?? "";
        row.Description = pdesc;
        row.Bundle = bundle;
        row.UploadedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done(new { ok = true, key = pk, name = row.Name, version = row.Version });
    }

    public async Task<Result> DeletePluginAsync(int id, string pluginKey)
    {
        var row = await _db.ProfilePlugins.FirstOrDefaultAsync(x => x.ProfileId == id && x.Key == pluginKey);
        if (row is null) return Result.NotFound("Plugin nicht gefunden.");
        _db.ProfilePlugins.Remove(row);
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        return Result.Done();
    }

    // ---- instance ↔ profile -----------------------------------------------------------------------
    // The instance is resolved by the caller (it alone knows the key's scope) and passed in TRACKED.

    public async Task<Result> AssignmentAsync(Instance inst)
    {
        Profile? prof = inst.ProfileId is int pid ? await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid) : null;
        return Result.Done(new
        {
            profileId = inst.ProfileId,
            profileName = prof?.Name,
            appliedRevision = inst.AppliedRevision,
            profileRevision = prof?.Revision,
            inSync = prof != null && inst.AppliedRevision == prof.Revision,
            lastSyncError = inst.LastSyncError
        });
    }

    public async Task<Result> AssignAsync(Instance inst, int? profileId)
    {
        if (profileId is int pid && !await ExistsAsync(pid)) return NoProfile;
        inst.ProfileId = profileId;
        // Force a re-apply even if revision numbers coincide (mirrors the admin assignment handler):
        // the instance compares only the number, so a reset on this side alone is overwritten by its
        // next beat — it has to be TOLD, via ResyncRequested.
        inst.AppliedRevision = 0;
        inst.ResyncRequestedAt = profileId is null ? null : DateTime.UtcNow;
        inst.LastSyncError = null;
        _instances.Log(inst, InstanceEventKind.SyncApplied, "Profil über die API zugewiesen.");
        await _db.SaveChangesAsync();
        return Result.Done();
    }

    public async Task<Result> UnassignAsync(Instance inst)
    {
        inst.ProfileId = null;
        await _db.SaveChangesAsync();
        return Result.Done();
    }

    /// <summary>There is no cloud-side apply — the instance is told on its next beat (ResyncRequested) to
    /// forget what it applied and pull its configuration again. The same path as the Details button.</summary>
    public async Task<Result> ResyncAsync(Instance inst)
    {
        if (inst.ProfileId is null)
            return Result.Done(new { ok = false, message = "Der Instanz ist kein Profil zugewiesen — es gibt nichts neu zu synchronisieren." });
        inst.ResyncRequestedAt = DateTime.UtcNow;
        inst.LastSyncError = null;
        await _db.SaveChangesAsync();
        return Result.Done(new { ok = true, message = "Neu-Synchronisierung vorgemerkt — die Instanz zieht die Konfiguration beim nächsten Kontakt." });
    }

    /// <summary>
    /// One site's own decision about compiled plugins, over its profile's: "allow", "deny", or ""/null = follow the profile.
    /// The site is told to re-apply its configuration (the same path as "Neu synchronisieren"), which carries the decision.
    /// </summary>
    public async Task<Result> SetNativePluginsAsync(Instance inst, string? value)
    {
        var policy = NativePluginsPolicy.Normalize(value);
        inst.NativePlugins = policy.Length == 0 ? null : policy;
        if (inst.ProfileId is not null) { inst.ResyncRequestedAt = DateTime.UtcNow; inst.LastSyncError = null; }
        await _db.SaveChangesAsync();
        var what = policy switch { NativePluginsPolicy.Allow => "erlaubt", NativePluginsPolicy.Deny => "verboten", _ => "wie im Profil" };
        return Result.Done(new
        {
            ok = true, nativePlugins = inst.NativePlugins ?? "",
            message = inst.ProfileId is null
                ? $"Native Plugins: {what}. Die Instanz hat kein Profil und bekommt erst mit einem Profil eine Konfiguration."
                : $"Native Plugins: {what}. Die Instanz übernimmt das beim nächsten Kontakt."
        });
    }

    /// <summary>
    /// One site's own word about installing from the MatCMS Store (matcms.de), over its profile's: "allow", "deny", or ""/null = follow the
    /// profile. Like <see cref="SetNativePluginsAsync"/> the site is told to re-apply its configuration, which carries the decision.
    /// </summary>
    public async Task<Result> SetMatcmsStoreAsync(Instance inst, string? value)
    {
        var policy = NativePluginsPolicy.Normalize(value);
        inst.MatcmsStore = policy.Length == 0 ? null : policy;
        if (inst.ProfileId is not null) { inst.ResyncRequestedAt = DateTime.UtcNow; inst.LastSyncError = null; }
        await _db.SaveChangesAsync();
        var what = policy switch { NativePluginsPolicy.Allow => "erlaubt", NativePluginsPolicy.Deny => "verboten", _ => "wie im Profil" };
        return Result.Done(new
        {
            ok = true, matcmsStore = inst.MatcmsStore ?? "",
            message = inst.ProfileId is null
                ? $"MatCMS Store: {what}. Die Instanz hat kein Profil und bekommt erst mit einem Profil eine Konfiguration."
                : $"MatCMS Store: {what}. Die Instanz übernimmt das beim nächsten Kontakt."
        });
    }

    /// <summary>
    /// One site's own word about its MCP server (<c>/mcp</c>), over its profile's: "allow", "deny", or ""/null = follow the profile. Like
    /// <see cref="SetNativePluginsAsync"/> the site is told to re-apply its configuration, which carries the decision. On alone lets nobody in:
    /// a client still needs a site API key (<see cref="SiteKeyService"/>).
    /// </summary>
    public async Task<Result> SetSiteMcpAsync(Instance inst, string? value)
    {
        var policy = NativePluginsPolicy.Normalize(value);
        inst.SiteMcp = policy.Length == 0 ? null : policy;
        if (inst.ProfileId is not null) { inst.ResyncRequestedAt = DateTime.UtcNow; inst.LastSyncError = null; }
        await _db.SaveChangesAsync();
        var what = policy switch { NativePluginsPolicy.Allow => "eingeschaltet", NativePluginsPolicy.Deny => "ausgeschaltet", _ => "wie im Profil" };
        return Result.Done(new
        {
            ok = true, siteMcp = inst.SiteMcp ?? "",
            message = inst.ProfileId is null
                ? $"MCP-Server: {what}. Die Instanz hat kein Profil und bekommt erst mit einem Profil eine Konfiguration."
                : $"MCP-Server: {what}. Die Instanz übernimmt das beim nächsten Kontakt."
        });
    }

    /// <summary>What the instances of a profile actually get, with everything it inherits — and from which profile each item comes.
    /// Secrets are masked. The same build as the instances' own /config, so it cannot disagree with what they receive.</summary>
    public async Task<Result> EffectiveAsync(int id, ApiKey? viewer = null)
    {
        if (!await MayReadAsync(id, viewer)) return NoProfile;
        var p = await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NoProfile;
        var origins = new Dictionary<string, string>();
        var c = await _profiles.BuildConfigAsync(p, default, origins);
        string Of(string kind, string key) => origins.TryGetValue(kind + ":" + key, out var n) ? n : p.Name;
        static bool Secret(string k) => k.Contains("password", StringComparison.OrdinalIgnoreCase) || k.Contains("apikey", StringComparison.OrdinalIgnoreCase) || k.Contains("secret", StringComparison.OrdinalIgnoreCase) || k.Contains("token", StringComparison.OrdinalIgnoreCase);
        var chain = await ProfileInheritance.ChainAsync(_db, p);
        return Result.Done(new
        {
            chain = chain.Select(x => new { x.Id, x.Name }),
            mailTransport = c.MailTransport, aiTransport = c.AiTransport, activateTemplate = c.ActivateTemplate, nativePlugins = c.NativePlugins, matcmsStore = c.MatcmsStore, siteMcp = c.SiteMcp,
            settings = c.Settings?.Select(kv => new { key = kv.Key, value = Secret(kv.Key) && !string.IsNullOrEmpty(kv.Value) ? "***" : kv.Value, from = Of("setting", kv.Key) }),
            users = c.Users?.Select(u => new { u.Username, u.Role, from = Of("user", u.Username) }),
            plugins = c.Plugins?.Select(x => new { x.Key, x.Version, from = Of("plugin", x.Key) }),
            components = c.Components?.Select(x => new { x.Type, x.Name, from = Of("component", x.Type) }),
            templates = c.Templates?.Select(x => new { x.Name, from = Of("template", x.Name) }),
            mailTemplates = c.MailTemplates?.Select(x => new { x.Key, from = Of("mail", x.Key) })
        });
    }

    /// <summary>The sender NAME of one site's mails, over its profile (empty = the profile's choice). Only the name — the address
    /// stays the profile's or the cloud's. Requests a resync so SMTP the profile rolls out picks it up; the relay uses it on the
    /// next message anyway.</summary>
    public async Task<Result> SetMailSenderAsync(Instance inst, string? name)
    {
        var clean = (name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (clean.Length > 100) return Result.Bad("Der Absendername darf höchstens 100 Zeichen haben.");
        inst.MailFromName = clean.Length == 0 ? null : clean;
        if (inst.ProfileId is not null) { inst.ResyncRequestedAt = DateTime.UtcNow; inst.LastSyncError = null; }
        await _db.SaveChangesAsync();
        return Result.Done(new
        {
            ok = true, mailFromName = inst.MailFromName ?? "",
            message = inst.MailFromName is null ? "Absendername: wie im Profil." : $"Absendername: „{inst.MailFromName}“."
        });
    }

    public static Result InstanceNotFound => NoInstance;
}
