using MatCMS.Shared;
using System.Text.Json;
using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Pages.Admin.Profiles;

/// <summary>
/// The profile itself: general settings, policy, which payloads to roll out, and a LIST per payload.
/// Editing an individual template/component/plugin happens on its own page (Template/Component/Plugin)
/// — the same split MatCMS uses, and the reason this page stays readable.
/// <para>Every handler that changes something the instances receive ends in
/// <c>ProfileService.TouchAsync</c> — a change that does not bump the revision is a change that
/// silently never arrives.</para>
/// </summary>
public class EditModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ProfileService _profiles;
    private readonly AuthService _auth;
    private readonly BackupStore _backups;

    public EditModel(AppDbContext db, ProfileService profiles, AuthService auth, BackupStore backups)
    {
        _db = db;
        _profiles = profiles;
        _auth = auth;
        _backups = backups;
    }

    public Profile Item { get; private set; } = new();
    public List<ProfileSetting> Settings { get; private set; } = new();
    public List<ProfileUser> Users { get; private set; } = new();
    public List<ProfilePlugin> Plugins { get; private set; } = new();
    public List<ProfileComponent> Components { get; private set; } = new();
    public List<ProfileTemplate> Templates { get; private set; } = new();
    public List<ProfileMailTemplate> MailTemplates { get; private set; } = new();
    public List<Instance> Instances { get; private set; } = new();

    // --- What is available globally, and what this profile has taken from it ------------------
    public List<StorePlugin> StorePlugins { get; private set; } = new();
    public List<StoreTemplate> StoreTemplates { get; private set; } = new();
    public List<StoreComponent> StoreComponents { get; private set; } = new();
    public List<StoreMailTemplate> StoreMailTemplates { get; private set; } = new();
    public List<Models.User> GlobalUsers { get; private set; } = new();

    public HashSet<int> SelectedPlugins { get; private set; } = new();
    public HashSet<int> SelectedTemplates { get; private set; } = new();
    public HashSet<int> SelectedComponents { get; private set; } = new();
    public HashSet<int> SelectedMailTemplates { get; private set; } = new();
    public HashSet<int> SelectedUsers { get; private set; } = new();

    /// <summary>True when the profile also defines its own item of that identity — the selection is
    /// then overridden locally, and the UI says so instead of leaving the operator to work it out.</summary>
    public bool PluginOverridden(string key) => Plugins.Any(p => p.Key == key);
    public bool TemplateOverridden(string name) => Templates.Any(t => t.Name == name);
    public bool ComponentOverridden(string type) => Components.Any(c => c.Type == type);
    public bool MailTemplateOverridden(string key) => MailTemplates.Any(m => m.Key == key);
    public bool UserOverridden(string username) => Users.Any(u => u.Username == username);

    // Each payload list shows the profile's OWN items and the ones it takes from the global store in
    // one place — the operator thinks in "templates this profile rolls out", not in where a row is
    // stored. What is left over is what the "Aus Global hinzufügen" picker offers.
    public List<StorePlugin> ChosenStorePlugins => StorePlugins.Where(p => SelectedPlugins.Contains(p.Id)).ToList();
    public List<StoreTemplate> ChosenStoreTemplates => StoreTemplates.Where(t => SelectedTemplates.Contains(t.Id)).ToList();
    public List<StoreComponent> ChosenStoreComponents => StoreComponents.Where(c => SelectedComponents.Contains(c.Id)).ToList();
    public List<StoreMailTemplate> ChosenStoreMailTemplates => StoreMailTemplates.Where(m => SelectedMailTemplates.Contains(m.Id)).ToList();
    public List<Models.User> ChosenGlobalUsers => GlobalUsers.Where(u => SelectedUsers.Contains(u.Id)).ToList();

    // Tile views. Built from the SAME two sources as the tables above and in the same order, so
    // switching the view never changes what is listed — only how it looks.
    public Shared.PayloadTileList UserTiles => new(
    [
        .. ChosenGlobalUsers.Select(u => new Shared.PayloadTile(
            Url.Page("/Admin/Users/Edit", new { id = u.Id })!, u.Username, u.Email ?? "", true,
            $"{u.Username} {u.Email} {u.DisplayName}",
            NoteKey: UserOverridden(u.Username) ? "profiles.overriddenLocally" : null)),
        .. Users.Select(u => new Shared.PayloadTile(
            Url.Page("User", new { profileId = Item.Id, id = u.Id })!, u.Username, u.Email ?? "", false,
            $"{u.Username} {u.Email} {u.DisplayName}"))
    ], "profiles.noUsers");

    public Shared.PayloadTileList PluginTiles => new(
    [
        .. ChosenStorePlugins.Select(p => new Shared.PayloadTile(
            Url.Page("/Admin/Store/Plugin", new { id = p.Id })!, p.Name, $"{p.Key} · {p.Version}", true,
            $"{p.Name} {p.Key} {p.Description}",
            NoteKey: PluginOverridden(p.Key) ? "profiles.overriddenLocally" : null)),
        .. Plugins.Select(p => new Shared.PayloadTile(
            Url.Page("Plugin", new { profileId = Item.Id, id = p.Id })!, p.Name, $"{p.Key} · {p.Version}", false,
            $"{p.Name} {p.Key} {p.Description}"))
    ], "profiles.noPlugins");

    public Shared.PayloadTileList ComponentTiles => new(
    [
        .. ChosenStoreComponents.Select(c => new Shared.PayloadTile(
            Url.Page("/Admin/Store/Component", new { id = c.Id })!, c.Name, c.Type, true,
            $"{c.Name} {c.Type} {c.Description}",
            NoteKey: ComponentOverridden(c.Type) ? "profiles.overriddenLocally" : null,
            PreviewUrl: Url.Page("/Admin/ComponentPreview", new { kind = "store", id = c.Id }))),
        .. Components.Select(c => new Shared.PayloadTile(
            Url.Page("Component", new { profileId = Item.Id, id = c.Id })!, c.Name, c.Type, false,
            $"{c.Name} {c.Type} {c.Description}",
            PreviewUrl: Url.Page("/Admin/ComponentPreview", new { kind = "profile", id = c.Id })))
    ], "profiles.noComponents");

    public Shared.PayloadTileList TemplateTiles => new(
    [
        .. ChosenStoreTemplates.Select(t => new Shared.PayloadTile(
            Url.Page("/Admin/Store/Template", new { id = t.Id })!, t.Name, t.Description ?? "", true,
            t.Name, Accent: t.AccentColor,
            NoteKey: TemplateOverridden(t.Name) ? "profiles.overriddenLocally" : null,
            PreviewUrl: Url.Page("/Admin/TemplatePreview", new { kind = "store", id = t.Id }))),
        .. Templates.Select(t => new Shared.PayloadTile(
            Url.Page("Template", new { profileId = Item.Id, id = t.Id })!, t.Name,
            $"{t.HeadingFont} / {t.BodyFont}", false,
            $"{t.Name} {t.HeadingFont} {t.BodyFont}", Accent: t.AccentColor,
            NoteKey: Item.ActivateTemplateName == t.Name ? "profiles.templateActive" : null,
            PreviewUrl: Url.Page("/Admin/TemplatePreview", new { kind = "profile", id = t.Id })))
    ], "profiles.noTemplates");

    public StorePicker PluginPicker => new(Item.Id, "plugins",
        StorePlugins.Where(p => !SelectedPlugins.Contains(p.Id))
            .Select(p => new PickerItem(p.Id, p.Name, $"{p.Key} {p.Version}")).ToList());

    public StorePicker TemplatePicker => new(Item.Id, "templates",
        StoreTemplates.Where(t => !SelectedTemplates.Contains(t.Id))
            .Select(t => new PickerItem(t.Id, t.Name, t.Description ?? "")).ToList());

    public StorePicker MailTemplatePicker => new(Item.Id, "mailtemplates",
        StoreMailTemplates.Where(m => !SelectedMailTemplates.Contains(m.Id))
            .Select(m => new PickerItem(m.Id, m.Name, m.Key)).ToList());

    public StorePicker ComponentPicker => new(Item.Id, "components",
        StoreComponents.Where(c => !SelectedComponents.Contains(c.Id))
            .Select(c => new PickerItem(c.Id, c.Name, c.Type)).ToList());

    public StorePicker UserPicker => new(Item.Id, "users",
        GlobalUsers.Where(u => !SelectedUsers.Contains(u.Id))
            .Select(u => new PickerItem(u.Id, u.Username, u.Email ?? "")).ToList());

    /// <summary>One row of the strategy form: which payload, which modes it may have, what is set.</summary>
    public sealed record ModeRow(string Field, string LabelKey, string Value, string[] Options);

    /// <summary>
    /// The strategy form, driven by data so all five payloads look and behave identically. Users are
    /// the odd one out: they get no "keep" option, because the cloud never rewrites an existing
    /// account — offering the choice would promise something the instance refuses to do.
    /// </summary>
    public List<ModeRow> Modes =>
    [
        new("settingsMode", "profiles.payloadSettings", ProfileService.Wire(Item.SettingsMode), ["keep", "add", "once"]),
        new("usersMode", "profiles.payloadUsers", ProfileService.Wire(Item.UsersMode), ["add", "once"]),
        new("pluginsMode", "profiles.payloadPlugins", ProfileService.Wire(Item.PluginsMode), ["keep", "add", "once"]),
        new("componentsMode", "profiles.payloadComponents", ProfileService.Wire(Item.ComponentsMode), ["keep", "add", "once"]),
        new("templatesMode", "profiles.payloadTemplates", ProfileService.Wire(Item.TemplatesMode), ["keep", "add", "once"]),
        new("mailTemplatesMode", "profiles.payloadMailTemplates", ProfileService.Wire(Item.MailTemplatesMode), ["keep", "add", "once"])
    ];

    /// <summary>Falls back to the stored mode rather than to a default: a form that arrives without
    /// the field (an older browser cache, a partial post) must not silently reset the strategy.</summary>
    private static SyncMode ParseMode(string? raw, SyncMode fallback) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "keep" => SyncMode.Keep,
        "add" => SyncMode.Add,
        "once" => SyncMode.Once,
        _ => fallback
    };

    /// <summary>Settings that get their own SMTP form; everything else shows in the free key/value list.</summary>
    public static readonly string[] SmtpKeys =
    [
        "smtp.host", "smtp.port", "smtp.user", "smtp.password", "smtp.fromEmail", "smtp.fromName", "smtp.ssl"
    ];

    public string Setting(string key) => Settings.FirstOrDefault(s => s.Key == key)?.Value ?? "";

    /// <summary>
    /// The free key/value rows — everything that is not owned by a settings group.
    /// <para>Filtered by <see cref="ProfileService.IsGroupKey"/> rather than by a list of SMTP keys,
    /// which is what it used to be: the translation credentials were showing up BOTH as their own
    /// group row and as three raw rows underneath, and the raw ones led to the free-setting editor,
    /// which refuses to save a group key. A row that can only be looked at is worse than no row.</para>
    /// </summary>
    /// <summary>The cloud-wide default, shown as the placeholder so an empty field says what it will
    /// actually do rather than just being blank.</summary>
    public double GlobalQuotaGb { get; private set; } = BackupStore.DefaultQuotaGb;

    /// <summary>What an empty field falls back to: the default profile's value for every other profile, the
    /// built-in value (quota) or "off" (retention) for the default profile itself.</summary>
    public Profile? DefaultProfile { get; private set; }
    public static string? Fallback(int? v) => v?.ToString();

    public List<ProfileSetting> OtherSettings =>
        Settings.Where(s => !ProfileService.IsGroupKey(s.Key)).OrderBy(s => s.Key).ToList();

    /// <summary>The backup policy as stored, or the defaults — so the tab opens on something sensible
    /// rather than on zeroes nobody would want rolled out.</summary>
    public BackupSchedule BackupPolicy { get; private set; } = new();

    public bool BackupToCloud { get; private set; }

    // --- Inheritance ---------------------------------------------------------------------------
    /// <summary>The profiles this one may inherit from (never itself or one below it).</summary>
    public List<Profile> ParentChoices { get; private set; } = new();
    /// <summary>What the parent chain rolls out, folded — drives the "vom Elternprofil an" notes. Null without a parent.</summary>
    public Profile? Inherited { get; private set; }
    public string? ParentName { get; private set; }
    public List<string> Children { get; private set; } = new();
    /// <summary>One row per item the instances get: area, identity, value (secrets masked), the profile it comes from.</summary>
    /// <summary>Area = the suffix of a <c>profiles.area.*</c> text; a Value of ours is a text key too (<c>profiles.*</c>) — the view translates both.</summary>
    public List<(string Area, string Item, string Value, string From)> Effective { get; private set; } = new();

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!await LoadAsync(id)) return RedirectToPage("Index");
        DefaultProfile = Item.IsDefault ? null : await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.IsDefault);
        MissingRecommended = await _profiles.MissingRecommendedAsync(Item.Id);
        GlobalQuotaGb = Item.IsDefault ? BackupStore.DefaultQuotaGb : await _backups.DefaultQuotaGbAsync();
        await LoadInheritanceAsync();
        return Page();
    }

    private async Task LoadInheritanceAsync()
    {
        ParentChoices = await _profiles.ParentChoicesAsync(Item.Id);
        Children = await _profiles.ChildNamesAsync(Item.Id);
        if (Item.ParentId is int pid && await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid) is { } parent)
        {
            ParentName = parent.Name;
            Inherited = await ProfileInheritance.EffectiveAsync(_db, parent);
        }

        // The SAME build the instances get, so this tab cannot disagree with what arrives.
        var origins = new Dictionary<string, string>();
        var c = await _profiles.BuildConfigAsync(Item, HttpContext.RequestAborted, origins);
        string Of(string kind, string key) => origins.TryGetValue(kind + ":" + key, out var n) ? n : Item.Name;
        static bool Secret(string k) => k.Contains("password", StringComparison.OrdinalIgnoreCase) || k.Contains("apikey", StringComparison.OrdinalIgnoreCase)
            || k.Contains("secret", StringComparison.OrdinalIgnoreCase) || k.Contains("token", StringComparison.OrdinalIgnoreCase);
        static string Short(string? v) => v is null ? "" : v.Length > 80 ? v[..80] + "…" : v;
        if (c.MailTransport == "cloud") Effective.Add(("mail", "transport", "profiles.viaCloud", ""));
        foreach (var kv in (c.Settings ?? new()).OrderBy(k => k.Key))
            Effective.Add(("setting", kv.Key, Secret(kv.Key) && !string.IsNullOrEmpty(kv.Value) ? "•••" : Short(kv.Value), Of("setting", kv.Key)));
        foreach (var u in c.Users ?? new()) Effective.Add(("user", u.Username, u.Role, Of("user", u.Username)));
        foreach (var p in c.Plugins ?? new()) Effective.Add(("plugin", p.Key, p.Version, Of("plugin", p.Key)));
        foreach (var x in c.Components ?? new()) Effective.Add(("component", x.Type, x.Name, Of("component", x.Type)));
        foreach (var t in c.Templates ?? new()) Effective.Add(("template", t.Name, t.Name == c.ActivateTemplate ? "profiles.effectiveActivates" : "", Of("template", t.Name)));
        foreach (var m in c.MailTemplates ?? new()) Effective.Add(("mailtemplate", m.Key, m.Subject, Of("mail", m.Key)));
    }

    private async Task<bool> LoadAsync(int id)
    {
        var profile = await _db.Profiles.FirstOrDefaultAsync(p => p.Id == id);
        if (profile is null) return false;

        Item = profile;
        Settings = await _db.ProfileSettings.AsNoTracking().Where(s => s.ProfileId == id).ToListAsync();
        BackupPolicy = BackupSchedule.Parse(Settings.FirstOrDefault(s => s.Key == BackupSchedule.ScheduleKey)?.Value);
        BackupToCloud = Settings.FirstOrDefault(s => s.Key == BackupSchedule.ToCloudKey)?.Value == "1";
        Users = await _db.ProfileUsers.AsNoTracking().Where(u => u.ProfileId == id).OrderBy(u => u.Username).ToListAsync();
        // Never load the bundle blobs for a listing — a few plugins with assets would drag megabytes
        // through memory on every page render for nothing.
        Plugins = await _db.ProfilePlugins.AsNoTracking().Where(p => p.ProfileId == id)
            .Select(p => new ProfilePlugin
            {
                Id = p.Id, ProfileId = p.ProfileId, Key = p.Key, Name = p.Name,
                Version = p.Version, Description = p.Description, UploadedAt = p.UploadedAt
            })
            .OrderBy(p => p.Name).ToListAsync();
        Components = await _db.ProfileComponents.AsNoTracking().Where(c => c.ProfileId == id).OrderBy(c => c.Name).ToListAsync();
        // Same reasoning: a template carries a lot of text, the listing only needs its identity.
        MailTemplates = await _db.ProfileMailTemplates.AsNoTracking().Where(m => m.ProfileId == id).OrderBy(m => m.Key).ToListAsync();
        Templates = await _db.ProfileTemplates.AsNoTracking().Where(t => t.ProfileId == id)
            .Select(t => new ProfileTemplate
            {
                Id = t.Id, ProfileId = t.ProfileId, Name = t.Name,
                AccentColor = t.AccentColor, HeadingFont = t.HeadingFont, BodyFont = t.BodyFont
            })
            .OrderBy(t => t.Name).ToListAsync();
        Instances = await _db.Instances.AsNoTracking().Where(i => i.ProfileId == id).OrderBy(i => i.Name).ToListAsync();

        // Bundles and template bodies are never loaded here — the picker only needs identities.
        StorePlugins = await _db.StorePlugins.AsNoTracking()
            .Select(p => new StorePlugin { Id = p.Id, Key = p.Key, Name = p.Name, Version = p.Version, Description = p.Description })
            .OrderBy(p => p.Name).ToListAsync();
        StoreTemplates = await _db.StoreTemplates.AsNoTracking()
            .Select(t => new StoreTemplate { Id = t.Id, Name = t.Name, Description = t.Description, AccentColor = t.AccentColor })
            .OrderBy(t => t.Name).ToListAsync();
        StoreComponents = await _db.StoreComponents.AsNoTracking()
            .Select(c => new StoreComponent { Id = c.Id, Type = c.Type, Name = c.Name, Description = c.Description })
            .OrderBy(c => c.Name).ToListAsync();
        StoreMailTemplates = await _db.StoreMailTemplates.AsNoTracking()
            .Select(m => new StoreMailTemplate { Id = m.Id, Key = m.Key, Name = m.Name, Description = m.Description, Subject = m.Subject, Enabled = m.Enabled })
            .OrderBy(m => m.Key).ToListAsync();
        GlobalUsers = await _db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync();

        SelectedPlugins = (await _db.ProfileStorePlugins.AsNoTracking().Where(x => x.ProfileId == id).Select(x => x.StorePluginId).ToListAsync()).ToHashSet();
        SelectedTemplates = (await _db.ProfileStoreTemplates.AsNoTracking().Where(x => x.ProfileId == id).Select(x => x.StoreTemplateId).ToListAsync()).ToHashSet();
        SelectedComponents = (await _db.ProfileStoreComponents.AsNoTracking().Where(x => x.ProfileId == id).Select(x => x.StoreComponentId).ToListAsync()).ToHashSet();
        SelectedMailTemplates = (await _db.ProfileStoreMailTemplates.AsNoTracking().Where(x => x.ProfileId == id).Select(x => x.StoreMailTemplateId).ToListAsync()).ToHashSet();
        SelectedUsers = (await _db.ProfileGlobalUsers.AsNoTracking().Where(x => x.ProfileId == id).Select(x => x.UserId).ToListAsync()).ToHashSet();

        return true;
    }

    /// <summary>
    /// Takes entries from the global store into this profile. Additive on purpose: the operator picks
    /// from a list of what is NOT in the profile yet and adds it, exactly like creating one — removing
    /// is the row action on the list, not the absence of a tick in a form they may never have opened.
    /// </summary>
    public async Task<IActionResult> OnPostAddFromStoreAsync(int id, string kind, int[]? ids)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        var wanted = (ids ?? []).Distinct().ToList();
        if (wanted.Count == 0)
        {
            TempData["FlashError"] = "Nichts ausgewählt.";
            return RedirectToPage(new { id, tab = kind });
        }

        var added = kind switch
        {
            "plugins" => await AddAsync(_db.ProfileStorePlugins, x => x.ProfileId == id, x => x.StorePluginId,
                wanted, sid => new ProfileStorePlugin { ProfileId = id, StorePluginId = sid }),
            "templates" => await AddAsync(_db.ProfileStoreTemplates, x => x.ProfileId == id, x => x.StoreTemplateId,
                wanted, sid => new ProfileStoreTemplate { ProfileId = id, StoreTemplateId = sid }),
            "components" => await AddAsync(_db.ProfileStoreComponents, x => x.ProfileId == id, x => x.StoreComponentId,
                wanted, sid => new ProfileStoreComponent { ProfileId = id, StoreComponentId = sid }),
            "mailtemplates" => await AddAsync(_db.ProfileStoreMailTemplates, x => x.ProfileId == id, x => x.StoreMailTemplateId,
                wanted, sid => new ProfileStoreMailTemplate { ProfileId = id, StoreMailTemplateId = sid }),
            "users" => await AddAsync(_db.ProfileGlobalUsers, x => x.ProfileId == id, x => x.UserId,
                wanted, sid => new ProfileGlobalUser { ProfileId = id, UserId = sid }),
            _ => 0
        };

        if (added > 0)
        {
            await _db.SaveChangesAsync();
            await _profiles.TouchAsync(id);
        }
        TempData["Flash"] = $"{added} aus dem Store übernommen.";
        return RedirectToPage(new { id, tab = kind });
    }

    /// <summary>Drops one global entry from this profile. The entry itself stays in the store, and
    /// anything already rolled out stays on the instances — this only stops future rollouts.</summary>
    public async Task<IActionResult> OnPostRemoveFromStoreAsync(int id, string kind, int storeId)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        switch (kind)
        {
            case "plugins":
                _db.ProfileStorePlugins.RemoveRange(_db.ProfileStorePlugins.Where(x => x.ProfileId == id && x.StorePluginId == storeId));
                break;
            case "templates":
                _db.ProfileStoreTemplates.RemoveRange(_db.ProfileStoreTemplates.Where(x => x.ProfileId == id && x.StoreTemplateId == storeId));
                break;
            case "components":
                _db.ProfileStoreComponents.RemoveRange(_db.ProfileStoreComponents.Where(x => x.ProfileId == id && x.StoreComponentId == storeId));
                break;
            case "mailtemplates":
                _db.ProfileStoreMailTemplates.RemoveRange(_db.ProfileStoreMailTemplates.Where(x => x.ProfileId == id && x.StoreMailTemplateId == storeId));
                break;
            case "users":
                _db.ProfileGlobalUsers.RemoveRange(_db.ProfileGlobalUsers.Where(x => x.ProfileId == id && x.UserId == storeId));
                break;
            default:
                return RedirectToPage(new { id });
        }

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = "Aus dem Profil entfernt.";
        return RedirectToPage(new { id, tab = kind });
    }

    /// <summary>Adds the links that are not there yet and reports how many. Re-adding something the
    /// profile already has is a no-op, not a duplicate row.</summary>
    private async Task<int> AddAsync<TLink>(
        Microsoft.EntityFrameworkCore.DbSet<TLink> set,
        System.Linq.Expressions.Expression<Func<TLink, bool>> mine,
        Func<TLink, int> targetId, List<int> wanted, Func<int, TLink> create) where TLink : class
    {
        var existing = (await set.Where(mine).ToListAsync()).Select(targetId).ToHashSet();
        var fresh = wanted.Where(w => !existing.Contains(w)).ToList();
        foreach (var add in fresh) set.Add(create(add));
        return fresh.Count;
    }

    // --- General + policy ---------------------------------------------------

    public async Task<IActionResult> OnPostGeneralAsync(
        int id, string name, string? description, bool autoApprove, bool isDefault,
        bool autoUpdateLocal, bool notifyOffline, bool notifyUpdate, string? notifyRecipients,
        bool syncSettings, bool syncUsers, bool syncPlugins, bool syncComponents, bool syncTemplates,
        bool syncMailTemplates, bool removeDefaultAdmin,
        string? settingsMode, string? usersMode, string? pluginsMode, string? componentsMode, string? templatesMode,
        string? mailTemplatesMode,
        string? activateTemplateName,
        string? backupQuotaGb = null,
        string? backupKeepDaily = null, string? backupKeepWeekly = null,
        string? backupKeepMonthly = null, string? backupMaxCount = null, string? nativePlugins = null, string? parentId = null, string? matcmsStore = null, string? siteMcp = null)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        if (!string.IsNullOrWhiteSpace(name)) profile.Name = name.Trim();
        profile.Description = description?.Trim() ?? "";
        profile.AutoApprove = autoApprove;
        // Empty means "use the cloud-wide default", so it has to stay distinguishable from a number.
        // Anything that is not a positive number becomes empty rather than being stored: a zero quota
        // would delete every backup these instances own on their next upload. Fractional GB allowed
        // (0.1 = 100 MB), comma or dot.
        profile.BackupQuotaGb = BackupStore.ParseGb(backupQuotaGb) is double gb && gb > 0 ? gb : null;
        // Retention: empty = use the cloud-wide default; 0 = that tier explicitly off. So a blank field
        // stays null and only a typed number (incl. 0) is stored.
        static int? Tier(string? s) => int.TryParse(s, out var n) && n >= 0 ? n : (int?)null;
        profile.BackupKeepDaily = Tier(backupKeepDaily);
        profile.BackupKeepWeekly = Tier(backupKeepWeekly);
        profile.BackupKeepMonthly = Tier(backupKeepMonthly);
        profile.BackupMaxCount = Tier(backupMaxCount);
        profile.AutoUpdateLocal = autoUpdateLocal;
        profile.NotifyOffline = notifyOffline;
        profile.NotifyUpdate = notifyUpdate;
        profile.NotifyRecipients = string.IsNullOrWhiteSpace(notifyRecipients) ? null : notifyRecipients.Trim();
        profile.SyncSettings = syncSettings;
        profile.SyncUsers = syncUsers;
        profile.RemoveDefaultAdmin = removeDefaultAdmin;
        // Only when the form carried the field: a post without it must not quietly reset the decision.
        if (nativePlugins is not null) profile.NativePlugins = MatCMS.Shared.NativePluginsPolicy.Normalize(nativePlugins);
        if (matcmsStore is not null) profile.MatcmsStore = MatCMS.Shared.NativePluginsPolicy.Normalize(matcmsStore);
        if (siteMcp is not null) profile.SiteMcp = MatCMS.Shared.NativePluginsPolicy.Normalize(siteMcp);
        profile.SyncPlugins = syncPlugins;
        profile.SyncComponents = syncComponents;
        profile.SyncTemplates = syncTemplates;
        profile.SyncMailTemplates = syncMailTemplates;
        profile.SettingsMode = ParseMode(settingsMode, profile.SettingsMode);
        profile.PluginsMode = ParseMode(pluginsMode, profile.PluginsMode);
        profile.ComponentsMode = ParseMode(componentsMode, profile.ComponentsMode);
        profile.TemplatesMode = ParseMode(templatesMode, profile.TemplatesMode);
        profile.MailTemplatesMode = ParseMode(mailTemplatesMode, profile.MailTemplatesMode);
        // Users never offer Keep — add-only is the whole point — so anything but "once" is Add.
        profile.UsersMode = ParseMode(usersMode, profile.UsersMode) == SyncMode.Once ? SyncMode.Once : SyncMode.Add;
        profile.ActivateTemplateName = string.IsNullOrWhiteSpace(activateTemplateName) ? null : activateTemplateName.Trim();

        await _db.SaveChangesAsync();

        // Exactly one profile is the default, so this both sets and clears. Unticking the box on the
        // current default is ignored — some profile has to catch instances that resolve to none.
        if (isDefault && !profile.IsDefault) await _profiles.SetDefaultAsync(id);

        // "Erbt von": only when the form carried the field. A loop or too deep a chain is refused, the rest is saved.
        if (parentId is not null && await _profiles.SetParentAsync(id, int.TryParse(parentId, out var pid) ? pid : null) is { } problem)
        {
            await _profiles.TouchAsync(id);
            TempData["FlashError"] = "Gespeichert, aber „Erbt von“ nicht: " + problem;
            return RedirectToPage(new { id });
        }

        await _profiles.TouchAsync(id);
        TempData["Flash"] = "Profil gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRotateCodeAsync(int id)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        var code = await _profiles.RotateJoinCodeAsync(profile);
        TempData["Flash"] = $"Neuer Join-Code: {code}";
        return RedirectToPage(new { id, tab = "general" });
    }

    // --- Backup payload -----------------------------------------------------

    /// <summary>
    /// Saves the backup policy. Its own handler, and therefore its own form: every tab on this page
    /// posts only its own fields, so saving on Allgemein cannot carry a stale — or empty — copy of
    /// the backup values along with it.
    /// <para>This used to be a page of its own whose save button reached back into the form with
    /// <c>form="editor-form"</c>, because the "Aus Profil entfernen" form could not be nested inside
    /// the editor. As a tab the two forms are plain siblings, so nothing has to sit outside the form
    /// it belongs to — a field that does would not be submitted at all and would arrive here empty.</para>
    /// </summary>
    public async Task<IActionResult> OnPostBackupAsync(
        int id, bool enabled, int intervalHours, int retain,
        bool templates, bool pages, bool menus, bool settings, bool submissions, bool forms, bool assets,
        bool plugins, bool pluginAssets, bool toCloud)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        // Saving this tab is what puts the group into the profile; the row's delete is what takes it
        // out again. That decision is not a checkbox halfway down the form.
        profile.SyncBackup = true;

        var cfg = new BackupSchedule
        {
            Enabled = enabled,
            // Clamped rather than trusted: the instance runs `Math.Max(1, IntervalHours)` anyway, so a
            // zero here would silently become hourly on every site instead of what was typed.
            IntervalHours = Math.Clamp(intervalHours, 1, 24 * 30),
            Retain = Math.Clamp(retain, 1, 100),
            Templates = templates, Pages = pages, Menus = menus, Settings = settings,
            Submissions = submissions, Forms = forms, Assets = assets, Plugins = plugins,
            PluginAssets = pluginAssets,
        };

        await UpsertSettingAsync(id, BackupSchedule.ScheduleKey, JsonSerializer.Serialize(cfg));
        await UpsertSettingAsync(id, BackupSchedule.ToCloudKey, toCloud ? "1" : "0");

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = "Backup-Einstellungen gespeichert.";
        return RedirectToPage(new { id, tab = "backup" });
    }

    /// <summary>Stops rolling the policy out. The stored values survive, and — more importantly —
    /// nothing is switched off on the instances: a site that was backing itself up keeps doing so.
    /// Taking a payload out of a profile has never meant undoing it on live sites.</summary>
    public async Task<IActionResult> OnPostBackupRemoveAsync(int id)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        profile.SyncBackup = false;
        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = "Backup-Einstellungen werden von diesem Profil nicht mehr ausgerollt.";
        return RedirectToPage(new { id, tab = "settings" });
    }

    /// <summary>Turns the AI group on for this profile and sets the monthly token budget per instance
    /// (empty/0 = unlimited). Saving this tab adds the group; the remove button takes it out. The
    /// provider key is NOT here — it lives centrally on the cloud (Einstellungen → KI).</summary>
    public async Task<IActionResult> OnPostAiAsync(int id, bool enabled, string? budget, string? instruction, bool backupBeforeAiChange,
        string? guideAssistant, string? guideTheme, string? guideSeo, string? guideBot)
    {
        var profile = await _db.Profiles.FindAsync(id);
        if (profile is null) return RedirectToPage("Index");

        // One checkbox drives it: ticked = roll AI out (SyncAi), unticked = stop (instances fall back to
        // "off" on the next sync — like mail, this group resets rather than leaving a site pointed at a
        // relay it may no longer use). The provider key is NOT here — it lives centrally on the cloud.
        profile.SyncAi = enabled;
        profile.AiMonthlyTokenBudget = int.TryParse((budget ?? "").Trim(), out var b) && b > 0 ? b : null;
        // Always-on context prepended to every AI prompt on assigned sites (brand/tone/language/facts).
        profile.AiInstruction = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim();
        // Safety switch for MCP content ops: take a local backup on the site before applying an AI change.
        // Read live at heartbeat-offer time (not rolled out via config), so it needs no revision bump.
        profile.BackupBeforeAiChange = backupBeforeAiChange;

        // Per-action guidance: keep only non-empty entries; store as a compact JSON map (null when all empty
        // so an unset profile stays clean). Rolled out with the AI group; TouchAsync below bumps the revision.
        var guides = new Dictionary<string, string>();
        void Add(string key, string? val) { var t = (val ?? "").Trim(); if (t.Length > 0) guides[key] = t; }
        // Entries this form has no field for (another plugin's "plugin:{key}") are kept; the two generators' keys are not —
        // the AI assistant replaced them (CMS 1.14) and their guidance went into its field.
        try
        {
            var old = string.IsNullOrWhiteSpace(profile.AiActionGuidesJson) ? null
                : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(profile.AiActionGuidesJson);
            foreach (var (k, v) in old ?? new())
                if (k is not ("pagegen" or "sitegen" or "assistant" or "theme" or "seo" or "plugin:bot")) Add(k, v);
        }
        catch (System.Text.Json.JsonException) { /* a broken map is rewritten from the form */ }
        Add("assistant", guideAssistant);
        Add("theme", guideTheme);
        Add("seo", guideSeo);
        Add("plugin:bot", guideBot);
        profile.AiActionGuidesJson = guides.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(guides);

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = enabled ? "KI ist für dieses Profil aktiv." : "KI ist für dieses Profil deaktiviert.";
        return RedirectToPage(new { id, tab = "ai" });
    }

    private async Task UpsertSettingAsync(int profileId, string key, string value)
    {
        var row = await _db.ProfileSettings.FirstOrDefaultAsync(s => s.ProfileId == profileId && s.Key == key);
        if (row is null)
        {
            row = new ProfileSetting { ProfileId = profileId, Key = key };
            _db.ProfileSettings.Add(row);
        }
        row.Value = value;
        row.IsSecret = false;
    }

    // --- Settings payload ---------------------------------------------------

    /// <summary>Recommended settings this profile does not carry.</summary>
    public List<InstanceSettingCatalog.Entry> MissingRecommended { get; private set; } = new();

    public async Task<IActionResult> OnPostAddRecommendedAsync(int id)
    {
        var added = await _profiles.AddRecommendedAsync(id);
        TempData["Flash"] = added == 0 ? "Alle empfohlenen Einstellungen sind bereits vorhanden." : $"{added} empfohlene Einstellung(en) ergänzt.";
        return RedirectToPage(new { id, tab = "settings" });
    }

    public async Task<IActionResult> OnPostDeleteSettingAsync(int id, int settingId)
    {
        var row = await _db.ProfileSettings.FirstOrDefaultAsync(s => s.Id == settingId && s.ProfileId == id);
        if (row is not null)
        {
            _db.ProfileSettings.Remove(row);
            await _db.SaveChangesAsync();
            await _profiles.TouchAsync(id);
        }
        return RedirectToPage(new { id, tab = "settings" });
    }

    // --- Users payload ------------------------------------------------------


    public async Task<IActionResult> OnPostDeleteUserAsync(int id, int userId)
    {
        var row = await _db.ProfileUsers.FirstOrDefaultAsync(u => u.Id == userId && u.ProfileId == id);
        if (row is not null)
        {
            _db.ProfileUsers.Remove(row);
            await _db.SaveChangesAsync();
            await _profiles.TouchAsync(id);
            // Deliberately not propagated: users are add-only on the instance, so removing one here
            // stops future rollouts but never deletes the account on a running site.
            TempData["Flash"] = "Benutzer aus dem Profil entfernt. Bereits ausgerollte Konten bleiben auf den Instanzen bestehen.";
        }
        return RedirectToPage(new { id, tab = "users" });
    }

    // --- Plugin upload ------------------------------------------------------
    // Editing an uploaded plugin happens on the Plugin page; this only takes new bundles in.



    // --- Template import ----------------------------------------------------

    /// <summary>
    /// Takes the JSON that MatCMS's template editor exports (*Template → Als JSON exportieren*), so a
    /// theme can be designed on a real site and rolled out from here without retyping it.
    /// </summary>
    public async Task<IActionResult> OnPostImportTemplateAsync(int id, string? templateJson)
    {
        if (string.IsNullOrWhiteSpace(templateJson))
        {
            TempData["FlashError"] = "Bitte das Template-JSON einfügen.";
            return RedirectToPage(new { id, tab = "templates" });
        }

        ProfileTemplate parsed;
        try
        {
            using var doc = JsonDocument.Parse(templateJson);
            var root = doc.RootElement;

            var name = JsonImport.Text(root, "Name").Trim();
            if (name.Length == 0)
            {
                TempData["FlashError"] = "Im JSON fehlt der Name.";
                return RedirectToPage(new { id, tab = "templates" });
            }

            parsed = new ProfileTemplate
            {
                Name = name,
                AccentColor = JsonImport.Text(root, "AccentColor", "#de7e11"),
                SecondaryColor = JsonImport.Text(root, "SecondaryColor"),
                HeadingFont = JsonImport.Text(root, "HeadingFont", "Geologica"),
                BodyFont = JsonImport.Text(root, "BodyFont", "Inter"),
                ButtonStyle = JsonImport.Text(root, "ButtonStyle", "solid"),
                HeadingColor = JsonImport.Text(root, "HeadingColor", "#010101"),
                TextColor = JsonImport.Text(root, "TextColor", "#1a1a1a"),
                BackgroundColor = JsonImport.Text(root, "BackgroundColor", "#ffffff"),
                AltBackground = JsonImport.Text(root, "AltBackground", "#f6f7f9"),
                ContainerWidth = JsonImport.Text(root, "ContainerWidth", "1180"),
                ButtonRadius = JsonImport.Text(root, "ButtonRadius", "0"),
                HeaderBackground = JsonImport.Text(root, "HeaderBackground"),
                HeaderTextColor = JsonImport.Text(root, "HeaderTextColor"),
                HeaderPadding = JsonImport.Text(root, "HeaderPadding", "16"),
                CustomCss = JsonImport.Text(root, "CustomCss"),
                CustomJs = JsonImport.Text(root, "CustomJs"),
                LayoutHtml = JsonImport.Text(root, "LayoutHtml"),
                MenuMapJson = JsonImport.Raw(root, "MenuMapJson", "{}"),
                ParametersJson = JsonImport.Raw(root, "ParametersJson", "[]"),
                ParamValuesJson = JsonImport.Raw(root, "ParamValuesJson", "{}"),
                SchemaVersion = JsonImport.Int(root, "SchemaVersion", 1),
                PartsJson = JsonImport.Raw(root, "PartsJson", "{}")
            };
        }
        catch (Exception ex)
        {
            TempData["FlashError"] = $"Das JSON konnte nicht gelesen werden: {ex.Message}";
            return RedirectToPage(new { id, tab = "templates" });
        }

        var existing = await _db.ProfileTemplates.FirstOrDefaultAsync(t => t.ProfileId == id && t.Name == parsed.Name);
        if (existing is null)
        {
            parsed.ProfileId = id;
            _db.ProfileTemplates.Add(parsed);
        }
        else
        {
            parsed.Id = existing.Id;
            parsed.ProfileId = id;
            _db.Entry(existing).CurrentValues.SetValues(parsed);
        }

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = $"Template \"{parsed.Name}\" importiert.";
        return RedirectToPage(new { id, tab = "templates" });
    }

    /// <summary>
    /// Imports a component from the JSON a component editor exports. Same shape on both sides, so a
    /// component built on an instance can be pasted straight into a profile.
    /// <para>The TYPE is the identity: importing one that already exists updates it in place rather
    /// than creating a second row the sync would then fight over.</para>
    /// </summary>
    public async Task<IActionResult> OnPostImportComponentAsync(int id, string? componentJson)
    {
        using var doc = JsonImport.TryParse(componentJson);
        if (doc is null)
        {
            TempData["FlashError"] = "Bitte gültiges Komponenten-JSON einfügen.";
            return RedirectToPage(new { id, tab = "components" });
        }

        var root = doc.RootElement;
        var type = JsonImport.Text(root, "Type").Trim().ToLowerInvariant();
        var name = JsonImport.Text(root, "Name").Trim();
        if (type.Length == 0 || name.Length == 0)
        {
            TempData["FlashError"] = "Im JSON fehlen Typ oder Name.";
            return RedirectToPage(new { id, tab = "components" });
        }

        var row = await _db.ProfileComponents.FirstOrDefaultAsync(c => c.ProfileId == id && c.Type == type);
        if (row is null)
        {
            row = new ProfileComponent { ProfileId = id, Type = type };
            _db.ProfileComponents.Add(row);
        }
        row.Name = name;
        row.Description = JsonImport.Text(root, "Description");
        row.Icon = JsonImport.Text(root, "Icon");
        row.FieldsJson = JsonImport.Raw(root, "FieldsJson", "[]");
        row.TemplateHtml = JsonImport.Text(root, "TemplateHtml");

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = $"Komponente \"{row.Name}\" importiert.";
        return RedirectToPage(new { id, tab = "components" });
    }

    /// <summary>
    /// Imports a user from JSON. The password arrives as a HASH — the same value the sync carries, so
    /// an account can be moved between profiles without anybody handling the plaintext. A JSON
    /// without one is refused rather than creating an account nobody can log into.
    /// </summary>
    public async Task<IActionResult> OnPostImportUserAsync(int id, string? userJson)
    {
        using var doc = JsonImport.TryParse(userJson);
        if (doc is null)
        {
            TempData["FlashError"] = "Bitte gültiges Benutzer-JSON einfügen.";
            return RedirectToPage(new { id, tab = "users" });
        }

        var root = doc.RootElement;
        var username = JsonImport.Text(root, "Username").Trim();
        var hash = JsonImport.Text(root, "PasswordHash").Trim();
        if (username.Length == 0 || hash.Length == 0)
        {
            TempData["FlashError"] = "Im JSON fehlen Benutzername oder Passwort-Hash.";
            return RedirectToPage(new { id, tab = "users" });
        }

        var row = await _db.ProfileUsers.FirstOrDefaultAsync(u => u.ProfileId == id && u.Username == username);
        if (row is null)
        {
            row = new ProfileUser { ProfileId = id, Username = username };
            _db.ProfileUsers.Add(row);
        }
        row.Email = JsonImport.Text(root, "Email");
        row.DisplayName = JsonImport.Text(root, "DisplayName");
        row.PasswordHash = hash;
        row.Role = JsonImport.Text(root, "Role", "Admin");

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = $"Benutzer \"{row.Username}\" importiert.";
        return RedirectToPage(new { id, tab = "users" });
    }

    /// <summary>Imports mail wording into this profile. The KEY is the identity, so re-importing
    /// replaces the wording rather than adding a second row the instance would have to choose
    /// between.</summary>
    public async Task<IActionResult> OnPostImportMailTemplateAsync(int id, string? mailJson)
    {
        using var doc = JsonImport.TryParse(mailJson);
        if (doc is null)
        {
            TempData["FlashError"] = "Bitte gültiges Vorlagen-JSON einfügen.";
            return RedirectToPage(new { id, tab = "mailtemplates" });
        }

        var root = doc.RootElement;
        var key = JsonImport.Text(root, "Key").Trim();
        var subject = JsonImport.Text(root, "Subject").Trim();
        if (key.Length == 0 || subject.Length == 0)
        {
            TempData["FlashError"] = "Im JSON fehlen Schlüssel oder Betreff.";
            return RedirectToPage(new { id, tab = "mailtemplates" });
        }

        var row = await _db.ProfileMailTemplates.FirstOrDefaultAsync(m => m.ProfileId == id && m.Key == key);
        if (row is null)
        {
            row = new ProfileMailTemplate { ProfileId = id, Key = key };
            _db.ProfileMailTemplates.Add(row);
        }
        var name = JsonImport.Text(root, "Name").Trim();
        row.Name = name.Length > 0 ? name : key;
        row.Description = JsonImport.Text(root, "Description");
        row.Subject = subject;
        row.Body = JsonImport.Text(root, "Body");
        row.Enabled = !string.Equals(JsonImport.Raw(root, "Enabled", "true"), "false", StringComparison.OrdinalIgnoreCase);
        // Absent reads as plain text: that is what every template was before the format existed.
        row.IsHtml = string.Equals(JsonImport.Raw(root, "IsHtml", "false"), "true", StringComparison.OrdinalIgnoreCase);

        await _db.SaveChangesAsync();
        await _profiles.TouchAsync(id);
        TempData["Flash"] = $"Vorlage \"{row.Name}\" importiert.";
        return RedirectToPage(new { id, tab = "mailtemplates" });
    }
}
