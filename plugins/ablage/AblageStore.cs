namespace MatCMS.Plugin.Ablage;

/// <summary>The tables of the store and the plain reads and writes on them. What a change MEANS (log, files on disk, rights) is in <see cref="AblageActions"/>.</summary>
public sealed class AblageStore
{
    public const string TFolders = "folders", TFiles = "files", TVersions = "versions", TActivity = "activity";

    private readonly IPluginData _data;
    public AblageStore(IPluginData data) => _data = data;

    public IDataTable Folders => _data.Table(TFolders);
    public IDataTable Files => _data.Table(TFiles);
    public IDataTable Versions => _data.Table(TVersions);
    public IDataTable Log => _data.Table(TActivity);

    public static void Declare(IDataBuilder b)
    {
        b.Table(TFolders, t => t.Int("parent_id", required: true, def: "0").Text("name", required: true, def: "").Text("description").Int("sort", def: "0")
            .Text("read_mode").Text("read_roles").Text("write_mode").Text("write_roles")
            .Timestamp("created").Text("created_by").Text("created_name").Timestamp("updated")
            .Timestamp("deleted").Text("deleted_by").Text("deleted_name").Int("templates", def: "0")
            .Index("parent_id"));
        b.Table(TFiles, t => t.Int("folder_id", required: true, def: "0").Text("name", required: true, def: "").Text("title").Text("description").Text("tags")
            .Text("ext").Text("type").Int("size", def: "0").Text("sha256").Int("version", def: "0").Int("last_version", def: "0").Int("downloads", def: "0")
            .Timestamp("created").Text("created_by").Text("created_name").Timestamp("updated").Text("updated_by").Text("updated_name")
            .Timestamp("deleted").Text("deleted_by").Text("deleted_name")
            .Index("folder_id").Index("deleted"));
        b.Table(TVersions, t => t.Int("file_id", required: true, def: "0").Int("version", required: true, def: "0").Text("store").Text("original").Text("ext").Text("type")
            .Int("size", def: "0").Text("sha256").Text("note").Timestamp("created").Text("created_by").Text("created_name")
            .UniqueIndex("file_id", "version"));
        b.Table(TActivity, t => t.Timestamp("at").Text("by").Text("by_name").Text("action").Text("kind").Int("item_id", def: "0").Text("item_name").Text("detail")
            .Index("at").Index("kind", "item_id").Index("by"));
    }

    // ---- mapping ------------------------------------------------------------------------------------------------------

    public static Folder FolderOf(DataRow r) => new(r.Id, r.Int("parent_id"), r.Text("name"), r.Text("description"), r.Int("sort"),
        AblageRights.CleanRead(r.Text("read_mode")), r.Text("read_roles"), AblageRights.CleanWrite(r.Text("write_mode")), r.Text("write_roles"),
        r.Timestamp("created"), r.Text("created_by"), r.Text("created_name"), r.Timestamp("updated"), r.Timestamp("deleted"), r.Text("deleted_by"), r.Text("deleted_name"), r.Int("templates") == 1);

    public static FileItem FileOf(DataRow r) => new(r.Id, r.Int("folder_id"), r.Text("name"), r.Text("title"), r.Text("description"), r.Text("tags"),
        r.Text("ext"), r.Text("type"), r.Int("size"), r.Text("sha256"), r.Int("version"), r.Int("downloads"),
        r.Timestamp("created"), r.Text("created_by"), r.Text("created_name"), r.Timestamp("updated"), r.Text("updated_by"), r.Text("updated_name"),
        r.Timestamp("deleted"), r.Text("deleted_by"), r.Text("deleted_name"));

    public static FileVersion VersionOf(DataRow r) => new(r.Id, r.Int("file_id"), r.Int("version"), r.Text("store"), r.Text("original"), r.Text("ext"), r.Text("type"),
        r.Int("size"), r.Text("sha256"), r.Text("note"), r.Timestamp("created"), r.Text("created_by"), r.Text("created_name"));

    public static Activity ActivityOf(DataRow r) => new(r.Id, r.Timestamp("at"), r.Text("by"), r.Text("by_name"), r.Text("action"), r.Text("kind"), r.Int("item_id"),
        r.Text("item_name"), r.Text("detail"));

    // ---- reads --------------------------------------------------------------------------------------------------------

    public async Task<FolderTree> TreeAsync(CancellationToken ct = default) =>
        new((await Folders.QueryAsync(DataQuery.Everything, ct)).Select(FolderOf));

    public async Task<Folder?> FolderAsync(long id, CancellationToken ct = default) =>
        id > 0 && await Folders.GetAsync(id, ct) is { } r ? FolderOf(r) : null;

    public async Task<FileItem?> FileAsync(long id, CancellationToken ct = default) =>
        id > 0 && await Files.GetAsync(id, ct) is { } r ? FileOf(r) : null;

    /// <summary>The files of a folder that are not in the trash, by name.</summary>
    public async Task<IReadOnlyList<FileItem>> FilesInAsync(long folderId, CancellationToken ct = default) =>
        (await Files.QueryAsync(DataQuery.Everything.Eq("folder_id", folderId).Where("deleted", DataOp.IsNull), ct))
            .Select(FileOf).OrderBy(f => f.Shown, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Every file (also trashed ones) of the given folders.</summary>
    public async Task<IReadOnlyList<FileItem>> AllFilesInAsync(IReadOnlyCollection<long> folderIds, CancellationToken ct = default) =>
        folderIds.Count == 0 ? Array.Empty<FileItem>()
            : (await Files.QueryAsync(DataQuery.Everything.Where("folder_id", DataOp.In, folderIds.ToList()), ct)).Select(FileOf).ToList();

    /// <summary>A file of this name in the folder (case ignored), not in the trash — an upload under the same name becomes its next version.</summary>
    public async Task<FileItem?> FileByNameAsync(long folderId, string name, CancellationToken ct = default) =>
        (await FilesInAsync(folderId, ct)).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<FileVersion>> VersionsOfAsync(long fileId, CancellationToken ct = default) =>
        (await Versions.QueryAsync(DataQuery.Everything.Eq("file_id", fileId).OrderBy("version", descending: true), ct)).Select(VersionOf).ToList();

    public async Task<FileVersion?> VersionAsync(long fileId, long version, CancellationToken ct = default) =>
        await Versions.FindAsync(DataQuery.Everything.Eq("file_id", fileId).Eq("version", version), ct) is { } r ? VersionOf(r) : null;

    public async Task<IReadOnlyList<FileItem>> TrashedFilesAsync(CancellationToken ct = default) =>
        (await Files.QueryAsync(DataQuery.Everything.Where("deleted", DataOp.NotNull).OrderBy("deleted", descending: true), ct)).Select(FileOf).ToList();

    /// <summary>
    /// Search over name, title, keywords and description of files not in the trash, in the given folders. Each word must match somewhere (case ignored);
    /// the database narrows by the first word, the rest is checked here.
    /// </summary>
    public async Task<IReadOnlyList<FileItem>> SearchAsync(string q, IReadOnlyCollection<long> folderIds, int max = 100, CancellationToken ct = default)
    {
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(w => w.Length > 0).Take(6).ToList();
        if (words.Count == 0 || folderIds.Count == 0) return Array.Empty<FileItem>();
        var first = words[0];
        var query = DataQuery.Everything.Where("deleted", DataOp.IsNull).Where("folder_id", DataOp.In, folderIds.ToList())
            .Either(new DataFilter("name", DataOp.Contains, first), new DataFilter("title", DataOp.Contains, first),
                new DataFilter("tags", DataOp.Contains, first), new DataFilter("description", DataOp.Contains, first))
            .OrderBy("updated", descending: true);
        var hits = (await Files.QueryAsync(query, ct)).Select(FileOf)
            .Where(f => words.All(w => Matches(f, w))).Take(max).ToList();
        return hits;
    }

    /// <summary>Files carrying a keyword (exactly, case ignored) in the given folders.</summary>
    public async Task<IReadOnlyList<FileItem>> TaggedAsync(string tag, IReadOnlyCollection<long> folderIds, CancellationToken ct = default)
    {
        if (tag.Trim().Length == 0 || folderIds.Count == 0) return Array.Empty<FileItem>();
        var rows = await Files.QueryAsync(DataQuery.Everything.Where("deleted", DataOp.IsNull).Where("folder_id", DataOp.In, folderIds.ToList())
            .Where("tags", DataOp.Contains, tag.Trim()), ct);
        return rows.Select(FileOf).Where(f => f.TagList.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f.Shown, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool Matches(FileItem f, string w) =>
        f.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || f.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)
        || f.Description.Contains(w, StringComparison.CurrentCultureIgnoreCase) || f.TagList.Any(t => t.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>The newest files (not trashed) of the given folders.</summary>
    public async Task<IReadOnlyList<FileItem>> RecentAsync(IReadOnlyCollection<long> folderIds, int max, CancellationToken ct = default) =>
        folderIds.Count == 0 ? Array.Empty<FileItem>()
            : (await Files.QueryAsync(DataQuery.Everything.Where("deleted", DataOp.IsNull).Where("folder_id", DataOp.In, folderIds.ToList())
                .OrderBy("updated", descending: true).Page(0, max), ct)).Select(FileOf).ToList();

    /// <summary>Every keyword in use (in the given folders), with its count.</summary>
    public async Task<IReadOnlyList<(string Tag, int Count)>> TagsAsync(IReadOnlyCollection<long>? folderIds = null, CancellationToken ct = default)
    {
        var q = DataQuery.Everything.Where("deleted", DataOp.IsNull).Where("tags", DataOp.NotNull);
        if (folderIds is not null) q = q.Where("folder_id", DataOp.In, folderIds.ToList());
        var counts = new Dictionary<string, (string Shown, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in (await Files.QueryAsync(q, ct)).Select(FileOf))
            foreach (var t in f.TagList)
                counts[t] = counts.TryGetValue(t, out var c) ? (c.Shown, c.Count + 1) : (t, 1);
        return counts.Values.OrderBy(v => v.Shown, StringComparer.CurrentCultureIgnoreCase).Select(v => (v.Shown, v.Count)).ToList();
    }

    public async Task<IReadOnlyList<Activity>> ActivityAsync(string? kind, long itemId, int max, CancellationToken ct = default)
    {
        var q = DataQuery.Everything;
        if (kind is not null) q = q.Eq("kind", kind).Eq("item_id", itemId);
        return (await Log.QueryAsync(q.OrderBy("at", descending: true).OrderBy("id", descending: true).Page(0, max), ct)).Select(ActivityOf).ToList();
    }

    public async Task<IReadOnlyList<Activity>> ActivityByAsync(string by, CancellationToken ct = default) =>
        (await Log.QueryAsync(DataQuery.Everything.Eq("by", by).OrderBy("at", descending: true), ct)).Select(ActivityOf).ToList();

    public async Task<long> CountFilesAsync(long folderId, CancellationToken ct = default) =>
        await Files.CountAsync(DataQuery.Everything.Eq("folder_id", folderId).Where("deleted", DataOp.IsNull), ct);
}
