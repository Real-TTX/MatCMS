namespace MatCMS.Shared;

/// <summary>
/// The cloud↔instance wire contract — <b>one</b> definition, referenced by both applications. It
/// used to be two hand-kept copies (<c>MatCMS/Services/CloudProtocol.cs</c> and
/// <c>MatCMS.Cloud/Services/InstanceProtocol.cs</c>) that had to be changed together, including two
/// version constants that had to be bumped together. Now there is nothing to keep in step.
/// <para>The instance always calls the cloud (outbound), so a site behind NAT/firewall needs no
/// inbound port and the cloud never holds a connection open. The one exception is cloud-initiated
/// adoption, where the cloud reaches the instance ONCE at <c>/api/cloud/link</c> to hand over the
/// credentials — everything after that is outbound again.</para>
/// </summary>
public static class CloudProtocol
{
    /// <summary>Contract version. Bump on <b>every</b> change to the payloads in this file: the cloud
    /// badges an instance reporting an older one as "veraltet", and both sides read this constant, so
    /// one edit covers both.</summary>
    public const int Version = 19;

    /// <summary>From this version on a site edits a page's blocks BY ID (page.updateBlocks keeps what it is not told to change,
    /// page.read hands out ids). The cloud refuses update_page_blocks for an older site: it would still replace the whole
    /// page with what the text validator lets through and lose pictures, links and nested blocks.</summary>
    public const int BlockPatchSince = 19;

    /// <summary>Header carrying the instance's bearer token.</summary>
    public const string TokenHeader = "X-MatCMS-Instance-Token";

    /// <summary>
    /// Header on a backup upload naming the request it answers (<see cref="PendingBackup.RequestId"/>);
    /// absent or <c>0</c> for a backup the site made on its own.
    /// <para>A constant rather than a magic string like its neighbours, because this one is
    /// load-bearing: it is what lets the cloud tell "the backup we asked for has arrived" from "a
    /// backup happened to arrive". A site that was offline for a week uploads last week's file the
    /// moment it comes back — without this header that stale upload would answer a request it never
    /// saw, and something would then be deleted on the strength of it.</para>
    /// </summary>
    public const string BackupRequestHeader = "X-MatCMS-Backup-Request";

    /// <summary>
    /// Header the cloud's EDGE puts on the requests of a further domain shown as an alias (<c>docs.matmon.eu</c>), carrying that domain.
    /// The edge rewrites <c>Host</c> to the node's host address, and the node's proxy does not trust the edge's X-Forwarded-Host — so
    /// without this the site saw every alias as its host address and its domain routing (Settings → Domains) never matched.
    /// The site only uses it to pick one of ITS OWN configured mappings; a forged value shows a public part of the site that the
    /// visitor could open by name anyway.
    /// </summary>
    public const string EdgeHostHeader = "X-MatCMS-Host";
}

/// <summary>
/// What a cloud sends to <c>/api/cloud/link</c> when the operator adopts an instance from the cloud
/// side. The credentials are an ADMIN ACCOUNT OF THAT INSTANCE and are verified there before the
/// link is accepted; they are never stored.
/// </summary>
public sealed class LinkRequest
{
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? CloudUrl { get; set; }
    public string? InstanceId { get; set; }
    public string? Token { get; set; }
}

/// <summary>Enrollment: an instance introduces itself with a profile's join code.</summary>
public sealed class RegisterRequest
{
    public string? JoinCode { get; set; }
    public int ProtocolVersion { get; set; } = CloudProtocol.Version;
    public string? Version { get; set; }
    public string? SiteName { get; set; }
    public string? Url { get; set; }
    public string? HostName { get; set; }
    public string? ContainerId { get; set; }
    public string? ImageRef { get; set; }
}

/// <summary>What the instance stores after a successful enrollment.</summary>
public sealed class RegisterResponse
{
    public string InstanceId { get; set; } = "";
    public string Token { get; set; } = "";

    /// <summary>"Pending" or "Approved" — with auto-approve off the instance must wait.</summary>
    public string Status { get; set; } = "";

    public string? ProfileName { get; set; }
    public string? DisplayName { get; set; }
}

/// <summary>What an instance reports on every beat (~60 s).</summary>
public sealed class HeartbeatRequest
{
    /// <summary>Contract version the instance speaks.</summary>
    public int ProtocolVersion { get; set; } = CloudProtocol.Version;

    /// <summary>Running MatCMS version (InformationalVersion), e.g. "1.0.42-20260806120000".</summary>
    public string? Version { get; set; }

    /// <summary>Site name — used as the display name until an operator renames the instance in the
    /// cloud.</summary>
    public string? SiteName { get; set; }

    /// <summary>Public URL of the site, for the "open site" link and the preview tile.</summary>
    public string? Url { get; set; }

    public string? HostName { get; set; }

    /// <summary>The instance's own container id, read from /proc/self/cgroup (or the hostname, which
    /// Docker sets to the short id). THE key to the local/remote decision — without it the cloud can
    /// never match a container on its daemon and the instance stays remote.</summary>
    public string? ContainerId { get; set; }

    /// <summary>Image reference the instance believes it runs.</summary>
    public string? ImageRef { get; set; }

    public int PageCount { get; set; }
    public int PluginCount { get; set; }
    public int UserCount { get; set; }

    /// <summary>Profile revision the instance has successfully applied. Anything below the profile's
    /// current revision means "out of sync" and makes the instance pull the config.</summary>
    public int AppliedRevision { get; set; }

    /// <summary>Why the last apply failed, if it did. Surfaced verbatim in the cloud UI.</summary>
    public string? SyncError { get; set; }

    /// <summary>What the last apply did, item by item. Empty from an instance that predates the
    /// report, which is why the cloud must treat it as "no information", not "nothing happened".</summary>
    public List<SyncItemReport>? SyncReport { get; set; }

    /// <summary>Outcomes of the content operations (see <see cref="PendingContentOp"/>) this instance
    /// pulled and applied since it last reported. Each entry lets the cloud mark that op done and stop
    /// offering it. Null/empty from an instance that predates content ops — the cloud then simply keeps
    /// the op pending (and the protocol gate stops it offering one to such an instance in the first
    /// place). Rides on the beat, like <see cref="SyncReport"/>.</summary>
    public List<ContentOpReport>? ContentOpReports { get; set; }

    /// <summary>
    /// When the instance finished that apply (UTC). The same report rides on every beat until the
    /// next apply, so this is what tells the cloud "this is a NEW run" — without it, a re-apply that
    /// happened to produce an identical report would silently vanish from the history.
    /// </summary>
    public DateTime? SyncRunAt { get; set; }

    /// <summary>The instance's newest log entries (errors/5xx), piggybacked on the beat so the cloud
    /// can show a site's recent problems without ever reaching in — the instance connects outbound, so
    /// there is no way to "query" its log otherwise. Bounded (the instance sends only the newest few)
    /// and deliberately WITHOUT the exception/stack blob: this is the overview, not the full log, and a
    /// stack trace per entry on every 60 s beat would be wasteful. The cloud dedups by
    /// <see cref="LogReport.SourceId"/>, so the same entries riding on successive beats are stored once.
    /// Null/empty from an instance that predates this (protocol &lt; 16) or simply has no errors.</summary>
    public List<LogReport>? RecentLogs { get; set; }

    /// <summary>Visitor statistics: the daily counters of the days the cloud does not have yet (or not complete —
    /// today and yesterday are re-sent), at most a couple of weeks per beat and only the top
    /// <see cref="StatKinds.WireTopPerKind"/> keys per kind. Sent only to a cloud that said it takes them
    /// (<see cref="HeartbeatResponse.StatsAccepted"/>), and throttled once caught up. Null = nothing this beat.</summary>
    public List<StatDayReport>? Stats { get; set; }

    /// <summary>The operations the site's loaded plugins offer (<see cref="PluginOperationInfo"/>, internal ones left out), so the cloud's MCP can
    /// list and run them generically. Sent on the first beat after a start and whenever the catalogue changed (a plugin switched on/off or
    /// updated); null = unchanged since the last beat the cloud took. The cloud keeps the last one it got. An older site never sends it.</summary>
    public List<PluginOperationInfo>? PluginOperations { get; set; }
}

/// <summary>One log entry as it travels on the heartbeat — a lean projection of the instance's own
/// LogEntry (no exception/stack blob; see <see cref="HeartbeatRequest.RecentLogs"/>).</summary>
public sealed class LogReport
{
    /// <summary>The entry's id in the INSTANCE's own log table. The cloud dedups on
    /// (instance, SourceId) so re-sends across beats do not pile up. (An instance whose DB was reset by
    /// a restore starts its ids over; a handful of new entries may then collide with old stored ones —
    /// acceptable for an ephemeral, pruned overview.)</summary>
    public long SourceId { get; set; }

    public DateTime TimeUtc { get; set; }

    /// <summary>"Error" | "Warning" | "Info".</summary>
    public string Level { get; set; } = "Error";

    public string Message { get; set; } = "";
    public string? Category { get; set; }
    public string? Path { get; set; }
    public string? Method { get; set; }
    public int? StatusCode { get; set; }

    /// <summary>Full exception text (type + message + stack), truncated. <b>Null on the heartbeat
    /// piggyback</b> (the overview stays lean) — only populated in the on-demand FULL log upload
    /// (<see cref="LogUpload"/>), which is what makes the stack trace worth carrying.</summary>
    public string? Exception { get; set; }
}

/// <summary>The cloud asks an instance to upload its FULL log now (on-demand, protocol ≥ 16). Rides on
/// the heartbeat response like <see cref="PendingBackup"/>: the cloud only ASKS; the instance uploads to
/// <c>POST /api/instances/{id}/logs</c>, echoing <see cref="RequestId"/> so a stale upload from a site
/// that was offline cannot answer a request it never saw.</summary>
public sealed class PendingLogFetch
{
    public int RequestId { get; set; }
}

/// <summary>Body of the on-demand full-log upload (instance → cloud). The whole current log slice, with
/// exception blobs, replacing the instance's mirror in the cloud for a coherent snapshot.</summary>
public sealed class LogUpload
{
    /// <summary>Echoes <see cref="PendingLogFetch.RequestId"/> — a counter that survives JSON so the
    /// cloud can tell "the log we asked for" from a spontaneous upload.</summary>
    public int RequestId { get; set; }
    public List<LogReport> Entries { get; set; } = new();
}

/// <summary>The cloud's answer. Pull-based: it only ever TELLS the instance what is pending; the
/// instance decides when to fetch and apply it.</summary>
public sealed class HeartbeatResponse
{
    /// <summary>Contract version the cloud speaks, so an instance can warn about a mismatch too.</summary>
    public int ProtocolVersion { get; set; }

    /// <summary>"Pending" | "Approved" — a pending instance gets no configuration.</summary>
    public string? Status { get; set; }

    /// <summary>
    /// The address under which an OPERATOR reaches this cloud — which is not necessarily the one the
    /// instance calls it at. A site in a Docker network may reach the cloud as http://cloud:8080 while
    /// the browser opens https://cloud.example.com; the instance needs the second one to allow the
    /// embedding, and only the cloud knows it.
    /// <para>Null when no canonical URL is configured there — the instance then falls back to the
    /// address it uses itself, which is right whenever the two are the same.</para>
    /// </summary>
    public string? CloudPublicUrl { get; set; }

    /// <summary>Newest published MatCMS release, or null when the registry check has not succeeded
    /// yet.</summary>
    public string? LatestVersion { get; set; }

    /// <summary>True when <see cref="LatestVersion"/> is newer than what the instance reported.</summary>
    public bool UpdateAvailable { get; set; }

    /// <summary>A backup an operator asked to be restored, or null. Null is the normal case, so an
    /// instance that does not know this field yet simply never restores anything — which is the right
    /// way for an unknown instruction about overwriting a live site to fail.</summary>
    public PendingRestore? Restore { get; set; }

    /// <summary>A backup the cloud has asked this instance to make and upload, or null. Same shape
    /// and same reasoning as <see cref="Restore"/>: the cloud asks, the instance acts.</summary>
    public PendingBackup? Backup { get; set; }

    /// <summary>True when the cloud can update this instance itself (it found the container on its
    /// own daemon).</summary>
    public bool CloudCanUpdate { get; set; }

    /// <summary>Name the cloud knows this instance by — lets the instance display the same label.</summary>
    public string? DisplayName { get; set; }

    public string? ProfileName { get; set; }

    /// <summary>Current revision of the assigned profile. When it differs from what the instance
    /// applied, the instance pulls <c>/api/instances/{id}/config</c>. 0 = nothing to sync.</summary>
    public int ConfigRevision { get; set; }

    /// <summary>An operator asked for the configuration to be applied again ("Neu synchronisieren"),
    /// whatever revision the instance says it applied — e.g. after its settings were replaced. The instance
    /// clears its applied revision and seed marks and pulls the config in this same beat. Additive: an
    /// instance that predates the field ignores it, a cloud that predates it never sets it.</summary>
    public bool ResyncRequested { get; set; }

    /// <summary>Content operations the cloud wants this instance to apply — pages to create, blocks to
    /// change, a site to generate (see <see cref="PendingContentOp"/>). Null/empty is the normal case,
    /// so an instance that predates the field simply never applies one — the right way for an unknown
    /// instruction about changing a live site to fail. Same pull shape as <see cref="Backup"/>: the
    /// cloud only ASKS; the instance applies each op through its OWN validated writers and reports back
    /// in <see cref="HeartbeatRequest.ContentOpReports"/>.</summary>
    public List<PendingContentOp>? ContentOps { get; set; }

    /// <summary>Set when an operator asked this instance for its FULL log (with stack traces). Null is
    /// the normal case; an instance that predates the field (protocol &lt; 16) simply never uploads one.
    /// The instance posts its log to <c>POST /api/instances/{id}/logs</c> and the cloud shows it under
    /// the instance's source in Protokoll. Complements the lean per-beat overview
    /// (<see cref="HeartbeatRequest.RecentLogs"/>).</summary>
    public PendingLogFetch? LogFetch { get; set; }

    /// <summary>True from a cloud that stores visitor statistics (protocol ≥ 17). An instance never sends its
    /// counters to a cloud that did not say so — an older one would just drop them.</summary>
    public bool StatsAccepted { get; set; }

    /// <summary>The newest day the cloud holds statistics for from this instance (<c>yyyy-MM-dd</c>), null = none.
    /// The instance sends from the day BEFORE it onwards — that day may have been sent before it was over — so
    /// a new link backfills and a normal beat only refreshes the last two days.</summary>
    public string? StatsHaveUntil { get; set; }
}

// --- Configuration payload ------------------------------------------------
// Delivered by GET /api/instances/{id}/config to an APPROVED instance. Plugin bundles are NOT
// inlined — they are fetched per plugin, so a profile with many plugins does not turn every sync
// into a multi-megabyte response.

public sealed class InstanceConfig
{
    public int Revision { get; set; }
    public string? ProfileName { get; set; }

    /// <summary>Which profile this configuration comes from. The instance needs it to scope its
    /// "already seeded once" marks: moving a site to another profile must let that profile seed
    /// again, otherwise a once-mode payload would silently never arrive.</summary>
    public int ProfileId { get; set; }

    /// <summary>Setting key → value, applied to the instance's own settings table. Null when the
    /// profile does not sync settings.</summary>
    public Dictionary<string, string?>? Settings { get; set; }

    public List<ConfigUser>? Users { get; set; }
    public List<ConfigComponent>? Components { get; set; }
    public List<ConfigPlugin>? Plugins { get; set; }
    public List<ConfigTemplate>? Templates { get; set; }
    public List<ConfigMailTemplate>? MailTemplates { get; set; }

    /// <summary>Name of the template that should become the ACTIVE design. Empty = leave the site's
    /// own choice alone.</summary>
    public string? ActivateTemplate { get; set; }

    /// <summary>Per-payload strategy: "keep" (make the instance match the profile on every revision),
    /// "add" (only add what is missing) or "once" (roll out on the first apply and never again).
    /// Sent as strings on purpose — an instance that does not know a mode yet falls back to "add"
    /// instead of misreading a number and overwriting a live site.</summary>
    public string SettingsMode { get; set; } = "keep";
    public string ComponentsMode { get; set; } = "keep";
    public string PluginsMode { get; set; } = "keep";
    public string TemplatesMode { get; set; } = "keep";
    public string UsersMode { get; set; } = "add";
    public string MailTemplatesMode { get; set; } = "keep";

    /// <summary>
    /// How the instance should SEND mail: "smtp" (its own or the rolled-out configuration) or
    /// "cloud" (hand the message to the cloud, which queues and delivers it).
    /// <para>A string, like the modes above, and for the same reason: an instance that predates the
    /// relay must fall back to sending it itself rather than misreading a number and quietly
    /// dropping every notification a site produces.</para>
    /// </summary>
    public string MailTransport { get; set; } = "smtp";

    /// <summary>
    /// Whether the instance may use AI features, and how: "off" (no AI) or "cloud" (relay every model
    /// call through the cloud, which holds the provider credential — the key never reaches the site).
    /// <para>A string, like the modes above: an instance that predates the field defaults to "off" and
    /// simply shows no AI features rather than misreading a number.</para>
    /// </summary>
    public string AiTransport { get; set; } = "off";

    /// <summary>An always-on instruction/context the cloud rolls out for this site's AI: brand, tone,
    /// language, facts the model should honour on EVERY AI action ("a vacation rental on the Baltic
    /// coast; warm tone; always German"). Prepended to every relayed system prompt. Empty/null = none.
    /// Rides with <see cref="AiTransport"/>; a site that predates the field simply ignores it.</summary>
    public string? AiInstruction { get; set; }

    /// <summary>Per-action AI guidance as a JSON map purpose→text ("pagegen"/"sitegen"/"theme"/"seo"),
    /// each augmenting that action's built-in prompt on the instance. Rides with <see cref="AiTransport"/>
    /// like <see cref="AiInstruction"/>; a site that predates the field ignores it. Empty/null = none.</summary>
    public string? AiActionGuidesJson { get; set; }

    /// <summary>When true, the instance removes the built-in default <c>admin</c> account — but ONLY if
    /// it still carries the default password (untouched) AND at least one OTHER Admin remains, so a
    /// provisioned site can shed its well-known default login without ever risking a lock-out. Default
    /// false, and an instance that predates the field simply ignores it (the default admin stays).</summary>
    public bool RemoveDefaultAdmin { get; set; }

    /// <summary>
    /// The operator's decision about compiled (native) plugins on this site: "allow", "deny", or null/empty = leave the site's own
    /// switch alone. A field of its own on purpose: the setting <c>plugins.allowNative</c> stays protected against every GENERIC
    /// writer (free profile rows, content ops, restored backups), because a package that brings compiled code must never bring the
    /// permission to run it as well. This field is the one explicit way the cloud's operator may decide it. A site that predates the
    /// field ignores it (its switch stays as it is).
    /// </summary>
    public string? NativePlugins { get; set; }

    /// <summary>
    /// Whether this site may install plugins from the MatCMS Store (matcms.de) ITSELF: "allow", "deny", or null/empty = no word (a site with a
    /// cloud then does not — its cloud's store is its store). Same values as <see cref="NativePluginsPolicy"/>. A field of its own like
    /// <see cref="NativePlugins"/>: the site's setting behind it is protected against every generic writer. A site that predates the field
    /// ignores it and installs only from its cloud, as before.
    /// </summary>
    public string? MatcmsStore { get; set; }

    /// <summary>
    /// The operator's decision about the site's own MCP server (<c>/mcp</c>, setting <c>mcp.enabled</c>): "allow", "deny", or null/empty = leave
    /// the site's own switch alone. Same values as <see cref="NativePluginsPolicy"/> and a field of its own for the same reason: the setting is
    /// protected against every generic writer (free rows, content ops, restores). A site that predates the field ignores it.
    /// </summary>
    public string? SiteMcp { get; set; }

    /// <summary>
    /// The site API keys the cloud made for THIS site (<see cref="ConfigSiteApiKey"/>: hash and rights only, never the key). The site adds what is
    /// missing, updates name/rights/expiry of what it has (matched by <see cref="ConfigSiteApiKey.CloudId"/>) and revokes a cloud-made key that is
    /// no longer listed. Its own keys are never touched. Null = the cloud says nothing (an older cloud); an empty list = no cloud keys.
    /// </summary>
    public List<ConfigSiteApiKey>? SiteApiKeys { get; set; }
}

/// <summary>The wire values of <see cref="InstanceConfig.NativePlugins"/>.</summary>
public static class NativePluginsPolicy
{
    public const string Allow = "allow", Deny = "deny";

    /// <summary>"allow", "deny" or "" (= don't touch) — anything else is "don't touch", never a guess.</summary>
    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Allow or "true" or "1" or "on" => Allow,
        Deny or "false" or "0" or "off" => Deny,
        _ => ""
    };
}

/// <summary>
/// One message an instance hands to the cloud for delivery (POST /api/instances/{id}/mail).
/// <para>There is no sender field on purpose. The cloud sends with ITS OWN address, so an instance
/// cannot claim to be somebody else and the cloud domain's SPF/DKIM always match. What the
/// instance may steer is where a reply goes.</para>
/// <para>Subject and body arrive already rendered: the instance owns its templates, the cloud only
/// carries the result.</para>
/// </summary>
/// <summary>
/// A backup the cloud wants this instance to restore. It rides on the heartbeat because the cloud
/// never reaches into a site: the instance learns of the request, fetches its own file and does the
/// work itself — the same pull that carries every other change.
/// </summary>
public sealed class PendingRestore
{
    public int BackupId { get; set; }
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }

    /// <summary>SHA-256 of the stored file, so the instance can tell a truncated download from a
    /// good one BEFORE it overwrites a live site with it.</summary>
    public string Sha256 { get; set; } = "";
}

/// <summary>What an instance reports back after attempting a restore it was asked for.</summary>
public sealed class RestoreReport
{
    public int BackupId { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// A backup the cloud wants this instance to MAKE and upload — the mirror of
/// <see cref="PendingRestore"/>, and deliberately built the same way: it rides on the heartbeat, the
/// cloud only ever asks, and the instance does the work with the code it already uses for its own
/// backups.
/// <para>Null is the normal case, so an instance that does not know this field yet simply never
/// makes one. That is the right way for an unknown instruction to fail here: the cloud sees that no
/// backup arrived, and whatever was waiting on it goes on waiting instead of proceeding without
/// it.</para>
/// </summary>
public sealed class PendingBackup
{
    /// <summary>
    /// Identifies THIS request. It comes back on the upload (<see cref="CloudProtocol.BackupRequestHeader"/>)
    /// and in <see cref="BackupReport"/>, and it is the only thing that lets the cloud say "the file
    /// we asked for is the one that arrived".
    /// <para>A counter rather than the request's timestamp: the value survives JSON, an HTTP header
    /// and two SQLite round trips as itself, while a time compared for equality across all of that
    /// is a coin toss. A comparison that quietly never matches would leave every removal waiting for
    /// ever; one that matches too eagerly would delete a site against the wrong file.</para>
    /// </summary>
    public int RequestId { get; set; }

    /// <summary>Why the cloud is asking, in the site's own language. Written into the instance's log
    /// so its operator can see that the cloud asked for this backup rather than the schedule.</summary>
    public string? Reason { get; set; }

    /// <summary>Include the site's user accounts (with their password hashes) — only for moving a site to another
    /// server, where its logins must come along. Never set by the schedule or an ordinary request; the cloud only
    /// sends it for an explicit request by a key that may restore. An instance that does not know the field makes its
    /// usual backup without users — the cloud sees the missing accounts, nothing silently goes wrong.</summary>
    public bool IncludeUsers { get; set; }
}

/// <summary>
/// What an instance reports back after attempting a backup it was asked for.
/// <para>A courtesy, not the gate. The cloud believes a backup exists because the FILE arrived,
/// never because a report said so — see <see cref="PendingBackup.RequestId"/>. A report that never
/// comes therefore costs nothing, and one claiming success while the upload failed changes
/// nothing.</para>
/// </summary>
public sealed class BackupReport
{
    public int RequestId { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }

    /// <summary>Name of the file the instance produced, for the log entry.</summary>
    public string? FileName { get; set; }
}

/// <summary>
/// One content change the cloud wants this instance to apply — the write side of Stage 2 (an AI, via the
/// cloud's MCP server, changing a connected site). Built exactly like <see cref="PendingBackup"/>: it rides
/// on the heartbeat, the cloud only ASKS, and the instance does the work with the SAME validated writers it
/// uses for its own AI generators (never applying anything as code). Add-only by default; a destructive
/// (overwrite) op is the "restore" of content and is gated cloud-side on the key's restore right.
/// <para>Delivered in a batch (<see cref="HeartbeatResponse.ContentOps"/>) so several changes apply in one
/// beat. Re-delivered until the matching <see cref="ContentOpReport"/> arrives; because add-only ops are
/// idempotent (a create dedupes by slug), a lost report costs a harmless re-apply, not a duplicate.</para>
/// </summary>
public sealed class PendingContentOp
{
    /// <summary>Identifies THIS op; echoed in <see cref="ContentOpReport.OpId"/> so the cloud can mark it
    /// done and stop offering it. A counter, for the same reason as <see cref="PendingBackup.RequestId"/>.</summary>
    public int OpId { get; set; }

    /// <summary>What to do. Increment 1: "page.create" | "page.generate" | "site.generate". The instance
    /// dispatches on this and refuses a kind it does not know (reported as "failed"), never guessing.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The op's parameters as JSON — shape depends on <see cref="Kind"/> (e.g. a page's title +
    /// slug + blocks, or a generation briefing). A string, not a typed field, so a new kind needs no
    /// contract change; the instance parses and RE-VALIDATES it with its own validators.</summary>
    public string PayloadJson { get; set; } = "";

    /// <summary>False = add-only (create what is missing, never overwrite — the safe default). True =
    /// overwrite existing content; only ever set for a caller whose key may restore, and the instance
    /// still applies it through its validated writer.</summary>
    public bool Overwrite { get; set; }

    /// <summary>Why the cloud is asking, in the site's language — written to the instance's log so its
    /// operator sees that the cloud (an AI action) made this change.</summary>
    public string? Reason { get; set; }

    /// <summary>When true, the instance takes a local backup (a restore point) BEFORE applying this beat's
    /// content ops. Set by the cloud from the profile's "Backup vor KI-Änderung" option. Additive/optional,
    /// so an older instance simply never backs up first (default false).</summary>
    public bool BackupFirst { get; set; }
}

/// <summary>
/// What an instance reports back after attempting a <see cref="PendingContentOp"/>. The cloud stores it and
/// stops offering the op; it computes nothing itself, exactly like <see cref="SyncItemReport"/>.
/// </summary>
public sealed class ContentOpReport
{
    public int OpId { get; set; }

    /// <summary>"applied" | "partial" | "skipped-exists" | "failed".</summary>
    public string Outcome { get; set; } = "";

    /// <summary>Human detail for the operator: what was created (e.g. the page slug), why it was skipped,
    /// or the error. Shown verbatim.</summary>
    public string? Detail { get; set; }

    /// <summary>For a READ op ("pages.list", "page.read"): the requested content, serialized by the INSTANCE
    /// (which owns its content format — the cloud never parses it). The MCP client fetches it via
    /// get_content_op. Null for a write op. Additive/optional, so an older peer simply never sets it.</summary>
    public string? ResultJson { get; set; }
}

public sealed class MailRequest
{
    public List<string> To { get; set; } = new();
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string? ReplyTo { get; set; }

    /// <summary>Whether <see cref="Body"/> is HTML. The cloud then sends it as multipart with a
    /// text alternative it derives itself — the instance already rendered the markup, and deriving
    /// the fallback where the message is actually built keeps one implementation of it.</summary>
    public bool IsHtml { get; set; }

    /// <summary>The name the site goes by (its "site.name"). Only an OFFER: the cloud uses it as the sender NAME when the
    /// site's profile says so ("Name der Website als Absender") and the operator gave the instance no name of its own — the
    /// address is always the cloud's. Additive: an older cloud ignores it, an older site sends none (the cloud then takes
    /// the instance's name).</summary>
    public string? SiteName { get; set; }
}

/// <summary>
/// What the cloud answers. <c>Queued</c> means accepted for delivery — NOT delivered: the cloud
/// spools every message and a worker sends it, so the instance is not left waiting on a foreign
/// SMTP server and a failed attempt can be retried instead of being lost.
/// </summary>
public sealed class MailResponse
{
    public bool Queued { get; set; }
    public string? Error { get; set; }
}

/// <summary>One chat message in an <see cref="AiRequest"/>.</summary>
public sealed class AiMessage
{
    /// <summary>"system" | "user" | "assistant".</summary>
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";

    /// <summary>Files that ride along with a USER message: pictures the model may look at, PDFs it may read. Empty for
    /// nearly every message. A text document never travels here — the instance reads it and puts its text into
    /// <see cref="Content"/>, which works with every model. An older cloud ignores the field and the model gets the text only.</summary>
    public List<AiAttachment> Attachments { get; set; } = new();
}

/// <summary>One file attached to an <see cref="AiMessage"/>, inline as base64 (the relay is one request, there is
/// no file store in between). The cloud bounds count and size; a model that cannot see pictures gets a line of
/// text in their place instead of an error.</summary>
public sealed class AiAttachment
{
    /// <summary>"image" | "file".</summary>
    public string Kind { get; set; } = "image";

    /// <summary>MIME type: image/jpeg, image/png, image/webp, application/pdf.</summary>
    public string MediaType { get; set; } = "";

    /// <summary>The original file name, shown to the model.</summary>
    public string Name { get; set; } = "";

    /// <summary>The bytes, base64-encoded.</summary>
    public string Data { get; set; } = "";
}

/// <summary>
/// An AI model call an instance relays through the cloud (POST /api/instances/{id}/ai). Unlike mail,
/// this is SYNCHRONOUS: the instance needs the completion back in the same response.
/// <para>The cloud fixes the MODEL and provider centrally (like it fixes the mail FROM), so an instance
/// cannot escalate to a costlier model or a different account through request fields — it supplies only
/// the task and the content. Token caps are clamped cloud-side.</para>
/// </summary>
public sealed class AiRequest
{
    /// <summary>What the instance is doing, for logging / limits (e.g. "rewrite", "generate", "seo",
    /// "theme"). Free string; advisory only.</summary>
    public string Purpose { get; set; } = "";

    /// <summary>The chat messages (a task/system message plus the content to work on).</summary>
    public List<AiMessage> Messages { get; set; } = new();

    /// <summary>Completion-length cap the instance would like; the cloud clamps it to its own maximum.</summary>
    public int? MaxTokens { get; set; }

    /// <summary>The answer must be one JSON object. The cloud asks the provider for JSON mode where it has one and
    /// quietly drops the request where it does not — the instance parses leniently either way.</summary>
    public bool Json { get; set; }
}

/// <summary>
/// What the cloud answers to an <see cref="AiRequest"/>. <c>Ok=false</c> carries a reason the instance
/// can show (provider error, budget exhausted, AI not enabled). Token counts feed budget accounting.
/// </summary>
public sealed class AiResponse
{
    public bool Ok { get; set; }
    public string? Text { get; set; }
    public string? Error { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }

    /// <summary>The model that answered — shown next to the answer so an editor knows who wrote it.</summary>
    public string? Model { get; set; }

    /// <summary>What the cloud had to leave out ("Bilder kann dieses Modell nicht sehen"), or null.</summary>
    public string? Note { get; set; }
}

/// <summary>
/// The wording of one kind of mail. <c>Key</c> is the identity — it names WHAT the mail is, and it
/// is the same key the CMS asks for when it sends one.
/// <para>Only wording travels. Which mails a site can send is decided by the CMS that sends them,
/// so a key the instance does not know is stored and simply never used — the alternative, refusing
/// it, would break rollout the moment the two sides differ by one release.</para>
/// </summary>
public sealed class ConfigMailTemplate
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>Whether the body is HTML.</summary>
    public bool IsHtml { get; set; }
}

/// <summary>A theme rolled out to the instance. <c>Name</c> is the identity; whether it becomes the
/// live design is decided once by <see cref="InstanceConfig.ActivateTemplate"/>.</summary>
public sealed class ConfigTemplate
{
    public string Name { get; set; } = "";
    public string AccentColor { get; set; } = "";
    public string SecondaryColor { get; set; } = "";
    public string HeadingFont { get; set; } = "";
    public string BodyFont { get; set; } = "";
    public string ButtonStyle { get; set; } = "";
    public string HeadingColor { get; set; } = "";
    public string TextColor { get; set; } = "";
    public string BackgroundColor { get; set; } = "";
    public string AltBackground { get; set; } = "";
    public string ContainerWidth { get; set; } = "";
    public string ButtonRadius { get; set; } = "";
    public string HeaderBackground { get; set; } = "";
    public string HeaderTextColor { get; set; } = "";
    public string HeaderPadding { get; set; } = "";
    public string CustomCss { get; set; } = "";
    public string CustomJs { get; set; } = "";
    public string LayoutHtml { get; set; } = "";
    public string MenuMapJson { get; set; } = "{}";
    public string ParametersJson { get; set; } = "[]";
    public string ParamValuesJson { get; set; } = "{}";
    public int SchemaVersion { get; set; } = 1;
    public string PartsJson { get; set; } = "{}";
}

public sealed class ConfigUser
{
    public string Username { get; set; } = "";
    public string? Email { get; set; }
    public string? DisplayName { get; set; }

    /// <summary>Already-hashed password, copied verbatim. The cloud never holds the plaintext.</summary>
    public string PasswordHash { get; set; } = "";

    public string Role { get; set; } = "Admin";
}

public sealed class ConfigComponent
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
    public string FieldsJson { get; set; } = "[]";
    public string TemplateHtml { get; set; } = "";
}

/// <summary>A plugin the instance should have. The bundle is downloaded separately from
/// <c>/api/instances/{id}/plugin/{key}</c>, and only when the version differs from what is
/// installed.</summary>
public sealed class ConfigPlugin
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";

    /// <summary>Taken over from the MatCMS Store: "matcms" plus the store's signature of exactly the bundle the instance will fetch, so the ROLLOUT
    /// checks it like a store install does (same fields as <see cref="CatalogPlugin"/>). Additive: an older cloud sends none, an older site ignores them.</summary>
    public string Origin { get; set; } = "";
    public string Signature { get; set; } = "";
    public string SignatureKeyId { get; set; } = "";
}

/// <summary>
/// What the instance did with one item while applying a configuration. The cloud computes none of
/// this — only the instance knows whether a component already existed or a plugin import failed, so
/// it says so and the cloud is a record keeper. Adding a payload type later needs no cloud-side
/// logic, just another line in the report.
/// </summary>
public sealed class SyncItemReport
{
    /// <summary>"setting" | "user" | "component" | "template" | "plugin".</summary>
    public string Kind { get; set; } = "";

    /// <summary>The identity on the instance: setting key, username, component type, template name,
    /// plugin key.</summary>
    public string Id { get; set; } = "";

    /// <summary>"installed" | "updated" | "skipped-exists" | "skipped-once" | "failed".</summary>
    public string Outcome { get; set; } = "";

    /// <summary>Why it failed, or why it was skipped when that is not obvious. Shown verbatim.</summary>
    public string? Detail { get; set; }
}

// --- Catalogue ------------------------------------------------------------
// What an approved instance sees when it browses the store itself ("Weiter durchsuchen…" in MatCMS),
// independent of any profile. Deliberately only the three catalogue types: users and settings are
// shared configuration, not something a site shops for, and must never be listed here.

public sealed class StoreCatalog
{
    public List<CatalogPlugin> Plugins { get; set; } = new();
    public List<CatalogTemplate> Templates { get; set; } = new();
    public List<CatalogComponent> Components { get; set; } = new();
}

public sealed class CatalogPlugin
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Who publishes the plugin in this store ("Herausgeber") and the publisher's website (http(s) or empty). Additive: an older
    /// cloud sends none, an older site ignores them.</summary>
    public string Publisher { get; set; } = "";
    public string PublisherUrl { get; set; } = "";

    /// <summary>
    /// The plugin's pictures, cover first. Additive: an older cloud sends none, an older site ignores the field. A site fetches the bytes
    /// with its own instance credentials (<c>/api/store/{publicId}/image/{id}</c>) and serves them to its admin itself — the address a
    /// site talks to its cloud by may be one the admin's browser cannot reach (an internal Docker name).
    /// </summary>
    public List<CatalogImage> Images { get; set; } = new();

    /// <summary>Taken over from the MatCMS Store: "matcms", else "". With it the store's signature of exactly this bundle and its key id, so a site can
    /// check the package against the keys in its own image (MatCMS.Shared/StoreSignature). Additive: an older cloud sends none, an older site ignores them.</summary>
    public string Origin { get; set; } = "";
    public string Signature { get; set; } = "";
    public string SignatureKeyId { get; set; } = "";
}

public sealed class CatalogImage
{
    public int Id { get; set; }
    public string Caption { get; set; } = "";
}

public sealed class CatalogTemplate
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string AccentColor { get; set; } = "";
}

public sealed class CatalogComponent
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}
