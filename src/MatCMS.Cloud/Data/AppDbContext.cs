using MatCMS.Cloud.Models;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<InstanceEvent> InstanceEvents => Set<InstanceEvent>();
    public DbSet<InstanceSyncRun> InstanceSyncRuns => Set<InstanceSyncRun>();
    public DbSet<SpooledMail> SpooledMails => Set<SpooledMail>();
    public DbSet<CloudBackup> CloudBackups => Set<CloudBackup>();

    // Deliberately WITHOUT a relationship to Instance: a backup that has to survive the removal of
    // its instance cannot hang off the row that is being removed. See ArchivedBackup.
    public DbSet<ArchivedBackup> ArchivedBackups => Set<ArchivedBackup>();
    public DbSet<CloudSetting> CloudSettings => Set<CloudSetting>();

    // Per-instance/per-month AI token ledger for the relay budget.
    public DbSet<AiUsage> AiUsages => Set<AiUsage>();

    // Operator API keys and their per-key instance scope.
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ApiKeyInstance> ApiKeyInstances => Set<ApiKeyInstance>();

    // Registered OAuth clients for the Authorization Code connector flow (native "Sign in", e.g. a ChatGPT GPT).
    public DbSet<OAuthClient> OAuthClients => Set<OAuthClient>();

    // Pending/completed content operations (AI changes via the MCP server), per instance.
    public DbSet<ContentOp> ContentOps => Set<ContentOp>();

    // Hosting increment 4: remote Docker hosts (node-agents) and the jobs they pull.
    public DbSet<Node> Nodes => Set<Node>();
    public DbSet<NodeJob> NodeJobs => Set<NodeJob>();
    // Hosting increment 5: moves between hosts.
    public DbSet<InstanceMigration> InstanceMigrations => Set<InstanceMigration>();

    // Further customer domains of an instance (www.…, old domains) next to its main one.
    public DbSet<InstanceDomain> InstanceDomains => Set<InstanceDomain>();
    public DbSet<InstanceSiteKey> InstanceSiteKeys => Set<InstanceSiteKey>();

    // Per-user instance scope for the "Operator" role (login users, not API keys).
    public DbSet<UserInstance> UserInstances => Set<UserInstance>();

    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<ProfileSetting> ProfileSettings => Set<ProfileSetting>();
    public DbSet<ProfileUser> ProfileUsers => Set<ProfileUser>();
    public DbSet<ProfilePlugin> ProfilePlugins => Set<ProfilePlugin>();
    public DbSet<ProfileComponent> ProfileComponents => Set<ProfileComponent>();
    public DbSet<ProfileMailTemplate> ProfileMailTemplates => Set<ProfileMailTemplate>();
    public DbSet<ProfileTemplate> ProfileTemplates => Set<ProfileTemplate>();

    // The global store plus the per-profile selections out of it.
    public DbSet<StorePlugin> StorePlugins => Set<StorePlugin>();
    public DbSet<StorePluginImage> StorePluginImages => Set<StorePluginImage>();
    public DbSet<StoreTemplate> StoreTemplates => Set<StoreTemplate>();
    public DbSet<StoreComponent> StoreComponents => Set<StoreComponent>();
    public DbSet<StoreMailTemplate> StoreMailTemplates => Set<StoreMailTemplate>();
    public DbSet<ProfileStorePlugin> ProfileStorePlugins => Set<ProfileStorePlugin>();
    public DbSet<ProfileStoreTemplate> ProfileStoreTemplates => Set<ProfileStoreTemplate>();
    public DbSet<ProfileStoreComponent> ProfileStoreComponents => Set<ProfileStoreComponent>();
    public DbSet<ProfileStoreMailTemplate> ProfileStoreMailTemplates => Set<ProfileStoreMailTemplate>();
    public DbSet<ProfileGlobalUser> ProfileGlobalUsers => Set<ProfileGlobalUser>();
    public DbSet<MatCMS.Cloud.Models.LogEntry> Logs => Set<MatCMS.Cloud.Models.LogEntry>();
    public DbSet<InstanceLogEntry> InstanceLogs => Set<InstanceLogEntry>();
    public DbSet<InstanceStat> InstanceStats => Set<InstanceStat>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>().HasIndex(u => u.Username).IsUnique();
        // Optimistic-concurrency guard so two simultaneous logins can't spend the same single-use
        // recovery code twice: the second UPDATE matches 0 rows and throws (handled in TwoFactorService).
        // Marking an existing column as a token only changes the generated WHERE clause — no migration.
        b.Entity<User>().Property(u => u.RecoveryCodes).IsConcurrencyToken();
        // One account per MatIdentity person (SQLite unique indexes ignore NULLs: accounts without MatIdentity are not affected).
        b.Entity<User>().HasIndex(u => u.ExternalSubject).IsUnique();

        // AI usage ledger: one row per instance per month; cascades with the instance.
        b.Entity<AiUsage>().HasIndex(u => new { u.InstanceId, u.Period }).IsUnique();
        b.Entity<AiUsage>()
            .HasOne(u => u.Instance).WithMany()
            .HasForeignKey(u => u.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CloudSetting>().HasIndex(s => s.Key).IsUnique();

        // Both are lookup keys on the API hot path (every heartbeat resolves by PublicId, and the
        // token hash is compared right after).
        b.Entity<Instance>().HasIndex(i => i.PublicId).IsUnique();
        b.Entity<Instance>().HasIndex(i => i.TokenHash);

        // API keys resolve by hash on every /api/v1 call — unique and indexed, same as instance
        // tokens. The scope link cascades from both ends: deleting the key or the instance drops only
        // the link, never the other side.
        b.Entity<ApiKey>().HasIndex(k => k.KeyHash).IsUnique();
        b.Entity<ApiKeyInstance>().HasIndex(x => new { x.ApiKeyId, x.InstanceId }).IsUnique();
        b.Entity<ApiKeyInstance>()
            .HasOne(x => x.ApiKey).WithMany(k => k.Instances)
            .HasForeignKey(x => x.ApiKeyId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ApiKeyInstance>()
            .HasOne(x => x.Instance).WithMany()
            .HasForeignKey(x => x.InstanceId).OnDelete(DeleteBehavior.Cascade);

        // OAuth connector clients resolve by ClientId on every authorize/token call.
        b.Entity<OAuthClient>().HasIndex(c => c.ClientId).IsUnique();

        // Per-user (Operator) instance scope — same shape as the API-key scope above.
        b.Entity<UserInstance>().HasIndex(x => new { x.UserId, x.InstanceId }).IsUnique();
        b.Entity<UserInstance>()
            .HasOne(x => x.User).WithMany(u => u.Instances)
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<UserInstance>()
            .HasOne(x => x.Instance).WithMany()
            .HasForeignKey(x => x.InstanceId).OnDelete(DeleteBehavior.Cascade);

        // Deleting a profile must never delete the instances that used it — they fall back to
        // "no profile" and simply stop receiving configuration.
        b.Entity<Instance>()
            .HasOne(i => i.Profile)
            .WithMany()
            .HasForeignKey(i => i.ProfileId)
            .OnDelete(DeleteBehavior.SetNull);

        b.Entity<InstanceEvent>()
            .HasOne(e => e.Instance)
            .WithMany()
            .HasForeignKey(e => e.InstanceId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<InstanceEvent>().HasIndex(e => new { e.InstanceId, e.CreatedAt });

        // Content ops cascade with their instance; the pending ones are looked up per instance on every
        // heartbeat, so index (InstanceId, DoneAt) — the exact filter "still pending for this site".
        b.Entity<ContentOp>()
            .HasOne(o => o.Instance).WithMany()
            .HasForeignKey(o => o.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ContentOp>().HasIndex(o => new { o.InstanceId, o.DoneAt });

        b.Entity<Node>().HasIndex(n => n.PublicId).IsUnique();
        b.Entity<Node>().HasIndex(n => n.Name).IsUnique();
        b.Entity<NodeJob>()
            .HasOne(j => j.Node).WithMany()
            .HasForeignKey(j => j.NodeId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<NodeJob>().HasIndex(j => new { j.NodeId, j.State });
        b.Entity<InstanceMigration>()
            .HasOne(m => m.Instance).WithMany()
            .HasForeignKey(m => m.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<InstanceMigration>().HasIndex(m => new { m.InstanceId, m.State });
        b.Entity<InstanceMigration>().HasIndex(m => m.TransferId);
        b.Entity<InstanceDomain>()
            .HasOne(d => d.Instance).WithMany()
            .HasForeignKey(d => d.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<InstanceDomain>().HasIndex(d => d.Domain).IsUnique();
        b.Entity<InstanceSiteKey>()
            .HasOne(k => k.Instance).WithMany().HasForeignKey(k => k.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<InstanceSiteKey>().HasIndex(k => k.Hash).IsUnique();
        // Deleting a node forgets where its instances ran; the instances themselves stay (they are sites,
        // not the node's property) and fall back to remote on their next beat.
        b.Entity<Instance>()
            .HasOne(i => i.Node).WithMany()
            .HasForeignKey(i => i.NodeId).OnDelete(DeleteBehavior.SetNull);
        // Dedup key for logs piggybacked on the heartbeat, plus the ordering the view reads back by.
        b.Entity<InstanceLogEntry>().HasIndex(l => new { l.InstanceId, l.SourceId }).IsUnique();
        // Visitor statistics go with their instance; a day is replaced as a whole, so the key is unique.
        b.Entity<InstanceStat>()
            .HasOne(s => s.Instance).WithMany()
            .HasForeignKey(s => s.InstanceId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<InstanceStat>().HasIndex(s => new { s.InstanceId, s.Day, s.Kind, s.Key }).IsUnique();

        // The join code is what an enrolling instance is resolved by, so it must be unique and fast.
        b.Entity<Profile>().HasIndex(p => p.JoinCode).IsUnique();
        b.Entity<Profile>().HasIndex(p => p.Name).IsUnique();

        // Payload identity within a profile: setting key, username, plugin key, component type.
        b.Entity<ProfileSetting>().HasIndex(s => new { s.ProfileId, s.Key }).IsUnique();
        b.Entity<ProfileUser>().HasIndex(u => new { u.ProfileId, u.Username }).IsUnique();
        b.Entity<ProfilePlugin>().HasIndex(p => new { p.ProfileId, p.Key }).IsUnique();
        b.Entity<ProfileComponent>().HasIndex(c => new { c.ProfileId, c.Type }).IsUnique();
        b.Entity<ProfileTemplate>().HasIndex(t => new { t.ProfileId, t.Name }).IsUnique();

        foreach (var relation in new Action[]
        {
            () => b.Entity<ProfileSetting>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade),
            () => b.Entity<ProfileUser>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade),
            () => b.Entity<ProfilePlugin>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade),
            () => b.Entity<ProfileComponent>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade),
            () => b.Entity<ProfileTemplate>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade)
        }) relation();

        // --- Store: identity is the same key the instance uses, so it must be unique here too ---
        b.Entity<StorePlugin>().HasIndex(p => p.Key).IsUnique();
        b.Entity<StorePluginImage>().HasOne(x => x.StorePlugin).WithMany().HasForeignKey(x => x.StorePluginId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<StorePluginImage>().HasIndex(x => new { x.StorePluginId, x.Sort });
        b.Entity<StoreTemplate>().HasIndex(t => t.Name).IsUnique();
        b.Entity<StoreComponent>().HasIndex(c => c.Type).IsUnique();

        // Selections cascade from both sides: deleting a profile or a store entry only removes the
        // link, never the other end.
        b.Entity<ProfileStorePlugin>().HasIndex(x => new { x.ProfileId, x.StorePluginId }).IsUnique();
        b.Entity<ProfileStoreTemplate>().HasIndex(x => new { x.ProfileId, x.StoreTemplateId }).IsUnique();
        b.Entity<ProfileStoreComponent>().HasIndex(x => new { x.ProfileId, x.StoreComponentId }).IsUnique();
        b.Entity<ProfileGlobalUser>().HasIndex(x => new { x.ProfileId, x.UserId }).IsUnique();

        foreach (var link in new Action[]
        {
            () => { b.Entity<ProfileStorePlugin>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
                    b.Entity<ProfileStorePlugin>().HasOne(x => x.StorePlugin).WithMany().HasForeignKey(x => x.StorePluginId).OnDelete(DeleteBehavior.Cascade); },
            () => { b.Entity<ProfileStoreTemplate>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
                    b.Entity<ProfileStoreTemplate>().HasOne(x => x.StoreTemplate).WithMany().HasForeignKey(x => x.StoreTemplateId).OnDelete(DeleteBehavior.Cascade); },
            () => { b.Entity<ProfileStoreComponent>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
                    b.Entity<ProfileStoreComponent>().HasOne(x => x.StoreComponent).WithMany().HasForeignKey(x => x.StoreComponentId).OnDelete(DeleteBehavior.Cascade); },
            () => { b.Entity<ProfileGlobalUser>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
                    b.Entity<ProfileGlobalUser>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade); }
        }) link();
    }
}
