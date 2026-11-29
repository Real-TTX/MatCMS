namespace MatCMS.Cloud.Models;

/// <summary>How a profile's instances send mail. Strings on the wire and in the database, so a
/// value nobody knows yet degrades to something safe instead of to a wrong number.</summary>
public static class MailSources
{
    /// <summary>The cloud's own SMTP settings are rolled out to the instances.</summary>
    public const string Global = "global";

    /// <summary>The profile carries its own SMTP values.</summary>
    public const string Own = "own";

    /// <summary>The instances send nothing themselves: each message goes to the cloud, which spools
    /// and delivers it with its OWN sender address.</summary>
    public const string Cloud = "cloud";

    /// <summary>Where a profile's mail really goes. "Global" while MatSMTP sets the cloud's mail (MATSMTP_*, MatOS) is the
    /// RELAY: the cloud's own settings are then MatSMTP's relay user, which may send only as the cloud's ONE sender address and is
    /// reachable only on MatOS's Docker network — not a credential to hand to every site. Rolling out the stored SMTP rows instead
    /// (what "global" did) sent the sites an old configuration the cloud itself no longer uses. Through the relay the sites'
    /// mail reaches MatSMTP via the cloud; without MatSMTP "global" is what it always was.</summary>
    public static string Delivered(string? source, bool matSmtp)
    {
        var s = Normalise(source);
        return matSmtp && s == Global ? Cloud : s;
    }

    public static string Normalise(string? v) => v?.Trim().ToLowerInvariant() switch
    {
        Global => Global,
        Cloud => Cloud,
        _ => Own,
    };
}

/// <summary>
/// How far a profile keeps reaching into an instance for one payload. The instance decides what this
/// means in practice — the cloud only states the intent — but the contract is:
/// <list type="bullet">
/// <item><see cref="Keep"/> — the instance is made to match the profile on every revision. The
/// profile owns these items.</item>
/// <item><see cref="Add"/> — only what is missing is added; anything the site already has is left
/// exactly as it is, on every revision.</item>
/// <item><see cref="Once"/> — rolled out on the FIRST apply and never touched again, no matter how
/// often the profile changes afterwards. For handing a site a starting set it then owns itself.</item>
/// </list>
/// <para>The numeric values matter: <c>Keep = 0</c> so profiles migrated from the old
/// <c>Overwrite* = true</c> flags keep behaving exactly as before.</para>
/// </summary>
public enum SyncMode
{
    Keep = 0,
    Add = 1,
    Once = 2
}

/// <summary>
/// A configuration bundle plus the policy that applies to every instance assigned to it.
/// <para>The <see cref="JoinCode"/> hangs off the PROFILE, not off the cloud: an instance that
/// enrolls with a profile's code lands in that profile automatically, so rolling out N sites needs
/// no per-instance assignment step.</para>
/// <para><see cref="Revision"/> is the whole sync mechanism: it is bumped on every change, rides on
/// the heartbeat response, and an instance whose <c>AppliedRevision</c> differs pulls the config and
/// applies it. Never bump it by hand — use <c>ProfileService.TouchAsync</c>.</para>
/// </summary>
public class Profile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Enrollment code for this profile. Rotatable; rotating invalidates pending rollouts
    /// but never affects instances that already hold a token.</summary>
    public string JoinCode { get; set; } = "";

    /// <summary>When true an enrolling instance is active immediately; otherwise it waits in
    /// <see cref="InstanceStatus.Pending"/> until an operator approves it.</summary>
    public bool AutoApprove { get; set; } = true;

    /// <summary>Profile new instances fall back to when none can be resolved. Exactly one at a time
    /// (enforced by <c>ProfileService</c>).</summary>
    public bool IsDefault { get; set; }

    /// <summary>Bumped on every content/policy change. The instance compares it against its own
    /// applied revision — that is the entire "is this instance in sync?" question.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>
    /// The profile this one inherits from ("Erbt von"), or null. Everything the parent rolls out reaches this profile's
    /// instances too; what this profile carries itself is added on top and wins per identity (setting key, user name,
    /// plugin key, …). A child can add and override, never take away. See <c>ProfileInheritance</c> for the exact rules.
    /// <para>A plain column, not a navigation: the chain is resolved over the (tiny) set of profiles in memory, guarded
    /// against loops and capped at <c>ProfileInheritance.MaxDepth</c>, and a profile with children cannot be deleted.</para>
    /// </summary>
    public int? ParentId { get; set; }

    /// <summary>
    /// The sender NAME of every mail is the site's own name ("Schalksteinnarren Besigheim &lt;noreply@…&gt;") while the
    /// address stays the profile's (or the cloud's, for the relay). Part of the mail group: it only counts while
    /// <see cref="SyncSmtp"/> is on. An instance can still be given a name of its own (<see cref="Instance.MailFromName"/>).
    /// </summary>
    public bool MailFromSiteName { get; set; }

    /// <summary>A detached copy, for the effective (inherited) view of a profile — never to be saved.</summary>
    public Profile Clone() => (Profile)MemberwiseClone();

    // --- Policy (was global before profiles existed; global settings are now only the fallback) ---
    public bool AutoUpdateLocal { get; set; }
    public bool NotifyOffline { get; set; } = true;
    public bool NotifyUpdate { get; set; } = true;

    /// <summary>Comma-separated. Empty = fall back to the global recipients.</summary>
    public string? NotifyRecipients { get; set; }

    /// <summary>
    /// How much backup storage the cloud grants each instance in this profile, in GB.
    /// Null (or empty in the form) falls back to the cloud-wide default.
    ///
    /// <para>Deliberately a column on the profile and NOT a rolled-out setting: this is what the
    /// CLOUD grants, not something a site configures about itself. An instance that could read — let
    /// alone be told — its own quota would be the wrong shape entirely; the number decides which of
    /// its uploads get pushed out again, and that decision belongs to the side holding the disk.</para>
    ///
    /// <para>It sits with the policy fields rather than on the backup group's page on purpose. That
    /// page is about what gets rolled out, and opening it switches the rollout ON — an operator who
    /// only wanted to grant a customer more space would have started backing up their sites.</para>
    /// </summary>
    /// <summary>Disk ceiling in GB, FRACTIONAL (e.g. 0.1 = 100 MB). Null = the cloud-wide default.
    /// The safety net that never keeps the very last backup from fitting.</summary>
    public double? BackupQuotaGb { get; set; }

    // --- Cloud-side retention (GFS) for AUTOMATIC backups --------------------
    // How many of the instance's OWN scheduled ("auto") backups the cloud keeps, in the classic
    // grandfather-father-son shape. Manual/API uploads are exempt — never auto-pruned. Null on the
    // profile = fall back to the cloud-wide default; 0 = that tier is off. Retention is entirely a
    // CLOUD decision (it holds the disk), like the quota above, and is not rolled out to the instance.
    public int? BackupKeepDaily { get; set; }
    public int? BackupKeepWeekly { get; set; }
    public int? BackupKeepMonthly { get; set; }

    /// <summary>Absolute cap on the number of AUTO backups kept, applied on top of the GFS tiers.
    /// Null = cloud-wide default, 0 = no count cap.</summary>
    public int? BackupMaxCount { get; set; }

    // --- Which payloads this profile pushes ---------------------------------
    public bool SyncSettings { get; set; }

    /// <summary>
    /// WHERE the mail configuration comes from — <see cref="MailSources"/>: the cloud's own SMTP
    /// settings, this profile's own values, or the cloud's relay (the instance hands each message
    /// over and the cloud spools and delivers it).
    /// <para>A string rather than the old <c>UseGlobalSmtp</c> boolean, for the same reason the sync
    /// modes are strings: there turned out to be a third answer, and a boolean can only ever give
    /// two. An unknown value is read as "own", the answer that changes nothing about how a site
    /// already sends.</para>
    /// </summary>
    public string MailSource { get; set; } = MailSources.Own;

    /// <summary>
    /// Whether this profile rolls out SMTP at all. Off = the instance's own mail configuration is
    /// left alone, whatever is stored here — a settings group has to be ticked ON before it may
    /// overwrite anything on a live site, rather than silently shipping because a field was filled in
    /// once. The stored values survive an untick; only the rollout stops.
    /// </summary>
    public bool SyncSmtp { get; set; }

    /// <summary>
    /// Whether this profile rolls out the MACHINE TRANSLATION credentials (provider, API key, URL).
    /// <para>Its own group rather than free key/value rows, for the same reason SMTP has one: these
    /// are credentials, they belong together, and a group has to be switched ON before it may
    /// overwrite what a site already has.</para>
    /// <para>Which LANGUAGES a site offers is deliberately not part of it. That is a decision about
    /// the site's content, not about an account — rolling it out would silently switch languages on
    /// and off underneath pages that are written in them.</para>
    /// </summary>
    public bool SyncTranslation { get; set; }

    /// <summary>
    /// Whether this profile decides the BACKUP policy of its sites: automatic backups on or off, how
    /// often, how many to keep, what goes in — and whether the finished file is handed to the cloud.
    /// <para>Its own group for the usual reason, and one more: "back this site up every night and
    /// upload it" is the single most consequential thing a profile can switch on remotely. It has to
    /// be a deliberate act.</para>
    /// <para>What is deliberately NOT rolled out is the granular selection inside a backup (which
    /// pages, which forms). Those name items that exist on one site and nowhere else — a profile
    /// distributing them would leave every other instance backing up nothing.</para>
    /// </summary>
    public bool SyncBackup { get; set; }
    public bool SyncUsers { get; set; }

    /// <summary>Let the instance drop the built-in default <c>admin</c>/<c>admin</c> login once a real
    /// admin exists. Guarded on the instance side (default password still set + another Admin present),
    /// so it can never lock anyone out. Opt-in, and independent of the add-only user rollout — the point
    /// is to shed the well-known default after provisioning your own account.</summary>
    public bool RemoveDefaultAdmin { get; set; }

    /// <summary>
    /// The sites' switch for compiled (native) plugins: "allow", "deny" or "" = leave each site's own choice alone (the default).
    /// Native plugins run with every right of the site's process, so this is a deliberate operator decision with a wire field of its
    /// own — never a free settings row, which the sites refuse for this key. <see cref="Instance.NativePlugins"/> overrides it per site.
    /// </summary>
    public string NativePlugins { get; set; } = "";

    /// <summary>
    /// Whether the profile's sites may install from the MatCMS Store (matcms.de) themselves: "allow", "deny" or "" = no word (the default; a
    /// site with a cloud then installs only from this cloud's store). <see cref="Instance.MatcmsStore"/> overrides it per site.
    /// </summary>
    public string MatcmsStore { get; set; } = "";

    /// <summary>
    /// The sites' own MCP server (<c>/mcp</c>, where an AI client works on a site directly): "allow" (on), "deny" (off) or "" = leave each site's
    /// own switch alone (the default). A wire field of its own like <see cref="NativePlugins"/> — the site refuses the setting in free rows.
    /// <see cref="Instance.SiteMcp"/> overrides it per site. Switching it on opens nothing by itself: a client still needs a site API key.
    /// </summary>
    public string SiteMcp { get; set; } = "";

    public bool SyncPlugins { get; set; }
    public bool SyncComponents { get; set; }
    public bool SyncTemplates { get; set; }
    public bool SyncMailTemplates { get; set; }

    /// <summary>Group switch for AI: when on, assigned instances may use AI features, relayed through
    /// the cloud (the provider key stays central). Off = the sites show no AI. Like the other Sync*
    /// switches, off rolls out nothing for the group.</summary>
    public bool SyncAi { get; set; }

    /// <summary>Monthly AI token budget the cloud grants EACH assigned instance (0 or null = unlimited).
    /// The cloud vergibt it and enforces it in the relay; the instance never sees the number — same
    /// stance as <see cref="BackupQuotaGb"/> ("the side holding the resource decides"). Over the budget,
    /// the relay refuses with a reason and the site's AI features pause until the month rolls over.</summary>
    public int? AiMonthlyTokenBudget { get; set; }

    /// <summary>Always-on AI instruction/context rolled out to assigned instances: brand, tone, language,
    /// facts the model must honour on EVERY AI action. Prepended to every relayed system prompt on the
    /// site. Empty = none. Rolled out only while <see cref="SyncAi"/> is on (rides the AiTransport group).</summary>
    public string? AiInstruction { get; set; }

    /// <summary>Per-action AI guidance as a JSON map purpose→text ("assistant"/"theme"/"seo"/"plugin:{key}", e.g. "plugin:bot"). Each
    /// entry is prepended to THAT action's built-in prompt on the instance (augments, never replaces), so an
    /// operator can steer "how it builds pages" per action. Rolled out with <see cref="SyncAi"/> as
    /// <c>ai.actionGuides</c>. Empty/"{}" = only the built-in defaults.</summary>
    public string? AiActionGuidesJson { get; set; }

    /// <summary>When on, an assigned instance takes a LOCAL backup (a restore point) before applying any AI
    /// content op (MCP Stage 2) — the operator's safety switch for "let AI change my site, but keep a
    /// rollback". Rides on each op as <see cref="MatCMS.Shared.PendingContentOp.BackupFirst"/>. Independent
    /// of <see cref="SyncBackup"/> (that rolls out the backup SCHEDULE); this is only about AI changes, so it
    /// applies even to a site that does not push scheduled backups to the cloud.</summary>
    public bool BackupBeforeAiChange { get; set; }

    /// <summary>
    /// Name of the template that should be the ACTIVE design on every assigned instance. Empty means
    /// "roll the templates out but leave the choice to the site" — switching the live design of a
    /// customer's website is a decision that deserves its own switch, not a side effect of syncing.
    /// </summary>
    public string? ActivateTemplateName { get; set; }

    /// <summary>
    /// How each payload is rolled out. Defaults to <see cref="SyncMode.Keep"/> — that is what
    /// "keep in sync" means. Users are the exception: they are add-only whatever the mode says,
    /// so their mode only chooses between "keep adding" and "seed once", never overwriting.
    /// Silently rewriting local accounts, or worse removing them, is how an operator gets locked
    /// out of their own site.
    /// </summary>
    public SyncMode SettingsMode { get; set; } = SyncMode.Keep;
    public SyncMode PluginsMode { get; set; } = SyncMode.Keep;
    public SyncMode ComponentsMode { get; set; } = SyncMode.Keep;
    public SyncMode TemplatesMode { get; set; } = SyncMode.Keep;
    public SyncMode MailTemplatesMode { get; set; } = SyncMode.Keep;
    public SyncMode UsersMode { get; set; } = SyncMode.Add;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One key/value setting pushed to the instance's own settings table (SMTP and anything
/// else addressable by a MatCMS setting key).</summary>
public class ProfileSetting
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Key { get; set; } = "";
    public string? Value { get; set; }

    /// <summary>Marks values that must not be rendered back into the admin UI (SMTP password).</summary>
    public bool IsSecret { get; set; }
}

/// <summary>An admin account rolled out to every instance of the profile. The password hash is
/// produced once here and copied verbatim — the plaintext never leaves this form.</summary>
public class ProfileUser
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Username { get; set; } = "";
    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "Admin";
}

/// <summary>A plugin bundle (the exact ZIP produced by MatCMS's <c>PluginPackager.Export</c>) held
/// for rollout. <see cref="Key"/> is the identity — a same-key import updates in place on the
/// instance and runs the plugin's own <c>Migrate</c>.</summary>
public class ProfilePlugin
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>The bundle itself. Served through its own endpoint rather than inlined in the config
    /// JSON, so a profile with many plugins does not turn every sync into a multi-megabyte payload.</summary>
    public byte[] Bundle { get; set; } = [];

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A visual theme rolled out to the profile's instances. Mirrors MatCMS's <c>Template</c> field for
/// field — <see cref="Name"/> is the identity, matching how MatCMS's own backup/restore identifies
/// templates. <c>IsActive</c> is deliberately NOT carried here: which design a site runs is decided
/// by <see cref="Profile.ActivateTemplateName"/>, once, rather than by every template row claiming it.
/// </summary>
public class ProfileTemplate
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Name { get; set; } = "";

    // ---- Designer values ----
    public string AccentColor { get; set; } = "#de7e11";
    public string SecondaryColor { get; set; } = "";
    public string HeadingFont { get; set; } = "Geologica";
    public string BodyFont { get; set; } = "Inter";
    public string ButtonStyle { get; set; } = "solid";
    public string HeadingColor { get; set; } = "#010101";
    public string TextColor { get; set; } = "#1a1a1a";
    public string BackgroundColor { get; set; } = "#ffffff";
    public string AltBackground { get; set; } = "#f6f7f9";
    public string ContainerWidth { get; set; } = "1180";
    public string ButtonRadius { get; set; } = "0";
    public string HeaderBackground { get; set; } = "";
    public string HeaderTextColor { get; set; } = "";
    public string HeaderPadding { get; set; } = "16";

    // ---- Code / layout ----
    public string CustomCss { get; set; } = "";
    public string CustomJs { get; set; } = "";
    public string LayoutHtml { get; set; } = "";
    public string MenuMapJson { get; set; } = "{}";
    public string ParametersJson { get; set; } = "[]";
    public string ParamValuesJson { get; set; } = "{}";

    /// <summary>Template FORMAT version this row was authored in (MatCMS converts older ones up).</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Per-page-type layout overrides as JSON.</summary>
    public string PartsJson { get; set; } = "{}";
}

/// <summary>A reusable block type rolled out to the profile's instances. <see cref="Type"/> is the
/// identity (it is unique per instance in MatCMS).</summary>
public class ProfileComponent
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
    public string FieldsJson { get; set; } = "[]";
    public string TemplateHtml { get; set; } = "";
}

/// <summary>Wording for one kind of mail, rolled out to the profile's instances. <see cref="Key"/>
/// is the identity, the same one MatCMS uses when it asks for a mail to send.</summary>
public class ProfileMailTemplate
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }

    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>Whether the body is HTML.</summary>
    public bool IsHtml { get; set; }
}
