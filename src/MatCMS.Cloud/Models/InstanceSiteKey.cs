namespace MatCMS.Cloud.Models;

/// <summary>
/// A site API key the cloud made for ONE instance (the site's own MCP server <c>/mcp</c> and its <c>/api/v1</c>), delivered in the instance's
/// configuration as <c>InstanceConfig.SiteApiKeys</c>. The key in clear is shown to the operator once when it is made and kept nowhere: this row
/// holds what the site holds — the SHA-256, the prefix, the rights. Revoking keeps the row (an audit trail of what could write to a site) and
/// the site revokes its copy on the next apply; deleting is not offered, a revoked row is the record.
/// </summary>
public class InstanceSiteKey
{
    public int Id { get; set; }
    public int InstanceId { get; set; }
    public Instance? Instance { get; set; }

    public string Name { get; set; } = "";
    /// <summary>The first characters of the key (<c>msk_ab12cd</c>), for both lists.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>SHA-256 of the whole key, lower-case hex — the same value the site stores.</summary>
    public string Hash { get; set; } = "";
    /// <summary>Comma-separated, cleaned by <c>SiteKeyRights.Clean</c> (the site cleans them again).</summary>
    public string Rights { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
    /// <summary>Who made it: the admin's name, or <c>api:</c>/<c>mcp:</c> + the operator key's name.</summary>
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }
}
