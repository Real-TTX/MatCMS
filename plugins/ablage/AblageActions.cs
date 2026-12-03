using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// What a change MEANS — the one place for it, used by the member area, the back office and the operations alike: the files on disk, the rows, the log.
/// Rights are checked by the callers (they know who is asking); the rules that hold for everybody (allowed types, size, names, loops) are checked here.
/// </summary>
public static class AblageActions
{
    /// <summary>The event other plugins answer with the roles they keep for an account: <c>{member_id}</c> → <c>{roles:[…]}</c>.</summary>
    public const string RolesEvent = "member.roles";
    /// <summary>The event other plugins answer with the role names they hand out: <c>{}</c> → <c>{roles:[…]}</c>.</summary>
    public const string RoleListEvent = "member.roles.list";

    // ---- who asks -----------------------------------------------------------------------------------------------------

    /// <summary>The person this request is for: the back office's admin, a member with the roles of the account AND those other plugins name for it, or nobody.</summary>
    public static async Task<Viewer> ViewerAsync(IPluginContext ctx, CancellationToken ct)
    {
        var rule = AblageSettings.TwoFactorRule(ctx);
        if (ctx.User.IsAdmin) return new Viewer { Admin = true, Name = ctx.User.Name, TwoFactorRule = rule, TwoFactor = true };
        if (ctx.Member is not { } m) return new Viewer { TwoFactorRule = rule };
        var roles = new HashSet<string>(m.Roles, StringComparer.OrdinalIgnoreCase);
        foreach (var answer in await ctx.Events.CollectAsync(RolesEvent, new JsonObject { ["member_id"] = m.Id }, ct))
            if (answer["roles"] is JsonArray list)
                foreach (var r in list)
                    if (r is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0) roles.Add(s.Trim());
        return new Viewer { MemberId = m.Id, Name = AblageText.MemberName(m), Roles = roles, TwoFactor = m.TwoFactorEnabled, TwoFactorRule = rule };
    }

    /// <summary>Role names to suggest in the rights form: those other plugins hand out, plus those already used in the store.</summary>
    public static async Task<IReadOnlyList<string>> KnownRolesAsync(IPluginContext ctx, FolderTree tree, CancellationToken ct)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var answer in await ctx.Events.CollectAsync(RoleListEvent, new JsonObject(), ct))
            if (answer["roles"] is JsonArray list)
                foreach (var r in list)
                    if (r is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0) set.Add(s.Trim());
        foreach (var f in tree.All)
            foreach (var r in AblageRights.CleanRoles(f.ReadRoles).Concat(AblageRights.CleanRoles(f.WriteRoles))) set.Add(r);
        return set.ToList();
    }

    // ---- the log ------------------------------------------------------------------------------------------------------

    public static Task LogAsync(AblageStore store, Actor who, string action, string kind, long itemId, string itemName, string detail = "", CancellationToken ct = default) =>
        store.Log.InsertAsync(new Dictionary<string, object?>
        {
            ["at"] = DateTime.UtcNow, ["by"] = who.By, ["by_name"] = who.Name, ["action"] = action, ["kind"] = kind, ["item_id"] = itemId,
            ["item_name"] = itemName, ["detail"] = AblageText.Line(detail, 400)
        }, ct);

    // ---- folders ------------------------------------------------------------------------------------------------------

    /// <summary>The rights of a folder as a form or an operation sent them; null = leave them as they are.</summary>
    public sealed record Rights(string ReadMode, string ReadRoles, string WriteMode, string WriteRoles)
    {
        public static Rights Clean(string? readMode, string? readRoles, string? writeMode, string? writeRoles) => new(
            AblageRights.CleanRead(readMode), AblageText.JoinTags(AblageRights.CleanRoles(readRoles)),
            AblageRights.CleanWrite(writeMode), AblageText.JoinTags(AblageRights.CleanRoles(writeRoles)));
    }

    /// <summary>Creates a folder. A member's folder always inherits (<paramref name="rights"/> null); only the back office sets rights.</summary>
    public static async Task<(long Id, string? Error)> CreateFolderAsync(IPluginContext ctx, AblageStore store, Actor who, long parentId, string name, string description,
        Rights? rights, CancellationToken ct = default)
    {
        name = AblageText.Line(name, 120);
        if (name.Length == 0) return (0, ctx.T("ablage.err.nameMissing"));
        var tree = await store.TreeAsync(ct);
        if (parentId != 0 && (!tree.Exists(parentId) || tree.IsGone(parentId))) return (0, ctx.T("ablage.err.noFolder"));
        if (tree.Children(parentId).Any(f => !f.IsTrashed && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
            return (0, ctx.T("ablage.err.folderExists", name));
        var r = rights ?? new Rights("", "", "", "");
        var now = DateTime.UtcNow;
        var sort = tree.Children(parentId).Select(f => f.Sort).DefaultIfEmpty(0).Max() + 10;
        var id = await store.Folders.InsertAsync(new Dictionary<string, object?>
        {
            ["parent_id"] = parentId, ["name"] = name, ["description"] = AblageText.Para(description, 1000), ["sort"] = sort,
            ["read_mode"] = r.ReadMode, ["read_roles"] = r.ReadRoles, ["write_mode"] = r.WriteMode, ["write_roles"] = r.WriteRoles,
            ["created"] = now, ["created_by"] = who.By, ["created_name"] = who.Name, ["updated"] = now
        }, ct);
        await LogAsync(store, who, "folder.create", "folder", id, name, parentId == 0 ? "" : tree.PathText(parentId), ct);
        return (id, null);
    }

    /// <summary>Changes a folder: name and description always, parent and rights only when given (the back office's).</summary>
    public static async Task<string?> UpdateFolderAsync(IPluginContext ctx, AblageStore store, Actor who, Folder f, string name, string description,
        long? parentId, Rights? rights, long? sort = null, CancellationToken ct = default)
    {
        name = AblageText.Line(name, 120);
        if (name.Length == 0) return ctx.T("ablage.err.nameMissing");
        var tree = await store.TreeAsync(ct);
        var parent = parentId ?? f.ParentId;
        if (parent != f.ParentId)
        {
            if (parent != 0 && (!tree.Exists(parent) || tree.IsGone(parent))) return ctx.T("ablage.err.noFolder");
            if (tree.WouldLoop(f.Id, parent)) return ctx.T("ablage.err.loop");
        }
        if (tree.Children(parent).Any(x => x.Id != f.Id && !x.IsTrashed && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            return ctx.T("ablage.err.folderExists", name);
        var values = new Dictionary<string, object?> { ["name"] = name, ["description"] = AblageText.Para(description, 1000), ["parent_id"] = parent, ["updated"] = DateTime.UtcNow };
        if (sort is long s) values["sort"] = s;
        if (rights is not null)
        {
            values["read_mode"] = rights.ReadMode; values["read_roles"] = rights.ReadRoles;
            values["write_mode"] = rights.WriteMode; values["write_roles"] = rights.WriteRoles;
        }
        await store.Folders.UpdateAsync(f.Id, values, ct);
        if (name != f.Name) await LogAsync(store, who, "folder.rename", "folder", f.Id, name, f.Name, ct);
        if (parent != f.ParentId) await LogAsync(store, who, "folder.move", "folder", f.Id, name, parent == 0 ? "/" : tree.PathText(parent), ct);
        if (rights is not null && (rights.ReadMode != f.ReadMode || rights.ReadRoles != f.ReadRoles || rights.WriteMode != f.WriteMode || rights.WriteRoles != f.WriteRoles))
            await LogAsync(store, who, "folder.rights", "folder", f.Id, name,
                $"read: {(rights.ReadMode.Length == 0 ? "inherit" : rights.ReadMode)} {rights.ReadRoles} · write: {(rights.WriteMode.Length == 0 ? "inherit" : rights.WriteMode)} {rights.WriteRoles}".Trim(), ct);
        if (description != f.Description && name == f.Name) await LogAsync(store, who, "folder.edit", "folder", f.Id, name, "", ct);
        return null;
    }

    /// <summary>Marks a folder as a template folder (its documents are offered under "Neues Dokument") or takes the mark away.</summary>
    public static async Task SetTemplatesAsync(AblageStore store, Actor who, long folderId, bool on, CancellationToken ct = default)
    {
        if (await store.FolderAsync(folderId, ct) is not { } f || f.Templates == on) return;
        await store.Folders.UpdateAsync(folderId, new Dictionary<string, object?> { ["templates"] = on ? 1L : 0L }, ct);
        await LogAsync(store, who, on ? "folder.templates" : "folder.notemplates", "folder", f.Id, f.Name, "", ct);
    }

    public static async Task TrashFolderAsync(AblageStore store, Actor who, Folder f, CancellationToken ct = default)
    {
        await store.Folders.UpdateAsync(f.Id, new Dictionary<string, object?> { ["deleted"] = DateTime.UtcNow, ["deleted_by"] = who.By, ["deleted_name"] = who.Name }, ct);
        await LogAsync(store, who, "trash", "folder", f.Id, f.Name, "", ct);
    }

    /// <summary>Takes a folder out of the trash. Refused while its parent is in the trash itself; a parent that is gone for good puts it on the top level.</summary>
    public static async Task<string?> RestoreFolderAsync(IPluginContext ctx, AblageStore store, Actor who, Folder f, CancellationToken ct = default)
    {
        var tree = await store.TreeAsync(ct);
        if (f.ParentId != 0 && tree.Exists(f.ParentId) && tree.IsGone(f.ParentId)) return ctx.T("ablage.err.parentTrashed");
        var values = new Dictionary<string, object?> { ["deleted"] = null, ["deleted_by"] = null, ["deleted_name"] = null, ["updated"] = DateTime.UtcNow };
        if (f.ParentId != 0 && !tree.Exists(f.ParentId)) values["parent_id"] = 0L;
        await store.Folders.UpdateAsync(f.Id, values, ct);
        await LogAsync(store, who, "restore", "folder", f.Id, f.Name, "", ct);
        return null;
    }

    /// <summary>Deletes a folder for good: itself, every folder below it, and every file in them with all versions.</summary>
    public static async Task<int> PurgeFolderAsync(IPluginContext ctx, AblageStore store, Actor who, Folder f, CancellationToken ct = default)
    {
        var tree = await store.TreeAsync(ct);
        var ids = tree.Descendants(f.Id).Select(d => d.Id).Append(f.Id).ToList();
        var files = await store.AllFilesInAsync(ids, ct);
        foreach (var file in files) await RemoveFileAsync(ctx, store, file, ct);
        foreach (var id in ids) await store.Folders.DeleteAsync(id, ct);
        await LogAsync(store, who, "purge", "folder", f.Id, f.Name, $"{ids.Count} / {files.Count}", ct);
        return files.Count;
    }

    // ---- files --------------------------------------------------------------------------------------------------------

    /// <summary>The answer of an upload: the file (new, or the one it became a version of), whether it was a new version, or why not.</summary>
    public sealed record UploadResult(FileItem? File, bool NewVersion, string? Error);

    /// <summary>
    /// Stores an uploaded file in a folder. A file of the same name already there gets it as its NEXT VERSION (re-uploading "Protokoll.pdf" keeps the old
    /// one); with <paramref name="intoFile"/> it always becomes that file's next version, whatever its name. The content is checked while it is written:
    /// allowed type by name AND by its first bytes, the size limit, and it is hashed on the way.
    /// </summary>
    public static async Task<UploadResult> UploadAsync(IPluginContext ctx, AblageStore store, Actor who, long folderId, string fileName, Stream content,
        FileItem? intoFile = null, string note = "", long maxBytes = 0, CancellationToken ct = default, string createdAction = "upload")
    {
        var name = AblageText.CleanName(fileName);
        var ext = AblageText.AllowedExt(name);
        if (name.Length == 0 || ext.Length == 0) return new(null, false, ctx.T("ablage.err.type", name));
        if (maxBytes <= 0) maxBytes = AblageSettings.MaxBytes(ctx);
        var tree = await store.TreeAsync(ct);
        var folder = intoFile?.FolderId ?? folderId;
        if (!tree.Exists(folder) || tree.IsGone(folder)) return new(null, false, ctx.T("ablage.err.noFolder"));

        var target = intoFile ?? await store.FileByNameAsync(folder, name, ct);
        var isNew = target is null;
        var now = DateTime.UtcNow;
        long fileId;
        if (target is null)
        {
            fileId = await store.Files.InsertAsync(new Dictionary<string, object?>
            {
                ["folder_id"] = folder, ["name"] = name, ["ext"] = ext, ["type"] = AblageText.TypeOf(ext), ["version"] = 0L, ["last_version"] = 0L,
                ["created"] = now, ["created_by"] = who.By, ["created_name"] = who.Name, ["updated"] = now, ["updated_by"] = who.By, ["updated_name"] = who.Name
            }, ct);
        }
        else fileId = target.Id;

        var stored = await StoreVersionAsync(ctx, store, who, fileId, name, ext, content, note, maxBytes, ct);
        if (stored.Error is not null)
        {
            if (isNew) await store.Files.DeleteAsync(fileId, ct);
            return new(null, false, stored.Error);
        }
        var shownName = isNew ? name : intoFile is not null ? AblageText.WithExt(target!.Name, ext) : target!.Name;
        await store.Files.UpdateAsync(fileId, new Dictionary<string, object?>
        {
            ["name"] = shownName, ["ext"] = ext, ["type"] = AblageText.TypeOf(ext), ["size"] = stored.Version!.Size, ["sha256"] = stored.Version.Sha256,
            ["version"] = stored.Version.Version, ["updated"] = now, ["updated_by"] = who.By, ["updated_name"] = who.Name
        }, ct);
        await LogAsync(store, who, isNew ? createdAction : "version", "file", fileId, shownName,
            isNew ? tree.PathText(folder) : "v" + AblageText.I(stored.Version.Version) + (note.Length > 0 ? " · " + note : ""), ct);
        return new(await store.FileAsync(fileId, ct), !isNew, null);
    }

    private sealed record Stored(FileVersion? Version, string? Error);

    /// <summary>Writes the content as the file's next version (number taken atomically) and records it. Nothing is left behind when it is refused.</summary>
    private static async Task<Stored> StoreVersionAsync(IPluginContext ctx, AblageStore store, Actor who, long fileId, string original, string ext, Stream content,
        string note, long maxBytes, CancellationToken ct)
    {
        var number = await store.Files.IncrementAsync(fileId, "last_version", 1, ct: ct);
        if (number is not long v) return new(null, ctx.T("ablage.err.noFile"));
        // a random part: two uploads at the same moment never write to the same name
        var name = $"f/{AblageText.I(fileId)}/{AblageText.I(v)}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}{ext}";
        using var check = new CheckedStream(content, maxBytes);
        try
        {
            await ctx.Files.SaveAsync(name, check, ct);
        }
        catch (TooLargeException)
        {
            return new(null, ctx.T("ablage.err.tooLarge", AblageText.Size(ctx, maxBytes)));
        }
        if (check.Length == 0 || !AblageText.LooksLike(ext, check.Head))
        {
            await ctx.Files.DeleteAsync(name, ct);
            return new(null, check.Length == 0 ? ctx.T("ablage.err.empty") : ctx.T("ablage.err.content", ext));
        }
        var now = DateTime.UtcNow;
        var sha = check.Sha256Hex();
        try
        {
            await store.Versions.InsertAsync(new Dictionary<string, object?>
            {
                ["file_id"] = fileId, ["version"] = v, ["store"] = name, ["original"] = AblageText.CleanName(original), ["ext"] = ext, ["type"] = AblageText.TypeOf(ext),
                ["size"] = check.Length, ["sha256"] = sha, ["note"] = AblageText.Line(note, 200), ["created"] = now, ["created_by"] = who.By, ["created_name"] = who.Name
            }, ct);
        }
        catch
        {
            await ctx.Files.DeleteAsync(name, ct);
            throw;
        }
        return new(new FileVersion(0, fileId, v, name, original, ext, AblageText.TypeOf(ext), check.Length, sha, note, now, who.By, who.Name), null);
    }

    /// <summary>An older version becomes the newest again — as a NEW version with its content (nothing is overwritten, the history stays).</summary>
    public static async Task<string?> RestoreVersionAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem file, long version, CancellationToken ct = default)
    {
        if (file.IsTrashed) return ctx.T("ablage.err.noFile");          // a version written into the trash would be invisible
        var old = await store.VersionAsync(file.Id, version, ct);
        if (old is null) return ctx.T("ablage.err.noVersion");
        await using var stream = await ctx.Files.OpenAsync(old.Store, ct);
        if (stream is null) return ctx.T("ablage.err.noVersion");
        var r = await UploadAsync(ctx, store, who, file.FolderId, AblageText.WithExt(file.Name, old.Ext), stream, file, ctx.T("ablage.note.restored", version), long.MaxValue, ct);
        return r.Error;
    }

    /// <summary>The fields a person edits: name (keeps its extension), title, description, keywords, folder.</summary>
    public static async Task<string?> UpdateFileAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem f, string name, string title, string description,
        string tags, long folderId, CancellationToken ct = default)
    {
        name = AblageText.CleanName(name);
        if (name.Length == 0) return ctx.T("ablage.err.nameMissing");
        // the extension says what the content is: renaming may not change it
        if (!string.Equals(System.IO.Path.GetExtension(name), f.Ext, StringComparison.OrdinalIgnoreCase)) name = AblageText.WithExt(name, f.Ext);
        var tree = await store.TreeAsync(ct);
        if (folderId != f.FolderId && (!tree.Exists(folderId) || tree.IsGone(folderId))) return ctx.T("ablage.err.noFolder");
        if (!string.Equals(name, f.Name, StringComparison.OrdinalIgnoreCase) || folderId != f.FolderId)
            if (await store.FileByNameAsync(folderId, name, ct) is { } other && other.Id != f.Id) return ctx.T("ablage.err.fileExists", name);
        var cleanTags = AblageText.JoinTags(AblageText.SplitTags(tags).Take(20));
        await store.Files.UpdateAsync(f.Id, new Dictionary<string, object?>
        {
            ["name"] = name, ["title"] = AblageText.Line(title, 200), ["description"] = AblageText.Para(description, 2000), ["tags"] = cleanTags,
            ["folder_id"] = folderId, ["updated"] = DateTime.UtcNow, ["updated_by"] = who.By, ["updated_name"] = who.Name
        }, ct);
        if (name != f.Name) await LogAsync(store, who, "rename", "file", f.Id, name, f.Name, ct);
        if (folderId != f.FolderId) await LogAsync(store, who, "move", "file", f.Id, name, tree.PathText(folderId), ct);
        if (AblageText.Line(title, 200) != f.Title || AblageText.Para(description, 2000) != f.Description || cleanTags != f.Tags)
            await LogAsync(store, who, "edit", "file", f.Id, name, "", ct);
        return null;
    }

    public static async Task TrashFileAsync(AblageStore store, Actor who, FileItem f, CancellationToken ct = default)
    {
        await store.Files.UpdateAsync(f.Id, new Dictionary<string, object?> { ["deleted"] = DateTime.UtcNow, ["deleted_by"] = who.By, ["deleted_name"] = who.Name }, ct);
        await LogAsync(store, who, "trash", "file", f.Id, f.Name, "", ct);
    }

    /// <summary>Takes a file out of the trash, into its folder — refused while that folder is in the trash or gone, or a file of its name is back there.</summary>
    public static async Task<string?> RestoreFileAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem f, CancellationToken ct = default)
    {
        var tree = await store.TreeAsync(ct);
        if (!tree.Exists(f.FolderId)) return ctx.T("ablage.err.noFolder");
        if (tree.IsGone(f.FolderId)) return ctx.T("ablage.err.folderTrashed");
        if (await store.FileByNameAsync(f.FolderId, f.Name, ct) is { } other && other.Id != f.Id) return ctx.T("ablage.err.fileExists", f.Name);
        await store.Files.UpdateAsync(f.Id, new Dictionary<string, object?> { ["deleted"] = null, ["deleted_by"] = null, ["deleted_name"] = null }, ct);
        await LogAsync(store, who, "restore", "file", f.Id, f.Name, "", ct);
        return null;
    }

    /// <summary>Deletes a file for good, with every version on disk.</summary>
    public static async Task PurgeFileAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem f, CancellationToken ct = default)
    {
        await RemoveFileAsync(ctx, store, f, ct);
        await LogAsync(store, who, "purge", "file", f.Id, f.Name, "", ct);
    }

    private static async Task RemoveFileAsync(IPluginContext ctx, AblageStore store, FileItem f, CancellationToken ct)
    {
        foreach (var v in await store.VersionsOfAsync(f.Id, ct))
            if (ctx.Files.IsValidName(v.Store)) await ctx.Files.DeleteAsync(v.Store, ct);
        await store.Versions.DeleteWhereAsync(DataQuery.Everything.Eq("file_id", f.Id), ct);
        await store.Files.DeleteAsync(f.Id, ct);
    }

    /// <summary>The daily job: what lies in the trash longer than the setting says goes for good.</summary>
    public static async Task<int> PurgeExpiredAsync(IPluginContext ctx, CancellationToken ct = default)
    {
        var store = new AblageStore(ctx.Data);
        var before = DateTime.UtcNow.AddDays(-AblageSettings.Days(ctx));
        var who = new Actor("job", ctx.T("ablage.log.job"));
        var n = 0;
        foreach (var r in await store.Folders.QueryAsync(DataQuery.Everything.Where("deleted", DataOp.Lt, before), ct))
        {
            if (await store.FolderAsync(r.Id, ct) is { } f) { await PurgeFolderAsync(ctx, store, who, f, ct); n++; }
        }
        foreach (var r in await store.Files.QueryAsync(DataQuery.Everything.Where("deleted", DataOp.Lt, before), ct))
        {
            await PurgeFileAsync(ctx, store, who, AblageStore.FileOf(r), ct);
            n++;
        }
        return n;
    }

    // ---- accounts -----------------------------------------------------------------------------------------------------

    /// <summary>An account was deleted: its name leaves every row (files stay — they belong to the site, not to whoever uploaded them).</summary>
    public static async Task EraseMemberAsync(IPluginContext ctx, long memberId, CancellationToken ct = default)
    {
        var store = new AblageStore(ctx.Data);
        var by = "m:" + AblageText.I(memberId);
        var gone = ctx.T("ablage.deletedMember");
        foreach (var (table, cols) in new (IDataTable, string[])[]
                 {
                     (store.Folders, new[] { "created", "deleted" }), (store.Files, new[] { "created", "updated", "deleted" }),
                     (store.Versions, new[] { "created" })
                 })
            foreach (var c in cols)
                await table.UpdateWhereAsync(DataQuery.Everything.Eq(c + "_by", by), new Dictionary<string, object?> { [c + "_by"] = "m:0", [c + "_name"] = gone }, ct);
        await store.Log.UpdateWhereAsync(DataQuery.Everything.Eq("by", by), new Dictionary<string, object?> { ["by"] = "m:0", ["by_name"] = gone }, ct);
    }

    /// <summary>The data-protection export: what the account did in the store (its log lines; the files themselves are the site's).</summary>
    public static async Task<JsonNode?> ExportMemberAsync(IPluginContext ctx, long memberId, CancellationToken ct = default)
    {
        var store = new AblageStore(ctx.Data);
        var lines = await store.ActivityByAsync("m:" + AblageText.I(memberId), ct);
        if (lines.Count == 0) return null;
        var list = new JsonArray();
        foreach (var a in lines)
            list.Add(new JsonObject
            {
                ["at"] = a.At?.ToString("o"), ["action"] = a.Action, ["kind"] = a.Kind, ["item"] = a.ItemName, ["detail"] = a.Detail, ["name"] = a.ByName
            });
        return new JsonObject { ["plugin"] = "ablage", ["data"] = new JsonObject { ["activity"] = list } };
    }
}

/// <summary>Thrown by <see cref="CheckedStream"/> when the content is larger than allowed.</summary>
public sealed class TooLargeException : Exception
{
    public TooLargeException() : base("The file is larger than allowed.") { }
}

/// <summary>A read-through stream that counts, hashes and keeps the first bytes of what passes — and stops at a size limit.</summary>
public sealed class CheckedStream : Stream
{
    private readonly Stream _inner;
    private readonly long _max;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _head = new byte[16];
    private int _headLength;
    private long _length;

    public CheckedStream(Stream inner, long max) { _inner = inner; _max = max; }

    /// <summary>The first bytes (up to 16).</summary>
    public ReadOnlySpan<byte> Head => _head.AsSpan(0, _headLength);

    public string Sha256Hex() => Convert.ToHexString(_hash.GetCurrentHash()).ToLowerInvariant();

    private void Seen(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        if (_headLength < _head.Length)
        {
            var take = Math.Min(_head.Length - _headLength, data.Length);
            data[..take].CopyTo(_head.AsSpan(_headLength));
            _headLength += take;
        }
        _hash.AppendData(data);
        _length += data.Length;
        if (_length > _max) throw new TooLargeException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var n = _inner.Read(buffer);
        Seen(buffer[..n]);
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var n = await _inner.ReadAsync(buffer, cancellationToken);
        Seen(buffer.Span[..n]);
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _length; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hash.Dispose();
        base.Dispose(disposing);
    }
}
