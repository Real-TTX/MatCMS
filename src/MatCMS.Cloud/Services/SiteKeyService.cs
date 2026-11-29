using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Shared;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Services;

/// <summary>
/// Site API keys the cloud makes for ONE instance (<see cref="InstanceSiteKey"/>) — so an operator can hand an AI client a key for a site's
/// own MCP server (<c>/mcp</c>) without signing in to that site. The admin page, <c>/api/v1/instances/{id}/site-keys</c> and the MCP tools
/// all come here.
/// <para>The key is made HERE, shown once, and kept nowhere: the row holds the SHA-256, and the site gets the same hash and the rights through
/// its configuration (<see cref="InstanceConfig.SiteApiKeys"/>). Making or revoking one asks the site to re-apply its configuration, so it
/// arrives on the next beat (about a minute) — the same path as the native-plugin switch.</para>
/// </summary>
public sealed class SiteKeyService
{
    private readonly AppDbContext _db;
    public SiteKeyService(AppDbContext db) => _db = db;

    public const int MaxActivePerInstance = 20;

    public sealed record Created(InstanceSiteKey Row, string Key);

    public Task<List<InstanceSiteKey>> ListAsync(Instance inst, CancellationToken ct = default) =>
        _db.InstanceSiteKeys.AsNoTracking().Where(k => k.InstanceId == inst.Id).OrderByDescending(k => k.Id).ToListAsync(ct);

    /// <summary>Makes a key for the site. Returns the row and the key in clear — the only moment it exists in clear — or the reason it was refused.</summary>
    public async Task<(Created? Made, string? Error)> CreateAsync(Instance inst, string? name, IEnumerable<string> rights, DateTime? expiresAt, string createdBy, CancellationToken ct = default)
    {
        if (inst.ProfileId is null)
            return (null, "Die Instanz hat kein Profil – ein Schlüssel erreicht sie erst mit einem Profil.");
        var clean = SiteKeyRights.Clean(rights);
        if (clean.Length == 0)
            return (null, "Keine gültigen Rechte. Beispiele: core.pages:write, core.media:read, blog:write.");
        if (expiresAt is { } e && e <= DateTime.UtcNow)
            return (null, "Das Ablaufdatum liegt in der Vergangenheit.");
        var active = await _db.InstanceSiteKeys.CountAsync(k => k.InstanceId == inst.Id && k.RevokedAt == null, ct);
        if (active >= MaxActivePerInstance)
            return (null, $"Diese Instanz hat schon {MaxActivePerInstance} aktive Schlüssel – erst einen widerrufen.");

        var key = SiteKeyRights.NewKey();
        var trimmed = (name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        var row = new InstanceSiteKey
        {
            InstanceId = inst.Id,
            Name = trimmed.Length == 0 ? "Cloud-Schlüssel" : trimmed.Length > 80 ? trimmed[..80] : trimmed,
            Prefix = key[..10], Hash = SiteKeyRights.Hash(key), Rights = clean, ExpiresAt = expiresAt,
            CreatedBy = createdBy.Length > 120 ? createdBy[..120] : createdBy
        };
        _db.InstanceSiteKeys.Add(row);
        RequestResync(inst);
        await _db.SaveChangesAsync(ct);
        return (new Created(row, key), null);
    }

    /// <summary>Revokes a key; the site revokes its copy on the next apply. False when there is no such (active) key on this instance.</summary>
    public async Task<bool> RevokeAsync(Instance inst, int keyId, CancellationToken ct = default)
    {
        var row = await _db.InstanceSiteKeys.FirstOrDefaultAsync(k => k.Id == keyId && k.InstanceId == inst.Id && k.RevokedAt == null, ct);
        if (row is null) return false;
        row.RevokedAt = DateTime.UtcNow;
        RequestResync(inst);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The list for an API answer — never the hash (it is not a secret on its own, but nothing outside needs it).</summary>
    public static object Describe(InstanceSiteKey k) => new
    {
        id = k.Id, name = k.Name, prefix = k.Prefix, rights = k.Rights.Split(',', StringSplitOptions.RemoveEmptyEntries),
        expiresAt = k.ExpiresAt, createdAt = k.CreatedAt, createdBy = k.CreatedBy, revokedAt = k.RevokedAt,
        active = k.RevokedAt is null && (k.ExpiresAt is null || k.ExpiresAt > DateTime.UtcNow)
    };

    /// <summary>The site pulls its configuration only when the revision moves or a re-sync is asked for; a key is per instance, so it is the latter.</summary>
    private static void RequestResync(Instance inst)
    {
        inst.ResyncRequestedAt = DateTime.UtcNow;
        inst.LastSyncError = null;
    }
}
