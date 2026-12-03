namespace MatCMS.Plugin.Ablage;

/// <summary>A folder of the tree. <see cref="ReadMode"/>/<see cref="WriteMode"/> empty = inherited from the parent.</summary>
public sealed record Folder(long Id, long ParentId, string Name, string Description, long Sort,
    string ReadMode, string ReadRoles, string WriteMode, string WriteRoles,
    DateTime? Created, string CreatedBy, string CreatedName, DateTime? Updated, DateTime? Deleted, string DeletedBy, string DeletedName, bool Templates = false)
{
    /// <summary>The folder itself was put into the trash (not: one of its parents).</summary>
    public bool IsTrashed => Deleted is not null;
}

/// <summary>A file with its current version.</summary>
public sealed record FileItem(long Id, long FolderId, string Name, string Title, string Description, string Tags, string Ext, string Type, long Size,
    string Sha256, long Version, long Downloads, DateTime? Created, string CreatedBy, string CreatedName, DateTime? Updated, string UpdatedBy, string UpdatedName,
    DateTime? Deleted, string DeletedBy, string DeletedName)
{
    /// <summary>The file was put into the trash.</summary>
    public bool IsTrashed => Deleted is not null;
    /// <summary>The keywords as typed, without empty ones.</summary>
    public IReadOnlyList<string> TagList => AblageText.SplitTags(Tags);
    /// <summary>What a list shows: the title, else the file name.</summary>
    public string Shown => Title.Length > 0 ? Title : Name;
}

/// <summary>One uploaded state of a file. <see cref="Store"/> is the name in the plugin's private files.</summary>
public sealed record FileVersion(long Id, long FileId, long Version, string Store, string Original, string Ext, string Type, long Size, string Sha256, string Note,
    DateTime? Created, string CreatedBy, string CreatedName);

/// <summary>A line of the log: who did what to which item.</summary>
public sealed record Activity(long Id, DateTime? At, string By, string ByName, string Action, string Kind, long ItemId, string ItemName, string Detail);

/// <summary>Who acts: <c>m:{id}</c> a member, <c>a:{name}</c> the back office, <c>op</c> an operation (AI, cloud, MCP).</summary>
public sealed record Actor(string By, string Name)
{
    public static Actor Of(IPluginContext ctx)
    {
        if (ctx.User.IsAdmin) return new Actor("a:" + ctx.User.Name, ctx.User.Name.Length > 0 ? ctx.User.Name : "Admin");
        if (ctx.Member is { } m) return new Actor("m:" + m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), AblageText.MemberName(m));
        return new Actor("op", ctx.Request.ApiCaller.Length > 0 ? "API " + ctx.Request.ApiCaller : "KI/API");
    }

    public static Actor Op(IPluginContext ctx) => new("op", ctx.Request.ApiCaller.Length > 0 ? "API " + ctx.Request.ApiCaller : "KI/API");
}

/// <summary>
/// The person a page is drawn for: an administrator of the back office (may do everything), a signed-in member with the roles of the account AND those
/// other plugins name for it (<c>member.roles</c>), or an anonymous visitor.
/// </summary>
public sealed class Viewer
{
    public bool Admin { get; init; }
    public long MemberId { get; init; }
    public string Name { get; init; } = "";
    public IReadOnlySet<string> Roles { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool TwoFactor { get; init; }
    /// <summary>The site's setting: "" off, "write" for writing, "all" for everything that is not public.</summary>
    public string TwoFactorRule { get; init; } = "";

    public bool SignedIn => MemberId > 0;

    public static readonly Viewer Anonymous = new();
    public static readonly Viewer Backoffice = new() { Admin = true };
}

/// <summary>What a viewer may do with a folder.</summary>
public enum Access
{
    /// <summary>Nothing (and the folder is not even shown).</summary>
    None,
    /// <summary>Would be allowed, but the site requires a second factor the member has not set up.</summary>
    NeedsTwoFactor,
    /// <summary>Allowed.</summary>
    Allowed
}
