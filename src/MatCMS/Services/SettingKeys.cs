namespace MatCMS.Services;

public static class SettingKeys
{
    public const string SiteName = "SiteName";
    public const string LogoUrl = "LogoUrl";
    /// <summary>The logo for the DARK back office (a light-text twin of <see cref="LogoUrl"/>); empty = the light logo is shown in both schemes.</summary>
    public const string LogoDarkUrl = "LogoDarkUrl";
    public const string FaviconUrl = "FaviconUrl";
    public const string TopBarLink1Text = "TopBarLink1Text";
    public const string TopBarLink1Url = "TopBarLink1Url";
    public const string TopBarLink2Text = "TopBarLink2Text";
    public const string TopBarLink2Url = "TopBarLink2Url";
    public const string FooterText = "FooterText";
    /// <summary>The footer text of ONE content language ("FooterText.en"); empty or absent = <see cref="FooterText"/>, which stays the
    /// text of the default language and of every language without its own. A plain row, so backups carry it like any setting.</summary>
    public static string FooterTextFor(string locale) => FooterText + "." + locale;
    public const string ContactRecipient = "ContactRecipient";

    // Error handling: slug of the page shown for 404 / server errors (empty = built-in default).
    public const string NotFoundPage = "error.notFoundPage";
    public const string ErrorPage = "error.errorPage";

    // i18n: comma-separated list of ACTIVE content languages (besides the always-on default "de"),
    // e.g. "en,fr". Managed under Settings → Sprachen. Only routable codes count (Localizer).
    public const string Languages = "i18n.languages";
    /// <summary>The dashboard layout new and unconfigured users get (an admin can save his own as the default) — same JSON as <c>User.DashboardJson</c>.</summary>
    public const string DashboardLayout = "dashboard.layout";

    // i18n: the DEFAULT (root) content language served at prefix-less URLs. Empty = "de". Applied at
    // startup (Localizer.SetDefaultCulture) → a change needs an app restart. Managed under Settings → Sprachen.
    public const string DefaultLanguage = "i18n.default";
    // i18n: the "Standardroute" — is the default language served at "/" (empty or "1", the behaviour every site had) or under its own
    // prefix like the others ("0": "/" sends to "/de", "/kontakt" to "/de/kontakt")? Read at startup AND switched live by the settings
    // page (Localizer.SetDefaultAtRoot); written elsewhere (restore, cloud op) it takes effect with the next start.
    public const string DefaultAtRoot = "i18n.rootRoute";

    // Machine translation (Settings → Sprachen): provider "deepl" | "libretranslate" | "" (off).
    // DeepL free keys end in ":fx" (api-free.deepl.com); LibreTranslate needs a reachable URL
    // (self-hosted container or public instance), key optional.
    public const string TranslateProvider = "translate.provider";
    public const string TranslateApiKey = "translate.apiKey";
    public const string TranslateUrl = "translate.url";

    // The starter content the seeder has already offered this site, one `kind:name` per line (DbSeeder), the footer made from its name among it. A restore
    // MERGES it with the backup's: an older backup without it must not make the next start put deleted templates back.
    public const string SeedOffered = "seed.offered";

    // Native plugins (compiled DLLs, loaded into the process with all of its rights — there is no sandbox):
    // "1" = allowed. OFF by default; the operator of the site decides, and a cloud profile can roll it out.
    public const string AllowNativePlugins = "plugins.allowNative";

    // The site's own MCP server at /mcp (Services/Mcp/SiteMcpServer.cs): "1" = on. OFF by default. It is a door into the whole content of
    // the site for whoever holds a key with core rights, so only the site's own admin opens it (Admin → API-Schlüssel) — never a cloud
    // rollout, a content operation or a restore (Protected), and a backup does not carry it (NotInBackup): a copy elsewhere starts closed.
    public const string McpEnabled = "mcp.enabled";

    // The MatCMS Store (matcms.de), see MatcmsStoreClient. MatcmsStore = the site's OWN switch, used while no cloud is connected: anything
    // but "0" = may install from it (on by default). MatcmsStoreCloud = the cloud operator's word for a connected site ("1" = allowed),
    // written ONLY by CloudSyncService from InstanceConfig.MatcmsStore; never written = not allowed. Both protected (below).
    public const string MatcmsStore = "store.matcms";
    public const string MatcmsStoreCloud = "store.matcmsCloud";

    // SEO: "true" serves /sitemap.xml (+ a /robots.txt that references it); anything else = off.
    public const string SitemapEnabled = "sitemap.enabled";

    // The admin bar over the public site for signed-in admins: "0" = off, anything else = on (default).
    // A free key, so a cloud profile can roll it out; each user can override it in their account.
    public const string AdminBar = "site.adminBar";

    // Optional public base URL (e.g. "https://example.com") used for absolute links in the sitemap /
    // robots.txt. Empty = derive from the request (only correct when not behind a scheme-changing proxy).
    public const string CanonicalUrl = "site.canonicalUrl";

    /// <summary>Domain routing (Settings → Domains, <see cref="MatCMS.Services.DomainRoutes"/>): one line per further domain, <c>host | /path | umleiten</c> —
    /// <c>docs.matmon.eu | /docs</c> shows the site's <c>/docs</c> part under that domain. A free key, so a cloud profile or instance config can roll it out.</summary>
    public const string DomainRouting = "site.domainRoutes";

    /// <summary>Settings → Domains.</summary>
    public static readonly string[] Domains = [DomainRouting];

    /// <summary>"1" lets visitors create their own guest-area account on <c>/registrieren</c>. Off unless the operator ticks it: until then only an
    /// administrator creates accounts, as always. A plugin that creates accounts for its own purpose (a shop's checkout) is not bound by it.</summary>
    public const string MembersSelfRegistration = "members.selfRegistration";

    /// <summary>
    /// "This site sits behind a proxy that terminates TLS."
    /// <para>Without it the app only sees the unencrypted hop to the proxy and builds every absolute
    /// address it emits — redirects above all — with http://. A browser on an https page then refuses
    /// them; the cloud's embedded view is where that shows up first, because a redirect to the login
    /// page turns into blocked mixed content.</para>
    /// <para>A SETTING and not only the environment variable, because it can then be rolled out from
    /// a cloud profile to a whole fleet at once — which is how a fleet gets this wrong: everywhere,
    /// for the same reason, on the same day.</para>
    /// </summary>
    public const string BehindHttpsProxy = "site.behindHttpsProxy";

    /// <summary>"1" = this instance is meant to be logged into inside the cloud admin's iframe, so its
    /// auth and antiforgery cookies switch to <c>SameSite=None; Secure</c>. A SETTING, not only the old
    /// <c>MatCms:EmbedAuth</c> env var, so the cloud can roll it out per profile — no container env
    /// editing. Requires HTTPS (a None cookie without Secure is rejected); a change takes effect on the
    /// next instance start, which the cloud can trigger for the instances it manages.</summary>
    public const string EmbedAuth = "site.embedAuth";

    /// <summary>"1" = show a "Mit Cloud anmelden" button on the login page and enable the SSO flow
    /// (/sso/start + /sso/callback): a user signs in with their MatCMS.Cloud account. Only works when
    /// this instance is connected to a cloud. A rollable DB setting (not env), like <see cref="EmbedAuth"/>
    /// — the cloud can switch it on per profile. Local login always stays available.</summary>
    public const string SsoEnabled = "sso.enabled";

    /// <summary>"1" = every back-office admin must set up two-factor auth; one who has not is funnelled
    /// to the enrolment page on their next admin request (forced setup, not a lock-out). Optional per
    /// account otherwise. A rollable DB setting (not env), like <see cref="SsoEnabled"/> — the cloud can
    /// switch it on for a whole fleet from a profile. The prefix is deliberately NOT one of the
    /// group-key prefixes (smtp./translate./backup./mail.transport) so it rides the free-settings
    /// rollout.</summary>
    public const string Require2fa = "security.require2fa";

    // "1" once the setup wizard has been completed (drives the dashboard prompt).
    public const string SetupComplete = "setup.complete";

    /// <summary>
    /// Whether the site still needs the setup wizard: not once it was completed, and not on a site a cloud set up — a profile that was applied
    /// (<see cref="CloudAppliedRevision"/> above 0) brought the admin, the theme, the mail and the settings the wizard asks for, so its "Welcome! Set
    /// up …" on a freshly provisioned instance only sent the operator through steps that were already done. The wizard itself stays reachable.
    /// </summary>
    public static bool IsSetupDone(Func<string, string?> get) =>
        get(SetupComplete) == "1" || (int.TryParse(get(CloudAppliedRevision), out var revision) && revision > 0);

    /// <summary>Site-wide DEFAULT anti-spam level for forms ("0".."3"; empty = "1"). A form may override
    /// it with its own <c>Form.SpamLevel</c>. A SETTING (not env) so the cloud can roll one policy out to
    /// a whole fleet — see <see cref="FormGuard"/>. 0 off, 1 invisible, 2 +proof-of-work, 3 +captcha.</summary>
    public const string AntiSpamLevel = "antispam.level";

    // Maintenance / "coming soon" mode (Settings → Wartung). When on, public visitors get a themed
    // maintenance page (HTTP 503); admins bypass it. Title/message are editable here; the standard page
    // uses the active template's colours and can be overridden via its "maintenance.html" layout part.
    public const string MaintenanceEnabled = "maintenance.enabled"; // "1" = on
    public const string MaintenanceTitle = "maintenance.title";
    public const string MaintenanceMessage = "maintenance.message";
    /// <summary>PBKDF2 hash of the PIN/password that lets a visitor past the maintenance page (<see cref="MaintenanceAccess"/>);
    /// empty = no way past. Set on this site only: protected from every outside writer and in no backup — a short PIN's hash
    /// is guessed offline in seconds, and a backup travels.</summary>
    public const string MaintenancePin = "maintenance.pinHash";
    /// <summary>A note for the site's admins about the maintenance (why, until when, who to ask). Shown only in the back office — on the
    /// dashboard and in the dialog that asks an admin to confirm a change made by somebody else (<see cref="MaintenanceNotice"/>).</summary>
    public const string MaintenanceNote = "maintenance.note";
    /// <summary>Who last changed the maintenance mode in Settings → Wartung, when, and to what (<see cref="MaintenanceNotice"/>). In no backup:
    /// a restore that changes the mode must read as a change from outside, not as the change the backup's admin once made.</summary>
    public const string MaintenanceLastChange = "maintenance.lastChange";

    // Custom code / tracking (own tab under Settings). Raw HTML injected site-wide.
    public const string CodeHead = "code.head";           // before </head>
    public const string CodeBodyStart = "code.bodyStart"; // right after <body>
    public const string CodeBodyEnd = "code.bodyEnd";     // before </body>
    public const string AnalyticsGa4 = "analytics.ga4";   // GA4 Measurement-ID (G-XXXXXXX) → auto-snippet

    // SMTP / e-mail settings (own tab under Settings; kept out of `All` so each form saves only its own keys).
    /// <summary>How this site sends mail: "smtp" (itself) or "cloud" (hand each message to the
    /// connected cloud, which spools and delivers it). Written by the cloud sync when a profile
    /// decides it; absent means smtp, which is what every site did before the relay existed.</summary>
    public const string MailTransport = "mail.transport";

    /// <summary>How this site uses AI: "cloud" (relay each model call through the connected cloud, which
    /// holds the provider key) or "off"/empty (no AI features). Rolled out from a profile's AI group —
    /// never a free key and never the key itself — same shape as <see cref="MailTransport"/>. Read via
    /// SiteContext.Get; the whole AI feature is gated on it.</summary>
    public const string AiTransport = "ai.transport";

    /// <summary>An always-on instruction/context the cloud rolled out for this site's AI (brand, tone,
    /// language, facts). Prepended to every relayed AI system prompt. Empty = none. Set only via the
    /// cloud profile — never edited on the instance.</summary>
    public const string AiInstruction = "ai.instruction";

    /// <summary>Per-action AI guidance rolled out from the cloud profile: a JSON map purpose→text
    /// ("assistant", "theme", "seo", "plugin:{key}" — e.g. "plugin:bot"), each augmenting that use's own prompt. Empty = none.
    /// Set only via the cloud profile — never edited on the instance.</summary>
    public const string AiActionGuides = "ai.actionGuides";

    /// <summary>"Über diese Website" (Einstellungen → KI): what EVERY use of AI on this site is told — brand, tone, form of
    /// address, facts. Edited on the site, so it works without a cloud; the cloud's <see cref="AiInstruction"/> comes before it.
    /// Not under <c>ai.</c> (the cloud's group) and not one of the AI keys of <see cref="AiOwn"/>: it is content and travels in
    /// a backup. How ONE helper works (the assistant's <see cref="AssistantPrompt"/>, the bot's own setting) is not in here.</summary>
    public const string AiSiteContext = "site.aiContext";

    /// <summary>The AI assistant's basic instruction (Admin → KI-Assistent → Grundanweisung), edited ON the site: how it
    /// works, what it may and may not do. Empty = the built-in default (<c>AssistantPrompt.Default</c>). Not under
    /// <c>ai.</c> on purpose — that prefix is the cloud profile's group, and a rollout must never overwrite what the
    /// site's own editor wrote here. The cloud's <see cref="AiInstruction"/> still rides along, ahead of it.</summary>
    public const string AssistantPrompt = "assistant.prompt";

    /// <summary>The site's OWN AI provider, set on the site (Einstellungen → KI), so AI works without a cloud: "" = through the
    /// cloud (when its profile switches AI on, <see cref="AiTransport"/>), "openai" = an API key (OpenAI or any compatible
    /// server, e.g. DeepSeek), "chatgpt" = a signed-in ChatGPT account (device code, like Codex). Own keys, not under <c>ai.</c>:
    /// a cloud rollout writes that group and must never switch off what the site's operator set up here.</summary>
    public const string AiOwnProvider = "assistant.provider";
    public const string AiOwnBaseUrl = "assistant.apiBaseUrl";
    public const string AiOwnModel = "assistant.apiModel";
    /// <summary>The API key, DataProtection-encrypted (purpose <c>MatCMS.AiSecrets</c>) — readable only by this installation.</summary>
    public const string AiOwnApiKey = "assistant.apiKey";
    public const string AiOwnChatGptModel = "assistant.chatgptModel";
    /// <summary>The ChatGPT sign-in (token document), DataProtection-encrypted. Its refresh token ROTATES and may be used once —
    /// a copy on another site would invalidate this one on its first renewal, which is why it is in no backup.</summary>
    public const string AiOwnChatGptTokens = "assistant.chatgptTokens";

    /// <summary>The site's own AI connection: configured HERE and nowhere else. Never in a backup (a key and a sign-in belong to
    /// this installation, and its encryption keys could not read them anywhere else), and protected from every outside writer.</summary>
    public static readonly string[] AiOwn = [AiOwnProvider, AiOwnBaseUrl, AiOwnModel, AiOwnApiKey, AiOwnChatGptModel, AiOwnChatGptTokens,
        AiProfiles, AiActiveProfile];

    /// <summary>The site's AI PROFILES (JSON list, see <c>OwnAi.Profile</c>): several connections kept side by side — "DeepSeek Flash",
    /// "OpenRouter free" — of which one is used. Each key inside is encrypted on its own. While this setting is absent, the single
    /// connection of the keys above is read as the one profile (sites set up before profiles existed).</summary>
    public const string AiProfiles = "assistant.profiles";
    /// <summary>Id of the profile in use; empty = no own profile, the cloud's relay (when the cloud switched AI on).</summary>
    public const string AiActiveProfile = "assistant.activeProfile";

    /// <summary>Each ChatGPT profile signs in on its own: its token document lives under this prefix + the profile id (encrypted, like
    /// <see cref="AiOwnChatGptTokens"/>, which is the one sign-in of a site from before — the first ChatGPT profile that needs it takes it over).</summary>
    public const string AiChatGptTokensPrefix = "assistant.chatgptTokens.";
    public static string AiChatGptTokensOf(string profileId) => AiChatGptTokensPrefix + profileId;

    /// <summary>One of the site's own AI keys (the fixed ones or a profile's sign-in) — never in a backup.</summary>
    /// <summary>Keys a backup never carries: the site's own AI keys and the maintenance PIN's hash.</summary>
    public static bool NotInBackup(string? key) => IsAiOwn(key) || string.Equals(key, MaintenancePin, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, McpEnabled, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, MaintenanceLastChange, StringComparison.OrdinalIgnoreCase);

    public static bool IsAiOwn(string? key) => key is not null
        && (AiOwn.Contains(key, StringComparer.OrdinalIgnoreCase) || key.StartsWith(AiChatGptTokensPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>A key no outside writer may set (<see cref="Protected"/> plus the profiles' sign-ins).</summary>
    public static bool IsProtected(string? key) => key is not null
        && (Protected.Contains(key, StringComparer.OrdinalIgnoreCase) || key.StartsWith(AiChatGptTokensPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether finished backups are handed to the connected cloud. Off unless somebody says
    /// otherwise — uploading a customer's whole site somewhere is a decision, not a default.</summary>
    public const string BackupToCloud = "backup.toCloud";

    public const string SmtpHost = "smtp.host";
    public const string SmtpPort = "smtp.port";
    public const string SmtpUser = "smtp.user";
    public const string SmtpPassword = "smtp.password";
    public const string SmtpFromEmail = "smtp.fromEmail";
    public const string SmtpFromName = "smtp.fromName";
    public const string SmtpSsl = "smtp.ssl";
    /// <summary>"1" = the sender NAME is the site's own name (SiteName), whatever smtp.fromName says — the address stays smtp.fromEmail.
    /// Rolled out by a cloud profile with "Name der Website als Absender"; a site without a cloud sets it on its SMTP tab.</summary>
    public const string SmtpFromSiteName = "smtp.fromSiteName";

    // Log system (Admin → Protokoll). Request logging is opt-in because it can grow fast; retention is
    // per category, in days (0 = keep, bounded only by the hard count cap). Read cached in the
    // middleware and by the retention sweeper.
    public const string LogRequests = "log.requests";                        // "on" = log EVERY HTTP request (category "webrequest")
    public const string LogRetentionErrorsDays = "log.retentionErrorsDays";  // errors/5xx (category "request"); default 90
    public const string LogRetentionRequestsDays = "log.retentionRequestsDays"; // full request log (category "webrequest"); default 14

    // Visitor statistics (Admin → Statistik). On unless switched off: cookie-less, only daily counts, no address
    // stored. Retention in days (default 400 — a year plus the same weeks of the year before, for comparison).
    public const string StatsEnabled = "stats.enabled";              // "0" = off; anything else = on
    public const string StatsRetentionDays = "stats.retentionDays";

    // MatCMS.Cloud link (Settings → Cloud). The cloud watches versions, notifies, and — when this
    // instance runs on ITS Docker host — can perform updates. Empty URL/id/token = fully offline.
    // The token is stored DataProtection-ENCRYPTED (see CloudService), never in the clear.
    public const string CloudUrl = "cloud.url";

    /// <summary>Die Adresse, unter der ein BETREIBER die Cloud aufruft — von ihr gemeldet, weil nur
    /// sie sie kennt. Kann sich von <see cref="CloudUrl"/> unterscheiden, wenn die Instanz die Cloud
    /// über einen internen Namen erreicht. Wird gebraucht, um die Einbettung zu erlauben.</summary>
    public const string CloudPublicUrl = "cloud.publicUrl";
    public const string CloudInstanceId = "cloud.instanceId";
    public const string CloudToken = "cloud.token";

    /// <summary>Profile revision this instance last applied successfully. Persisted (not in-memory)
    /// so a restart does not re-apply the whole configuration.</summary>
    public const string CloudAppliedRevision = "cloud.appliedRevision";

    /// <summary>Why the last apply failed; empty when it succeeded. Reported back on every heartbeat.</summary>
    public const string CloudSyncError = "cloud.syncError";

    /// <summary>The per-item outcome of the last apply, as JSON. Sent to the cloud on the next
    /// heartbeat so it can show what actually happened without deriving anything.</summary>
    public const string CloudSyncReport = "cloud.syncReport";

    /// <summary>Which payloads a "once" profile has already seeded here, as
    /// <c>&lt;profileId&gt;|settings,users,…</c>. The profile id is part of the value on purpose:
    /// moving this site to another profile must let that profile seed once as well, and comparing
    /// the id is cheaper — and harder to get wrong — than clearing the mark on every link change.</summary>
    public const string CloudSeeded = "cloud.seeded";

    /// <summary>When the last apply finished (round-trip UTC). Sent on the heartbeat so the cloud can
    /// tell a NEW run from the same report being repeated every minute.</summary>
    public const string CloudSyncRunAt = "cloud.syncRunAt";

    /// <summary>The cloud address this link was made at through the binding cms.cloud (MatOS), empty for a link made by hand
    /// (<see cref="CloudBinding"/>, <c>CloudService.EnsureBindingAsync</c>).</summary>
    public const string CloudBinding = "cloud.binding";

    // Note: TopBarLink1/2 are intentionally NOT here — the top bar moved to the "toolbar" menu.
    // The constants remain for the one-time migration in DbSeeder.
    public static readonly string[] All =
    [
        CanonicalUrl, BehindHttpsProxy, SiteName, LogoUrl, LogoDarkUrl, FaviconUrl,
        FooterText, ContactRecipient, AntiSpamLevel, AdminBar, MembersSelfRegistration
    ];

    /// <summary>SMTP setting keys (managed on the Settings → SMTP tab).</summary>
    public static readonly string[] Smtp =
    [
        SmtpHost, SmtpPort, SmtpUser, SmtpPassword, SmtpFromEmail, SmtpFromName, SmtpSsl, SmtpFromSiteName
    ];

    /// <summary>Error-handling setting keys (managed on the Settings → Fehlerhandling tab).</summary>
    public static readonly string[] Errors = [NotFoundPage, ErrorPage];

    /// <summary>Security-policy keys (managed on the Settings → Sicherheit tab).</summary>
    public static readonly string[] Security = [Require2fa];

    // Settings → Protokoll & Statistik.
    public static readonly string[] Logs = [LogRequests, LogRetentionErrorsDays, LogRetentionRequestsDays, StatsEnabled, StatsRetentionDays];

    /// <summary>Custom-code / tracking keys (managed on the Settings → Code tab).</summary>
    public static readonly string[] Code = [AnalyticsGa4, CodeHead, CodeBodyStart, CodeBodyEnd];

    /// <summary>Maintenance-mode keys (managed on the Settings → Wartung tab).</summary>
    public static readonly string[] Maintenance = [MaintenanceEnabled, MaintenanceTitle, MaintenanceMessage, MaintenanceNote];

    /// <summary>Machine-translation keys (managed on the Settings → Sprachen tab).</summary>
    public static readonly string[] Translate = [TranslateProvider, TranslateApiKey, TranslateUrl];

    // "Beitrag aus Link": access to the site's OWN Instagram / Facebook accounts through Meta's API, so
    // a post can be taken over completely (full caption, every carousel image). Without them the import
    // falls back to the public preview data, which Meta mostly withholds. Per site, never rolled out —
    // a token names one account. The Instagram token is long-lived (60 days) and is refreshed by the
    // import itself; RefreshedAt records when, so it is not refreshed on every call.
    public const string SocialInstagramToken = "social.instagram.token";
    public const string SocialInstagramRefreshedAt = "social.instagram.refreshedAt";
    public const string SocialFacebookToken = "social.facebook.token";

    /// <summary>Social access keys edited on Settings → Social Media (RefreshedAt is written by the import).</summary>
    public static readonly string[] Social = [SocialInstagramToken, SocialFacebookToken];

    /// <summary>MatCMS.Cloud link keys (managed on the Settings → Cloud tab). Deliberately NOT part
    /// of any generic save path — the token needs encrypting, so CloudService owns these. Also the
    /// deny-list for pushed settings: a profile must never be able to rewrite the cloud link.</summary>
    public static readonly string[] Cloud =
        [CloudUrl, CloudPublicUrl, CloudInstanceId, CloudToken, CloudAppliedRevision, CloudSyncError, CloudSyncReport, CloudSeeded, CloudSyncRunAt, CloudBinding];

    /// <summary>
    /// Keys no OUTSIDE source may write: a cloud rollout, a content operation (MCP `set_setting`) or a restored backup.
    /// The cloud link keys, because one site's configuration must not hijack another's connection — and
    /// <see cref="AllowNativePlugins"/>, because a package that brings compiled code and also the permission to run it
    /// would make the permission worth nothing. It is set on the site, by whoever operates the site — or by the cloud's
    /// operator through the ONE dedicated profile/instance switch (<c>InstanceConfig.NativePlugins</c>, applied by
    /// <c>CloudSyncService.ApplyNativePluginsAsync</c>), never through a generic path.
    /// </summary>
    public static readonly string[] Protected = [.. Cloud, AllowNativePlugins, MatcmsStore, MatcmsStoreCloud, MaintenancePin, McpEnabled, .. AiOwn];
}
