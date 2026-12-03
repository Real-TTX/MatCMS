namespace MatCMS.Plugin.Ablage;

/// <summary>
/// The rights of the store, as pure functions over the folder tree (no database — tested on their own). A folder's own setting wins; an empty one is
/// the parent's; the top level without a setting is <see cref="None"/> (back office only): a new store is CLOSED, nothing becomes visible by accident.
/// Writing implies reading. Changing rights is never a member's — only the back office's.
/// </summary>
public static class AblageRights
{
    /// <summary>Read: everybody, also signed out.</summary>
    public const string Public = "public";
    /// <summary>Read: every signed-in member.</summary>
    public const string Members = "members";
    /// <summary>Read or write: members holding one of the listed roles.</summary>
    public const string Roles = "roles";
    /// <summary>Read or write: the back office only.</summary>
    public const string None = "none";
    /// <summary>Not set here: the parent's.</summary>
    public const string Inherit = "";

    public static readonly string[] ReadModes = { Inherit, Public, Members, Roles, None };
    public static readonly string[] WriteModes = { Inherit, Roles, None };

    /// <summary>A rule after inheritance: the mode and, for <see cref="Roles"/>, the roles; <see cref="From"/> is the folder that set it (0 = the default).</summary>
    public sealed record Rule(string Mode, IReadOnlyList<string> RoleList, long From);

    /// <summary>A mode as stored: one of the known ones, else <see cref="Inherit"/> (a value from a form or an operation is never trusted).</summary>
    public static string CleanRead(string? mode) => ReadModes.Contains(mode ?? "") ? mode ?? "" : Inherit;
    /// <inheritdoc cref="CleanRead"/>
    public static string CleanWrite(string? mode) => WriteModes.Contains(mode ?? "") ? mode ?? "" : Inherit;

    /// <summary>The roles of a rule cleaned: trimmed, no commas, no doubles, at most 30.</summary>
    public static IReadOnlyList<string> CleanRoles(string? csv) => AblageText.SplitTags(csv).Take(30).ToList();

    /// <summary>The effective read rule of a folder.</summary>
    public static Rule Read(FolderTree tree, long folderId) => Resolve(tree, folderId, f => (f.ReadMode, f.ReadRoles));

    /// <summary>The effective write rule of a folder.</summary>
    public static Rule Write(FolderTree tree, long folderId) => Resolve(tree, folderId, f => (f.WriteMode, f.WriteRoles));

    private static Rule Resolve(FolderTree tree, long folderId, Func<Folder, (string Mode, string Roles)> pick)
    {
        foreach (var f in tree.SelfAndAncestors(folderId))
        {
            var (mode, roles) = pick(f);
            if (mode.Length > 0) return new Rule(mode, CleanRoles(roles), f.Id);
        }
        return new Rule(None, Array.Empty<string>(), 0);
    }

    private static bool Holds(Viewer v, Rule r) => v.SignedIn && r.RoleList.Any(v.Roles.Contains);

    /// <summary>
    /// May the viewer read the folder (its files, its sub-folders' names)? A folder in the trash — or below one — is readable by nobody here (the trash
    /// pages ask <see cref="CanWriteIgnoringTrash"/>). Write implies read.
    /// </summary>
    public static Access CanRead(FolderTree tree, Viewer v, long folderId)
    {
        if (!tree.Exists(folderId) || tree.IsGone(folderId)) return Access.None;
        if (v.Admin) return Access.Allowed;
        var r = Read(tree, folderId);
        var allowed = r.Mode switch
        {
            Public => true,
            Members => v.SignedIn,
            Roles => Holds(v, r),
            _ => false
        };
        if (!allowed && WriteRule(tree, v, folderId)) allowed = true;
        if (!allowed) return Access.None;
        if (r.Mode != Public && v.TwoFactorRule == "all" && !v.TwoFactor) return Access.NeedsTwoFactor;
        return Access.Allowed;
    }

    /// <summary>May the viewer change what is in the folder (upload, new version, rename, sub-folder, trash)?</summary>
    public static Access CanWrite(FolderTree tree, Viewer v, long folderId)
    {
        if (!tree.Exists(folderId) || tree.IsGone(folderId)) return Access.None;
        return CanWriteIgnoringTrash(tree, v, folderId);
    }

    /// <summary>Write access as if nothing were in the trash — for the trash itself (may this member take a thing back out?).</summary>
    public static Access CanWriteIgnoringTrash(FolderTree tree, Viewer v, long folderId)
    {
        if (!tree.Exists(folderId)) return Access.None;
        if (v.Admin) return Access.Allowed;
        if (!WriteRule(tree, v, folderId)) return Access.None;
        if (v.TwoFactorRule is "write" or "all" && !v.TwoFactor) return Access.NeedsTwoFactor;
        return Access.Allowed;
    }

    private static bool WriteRule(FolderTree tree, Viewer v, long folderId)
    {
        var w = Write(tree, folderId);
        return w.Mode == Roles && Holds(v, w);
    }

    /// <summary>The top of what a viewer sees: readable folders whose parent is NOT readable (or the top level).</summary>
    public static IReadOnlyList<Folder> Roots(FolderTree tree, Viewer v) =>
        tree.All.Where(f => CanRead(tree, v, f.Id) != Access.None)
            .Where(f => f.ParentId == 0 || CanRead(tree, v, f.ParentId) == Access.None)
            .OrderBy(f => f.Sort).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The words for a rule: "Öffentlich", "Alle Mitglieder", "Rollen: vorstand, kasse", "Nur Backoffice".</summary>
    public static string Describe(IPluginContext ctx, Rule r) => r.Mode switch
    {
        Public => ctx.T("ablage.rights.public"),
        Members => ctx.T("ablage.rights.members"),
        Roles => r.RoleList.Count == 0 ? ctx.T("ablage.rights.rolesNone") : ctx.T("ablage.rights.rolesList", string.Join(", ", r.RoleList)),
        _ => ctx.T("ablage.rights.none")
    };
}

/// <summary>The whole folder tree in memory (folders are few; files are asked per folder).</summary>
public sealed class FolderTree
{
    private readonly Dictionary<long, Folder> _byId;
    private readonly ILookup<long, Folder> _children;

    public FolderTree(IEnumerable<Folder> folders)
    {
        All = folders.ToList();
        _byId = All.ToDictionary(f => f.Id);
        _children = All.ToLookup(f => f.ParentId);
    }

    public IReadOnlyList<Folder> All { get; }

    public bool Exists(long id) => _byId.ContainsKey(id);

    public Folder? Get(long id) => _byId.TryGetValue(id, out var f) ? f : null;

    /// <summary>The sub-folders, in their order (trashed ones included — callers filter).</summary>
    public IEnumerable<Folder> Children(long parentId) =>
        _children[parentId].OrderBy(f => f.Sort).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>The folder, then its parent, up to the top. Stops at a loop or a missing parent (a restore may leave one).</summary>
    public IEnumerable<Folder> SelfAndAncestors(long id)
    {
        var seen = new HashSet<long>();
        var cur = Get(id);
        while (cur is not null && seen.Add(cur.Id) && seen.Count <= 64)
        {
            yield return cur;
            cur = cur.ParentId == 0 ? null : Get(cur.ParentId);
        }
    }

    /// <summary>The path from the top down to the folder.</summary>
    public IReadOnlyList<Folder> Path(long id) => SelfAndAncestors(id).Reverse().ToList();

    /// <summary>The folder or one above it is in the trash.</summary>
    public bool IsGone(long id) => SelfAndAncestors(id).Any(f => f.IsTrashed);

    /// <summary>Every folder below <paramref name="id"/> (not the folder itself), loop-safe.</summary>
    public IReadOnlyList<Folder> Descendants(long id)
    {
        var list = new List<Folder>();
        var seen = new HashSet<long> { id };
        var queue = new Queue<long>();
        queue.Enqueue(id);
        while (queue.Count > 0)
            foreach (var c in _children[queue.Dequeue()])
                if (seen.Add(c.Id)) { list.Add(c); queue.Enqueue(c.Id); }
        return list;
    }

    /// <summary>Would hanging <paramref name="id"/> under <paramref name="newParent"/> make a loop?</summary>
    public bool WouldLoop(long id, long newParent) =>
        newParent == id || (newParent != 0 && Descendants(id).Any(d => d.Id == newParent));

    /// <summary>The folders in tree order with their depth — for lists and drop-downs.</summary>
    public IReadOnlyList<(Folder Folder, int Depth)> Flat(bool withTrashed = false)
    {
        var list = new List<(Folder, int)>();
        var seen = new HashSet<long>();
        void Walk(long parent, int depth)
        {
            foreach (var f in Children(parent))
            {
                if (!seen.Add(f.Id) || (!withTrashed && f.IsTrashed)) continue;
                list.Add((f, depth));
                Walk(f.Id, depth + 1);
            }
        }
        Walk(0, 0);
        // orphans (parent missing after a restore) show at the top level
        foreach (var f in All.Where(f => !seen.Contains(f.Id) && f.ParentId != 0 && !Exists(f.ParentId) && (withTrashed || !f.IsTrashed)))
        {
            seen.Add(f.Id);
            list.Add((f, 0));
            Walk(f.Id, 1);
        }
        return list;
    }

    /// <summary>"Verein / Vorstand / Protokolle".</summary>
    public string PathText(long id) => string.Join(" / ", Path(id).Select(f => f.Name));
}
