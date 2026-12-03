using System.Globalization;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// The back office: the folder tree with its rights, one folder (rights, files, upload), one file (data, versions, history), search, trash, log. Every
/// screen is a tree of library components; the one raw piece is the indented name cell of the tree (as the docs and the shop do).
/// The administrator may do everything — including what members never may: set rights, create top-level folders, move folders, delete for good.
/// </summary>
public static class AblageAdmin
{
    public const string Section = "/admin/p/ablage";
    public static string FolderUrl(long id) => Section + "/folders/" + I(id);
    public static string FileUrl(long id) => Section + "/files/" + I(id);
    private static string EditUrl(long id) => FileUrl(id) + "/edit";
    private static string PdfUrl(long id) => FileUrl(id) + "/pdf";
    private static string DownloadUrl(long id, long version = 0) => FileUrl(id) + "/download" + (version > 0 ? "?v=" + I(version) : "");

    public static void Register(IPluginBuilder b)
    {
        b.Admin.Section("ablage.nav", "ti-folders", AdminGroup.Content, 40)
            .Page("folders", null, FoldersAsync)
            .Page("folders/{id}", null, FolderAsync)
            .Page("files/{id}", null, FileAsync)
            .Page("files/{id}/download", null, DownloadAsync)
            .Page("files/{id}/edit", null, EditAsync)
            .Page("files/{id}/pdf", null, PdfAsync)
            .Page("search", null, SearchAsync)
            .Page("trash", null, TrashAsync)
            .Page("log", null, LogAsync)
            .Link("ablage.admin.folders", "folders", "ti-folders", also: new[] { "folders/{id}", "files/{id}", "files/{id}/edit" })
            .Link("ablage.admin.search", "search", "ti-search")
            .Link("ablage.admin.trash", "trash", "ti-trash")
            .Link("ablage.admin.log", "log", "ti-history")
            .Link("ablage.admin.settings", "_settings", "ti-settings");
        b.Admin.Tile(TileAsync);
    }

    private static long Id(IPluginContext ctx) => long.TryParse(ctx.Request.R("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    private static string PublicFolder(long id) => AblageUrls.Root + "/ordner/" + I(id);
    private static string PublicFile(long id) => AblageUrls.Root + "/datei/" + I(id);

    /// <summary>The rule of a folder in words, with "(geerbt)" when it comes from above.</summary>
    private static string RuleText(IPluginContext ctx, AblageRights.Rule r, long folderId) =>
        AblageRights.Describe(ctx, r) + (r.From != folderId ? " · " + ctx.T("ablage.rights.inherited") : "");

    // ---- the tree -----------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> FoldersAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        if (ctx.Request.IsPost && ctx.Request.Action == "starters")
        {
            var (folderId, created) = await AblageDocs.CreateStartersAsync(ctx, store, Actor.Of(ctx), ct);
            return folderId == 0 ? PluginResult.Redirect(Section + "/folders", ctx.T("ablage.admin.startersFailed"), true)
                : PluginResult.Redirect(FolderUrl(folderId), ctx.T("ablage.admin.startersCreated", created));
        }
        if (ctx.Request.IsPost && long.TryParse(ctx.Request.F("id"), out var pid) && tree.Get(pid) is { } target)
        {
            var who = Actor.Of(ctx);
            switch (ctx.Request.Action)
            {
                case "up":
                case "down":
                    await MoveAsync(store, tree, target, ctx.Request.Action == "up" ? -1 : 1, ct);
                    break;
                case "trash":
                    await AblageActions.TrashFolderAsync(store, who, target, ct);
                    return PluginResult.Redirect(Section + "/folders", ctx.T("ablage.admin.trashedFolder", target.Name));
            }
            return PluginResult.Redirect(Section + "/folders");
        }

        var rows = new List<UiTableRow>();
        foreach (var (f, depth) in tree.Flat())
        {
            var count = await store.CountFilesAsync(f.Id, ct);
            var arrow = depth > 0 ? "<i class=\"ti ti-corner-down-right muted\" aria-hidden=\"true\"></i> " : "";
            var name = Ui.Html($"<div style=\"padding-left:{depth * 24}px\">{arrow}<i class=\"ti ti-folder\" aria-hidden=\"true\"></i> <a href=\"{FolderUrl(f.Id)}\"><strong>{H(f.Name)}</strong></a>"
                               + (f.Description.Length > 0 ? $"<div class=\"muted\">{H(f.Description)}</div>" : "") + "</div>");
            var siblings = tree.Children(f.ParentId).Where(x => !x.IsTrashed).ToList();
            var idx = siblings.FindIndex(x => x.Id == f.Id);
            var actions = Ui.Inline(
                idx > 0 ? Ui.Action(ctx.T("ablage.admin.up"), "up", I(f.Id), icon: "ti-arrow-up") : null,
                idx >= 0 && idx < siblings.Count - 1 ? Ui.Action(ctx.T("ablage.admin.down"), "down", I(f.Id), icon: "ti-arrow-down") : null,
                Ui.Button(ctx.T("ablage.admin.addSub"), FolderUrl(0) + "?parent=" + I(f.Id), UiButtonKind.Ghost, "ti-folder-plus", small: true) with { IconOnly = true },
                Ui.Button(ctx.T("ablage.admin.edit"), FolderUrl(f.Id), UiButtonKind.Ghost, "ti-pencil", small: true),
                Ui.Action(ctx.T("ablage.admin.toTrash"), "trash", I(f.Id), UiButtonKind.Danger, confirm: ctx.T("ablage.admin.trashFolderConfirm", f.Name), icon: "ti-trash"));
            var read = AblageRights.Read(tree, f.Id);
            var write = AblageRights.Write(tree, f.Id);
            rows.Add(Ui.RowFor(tree.PathText(f.Id) + " " + f.Description, name,
                Ui.Text(RuleText(ctx, read, f.Id)) with { Inline = true }, Ui.Text(RuleText(ctx, write, f.Id)) with { Inline = true }, I(count), actions));
        }
        var table = Ui.Table(
            new[] { Ui.Column(ctx.T("ablage.admin.colFolder")), Ui.Column(ctx.T("ablage.admin.colRead")), Ui.Column(ctx.T("ablage.admin.colWrite")),
                    Ui.Column(ctx.T("ablage.admin.colFiles"), right: true), Ui.Column("", actions: true) },
            rows, searchPlaceholder: ctx.T("ablage.admin.searchFolders"), emptyText: ctx.T("ablage.admin.noFolders")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("ablage.admin.newFolder"), FolderUrl(0), icon: "ti-plus") }
        };
        return PluginResult.Page(Ui.Stack(
            Ui.PageHead(null, null, Ui.Button(ctx.T("ablage.admin.openArea"), AblageUrls.Root, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true }),
            table, Ui.Muted(ctx.T("ablage.admin.treeHelp")),
            Ui.Card(ctx.T("ablage.admin.templates"), Ui.Muted(ctx.T("ablage.admin.templatesHelp")),
                Ui.Action(ctx.T("ablage.admin.createStarters"), "starters", null, UiButtonKind.Ghost, icon: "ti-template") with { WithLabel = true })), ctx.T("ablage.admin.folders"));
    }

    private static async Task MoveAsync(AblageStore store, FolderTree tree, Folder f, int by, CancellationToken ct)
    {
        var siblings = tree.Children(f.ParentId).Where(x => !x.IsTrashed).ToList();
        var i = siblings.FindIndex(x => x.Id == f.Id);
        var j = i + by;
        if (i < 0 || j < 0 || j >= siblings.Count) return;
        (siblings[i], siblings[j]) = (siblings[j], siblings[i]);
        for (var k = 0; k < siblings.Count; k++)
            if (siblings[k].Sort != (k + 1) * 10) await store.Folders.UpdateAsync(siblings[k].Id, new Dictionary<string, object?> { ["sort"] = (long)((k + 1) * 10) }, ct);
    }

    // ---- one folder ---------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> FolderAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var id = Id(ctx);
        var folder = id > 0 ? tree.Get(id) : null;
        if (id > 0 && folder is null) return PluginResult.Redirect(Section + "/folders");
        var req = ctx.Request;
        var who = Actor.Of(ctx);
        string? error = null;
        var parentQ = long.TryParse(req.IsPost ? req.F("parent") : req.Q("parent"), out var pq) ? pq : folder?.ParentId ?? 0;

        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                {
                    var rights = AblageActions.Rights.Clean(req.F("read_mode"), req.F("read_roles"), req.F("write_mode"), req.F("write_roles"));
                    if (folder is null)
                    {
                        var (newId, problem) = await AblageActions.CreateFolderAsync(ctx, store, who, parentQ, req.F("name"), req.F("description"), rights, ct);
                        if (problem is null)
                        {
                            await AblageActions.SetTemplatesAsync(store, who, newId, req.F("templates") is "on" or "true" or "1", ct);
                            return PluginResult.Redirect(FolderUrl(newId), ctx.T("ablage.admin.saved"));
                        }
                        error = problem;
                    }
                    else
                    {
                        error = await AblageActions.UpdateFolderAsync(ctx, store, who, folder, req.F("name"), req.F("description"), parentQ, rights, ct: ct);
                        if (error is null)
                        {
                            await AblageActions.SetTemplatesAsync(store, who, folder.Id, req.F("templates") is "on" or "true" or "1", ct);
                            return PluginResult.Redirect(FolderUrl(folder.Id), ctx.T("ablage.admin.saved"));
                        }
                    }
                    break;
                }
                case "upload" when folder is not null:
                {
                    var up = req.File("file");
                    if (up is null || up.Length == 0) return PluginResult.Redirect(FolderUrl(folder.Id), ctx.T("ablage.admin.noFileChosen"), true);
                    await using var s = up.OpenRead();
                    var r = await AblageActions.UploadAsync(ctx, store, who, folder.Id, up.FileName, s, null, "", 0, ct);
                    if (r.Error is not null) return PluginResult.Redirect(FolderUrl(folder.Id), r.Error, true);
                    return PluginResult.Redirect(FolderUrl(folder.Id),
                        r.NewVersion ? ctx.T("ablage.admin.uploadedVersion", r.File!.Name, r.File.Version) : ctx.T("ablage.admin.uploaded", r.File!.Name));
                }
                case "trashFile" when folder is not null:
                    if (long.TryParse(req.F("id"), out var fid) && await store.FileAsync(fid, ct) is { IsTrashed: false } file)
                    {
                        await AblageActions.TrashFileAsync(store, who, file, ct);
                        return PluginResult.Redirect(FolderUrl(folder.Id), ctx.T("ablage.admin.trashedFile", file.Name));
                    }
                    return PluginResult.Redirect(FolderUrl(folder.Id));
                case "trash" when folder is not null:
                    await AblageActions.TrashFolderAsync(store, who, folder, ct);
                    return PluginResult.Redirect(Section + "/folders", ctx.T("ablage.admin.trashedFolder", folder.Name));
                case "newDoc" when folder is not null:
                {
                    var (doc, problem) = await AblagePublic.NewDocAsync(ctx, store, tree, Viewer.Backoffice, who, folder.Id, req.F("title"), req.F("template"), ct);
                    if (doc is not null) return PluginResult.Redirect(EditUrl(doc.Id), ctx.T("ablage.admin.docCreated", doc.Name));
                    return PluginResult.Redirect(FolderUrl(folder.Id), problem ?? "", true);
                }
            }
        }

        var roles = await AblageActions.KnownRolesAsync(ctx, tree, ct);
        var name = req.IsPost ? req.F("name") : folder?.Name ?? "";
        var description = req.IsPost ? req.F("description") : folder?.Description ?? "";
        var readMode = req.IsPost ? AblageRights.CleanRead(req.F("read_mode")) : folder?.ReadMode ?? "";
        var writeMode = req.IsPost ? AblageRights.CleanWrite(req.F("write_mode")) : folder?.WriteMode ?? "";
        var readRoles = req.IsPost ? req.F("read_roles") : folder?.ReadRoles ?? "";
        var writeRoles = req.IsPost ? req.F("write_roles") : folder?.WriteRoles ?? "";

        // what "inherit" would give here: the parent's rule (for a new folder: the chosen parent's)
        var parentForRule = folder?.ParentId ?? parentQ;
        string Inherited(Func<FolderTree, long, AblageRights.Rule> pick) =>
            parentForRule == 0 ? AblageRights.Describe(ctx, new AblageRights.Rule(AblageRights.None, Array.Empty<string>(), 0)) : AblageRights.Describe(ctx, pick(tree, parentForRule));

        var excluded = folder is null ? new HashSet<long>() : tree.Descendants(folder.Id).Select(d => d.Id).Append(folder.Id).ToHashSet();
        var parents = new List<UiOption> { Ui.Option("0", ctx.T("ablage.admin.topLevel")) };
        parents.AddRange(tree.Flat().Where(x => !excluded.Contains(x.Folder.Id)).Select(x => Ui.Option(I(x.Folder.Id), new string(' ', x.Depth * 3) + x.Folder.Name)));

        var form = Ui.Form(
            error is null ? null : Ui.Alert(error, UiTone.Error),
            Ui.Input("name", ctx.T("ablage.field.name"), name) with { Required = true, MaxLength = 120 },
            Ui.Select("parent", ctx.T("ablage.admin.parent"), I(parentQ), parents.ToArray()),
            Ui.TextArea("description", ctx.T("ablage.field.description"), description, 2),
            Ui.Heading(ctx.T("ablage.admin.rights"), 3),
            Ui.Select("read_mode", ctx.T("ablage.admin.readMode"), readMode,
                Ui.Option("", ctx.T("ablage.admin.inheritAs", Inherited(AblageRights.Read))), Ui.Option(AblageRights.Public, ctx.T("ablage.rights.public")),
                Ui.Option(AblageRights.Members, ctx.T("ablage.rights.members")), Ui.Option(AblageRights.Roles, ctx.T("ablage.admin.byRoles")),
                Ui.Option(AblageRights.None, ctx.T("ablage.rights.none"))),
            Ui.Tags("read_roles", ctx.T("ablage.admin.readRoles"), readRoles, roles) with { Help = ctx.T("ablage.admin.rolesHelp") },
            Ui.Select("write_mode", ctx.T("ablage.admin.writeMode"), writeMode,
                Ui.Option("", ctx.T("ablage.admin.inheritAs", Inherited(AblageRights.Write))), Ui.Option(AblageRights.Roles, ctx.T("ablage.admin.byRoles")),
                Ui.Option(AblageRights.None, ctx.T("ablage.rights.none"))),
            Ui.Tags("write_roles", ctx.T("ablage.admin.writeRoles"), writeRoles, roles) with { Help = ctx.T("ablage.admin.writeHelp") },
            Ui.Checkbox("templates", ctx.T("ablage.admin.isTemplates"), req.IsPost ? req.F("templates") is "on" or "true" or "1" : folder?.Templates ?? false) with { Help = ctx.T("ablage.admin.isTemplatesHelp") },
            Ui.FormActions(Ui.Submit(ctx.T("ablage.admin.save"), name: "action", value: "save"),
                folder is null ? null : Ui.Submit(ctx.T("ablage.admin.toTrash"), UiButtonKind.Danger, "action", "trash", ctx.T("ablage.admin.trashFolderConfirm", folder.Name), "ti-trash"))
        );

        if (folder is null)
            return PluginResult.Page(Ui.Columns(new UiNode?[] { Ui.Card(form) }, new UiNode?[] { Ui.Card(ctx.T("ablage.admin.rights"), Ui.Muted(ctx.T("ablage.admin.rightsHelp"))) }),
                ctx.T("ablage.admin.newFolder"));

        var files = await store.FilesInAsync(folder.Id, ct);
        var fileRows = files.Select(f => Ui.RowFor(f.Name + " " + f.Title + " " + f.Tags,
            Ui.Html($"<a href=\"{FileUrl(f.Id)}\"><i class=\"ti {Icon(f.Ext)}\" aria-hidden=\"true\"></i> <strong>{H(f.Shown)}</strong></a>"
                    + (f.Title.Length > 0 ? $"<div class=\"muted\">{H(f.Name)}</div>" : "")),
            Ui.Text("v" + I(f.Version)) with { Inline = true }, Size(ctx, f.Size), Ui.Text(Stamp(ctx, f.Updated) + (f.UpdatedName.Length > 0 ? " · " + f.UpdatedName : "")) with { Inline = true },
            Ui.Inline(
                Ui.Button(ctx.T("ablage.admin.download"), DownloadUrl(f.Id), UiButtonKind.Ghost, "ti-download", small: true) with { IconOnly = true },
                Ui.Button(ctx.T("ablage.admin.edit"), FileUrl(f.Id), UiButtonKind.Ghost, "ti-pencil", small: true),
                Ui.Action(ctx.T("ablage.admin.toTrash"), new Dictionary<string, string> { ["action"] = "trashFile", ["id"] = I(f.Id) }, UiButtonKind.Danger,
                    ctx.T("ablage.admin.trashFileConfirm", f.Name), "ti-trash"))));
        var filesTable = Ui.Table(
            new[] { Ui.Column(ctx.T("ablage.field.name")), Ui.Column(ctx.T("ablage.field.version")), Ui.Column(ctx.T("ablage.field.size"), right: true),
                    Ui.Column(ctx.T("ablage.field.changed")), Ui.Column("", actions: true) },
            fileRows, searchPlaceholder: files.Count > 8 ? ctx.T("ablage.admin.searchFiles") : null, emptyText: ctx.T("ablage.admin.noFiles"));
        var upload = Ui.Form(
            Ui.File("file", ctx.T("ablage.admin.chooseFile"), Accept) with { Help = ctx.T("ablage.admin.uploadHelp", Size(ctx, AblageSettings.MaxBytes(ctx))) },
            Ui.FormActions(Ui.Submit(ctx.T("ablage.admin.upload"), name: "action", value: "upload", icon: "ti-upload"))) with { Upload = true };
        var templates = await AblageDocs.TemplatesAsync(store, tree, Viewer.Backoffice, ct);
        var templateOptions = new List<UiOption> { Ui.Option("", ctx.T("ablage.pub.noTemplate")) };
        templateOptions.AddRange(templates.Select(t => Ui.Option(I(t.Id), AblagePrint.StripExt(t.Shown) + " · " + tree.PathText(t.FolderId))));
        var newDoc = Ui.Form(
            Ui.Input("title", ctx.T("ablage.field.title"), "") with { Required = true, MaxLength = 120, Placeholder = ctx.T("ablage.pub.newDocPlaceholder") },
            templates.Count > 0 ? Ui.Select("template", ctx.T("ablage.pub.template"), "", templateOptions.ToArray()) : null,
            Ui.Muted(templates.Count > 0 ? ctx.T("ablage.pub.newDocHint") : ctx.T("ablage.admin.noTemplatesYet")),
            Ui.FormActions(Ui.Submit(ctx.T("ablage.pub.newDocButton"), name: "action", value: "newDoc", icon: "ti-file-pencil")));
        var subs = tree.Children(folder.Id).Where(c => !c.IsTrashed).ToList();
        var subList = Ui.Table(new[] { Ui.Column(ctx.T("ablage.admin.colFolder")), Ui.Column(ctx.T("ablage.admin.colRead")) },
            subs.Select(s => Ui.Row(Ui.Link(s.Name, FolderUrl(s.Id)), RuleText(ctx, AblageRights.Read(tree, s.Id), s.Id))),
            emptyText: ctx.T("ablage.admin.noSubfolders")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("ablage.admin.addSub"), FolderUrl(0) + "?parent=" + I(folder.Id), UiButtonKind.Ghost, "ti-folder-plus", small: true) }
        };

        var main = new UiNode?[]
        {
            Ui.PageHead(tree.PathText(folder.Id), null, Ui.Button(ctx.T("ablage.admin.openArea"), PublicFolder(folder.Id), UiButtonKind.Ghost, "ti-external-link") with { NewTab = true }),
            Ui.Card(ctx.T("ablage.admin.files"), filesTable, upload),
            Ui.Card(ctx.T("ablage.pub.newDoc"), newDoc),
            Ui.Card(ctx.T("ablage.admin.subfolders"), subList)
        };
        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("ablage.admin.folderSettings"), form),
            Ui.Card(ctx.T("ablage.admin.effective"), Ui.KeyValue(
                (ctx.T("ablage.admin.colRead"), RuleText(ctx, AblageRights.Read(tree, folder.Id), folder.Id)),
                (ctx.T("ablage.admin.colWrite"), RuleText(ctx, AblageRights.Write(tree, folder.Id), folder.Id)),
                (ctx.T("ablage.admin.created"), Stamp(ctx, folder.Created) + (folder.CreatedName.Length > 0 ? " · " + folder.CreatedName : ""))))
        };
        return PluginResult.Page(Ui.Columns(main, side), folder.Name);
    }

    // ---- one file -----------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> FileAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null) return PluginResult.Redirect(Section + "/folders");
        var tree = await store.TreeAsync(ct);
        var req = ctx.Request;
        var who = Actor.Of(ctx);
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                    var target = long.TryParse(req.F("folder"), out var t) ? t : file.FolderId;
                    error = await AblageActions.UpdateFileAsync(ctx, store, who, file, req.F("name"), req.F("title"), req.F("description"), req.F("tags"), target, ct);
                    if (error is null) return PluginResult.Redirect(FileUrl(file.Id), ctx.T("ablage.admin.saved"));
                    break;
                case "version":
                {
                    var up = req.File("file");
                    if (up is null || up.Length == 0) return PluginResult.Redirect(FileUrl(file.Id), ctx.T("ablage.admin.noFileChosen"), true);
                    await using var s = up.OpenRead();
                    var r = await AblageActions.UploadAsync(ctx, store, who, file.FolderId, up.FileName, s, file, Line(req.F("note"), 200), 0, ct);
                    return r.Error is null ? PluginResult.Redirect(FileUrl(file.Id), ctx.T("ablage.admin.versionSaved", r.File!.Version))
                        : PluginResult.Redirect(FileUrl(file.Id), r.Error, true);
                }
                case "restoreVersion":
                    error = long.TryParse(req.F("v"), out var ver) ? await AblageActions.RestoreVersionAsync(ctx, store, who, file, ver, ct) : ctx.T("ablage.err.noVersion");
                    if (error is null) return PluginResult.Redirect(FileUrl(file.Id), ctx.T("ablage.admin.versionRestored", ver));
                    break;
                case "trash":
                    await AblageActions.TrashFileAsync(store, who, file, ct);
                    return PluginResult.Redirect(FolderUrl(file.FolderId), ctx.T("ablage.admin.trashedFile", file.Name));
                case "restore":
                    error = await AblageActions.RestoreFileAsync(ctx, store, who, file, ct);
                    if (error is null) return PluginResult.Redirect(FileUrl(file.Id), ctx.T("ablage.admin.restored", file.Name));
                    break;
                case "storePdf" when AblageDocs.IsDoc(file) && !file.IsTrashed:
                {
                    var r = await AblageDocs.StorePdfAsync(ctx, store, who, file, ct);
                    if (r.Error is null && r.File is not null) return PluginResult.Redirect(FileUrl(r.File.Id), ctx.T("ablage.admin.pdfStored", r.File.Name, r.File.Version));
                    error = r.Error;
                    break;
                }
            }
        }

        var versions = await store.VersionsOfAsync(file.Id, ct);
        var history = await store.ActivityAsync("file", file.Id, 50, ct);
        var folders = tree.Flat().Select(x => Ui.Option(I(x.Folder.Id), new string(' ', x.Depth * 3) + x.Folder.Name)).ToList();
        if (!tree.Exists(file.FolderId) || tree.Get(file.FolderId)!.IsTrashed) folders.Insert(0, Ui.Option(I(file.FolderId), "—"));
        var edit = Ui.Form(
            error is null ? null : Ui.Alert(error, UiTone.Error),
            file.IsTrashed ? Ui.Alert(ctx.T("ablage.admin.isTrashed", Stamp(ctx, file.Deleted), file.DeletedName), UiTone.Warning) : null,
            Ui.Input("name", ctx.T("ablage.field.fileName"), file.Name) with { Required = true, MaxLength = 120, Help = ctx.T("ablage.admin.nameHelp") },
            Ui.Input("title", ctx.T("ablage.field.title"), file.Title) with { MaxLength = 200 },
            Ui.Select("folder", ctx.T("ablage.field.folder"), I(file.FolderId), folders.ToArray()),
            Ui.Tags("tags", ctx.T("ablage.field.tags"), file.Tags, (await store.TagsAsync(null, ct)).Select(x => x.Tag)),
            Ui.TextArea("description", ctx.T("ablage.field.description"), file.Description, 3),
            Ui.FormActions(Ui.Submit(ctx.T("ablage.admin.save"), name: "action", value: "save"),
                file.IsTrashed ? Ui.Submit(ctx.T("ablage.admin.restore"), UiButtonKind.Ghost, "action", "restore", icon: "ti-arrow-back-up")
                    : Ui.Submit(ctx.T("ablage.admin.toTrash"), UiButtonKind.Danger, "action", "trash", ctx.T("ablage.admin.trashFileConfirm", file.Name), "ti-trash")));

        var versionRows = versions.Select(v => Ui.Row(
            Ui.Html("v" + I(v.Version) + (v.Version == file.Version ? " <span class=\"badge\">" + H(ctx.T("ablage.pub.current")) + "</span>" : "")
                    + (v.Note.Length > 0 ? $"<div class=\"muted\">{H(v.Note)}</div>" : "")),
            Ui.Text(Stamp(ctx, v.Created)) with { Inline = true }, Ui.Text(v.CreatedName) with { Inline = true }, Size(ctx, v.Size),
            Ui.Inline(
                Ui.Button(ctx.T("ablage.admin.download"), DownloadUrl(file.Id, v.Version), UiButtonKind.Ghost, "ti-download", small: true) with { IconOnly = true },
                v.Version != file.Version && !file.IsTrashed
                    ? Ui.Action(ctx.T("ablage.admin.restoreVersion"), new Dictionary<string, string> { ["action"] = "restoreVersion", ["v"] = I(v.Version) }, UiButtonKind.Ghost,
                        ctx.T("ablage.pub.restoreVersionConfirm", v.Version), "ti-arrow-back-up") with { WithLabel = true }
                    : null)));
        var versionTable = Ui.Table(new[] { Ui.Column(ctx.T("ablage.field.version")), Ui.Column(ctx.T("ablage.field.date")), Ui.Column(ctx.T("ablage.field.by")),
                                            Ui.Column(ctx.T("ablage.field.size"), right: true), Ui.Column("", actions: true) }, versionRows);
        var newVersion = file.IsTrashed ? null : Ui.Form(
            Ui.File("file", ctx.T("ablage.admin.chooseFile"), Accept),
            Ui.Input("note", ctx.T("ablage.field.note"), "") with { MaxLength = 200 },
            Ui.FormActions(Ui.Submit(ctx.T("ablage.admin.uploadVersion"), name: "action", value: "version", icon: "ti-upload"))) with { Upload = true };
        var historyTable = Ui.Table(new[] { Ui.Column(ctx.T("ablage.field.date")), Ui.Column(ctx.T("ablage.field.by")), Ui.Column(ctx.T("ablage.admin.colAction")) },
            history.Select(a => Ui.Row(Ui.Text(Stamp(ctx, a.At)) with { Inline = true }, Ui.Text(a.ByName) with { Inline = true }, AblagePublic.ActionText(ctx, a))),
            emptyText: ctx.T("ablage.admin.noHistory"));

        var isDoc = AblageDocs.IsDoc(file);
        UiNode preview = isDoc
            ? Ui.Html("<style>" + AblageMarkdown.Css + "</style>" + AblageMarkdown.Html(await AblageDocs.ReadTextAsync(ctx, store, file, 0, ct) ?? ""))
            : file.Ext == ".pdf"
            ? Ui.Html($"<iframe src=\"{DownloadUrl(file.Id)}?inline=1\" title=\"{H(file.Shown)}\" style=\"width:100%;height:70vh;border:1px solid var(--line);border-radius:var(--mat-radius-lg,10px);background:#fff\"></iframe>")
            : IsImage(file.Ext)
                ? Ui.Html($"<img src=\"{DownloadUrl(file.Id)}?inline=1\" alt=\"{H(file.Shown)}\" style=\"max-width:100%;height:auto;border-radius:var(--mat-radius-lg,10px)\">")
                : Ui.Empty(ctx.T("ablage.pub.noPreview"));

        var main = new UiNode?[]
        {
            Ui.PageHead(tree.Exists(file.FolderId) ? tree.PathText(file.FolderId) : null, null, new UiNode?[]
            {
                isDoc && !file.IsTrashed ? Ui.Button(ctx.T("ablage.pub.editDoc"), EditUrl(file.Id), UiButtonKind.Primary, "ti-pencil") : null,
                isDoc ? Ui.Button(ctx.T("ablage.pub.asPdf"), PdfUrl(file.Id), UiButtonKind.Ghost, "ti-file-type-pdf") with { NewTab = true } : null,
                isDoc && !file.IsTrashed ? Ui.Action(ctx.T("ablage.pub.storePdf"), "storePdf", null, UiButtonKind.Ghost, icon: "ti-file-export") with { WithLabel = true } : null,
                Ui.Button(ctx.T("ablage.admin.download"), DownloadUrl(file.Id), isDoc ? UiButtonKind.Ghost : UiButtonKind.Primary, "ti-download"),
                file.IsTrashed ? null : Ui.Button(ctx.T("ablage.admin.openArea"), PublicFile(file.Id), UiButtonKind.Ghost, "ti-external-link") with { NewTab = true }
            }.OfType<UiNode>().ToArray()),
            Ui.Card(ctx.T("ablage.admin.preview"), preview),
            Ui.Card(ctx.T("ablage.pub.versions"), versionTable, newVersion),
            Ui.Card(ctx.T("ablage.pub.history"), historyTable)
        };
        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("ablage.admin.fileData"), edit),
            Ui.Card(Ui.KeyValue((ctx.T("ablage.field.size"), Size(ctx, file.Size)), (ctx.T("ablage.field.type"), file.Ext.TrimStart('.').ToUpperInvariant()),
                (ctx.T("ablage.admin.downloads"), I(file.Downloads)), (ctx.T("ablage.admin.created"), Stamp(ctx, file.Created) + (file.CreatedName.Length > 0 ? " · " + file.CreatedName : "")),
                ("SHA-256", file.Sha256.Length > 16 ? file.Sha256[..16] + "…" : file.Sha256)))
        };
        return PluginResult.Page(Ui.Columns(main, side), file.Shown);
    }

    // ---- a written document -------------------------------------------------------------------------------------------

    /// <summary>The editor in the back office: text, server-drawn preview, note; saving checks the version it started from (as in the member area).</summary>
    public static async Task<PluginResult> EditAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null || !AblageDocs.IsDoc(file)) return PluginResult.Redirect(Section + "/folders");
        if (file.IsTrashed) return PluginResult.Redirect(FileUrl(file.Id));
        var req = ctx.Request;
        string text, note = "";
        long baseVersion = file.Version;
        string? error = null;
        UiNode? preview = null;
        if (req.IsPost)
        {
            text = AblageDocs.Normalize(req.F("text"));
            note = Line(req.F("note"), 200);
            baseVersion = long.TryParse(req.F("base"), out var b) ? b : 0;
            if (req.Action == "save")
            {
                var r = await AblageDocs.SaveAsync(ctx, store, Actor.Of(ctx), file, text, baseVersion, note, ct);
                if (r.Error is null)
                    return PluginResult.Redirect(FileUrl(file.Id), r.Changed ? ctx.T("ablage.admin.docSaved", r.File!.Version) : ctx.T("ablage.msg.docUnchanged"));
                error = r.Error;
                baseVersion = file.Version;                                       // a second click saves over the other version (which stays in the history)
            }
            else preview = Ui.Card(ctx.T("ablage.pub.preview"), Ui.Html("<style>" + AblageMarkdown.Css + "</style>" + AblageMarkdown.Html(text)));
        }
        else text = await AblageDocs.ReadTextAsync(ctx, store, file, 0, ct) ?? "";

        var tree = await store.TreeAsync(ct);
        var form = Ui.Form(
            error is null ? null : Ui.Alert(error, UiTone.Error),
            Ui.Hidden("base", I(baseVersion)),
            Ui.TextArea("text", ctx.T("ablage.pub.text"), text, 26) with { Help = ctx.T("ablage.admin.markdownHelp") },
            Ui.Input("note", ctx.T("ablage.field.note"), note) with { MaxLength = 200, Placeholder = ctx.T("ablage.pub.notePlaceholder") },
            Ui.FormActions(Ui.Submit(ctx.T("ablage.admin.save"), name: "action", value: "save", icon: "ti-device-floppy"),
                Ui.Submit(ctx.T("ablage.pub.preview"), UiButtonKind.Ghost, "action", "preview", icon: "ti-eye"),
                Ui.Button(ctx.T("ablage.pub.cancel"), FileUrl(file.Id), UiButtonKind.Ghost)));
        var help = Ui.Card(ctx.T("ablage.pub.formatHelp"), Ui.KeyValue(
            ("# …", ctx.T("ablage.fmt.heading")), ("**…**", ctx.T("ablage.fmt.bold")), ("*…*", ctx.T("ablage.fmt.italic")), ("- …", ctx.T("ablage.fmt.list")),
            ("1. …", ctx.T("ablage.fmt.numbered")), ("- [ ] …", ctx.T("ablage.fmt.task")), ("> …", ctx.T("ablage.fmt.quote")), ("[…](https://…)", ctx.T("ablage.fmt.link")),
            ("| A | B |", ctx.T("ablage.fmt.table")), ("---", ctx.T("ablage.fmt.rule")), ("`…`", ctx.T("ablage.fmt.code"))),
            Ui.Muted(ctx.T("ablage.fmt.placeholders")));
        var main = new UiNode?[]
        {
            Ui.PageHead(tree.Exists(file.FolderId) ? tree.PathText(file.FolderId) : null, null),
            Ui.Card(ctx.T("ablage.pub.editingVersion", I(file.Version), Stamp(ctx, file.Updated)), form),
            preview
        };
        return PluginResult.Page(Ui.Columns(main, new UiNode?[] { help }), ctx.T("ablage.pub.editTitle", file.Shown));
    }

    /// <summary>A document as a PDF on the letterhead (also one in the trash: the back office may look at everything).</summary>
    public static async Task<PluginResult> PdfAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null || !AblageDocs.IsDoc(file)) return PluginResult.NotFound();
        return await AblagePublic.PdfOfAsync(ctx, store, file, ct);
    }

    /// <summary>The back office's own way to a file — also to one in the trash and to every version.</summary>
    public static async Task<PluginResult> DownloadAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null) return PluginResult.NotFound();
        return await AblagePublic.ServeAsync(ctx, store, file, long.TryParse(ctx.Request.Q("v"), out var v) ? v : 0, ctx.Request.Q("inline") == "1", ct);
    }

    // ---- search -------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> SearchAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var q = Line(ctx.Request.Q("q"), 100);
        var tag = Line(ctx.Request.Q("tag"), 40);
        var all = tree.All.Where(f => !tree.IsGone(f.Id)).Select(f => f.Id).ToList();
        var hits = tag.Length > 0 ? await store.TaggedAsync(tag, all, ct) : q.Length > 0 ? await store.SearchAsync(q, all, 300, ct) : Array.Empty<FileItem>();
        var tags = await store.TagsAsync(all, ct);
        var form = Ui.Form(Ui.Input("q", ctx.T("ablage.admin.searchLabel"), q) with { Placeholder = ctx.T("ablage.pub.searchPlaceholder") },
            Ui.FormActions(Ui.Submit(ctx.T("ablage.pub.search"), icon: "ti-search"))) with { Action = Section + "/search" };
        var nodes = new List<UiNode?> { Ui.Card(form) };
        if (tags.Count > 0)
            nodes.Add(Ui.Card(ctx.T("ablage.field.tags"), Ui.Html(string.Concat(tags.Select(t =>
                $"<a class=\"badge\" href=\"{Section}/search?tag={Uri.EscapeDataString(t.Tag)}\">{H(t.Tag)} · {I(t.Count)}</a> ")))));
        if (q.Length > 0 || tag.Length > 0)
            nodes.Add(Ui.Table(new[] { Ui.Column(ctx.T("ablage.field.name")), Ui.Column(ctx.T("ablage.field.folder")), Ui.Column(ctx.T("ablage.field.changed")), Ui.Column("", actions: true) },
                hits.Select(f => Ui.Row(Ui.Link(f.Shown, FileUrl(f.Id)), Ui.Link(tree.PathText(f.FolderId), FolderUrl(f.FolderId)), Ui.Text(Stamp(ctx, f.Updated)) with { Inline = true },
                    Ui.Button(ctx.T("ablage.admin.download"), DownloadUrl(f.Id), UiButtonKind.Ghost, "ti-download", small: true) with { IconOnly = true })),
                emptyText: ctx.T("ablage.pub.noHits")));
        return PluginResult.Page(Ui.Stack(nodes.ToArray()), ctx.T("ablage.admin.search"));
    }

    // ---- trash --------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> TrashAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var who = Actor.Of(ctx);
        if (ctx.Request.IsPost)
        {
            long.TryParse(ctx.Request.F("id"), out var id);
            switch (ctx.Request.Action)
            {
                case "restoreFolder" when tree.Get(id) is { IsTrashed: true } f:
                {
                    var problem = await AblageActions.RestoreFolderAsync(ctx, store, who, f, ct);
                    return PluginResult.Redirect(Section + "/trash", problem ?? ctx.T("ablage.admin.restored", f.Name), problem is not null);
                }
                case "purgeFolder" when tree.Get(id) is { IsTrashed: true } f:
                    await AblageActions.PurgeFolderAsync(ctx, store, who, f, ct);
                    return PluginResult.Redirect(Section + "/trash", ctx.T("ablage.admin.purged", f.Name));
                case "restoreFile" when await store.FileAsync(id, ct) is { IsTrashed: true } file:
                {
                    var problem = await AblageActions.RestoreFileAsync(ctx, store, who, file, ct);
                    return PluginResult.Redirect(Section + "/trash", problem ?? ctx.T("ablage.admin.restored", file.Name), problem is not null);
                }
                case "purgeFile" when await store.FileAsync(id, ct) is { IsTrashed: true } file:
                    await AblageActions.PurgeFileAsync(ctx, store, who, file, ct);
                    return PluginResult.Redirect(Section + "/trash", ctx.T("ablage.admin.purged", file.Name));
                case "empty":
                {
                    var n = 0;
                    foreach (var f in tree.All.Where(f => f.IsTrashed)) { if (await store.FolderAsync(f.Id, ct) is { } still) { await AblageActions.PurgeFolderAsync(ctx, store, who, still, ct); n++; } }
                    foreach (var file in await store.TrashedFilesAsync(ct)) { await AblageActions.PurgeFileAsync(ctx, store, who, file, ct); n++; }
                    return PluginResult.Redirect(Section + "/trash", ctx.T("ablage.admin.emptied", n));
                }
            }
            return PluginResult.Redirect(Section + "/trash");
        }

        var rows = new List<UiTableRow>();
        foreach (var f in tree.All.Where(f => f.IsTrashed).OrderByDescending(f => f.Deleted))
            rows.Add(Ui.Row(Ui.Html($"<i class=\"ti ti-folder\" aria-hidden=\"true\"></i> <strong>{H(f.Name)}</strong>"), f.ParentId == 0 ? "/" : tree.PathText(f.ParentId),
                Ui.Text(Stamp(ctx, f.Deleted) + " · " + f.DeletedName) with { Inline = true }, TrashActions(ctx, "Folder", f.Id, f.Name)));
        foreach (var f in await store.TrashedFilesAsync(ct))
            rows.Add(Ui.Row(Ui.Html($"<a href=\"{FileUrl(f.Id)}\"><i class=\"ti {Icon(f.Ext)}\" aria-hidden=\"true\"></i> <strong>{H(f.Shown)}</strong></a>"),
                tree.Exists(f.FolderId) ? tree.PathText(f.FolderId) : "—", Ui.Text(Stamp(ctx, f.Deleted) + " · " + f.DeletedName) with { Inline = true },
                TrashActions(ctx, "File", f.Id, f.Name)));
        var table = Ui.Table(new[] { Ui.Column(ctx.T("ablage.field.name")), Ui.Column(ctx.T("ablage.field.folder")), Ui.Column(ctx.T("ablage.pub.trashedBy")), Ui.Column("", actions: true) },
            rows, emptyText: ctx.T("ablage.pub.trashEmpty")) with
        {
            Below = rows.Count == 0 ? Array.Empty<UiNode>() : new UiNode[]
            {
                Ui.Action(ctx.T("ablage.admin.emptyTrash"), "empty", null, UiButtonKind.Danger, ctx.T("ablage.admin.emptyConfirm"), "ti-trash-x") with { WithLabel = true }
            }
        };
        return PluginResult.Page(Ui.Stack(table, Ui.Muted(ctx.T("ablage.pub.trashHint", AblageSettings.Days(ctx)))), ctx.T("ablage.admin.trash"));
    }

    private static UiNode TrashActions(IPluginContext ctx, string kind, long id, string name) => Ui.Inline(
        Ui.Action(ctx.T("ablage.admin.restore"), "restore" + kind, I(id), UiButtonKind.Ghost, icon: "ti-arrow-back-up") with { WithLabel = true },
        Ui.Action(ctx.T("ablage.admin.purge"), "purge" + kind, I(id), UiButtonKind.Danger, ctx.T("ablage.admin.purgeConfirm", name), "ti-trash-x"));

    // ---- log ----------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> LogAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var lines = await store.ActivityAsync(null, 0, 1000, ct);
        var rows = lines.Select(a => Ui.RowFor(a.ByName + " " + a.ItemName + " " + a.Action + " " + a.Detail,
            Ui.Text(Stamp(ctx, a.At)) with { Inline = true }, Ui.Text(a.ByName) with { Inline = true },
            a.Kind == "file" ? Ui.Link(a.ItemName, FileUrl(a.ItemId)) : (UiNode)Ui.Link(a.ItemName, FolderUrl(a.ItemId)),
            AblagePublic.ActionText(ctx, a)) with { Tags = a.Kind });
        var table = Ui.Table(new[] { Ui.Column(ctx.T("ablage.field.date")), Ui.Column(ctx.T("ablage.field.by")), Ui.Column(ctx.T("ablage.admin.colItem")), Ui.Column(ctx.T("ablage.admin.colAction")) },
            rows, searchPlaceholder: ctx.T("ablage.admin.searchLog"), pageSize: 50, emptyText: ctx.T("ablage.admin.noHistory")) with
        {
            Filter = Ui.ListFilter(ctx.T("ablage.admin.colItem"), ("", ctx.T("ablage.admin.all")), ("file", ctx.T("ablage.admin.files")), ("folder", ctx.T("ablage.admin.foldersShort")))
        };
        return PluginResult.Page(Ui.Stack(table, Ui.Muted(ctx.T("ablage.admin.logHelp"))), ctx.T("ablage.admin.log"));
    }

    // ---- dashboard ----------------------------------------------------------------------------------------------------

    public static async Task<UiStat?> TileAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var files = await store.Files.CountAsync(DataQuery.Everything.Where("deleted", DataOp.IsNull), ct);
        var trash = await store.Files.CountAsync(DataQuery.Everything.Where("deleted", DataOp.NotNull), ct);
        return Ui.Stat(ctx.T("ablage.tile"), I(files), trash > 0 ? ctx.T("ablage.tileTrash", trash) : null, href: Section + "/folders");
    }
}
