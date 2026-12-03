using System.Globalization;
using System.Text;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>Addresses of the member area. Every link goes through here (with the language prefix of the page).</summary>
public static class AblageUrls
{
    public const string Root = "/ablage";
    public static string Base(IPluginContext ctx) => ctx.Site.LocalePrefix(ctx.Locale) + Root;
    public static string Folder(IPluginContext ctx, long id) => Base(ctx) + "/ordner/" + I(id);
    public static string File(IPluginContext ctx, long id) => Base(ctx) + "/datei/" + I(id);
    public static string Download(IPluginContext ctx, long id, long version = 0, bool inline = false)
    {
        var q = new List<string>();
        if (version > 0) q.Add("v=" + I(version));
        if (inline) q.Add("inline=1");
        return File(ctx, id) + "/download" + (q.Count > 0 ? "?" + string.Join("&", q) : "");
    }
    public static string Search(IPluginContext ctx, string q = "", string tag = "") =>
        Base(ctx) + "/suche" + (tag.Length > 0 ? "?tag=" + Uri.EscapeDataString(tag) : q.Length > 0 ? "?q=" + Uri.EscapeDataString(q) : "");
    public static string Trash(IPluginContext ctx) => Base(ctx) + "/papierkorb";
    public static string Upload(IPluginContext ctx) => Base(ctx) + "/hochladen";
    public static string Edit(IPluginContext ctx, long id) => File(ctx, id) + "/bearbeiten";
    public static string Pdf(IPluginContext ctx, long id) => File(ctx, id) + "/pdf";
}

/// <summary>
/// The member area: what a visitor may read, and — with the right to write — upload, new versions, folders, renaming, the trash. Plain HTML in the site's
/// look (the public site loads no admin toolkit), every value encoded. A folder or file a visitor may not read answers 404, not 403: it does not say
/// that it exists. A signed-out visitor who follows a link to something for members is sent to sign in first.
/// </summary>
public static class AblagePublic
{
    public static void Register(IPluginBuilder b)
    {
        // Pages with a form carry the antiforgery token (and are therefore never cached); a page only to read needs none. Several members of one
        // club may share an address (the club house), so the POST limit is generous.
        var read = new PublicRouteOptions { Methods = PluginMethod.Get };
        var form = new PublicRouteOptions { Antiforgery = true, PostsPerMinute = 120 };
        b.Route(AblageUrls.Root, IndexAsync, read);
        b.Route(AblageUrls.Root + "/suche", SearchAsync, read);
        b.Route(AblageUrls.Root + "/papierkorb", TrashAsync, form);
        b.Route(AblageUrls.Root + "/ordner/{id}", FolderAsync, form);
        b.Route(AblageUrls.Root + "/datei/{id}", FileAsync, form);
        b.Route(AblageUrls.Root + "/datei/{id}/download", DownloadAsync, read);
        b.Route(AblageUrls.Root + "/datei/{id}/bearbeiten", EditAsync, form);
        b.Route(AblageUrls.Root + "/datei/{id}/pdf", PdfAsync, read);
        b.Route(AblageUrls.Root + "/hochladen", UploadAsync, new PublicRouteOptions
        {
            Methods = PluginMethod.Post, RequireMember = true, Antiforgery = true, PostsPerMinute = 120, MaxBodyMegabytes = AblageSettings.HardMaxMb
        });
    }

    private static long Id(IPluginContext ctx) => long.TryParse(ctx.Request.R("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    private static string Here(IPluginContext ctx) => ctx.Site.LocalePrefix(ctx.Locale) + ctx.Request.Path;

    private static PluginResult SignIn(IPluginContext ctx) =>
        PluginResult.Redirect(MemberPaths.SignIn + "?returnUrl=" + Uri.EscapeDataString(Here(ctx)));

    private static PluginResult TwoFactor(IPluginContext ctx) =>
        PluginResult.Redirect(MemberPaths.Security + "?pflicht=1&returnUrl=" + Uri.EscapeDataString(Here(ctx)));

    /// <summary>
    /// The gate in front of a folder: null = go on. A signed-out visitor gets the sign-in page for anything that exists and is not public, a member
    /// without the required second factor the page that sets it up, everybody else who may not read it a 404.
    /// </summary>
    private static PluginResult? Gate(IPluginContext ctx, FolderTree tree, Viewer v, long folderId)
    {
        var access = AblageRights.CanRead(tree, v, folderId);
        if (access == Access.Allowed) return null;
        if (access == Access.NeedsTwoFactor) return TwoFactor(ctx);
        if (!v.SignedIn && !v.Admin && tree.Exists(folderId) && !tree.IsGone(folderId)) return SignIn(ctx);
        return NotFound(ctx);
    }

    private static PluginResult NotFound(IPluginContext ctx) =>
        Page(ctx, ctx.T("ablage.pub.notFound"), $"<h1>{H(ctx.T("ablage.pub.notFound"))}</h1><p>{H(ctx.T("ablage.pub.notFoundText"))}</p><p><a class=\"ab-btn ghost\" href=\"{AblageUrls.Base(ctx)}\">{H(ctx.T("ablage.pub.toStart"))}</a></p>").WithStatus(404);

    // ---- start --------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> IndexAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var tree = await store.TreeAsync(ct);
        var roots = AblageRights.Roots(tree, v);
        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, ""));
        sb.Append("<h1>").Append(H(AblageSettings.AreaTitle(ctx))).Append("</h1>");
        if (roots.Count == 0)
        {
            sb.Append("<div class=\"ab-empty\">");
            if (!v.SignedIn && !v.Admin)
                sb.Append("<p>").Append(H(ctx.T("ablage.pub.signInFirst"))).Append("</p><p><a class=\"ab-btn\" href=\"").Append(H(MemberPaths.SignIn + "?returnUrl=" + Uri.EscapeDataString(AblageUrls.Base(ctx))))
                  .Append("\">").Append(H(ctx.T("ablage.pub.signIn"))).Append("</a></p>");
            else sb.Append("<p>").Append(H(ctx.T("ablage.pub.nothingYet"))).Append("</p>");
            sb.Append("</div>");
            return Page(ctx, AblageSettings.AreaTitle(ctx), sb.ToString());
        }
        sb.Append("<div class=\"ab-folders\">");
        foreach (var f in roots) sb.Append(await FolderCardAsync(ctx, store, tree, v, f, ct));
        sb.Append("</div>");
        var readable = Readable(tree, v);
        var recent = await store.RecentAsync(readable, 8, ct);
        if (recent.Count > 0)
            sb.Append("<h2>").Append(H(ctx.T("ablage.pub.recent"))).Append("</h2>").Append(FileTable(ctx, tree, recent, showFolder: true));
        if (!v.SignedIn && !v.Admin)
            sb.Append("<p class=\"ab-muted\">").Append(H(ctx.T("ablage.pub.moreWhenSignedIn"))).Append(" <a href=\"")
              .Append(H(MemberPaths.SignIn + "?returnUrl=" + Uri.EscapeDataString(AblageUrls.Base(ctx)))).Append("\">").Append(H(ctx.T("ablage.pub.signIn"))).Append("</a></p>");
        return Page(ctx, AblageSettings.AreaTitle(ctx), sb.ToString());
    }

    /// <summary>The ids of every folder the viewer may read.</summary>
    public static IReadOnlyList<long> Readable(FolderTree tree, Viewer v) =>
        tree.All.Where(f => AblageRights.CanRead(tree, v, f.Id) == Access.Allowed).Select(f => f.Id).ToList();

    private static async Task<string> FolderCardAsync(IPluginContext ctx, AblageStore store, FolderTree tree, Viewer v, Folder f, CancellationToken ct)
    {
        var count = await store.CountFilesAsync(f.Id, ct);
        var subs = tree.Children(f.Id).Count(c => !c.IsTrashed && AblageRights.CanRead(tree, v, c.Id) != Access.None);
        var lockIcon = AblageRights.Read(tree, f.Id).Mode == AblageRights.Public ? "ti-world" : "ti-lock";
        var sb = new StringBuilder("<a class=\"ab-folder\" href=\"").Append(AblageUrls.Folder(ctx, f.Id)).Append("\"><i class=\"ti ti-folder\" aria-hidden=\"true\"></i><span><strong>")
            .Append(H(f.Name)).Append("</strong>");
        if (f.Description.Length > 0) sb.Append("<small>").Append(H(f.Description)).Append("</small>");
        sb.Append("<small class=\"ab-muted\"><i class=\"ti ").Append(lockIcon).Append("\" aria-hidden=\"true\"></i> ")
          .Append(H(Count(ctx, "ablage.count.file.", count))).Append(subs > 0 ? " · " + H(Count(ctx, "ablage.count.folder.", subs)) : "").Append("</small></span></a>");
        return sb.ToString();
    }

    /// <summary>"1 Datei" / "3 Dateien": keys <c>{prefix}1</c> and <c>{prefix}n</c>.</summary>
    public static string Count(IPluginContext ctx, string prefix, long n) => ctx.T(prefix + (n == 1 ? "1" : "n"), I(n));

    // ---- a folder -----------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> FolderAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var tree = await store.TreeAsync(ct);
        var id = Id(ctx);
        if (Gate(ctx, tree, v, id) is { } deny) return deny;
        var folder = tree.Get(id)!;
        var write = AblageRights.CanWrite(tree, v, id);
        string? error = null;

        if (ctx.Request.IsPost)
        {
            if (write == Access.NeedsTwoFactor) return TwoFactor(ctx);
            if (write != Access.Allowed) return NotFound(ctx);
            var who = Actor.Of(ctx);
            switch (ctx.Request.Action)
            {
                case "mkdir":
                {
                    var (newId, problem) = await AblageActions.CreateFolderAsync(ctx, store, who, id, ctx.Request.F("name"), ctx.Request.F("description"), null, ct);
                    if (problem is null) return PluginResult.Redirect(AblageUrls.Folder(ctx, newId) + "?m=folderCreated");
                    error = problem;
                    break;
                }
                case "rename":
                {
                    var problem = await AblageActions.UpdateFolderAsync(ctx, store, who, folder, ctx.Request.F("name"), ctx.Request.F("description"), null, null, ct: ct);
                    if (problem is null) return PluginResult.Redirect(AblageUrls.Folder(ctx, id) + "?m=saved");
                    error = problem;
                    break;
                }
                case "trash":
                    // a member may trash a sub-folder of a folder they can write — never a folder on the top level, and never the one they cannot write in
                    if (folder.ParentId == 0 && !v.Admin || folder.ParentId != 0 && AblageRights.CanWrite(tree, v, folder.ParentId) != Access.Allowed)
                    {
                        error = ctx.T("ablage.err.cannotTrashFolder");
                        break;
                    }
                    await AblageActions.TrashFolderAsync(store, who, folder, ct);
                    return PluginResult.Redirect((folder.ParentId != 0 ? AblageUrls.Folder(ctx, folder.ParentId) : AblageUrls.Base(ctx)) + "?m=trashed");
                case "trashFile":
                    if (long.TryParse(ctx.Request.F("id"), out var fid) && await store.FileAsync(fid, ct) is { IsTrashed: false } file && file.FolderId == id)
                    {
                        await AblageActions.TrashFileAsync(store, who, file, ct);
                        return PluginResult.Redirect(AblageUrls.Folder(ctx, id) + "?m=trashed");
                    }
                    return NotFound(ctx);
                case "newDoc":
                {
                    var (doc, problem) = await NewDocAsync(ctx, store, tree, v, who, id, ctx.Request.F("title"), ctx.Request.F("template"), ct);
                    if (doc is not null) return PluginResult.Redirect(AblageUrls.Edit(ctx, doc.Id) + "?m=docCreated");
                    error = problem;
                    break;
                }
            }
            tree = await store.TreeAsync(ct);
            folder = tree.Get(id)!;
        }

        var files = await store.FilesInAsync(id, ct);
        var subs = tree.Children(id).Where(c => !c.IsTrashed && AblageRights.CanRead(tree, v, c.Id) != Access.None).ToList();
        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, ""));
        sb.Append(Crumbs(ctx, tree, v, id, false));
        sb.Append(Notice(ctx, error));
        sb.Append("<div class=\"ab-head\"><div><h1><i class=\"ti ti-folder\" aria-hidden=\"true\"></i> ").Append(H(folder.Name)).Append("</h1>");
        if (folder.Description.Length > 0) sb.Append("<p class=\"ab-lead\">").Append(H(folder.Description)).Append("</p>");
        sb.Append("<p class=\"ab-muted ab-small\"><i class=\"ti ").Append(AblageRights.Read(tree, id).Mode == AblageRights.Public ? "ti-world" : "ti-lock").Append("\" aria-hidden=\"true\"></i> ")
          .Append(H(ctx.T("ablage.pub.whoReads", AblageRights.Describe(ctx, AblageRights.Read(tree, id))))).Append("</p></div>");
        if (write == Access.Allowed && v.Admin)
            sb.Append("<div class=\"ab-actions\"><a class=\"ab-btn ghost\" href=\"").Append(AblageAdmin.FolderUrl(id)).Append("\"><i class=\"ti ti-settings\" aria-hidden=\"true\"></i> ")
              .Append(H(ctx.T("ablage.pub.inBackoffice"))).Append("</a></div>");
        sb.Append("</div>");

        if (subs.Count > 0)
        {
            sb.Append("<div class=\"ab-folders\">");
            foreach (var s in subs) sb.Append(await FolderCardAsync(ctx, store, tree, v, s, ct));
            sb.Append("</div>");
        }
        if (files.Count > 0) sb.Append(FileTable(ctx, tree, files, showFolder: false, trashFrom: write == Access.Allowed ? id : 0));
        else if (subs.Count == 0) sb.Append("<div class=\"ab-empty\"><p>").Append(H(ctx.T("ablage.pub.emptyFolder"))).Append("</p></div>");

        if (write == Access.Allowed) sb.Append(WriterTools(ctx, v, tree, folder, await AblageDocs.TemplatesAsync(store, tree, v, ct)));
        else if (write == Access.NeedsTwoFactor)
            sb.Append("<p class=\"ab-notice\">").Append(H(ctx.T("ablage.pub.twoFactorToWrite"))).Append(" <a href=\"")
              .Append(H(MemberPaths.Security + "?pflicht=1&returnUrl=" + Uri.EscapeDataString(Here(ctx)))).Append("\">").Append(H(ctx.T("ablage.pub.twoFactorSetUp"))).Append("</a></p>");
        return Page(ctx, folder.Name, sb.ToString());
    }

    /// <summary>
    /// A new written document in a folder, empty or from a template. A template must be one the viewer may read (the id comes from a form and is
    /// checked against that list, never just looked up).
    /// </summary>
    public static async Task<(FileItem? Doc, string? Error)> NewDocAsync(IPluginContext ctx, AblageStore store, FolderTree tree, Viewer v, Actor who, long folderId,
        string title, string templateId, CancellationToken ct)
    {
        var text = "";
        if (long.TryParse(templateId, out var tid) && tid > 0)
        {
            var template = (await AblageDocs.TemplatesAsync(store, tree, v, ct)).FirstOrDefault(t => t.Id == tid);
            if (template is null) return (null, ctx.T("ablage.err.noTemplate"));
            text = AblageDocs.Fill(ctx, await AblageDocs.ReadTextAsync(ctx, store, template, 0, ct) ?? "", Line(title, 120), who.Name);
        }
        return await AblageDocs.CreateAsync(ctx, store, who, folderId, title, text, ct);
    }

    /// <summary>Upload, new document, new folder, rename and trash for whoever may write here.</summary>
    private static string WriterTools(IPluginContext ctx, Viewer v, FolderTree tree, Folder folder, IReadOnlyList<FileItem> templates)
    {
        var sb = new StringBuilder("<div class=\"ab-tools\">");
        sb.Append("<details class=\"ab-box\"><summary><i class=\"ti ti-file-pencil\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.newDoc"))).Append("</summary>")
          .Append("<form method=\"post\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"newDoc\">")
          .Append(Field(ctx.T("ablage.field.title"), $"<input type=\"text\" name=\"title\" required maxlength=\"120\" placeholder=\"{H(ctx.T("ablage.pub.newDocPlaceholder"))}\">"));
        if (templates.Count > 0)
        {
            var options = new StringBuilder("<option value=\"\">").Append(H(ctx.T("ablage.pub.noTemplate"))).Append("</option>");
            foreach (var t in templates) options.Append("<option value=\"").Append(I(t.Id)).Append("\">").Append(H(AblagePrint.StripExt(t.Shown))).Append("</option>");
            sb.Append(Field(ctx.T("ablage.pub.template"), "<select name=\"template\">" + options + "</select>"));
        }
        sb.Append("<p class=\"ab-muted ab-small\">").Append(H(ctx.T("ablage.pub.newDocHint"))).Append("</p>")
          .Append("<button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.newDocButton"))).Append("</button></form></details>");
        if (v.SignedIn)
        {
            sb.Append("<form class=\"ab-box\" method=\"post\" action=\"").Append(AblageUrls.Upload(ctx)).Append("\" enctype=\"multipart/form-data\">").Append(ctx.Antiforgery)
              .Append("<input type=\"hidden\" name=\"folder\" value=\"").Append(I(folder.Id)).Append("\"><h2><i class=\"ti ti-upload\" aria-hidden=\"true\"></i> ")
              .Append(H(ctx.T("ablage.pub.upload"))).Append("</h2><input type=\"file\" name=\"file\" multiple required accept=\"").Append(H(Accept)).Append("\">")
              .Append("<p class=\"ab-muted ab-small\">").Append(H(ctx.T("ablage.pub.uploadHint", Size(ctx, AblageSettings.MaxBytes(ctx))))).Append("</p>")
              .Append("<button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.uploadButton"))).Append("</button></form>");
        }
        else
            sb.Append("<p class=\"ab-box ab-muted\">").Append(H(ctx.T("ablage.pub.adminUpload"))).Append(" <a href=\"").Append(AblageAdmin.FolderUrl(folder.Id)).Append("\">")
              .Append(H(ctx.T("ablage.pub.inBackoffice"))).Append("</a></p>");

        sb.Append("<details class=\"ab-box\"><summary><i class=\"ti ti-folder-plus\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.newFolder"))).Append("</summary>")
          .Append("<form method=\"post\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"mkdir\">")
          .Append(Field(ctx.T("ablage.field.name"), "<input type=\"text\" name=\"name\" required maxlength=\"120\">"))
          .Append(Field(ctx.T("ablage.field.description"), "<textarea name=\"description\" rows=\"2\" maxlength=\"1000\"></textarea>"))
          .Append("<p class=\"ab-muted ab-small\">").Append(H(ctx.T("ablage.pub.newFolderHint"))).Append("</p>")
          .Append("<button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.create"))).Append("</button></form></details>");

        sb.Append("<details class=\"ab-box\"><summary><i class=\"ti ti-pencil\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.editFolder"))).Append("</summary>")
          .Append("<form method=\"post\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"rename\">")
          .Append(Field(ctx.T("ablage.field.name"), $"<input type=\"text\" name=\"name\" required maxlength=\"120\" value=\"{H(folder.Name)}\">"))
          .Append(Field(ctx.T("ablage.field.description"), $"<textarea name=\"description\" rows=\"2\" maxlength=\"1000\">{H(folder.Description)}</textarea>"))
          .Append("<div class=\"ab-actions\"><button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.save"))).Append("</button></div></form>");
        var mayTrash = v.Admin || folder.ParentId != 0 && AblageRights.CanWrite(tree, v, folder.ParentId) == Access.Allowed;
        if (mayTrash)
            sb.Append("<form method=\"post\" class=\"ab-inline\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"trash\">")
              .Append("<button class=\"ab-btn danger\" type=\"submit\" data-confirm=\"").Append(H(ctx.T("ablage.pub.trashFolderConfirm", folder.Name))).Append("\"><i class=\"ti ti-trash\" aria-hidden=\"true\"></i> ")
              .Append(H(ctx.T("ablage.pub.trashFolder"))).Append("</button></form>");
        sb.Append("</details>");
        sb.Append("<p class=\"ab-small\"><a href=\"").Append(AblageUrls.Trash(ctx)).Append("\"><i class=\"ti ti-trash\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.trash"))).Append("</a></p>");
        return sb.Append("</div>").ToString();
    }

    private static string Field(string label, string control) => $"<label class=\"ab-field\"><span>{H(label)}</span>{control}</label>";

    // ---- a file -------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> FileAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null || file.IsTrashed) return NotFound(ctx);
        var tree = await store.TreeAsync(ct);
        if (Gate(ctx, tree, v, file.FolderId) is { } deny) return deny;
        var write = AblageRights.CanWrite(tree, v, file.FolderId);
        string? error = null;

        if (ctx.Request.IsPost)
        {
            if (write == Access.NeedsTwoFactor) return TwoFactor(ctx);
            if (write != Access.Allowed) return NotFound(ctx);
            var who = Actor.Of(ctx);
            switch (ctx.Request.Action)
            {
                case "edit":
                {
                    var target = long.TryParse(ctx.Request.F("folder"), out var t) ? t : file.FolderId;
                    if (target != file.FolderId && AblageRights.CanWrite(tree, v, target) != Access.Allowed)
                    {
                        error = ctx.T("ablage.err.noWriteThere");
                        break;
                    }
                    error = await AblageActions.UpdateFileAsync(ctx, store, who, file, ctx.Request.F("name"), ctx.Request.F("title"), ctx.Request.F("description"),
                        ctx.Request.F("tags"), target, ct);
                    if (error is null) return PluginResult.Redirect(AblageUrls.File(ctx, file.Id) + "?m=saved");
                    break;
                }
                case "restoreVersion":
                    error = long.TryParse(ctx.Request.F("v"), out var ver) ? await AblageActions.RestoreVersionAsync(ctx, store, who, file, ver, ct) : ctx.T("ablage.err.noVersion");
                    if (error is null) return PluginResult.Redirect(AblageUrls.File(ctx, file.Id) + "?m=versionRestored");
                    break;
                case "trash":
                    await AblageActions.TrashFileAsync(store, who, file, ct);
                    return PluginResult.Redirect(AblageUrls.Folder(ctx, file.FolderId) + "?m=trashed");
                case "storePdf" when AblageDocs.IsDoc(file):
                {
                    var r = await AblageDocs.StorePdfAsync(ctx, store, who, file, ct);
                    if (r.Error is null && r.File is not null) return PluginResult.Redirect(AblageUrls.File(ctx, r.File.Id) + "?m=pdfStored");
                    error = r.Error;
                    break;
                }
            }
            file = await store.FileAsync(file.Id, ct) ?? file;
        }

        var versions = await store.VersionsOfAsync(file.Id, ct);
        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, ""));
        sb.Append(Crumbs(ctx, tree, v, file.FolderId, true));
        sb.Append(Notice(ctx, error));
        sb.Append("<div class=\"ab-head\"><div><h1><i class=\"ti ").Append(Icon(file.Ext)).Append("\" aria-hidden=\"true\"></i> ").Append(H(file.Shown)).Append("</h1>");
        if (file.Title.Length > 0) sb.Append("<p class=\"ab-muted\">").Append(H(file.Name)).Append("</p>");
        var isDoc = AblageDocs.IsDoc(file);
        sb.Append("</div><div class=\"ab-actions\">");
        if (isDoc)
        {
            if (write == Access.Allowed)
                sb.Append("<a class=\"ab-btn\" href=\"").Append(AblageUrls.Edit(ctx, file.Id)).Append("\"><i class=\"ti ti-pencil\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.editDoc"))).Append("</a>");
            sb.Append("<a class=\"ab-btn ghost\" href=\"").Append(AblageUrls.Pdf(ctx, file.Id)).Append("\" target=\"_blank\" rel=\"noopener\"><i class=\"ti ti-file-type-pdf\" aria-hidden=\"true\"></i> ")
              .Append(H(ctx.T("ablage.pub.asPdf"))).Append("</a>");
            if (write == Access.Allowed)
                sb.Append("<form method=\"post\" class=\"ab-inline\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"storePdf\"><button class=\"ab-btn ghost\" type=\"submit\" title=\"")
                  .Append(H(ctx.T("ablage.pub.storePdfHint"))).Append("\"><i class=\"ti ti-file-export\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.storePdf"))).Append("</button></form>");
        }
        sb.Append("<a class=\"ab-btn").Append(isDoc ? " ghost" : "").Append("\" href=\"").Append(AblageUrls.Download(ctx, file.Id)).Append("\"><i class=\"ti ti-download\" aria-hidden=\"true\"></i> ")
          .Append(H(ctx.T("ablage.pub.download"))).Append("</a>");
        if (Inline(file.Ext))
            sb.Append("<a class=\"ab-btn ghost\" href=\"").Append(AblageUrls.Download(ctx, file.Id, inline: true)).Append("\" target=\"_blank\" rel=\"noopener\"><i class=\"ti ti-external-link\" aria-hidden=\"true\"></i> ")
              .Append(H(ctx.T("ablage.pub.openNew"))).Append("</a>");
        sb.Append("</div></div>");

        sb.Append("<div class=\"ab-file\"><div class=\"ab-preview").Append(isDoc ? " ab-paper" : "").Append("\">");
        if (isDoc)
            sb.Append(AblageMarkdown.Html(await AblageDocs.ReadTextAsync(ctx, store, file, 0, ct) ?? ""));
        else if (file.Ext == ".pdf")
            sb.Append("<iframe src=\"").Append(AblageUrls.Download(ctx, file.Id, inline: true)).Append("\" title=\"").Append(H(file.Shown)).Append("\" loading=\"lazy\"></iframe>");
        else if (IsImage(file.Ext))
            sb.Append("<img src=\"").Append(AblageUrls.Download(ctx, file.Id, inline: true)).Append("\" alt=\"").Append(H(file.Shown)).Append("\">");
        else
            sb.Append("<div class=\"ab-noprev\"><i class=\"ti ").Append(Icon(file.Ext)).Append("\" aria-hidden=\"true\"></i><p>").Append(H(ctx.T("ablage.pub.noPreview"))).Append("</p></div>");
        sb.Append("</div><aside class=\"ab-meta\"><dl>");
        void Row(string label, string html) => sb.Append("<dt>").Append(H(label)).Append("</dt><dd>").Append(html).Append("</dd>");
        Row(ctx.T("ablage.field.size"), H(Size(ctx, file.Size)));
        Row(ctx.T("ablage.field.version"), H(I(file.Version)));
        Row(ctx.T("ablage.field.changed"), H(Stamp(ctx, file.Updated)) + (file.UpdatedName.Length > 0 && (v.SignedIn || v.Admin) ? "<br><span class=\"ab-muted\">" + H(file.UpdatedName) + "</span>" : ""));
        if (file.TagList.Count > 0)
            Row(ctx.T("ablage.field.tags"), string.Concat(file.TagList.Select(t => $"<a class=\"ab-tag\" href=\"{H(AblageUrls.Search(ctx, tag: t))}\">{H(t)}</a> ")));
        sb.Append("</dl>");
        if (file.Description.Length > 0) sb.Append("<p class=\"ab-desc\">").Append(H(file.Description).Replace("\n", "<br>")).Append("</p>");
        sb.Append("</aside></div>");

        if (versions.Count > 1 || write == Access.Allowed)
        {
            sb.Append("<h2>").Append(H(ctx.T("ablage.pub.versions"))).Append("</h2><div class=\"ab-table-wrap\"><table class=\"ab-table\"><thead><tr><th>")
              .Append(H(ctx.T("ablage.field.version"))).Append("</th><th>").Append(H(ctx.T("ablage.field.date"))).Append("</th><th>").Append(H(ctx.T("ablage.field.by")))
              .Append("</th><th class=\"r\">").Append(H(ctx.T("ablage.field.size"))).Append("</th><th></th></tr></thead><tbody>");
            foreach (var ver in versions)
            {
                sb.Append("<tr><td>v").Append(I(ver.Version)).Append(ver.Version == file.Version ? " <span class=\"ab-tag\">" + H(ctx.T("ablage.pub.current")) + "</span>" : "")
                  .Append(ver.Note.Length > 0 ? "<br><small class=\"ab-muted\">" + H(ver.Note) + "</small>" : "").Append("</td><td>").Append(H(Stamp(ctx, ver.Created)))
                  .Append("</td><td>").Append(v.SignedIn || v.Admin ? H(ver.CreatedName) : "").Append("</td><td class=\"r\">").Append(H(Size(ctx, ver.Size))).Append("</td><td class=\"ab-row-actions\">")
                  .Append("<a href=\"").Append(AblageUrls.Download(ctx, file.Id, ver.Version)).Append("\" title=\"").Append(H(ctx.T("ablage.pub.download"))).Append("\"><i class=\"ti ti-download\" aria-label=\"")
                  .Append(H(ctx.T("ablage.pub.download"))).Append("\"></i></a>");
                if (write == Access.Allowed && ver.Version != file.Version)
                    sb.Append("<form method=\"post\" class=\"ab-inline\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"restoreVersion\"><input type=\"hidden\" name=\"v\" value=\"")
                      .Append(I(ver.Version)).Append("\"><button class=\"ab-link\" type=\"submit\" data-confirm=\"").Append(H(ctx.T("ablage.pub.restoreVersionConfirm", ver.Version))).Append("\">")
                      .Append(H(ctx.T("ablage.pub.restoreVersion"))).Append("</button></form>");
                sb.Append("</td></tr>");
            }
            sb.Append("</tbody></table></div>");
        }

        if (write == Access.Allowed)
        {
            sb.Append("<div class=\"ab-tools\">");
            if (v.SignedIn)
                sb.Append("<form class=\"ab-box\" method=\"post\" action=\"").Append(AblageUrls.Upload(ctx)).Append("\" enctype=\"multipart/form-data\">").Append(ctx.Antiforgery)
                  .Append("<input type=\"hidden\" name=\"file_id\" value=\"").Append(I(file.Id)).Append("\"><h2><i class=\"ti ti-upload\" aria-hidden=\"true\"></i> ")
                  .Append(H(ctx.T("ablage.pub.newVersion"))).Append("</h2><input type=\"file\" name=\"file\" required accept=\"").Append(H(Accept)).Append("\">")
                  .Append(Field(ctx.T("ablage.field.note"), "<input type=\"text\" name=\"note\" maxlength=\"200\">"))
                  .Append("<button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.uploadVersion"))).Append("</button></form>");
            var folders = tree.Flat().Where(x => AblageRights.CanWrite(tree, v, x.Folder.Id) == Access.Allowed).ToList();
            sb.Append("<details class=\"ab-box\"").Append(error is not null ? " open" : "").Append("><summary><i class=\"ti ti-pencil\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.editFile"))).Append("</summary>")
              .Append("<form method=\"post\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"edit\">")
              .Append(Field(ctx.T("ablage.field.fileName"), $"<input type=\"text\" name=\"name\" required maxlength=\"120\" value=\"{H(file.Name)}\">"))
              .Append(Field(ctx.T("ablage.field.title"), $"<input type=\"text\" name=\"title\" maxlength=\"200\" value=\"{H(file.Title)}\">"))
              .Append(Field(ctx.T("ablage.field.tags"), $"<input type=\"text\" name=\"tags\" maxlength=\"400\" value=\"{H(file.Tags)}\" placeholder=\"{H(ctx.T("ablage.field.tagsHint"))}\">"))
              .Append(Field(ctx.T("ablage.field.description"), $"<textarea name=\"description\" rows=\"3\" maxlength=\"2000\">{H(file.Description)}</textarea>"));
            var options = new StringBuilder();
            foreach (var (f, depth) in folders)
                options.Append("<option value=\"").Append(I(f.Id)).Append('"').Append(f.Id == file.FolderId ? " selected" : "").Append('>')
                       .Append(new string(' ', depth * 3)).Append(H(f.Name)).Append("</option>");
            sb.Append(Field(ctx.T("ablage.field.folder"), "<select name=\"folder\">" + options + "</select>"))
              .Append("<div class=\"ab-actions\"><button class=\"ab-btn\" type=\"submit\">").Append(H(ctx.T("ablage.pub.save"))).Append("</button></div></form>")
              .Append("<form method=\"post\" class=\"ab-inline\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"trash\"><button class=\"ab-btn danger\" type=\"submit\" data-confirm=\"")
              .Append(H(ctx.T("ablage.pub.trashFileConfirm", file.Name))).Append("\"><i class=\"ti ti-trash\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.trashFile"))).Append("</button></form></details>");
            var history = await store.ActivityAsync("file", file.Id, 20, ct);
            if (history.Count > 0)
            {
                sb.Append("<details class=\"ab-box\"><summary><i class=\"ti ti-history\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.history"))).Append("</summary><ul class=\"ab-history\">");
                foreach (var a in history)
                    sb.Append("<li><span class=\"ab-muted\">").Append(H(Stamp(ctx, a.At))).Append("</span> ").Append(H(a.ByName)).Append(" – ").Append(H(ActionText(ctx, a))).Append("</li>");
                sb.Append("</ul></details>");
            }
            sb.Append("</div>");
        }
        return Page(ctx, file.Shown, sb.ToString());
    }

    /// <summary>A log line in words: "hat hochgeladen", "Version 3 hochgeladen", "umbenannt (vorher: …)".</summary>
    public static string ActionText(IPluginContext ctx, Activity a)
    {
        var key = "ablage.log." + a.Action;
        var text = ctx.T(key);
        if (text == key) text = a.Action;
        return a.Detail.Length > 0 ? text + " (" + a.Detail + ")" : text;
    }

    // ---- a written document -------------------------------------------------------------------------------------------

    /// <summary>
    /// The editor of a document: the Markdown text, a preview drawn by the server (the same renderer as the page, so it shows exactly what will be
    /// saved), a note for the version. Saving checks the version the writer started from; when somebody saved in between, the text stays in the
    /// editor and a second "Speichern" lays it over as the next version (the other one stays in the versions).
    /// </summary>
    public static async Task<PluginResult> EditAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null || file.IsTrashed || !AblageDocs.IsDoc(file)) return NotFound(ctx);
        var tree = await store.TreeAsync(ct);
        if (Gate(ctx, tree, v, file.FolderId) is { } deny) return deny;
        var write = AblageRights.CanWrite(tree, v, file.FolderId);
        if (write == Access.NeedsTwoFactor) return TwoFactor(ctx);
        if (write != Access.Allowed) return NotFound(ctx);

        string text, note = "";
        long baseVersion = file.Version;
        string? error = null, preview = null;
        if (ctx.Request.IsPost)
        {
            text = AblageDocs.Normalize(ctx.Request.F("text"));
            note = Line(ctx.Request.F("note"), 200);
            baseVersion = long.TryParse(ctx.Request.F("base"), out var b) ? b : 0;
            if (ctx.Request.Action == "save")
            {
                var r = await AblageDocs.SaveAsync(ctx, store, Actor.Of(ctx), file, text, baseVersion, note, ct);
                if (r.Error is null) return PluginResult.Redirect(AblageUrls.File(ctx, file.Id) + (r.Changed ? "?m=docSaved" : "?m=docUnchanged"));
                error = r.Error;
                baseVersion = file.Version;                                       // a second click saves over the other version (which stays in the history)
            }
            else preview = AblageMarkdown.Html(text);
        }
        else text = await AblageDocs.ReadTextAsync(ctx, store, file, 0, ct) ?? "";

        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, ""));
        sb.Append(Crumbs(ctx, tree, v, file.FolderId, true));
        sb.Append(Notice(ctx, error));
        sb.Append("<div class=\"ab-head\"><div><h1><i class=\"ti ti-file-pencil\" aria-hidden=\"true\"></i> ").Append(H(file.Shown)).Append("</h1><p class=\"ab-muted ab-small\">")
          .Append(H(ctx.T("ablage.pub.editingVersion", I(file.Version), Stamp(ctx, file.Updated)))).Append("</p></div>")
          .Append("<div class=\"ab-actions\"><a class=\"ab-btn ghost\" href=\"").Append(AblageUrls.File(ctx, file.Id)).Append("\">").Append(H(ctx.T("ablage.pub.cancel"))).Append("</a></div></div>");
        sb.Append("<form method=\"post\" class=\"ab-editor\" data-ab-editor>").Append(ctx.Antiforgery)
          .Append("<input type=\"hidden\" name=\"base\" value=\"").Append(I(baseVersion)).Append("\">")
          .Append("<div class=\"ab-edit-grid").Append(preview is not null ? " with-preview" : "").Append("\"><label class=\"ab-field\"><span>").Append(H(ctx.T("ablage.pub.text"))).Append("</span>")
          .Append("<textarea name=\"text\" rows=\"24\" class=\"ab-code\" spellcheck=\"true\" maxlength=\"").Append(I(AblageDocs.MaxTextChars)).Append("\">").Append(H(text)).Append("</textarea></label>");
        if (preview is not null)
            sb.Append("<div class=\"ab-field\"><span>").Append(H(ctx.T("ablage.pub.preview"))).Append("</span><div class=\"ab-preview ab-paper\">").Append(preview).Append("</div></div>");
        sb.Append("</div>")
          .Append(Field(ctx.T("ablage.field.note"), $"<input type=\"text\" name=\"note\" maxlength=\"200\" value=\"{H(note)}\" placeholder=\"{H(ctx.T("ablage.pub.notePlaceholder"))}\">"))
          .Append("<div class=\"ab-actions\"><button class=\"ab-btn\" type=\"submit\" name=\"action\" value=\"save\"><i class=\"ti ti-device-floppy\" aria-hidden=\"true\"></i> ")
          .Append(H(ctx.T("ablage.pub.save"))).Append("</button><button class=\"ab-btn ghost\" type=\"submit\" name=\"action\" value=\"preview\"><i class=\"ti ti-eye\" aria-hidden=\"true\"></i> ")
          .Append(H(ctx.T("ablage.pub.preview"))).Append("</button></div></form>");
        sb.Append(FormatHelp(ctx));
        sb.Append(DirtyScript);
        return Page(ctx, ctx.T("ablage.pub.editTitle", file.Shown), sb.ToString());
    }

    /// <summary>What can be written, as a small table under the editor.</summary>
    private static string FormatHelp(IPluginContext ctx)
    {
        var rows = new (string Syntax, string Key)[]
        {
            ("# …   ## …   ### …", "ablage.fmt.heading"), ("**…**", "ablage.fmt.bold"), ("*…*", "ablage.fmt.italic"), ("- …", "ablage.fmt.list"),
            ("1. …", "ablage.fmt.numbered"), ("- [ ] …   - [x] …", "ablage.fmt.task"), ("> …", "ablage.fmt.quote"), ("[…](https://…)", "ablage.fmt.link"),
            ("| A | B |\n| --- | --- |\n| 1 | 2 |", "ablage.fmt.table"), ("---", "ablage.fmt.rule"), ("`…`", "ablage.fmt.code")
        };
        var sb = new StringBuilder("<details class=\"ab-box ab-help\"><summary><i class=\"ti ti-help\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.formatHelp")))
            .Append("</summary><table class=\"ab-table\"><tbody>");
        foreach (var (syntax, key) in rows) sb.Append("<tr><td><code>").Append(H(syntax).Replace("\n", "<br>")).Append("</code></td><td>").Append(H(ctx.T(key))).Append("</td></tr>");
        return sb.Append("</tbody></table><p class=\"ab-muted ab-small\">").Append(H(ctx.T("ablage.fmt.placeholders"))).Append("</p></details>").ToString();
    }

    /// <summary>Asks before leaving the editor with unsaved changes (the browser's own question; not when the form is sent).</summary>
    private const string DirtyScript = """
<script>(function(){var f=document.querySelector('form[data-ab-editor]');if(!f)return;var t=f.querySelector('textarea'),start=t.value,sending=false;
f.addEventListener('submit',function(){sending=true;});window.addEventListener('beforeunload',function(e){if(!sending&&t.value!==start){e.preventDefault();e.returnValue='';}});})();</script>
""";

    /// <summary>A document as a PDF on the letterhead, for reading or printing (nothing is stored; "Als PDF ablegen" on the file's page stores one).</summary>
    public static async Task<PluginResult> PdfAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null || file.IsTrashed || !AblageDocs.IsDoc(file)) return PluginResult.NotFound();
        var tree = await store.TreeAsync(ct);
        if (Gate(ctx, tree, v, file.FolderId) is { } deny) return deny.Kind == PluginResult.ResultKind.Redirect ? deny : PluginResult.NotFound();
        return await PdfOfAsync(ctx, store, file, ct);
    }

    /// <summary>The PDF answer for a document (member area and back office).</summary>
    public static async Task<PluginResult> PdfOfAsync(IPluginContext ctx, AblageStore store, FileItem file, CancellationToken ct)
    {
        var text = await AblageDocs.ReadTextAsync(ctx, store, file, 0, ct);
        if (text is null) return PluginResult.NotFound();
        return AblagePrint.Result(await AblagePrint.DocumentAsync(ctx, file, text, ct), file.Shown);
    }

    // ---- the download -------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> DownloadAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var file = await store.FileAsync(Id(ctx), ct);
        if (file is null) return PluginResult.NotFound();
        var tree = await store.TreeAsync(ct);
        // a file in the trash is not served here (the back office has its own way to it); the rights are asked on EVERY request
        if (file.IsTrashed) return PluginResult.NotFound();
        if (Gate(ctx, tree, v, file.FolderId) is { } deny) return deny.Kind == PluginResult.ResultKind.Redirect ? deny : PluginResult.NotFound();
        return await ServeAsync(ctx, store, file, long.TryParse(ctx.Request.Q("v"), out var ver) ? ver : 0, ctx.Request.Q("inline") == "1", ct);
    }

    /// <summary>
    /// Streams a version (0 = the current one). Inline only for PDF and pictures, everything else as a download; never sniffed, never cached, a picture
    /// sandboxed. The name in the header is the file's (with the version's extension).
    /// </summary>
    public static async Task<PluginResult> ServeAsync(IPluginContext ctx, AblageStore store, FileItem file, long version, bool inline, CancellationToken ct)
    {
        var ver = await store.VersionAsync(file.Id, version > 0 ? version : file.Version, ct);
        if (ver is null || !ctx.Files.IsValidName(ver.Store)) return PluginResult.NotFound();
        var stream = await ctx.Files.OpenAsync(ver.Store, ct);
        if (stream is null) return PluginResult.NotFound();
        var show = inline && Inline(ver.Ext);
        if (!show) await store.Files.IncrementAsync(file.Id, "downloads", 1, ct: ct);
        var name = WithExt(file.Name, ver.Ext);
        if (ver.Version != file.Version) name = WithExt(System.IO.Path.GetFileNameWithoutExtension(file.Name) + " (v" + I(ver.Version) + ")", ver.Ext);
        var csp = IsImage(ver.Ext) ? "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'self'; sandbox" : "frame-ancestors 'self'";
        return PluginResult.FromStream(stream, TypeOf(ver.Ext))
            .WithHeader("Content-Disposition", Disposition(show, name))
            .WithHeader("X-Content-Type-Options", "nosniff")
            .WithHeader("Cache-Control", "private, no-store")
            .WithHeader("X-Robots-Tag", "noindex")
            .WithHeader("Content-Security-Policy", csp);
    }

    // ---- search -------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> SearchAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var tree = await store.TreeAsync(ct);
        var q = Line(ctx.Request.Q("q"), 100);
        var tag = Line(ctx.Request.Q("tag"), 40);
        var readable = Readable(tree, v);
        var hits = tag.Length > 0 ? await store.TaggedAsync(tag, readable, ct) : await store.SearchAsync(q, readable, 100, ct);
        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, q));
        sb.Append("<nav class=\"ab-crumbs\"><a href=\"").Append(AblageUrls.Base(ctx)).Append("\">").Append(H(AblageSettings.AreaTitle(ctx))).Append("</a></nav>");
        sb.Append("<h1>").Append(H(tag.Length > 0 ? ctx.T("ablage.pub.taggedTitle", tag) : q.Length > 0 ? ctx.T("ablage.pub.searchTitle", q) : ctx.T("ablage.pub.search"))).Append("</h1>");
        if (q.Length == 0 && tag.Length == 0)
        {
            var tags = await store.TagsAsync(readable, ct);
            if (tags.Count > 0)
                sb.Append("<p>").Append(string.Concat(tags.Select(t => $"<a class=\"ab-tag\" href=\"{H(AblageUrls.Search(ctx, tag: t.Tag))}\">{H(t.Tag)} <small>{I(t.Count)}</small></a> "))).Append("</p>");
        }
        else if (hits.Count == 0) sb.Append("<div class=\"ab-empty\"><p>").Append(H(ctx.T("ablage.pub.noHits"))).Append("</p></div>");
        else sb.Append("<p class=\"ab-muted\">").Append(H(Count(ctx, "ablage.count.hit.", hits.Count))).Append("</p>").Append(FileTable(ctx, tree, hits, showFolder: true));
        return Page(ctx, ctx.T("ablage.pub.search"), sb.ToString());
    }

    // ---- the trash ----------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> TrashAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        if (!v.SignedIn && !v.Admin) return SignIn(ctx);
        var tree = await store.TreeAsync(ct);
        bool MayFolder(Folder f) => f.ParentId == 0 ? v.Admin : AblageRights.CanWriteIgnoringTrash(tree, v, f.ParentId) == Access.Allowed;
        bool MayFile(FileItem f) => AblageRights.CanWriteIgnoringTrash(tree, v, f.FolderId) == Access.Allowed;
        string? error = null;
        if (ctx.Request.IsPost && long.TryParse(ctx.Request.F("id"), out var id))
        {
            var who = Actor.Of(ctx);
            if (ctx.Request.Action == "restoreFolder" && tree.Get(id) is { IsTrashed: true } folder && MayFolder(folder))
            {
                error = await AblageActions.RestoreFolderAsync(ctx, store, who, folder, ct);
                if (error is null) return PluginResult.Redirect(AblageUrls.Folder(ctx, folder.Id) + "?m=restored");
            }
            else if (ctx.Request.Action == "restoreFile" && await store.FileAsync(id, ct) is { IsTrashed: true } file && MayFile(file))
            {
                error = await AblageActions.RestoreFileAsync(ctx, store, who, file, ct);
                if (error is null) return PluginResult.Redirect(AblageUrls.File(ctx, file.Id) + "?m=restored");
            }
            else return NotFound(ctx);
            tree = await store.TreeAsync(ct);
        }
        var folders = tree.All.Where(f => f.IsTrashed && MayFolder(f)).OrderByDescending(f => f.Deleted).ToList();
        var files = (await store.TrashedFilesAsync(ct)).Where(MayFile).ToList();
        var sb = new StringBuilder();
        sb.Append(Toolbar(ctx, v, ""));
        sb.Append("<nav class=\"ab-crumbs\"><a href=\"").Append(AblageUrls.Base(ctx)).Append("\">").Append(H(AblageSettings.AreaTitle(ctx))).Append("</a></nav>");
        sb.Append("<h1><i class=\"ti ti-trash\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.trash"))).Append("</h1>").Append(Notice(ctx, error));
        sb.Append("<p class=\"ab-muted\">").Append(H(ctx.T("ablage.pub.trashHint", AblageSettings.Days(ctx)))).Append("</p>");
        if (folders.Count == 0 && files.Count == 0)
            return Page(ctx, ctx.T("ablage.pub.trash"), sb.Append("<div class=\"ab-empty\"><p>").Append(H(ctx.T("ablage.pub.trashEmpty"))).Append("</p></div>").ToString());
        sb.Append("<div class=\"ab-table-wrap\"><table class=\"ab-table\"><thead><tr><th>").Append(H(ctx.T("ablage.field.name"))).Append("</th><th>").Append(H(ctx.T("ablage.field.folder")))
          .Append("</th><th>").Append(H(ctx.T("ablage.pub.trashedBy"))).Append("</th><th></th></tr></thead><tbody>");
        foreach (var f in folders)
            sb.Append("<tr><td><i class=\"ti ti-folder\" aria-hidden=\"true\"></i> ").Append(H(f.Name)).Append("</td><td>").Append(H(f.ParentId == 0 ? "/" : tree.PathText(f.ParentId)))
              .Append("</td><td>").Append(H(Stamp(ctx, f.Deleted))).Append("<br><small class=\"ab-muted\">").Append(H(f.DeletedName)).Append("</small></td><td class=\"ab-row-actions\">")
              .Append(RestoreButton(ctx, "restoreFolder", f.Id)).Append("</td></tr>");
        foreach (var f in files)
            sb.Append("<tr><td><i class=\"ti ").Append(Icon(f.Ext)).Append("\" aria-hidden=\"true\"></i> ").Append(H(f.Shown)).Append("</td><td>").Append(H(tree.PathText(f.FolderId)))
              .Append("</td><td>").Append(H(Stamp(ctx, f.Deleted))).Append("<br><small class=\"ab-muted\">").Append(H(f.DeletedName)).Append("</small></td><td class=\"ab-row-actions\">")
              .Append(RestoreButton(ctx, "restoreFile", f.Id)).Append("</td></tr>");
        sb.Append("</tbody></table></div>");
        return Page(ctx, ctx.T("ablage.pub.trash"), sb.ToString());
    }

    private static string RestoreButton(IPluginContext ctx, string action, long id) =>
        $"<form method=\"post\" class=\"ab-inline\">{ctx.Antiforgery}<input type=\"hidden\" name=\"action\" value=\"{action}\"><input type=\"hidden\" name=\"id\" value=\"{I(id)}\">" +
        $"<button class=\"ab-btn ghost sm\" type=\"submit\"><i class=\"ti ti-arrow-back-up\" aria-hidden=\"true\"></i> {H(ctx.T("ablage.pub.restore"))}</button></form>";

    // ---- the upload ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The POST target of both upload forms: files into a folder (<c>folder</c>), or ONE file as the next version of a file (<c>file_id</c>). Write
    /// rights are checked here again. Everything fine: back to where the form was with a short message; something refused: a page that says what and why.
    /// </summary>
    public static async Task<PluginResult> UploadAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        var tree = await store.TreeAsync(ct);
        FileItem? into = null;
        long folderId;
        if (long.TryParse(ctx.Request.F("file_id"), out var fileId) && fileId > 0)
        {
            into = await store.FileAsync(fileId, ct);
            if (into is null || into.IsTrashed) return NotFound(ctx);
            folderId = into.FolderId;
        }
        else if (!long.TryParse(ctx.Request.F("folder"), out folderId)) return NotFound(ctx);
        var write = AblageRights.CanWrite(tree, v, folderId);
        if (write == Access.NeedsTwoFactor) return TwoFactor(ctx);
        if (write != Access.Allowed) return NotFound(ctx);

        var uploads = ctx.Request.Files.Where(f => f.Field == "file" && f.Length > 0).Take(into is null ? 50 : 1).ToList();
        var back = into is null ? AblageUrls.Folder(ctx, folderId) : AblageUrls.File(ctx, into.Id);
        if (uploads.Count == 0) return PluginResult.Redirect(back + "?m=nothing");
        var who = Actor.Of(ctx);
        var ok = 0;
        var asVersion = 0;
        var problems = new List<(string Name, string Why)>();
        var max = AblageSettings.MaxBytes(ctx);
        foreach (var up in uploads)
        {
            if (up.Length > max)
            {
                problems.Add((up.FileName, ctx.T("ablage.err.tooLarge", Size(ctx, max))));
                continue;
            }
            await using var stream = up.OpenRead();
            var r = await AblageActions.UploadAsync(ctx, store, who, folderId, up.FileName, stream, into, Line(ctx.Request.F("note"), 200), max, ct);
            if (r.Error is null) { ok++; if (r.NewVersion) asVersion++; }
            else problems.Add((up.FileName, r.Error));
        }
        if (problems.Count == 0) return PluginResult.Redirect(back + "?m=" + (into is null ? "uploaded&n=" + I(ok) + (asVersion > 0 ? "&v=" + I(asVersion) : "") : "versionUploaded"));
        var sb = new StringBuilder();
        sb.Append("<h1>").Append(H(ctx.T("ablage.pub.uploadResult"))).Append("</h1>");
        if (ok > 0) sb.Append("<p class=\"ab-notice ok\">").Append(H(Count(ctx, "ablage.count.uploaded.", ok))).Append("</p>");
        sb.Append("<div class=\"ab-notice err\"><p>").Append(H(ctx.T("ablage.pub.uploadRefused"))).Append("</p><ul>");
        foreach (var (name, why) in problems) sb.Append("<li><strong>").Append(H(CleanName(name))).Append("</strong>: ").Append(H(why)).Append("</li>");
        sb.Append("</ul></div><p><a class=\"ab-btn\" href=\"").Append(H(back)).Append("\">").Append(H(ctx.T("ablage.pub.back"))).Append("</a></p>");
        return Page(ctx, ctx.T("ablage.pub.uploadResult"), sb.ToString()).WithStatus(problems.Count == uploads.Count ? 422 : 200);
    }

    // ---- pieces -------------------------------------------------------------------------------------------------------

    /// <summary>A list of files: name (to its page), folder, size, date, download — and, for a writer, "to the trash" per row.</summary>
    public static string FileTable(IPluginContext ctx, FolderTree tree, IReadOnlyList<FileItem> files, bool showFolder, long trashFrom = 0)
    {
        var sb = new StringBuilder("<div class=\"ab-table-wrap\"><table class=\"ab-table\"><thead><tr><th>").Append(H(ctx.T("ablage.field.name"))).Append("</th>");
        if (showFolder) sb.Append("<th>").Append(H(ctx.T("ablage.field.folder"))).Append("</th>");
        sb.Append("<th class=\"r\">").Append(H(ctx.T("ablage.field.size"))).Append("</th><th>").Append(H(ctx.T("ablage.field.changed"))).Append("</th><th></th></tr></thead><tbody>");
        foreach (var f in files)
        {
            sb.Append("<tr><td><a class=\"ab-name\" href=\"").Append(AblageUrls.File(ctx, f.Id)).Append("\"><i class=\"ti ").Append(Icon(f.Ext)).Append("\" aria-hidden=\"true\"></i> ")
              .Append(H(f.Shown)).Append("</a>");
            if (f.Title.Length > 0) sb.Append("<br><small class=\"ab-muted\">").Append(H(f.Name)).Append("</small>");
            if (f.TagList.Count > 0) sb.Append("<br>").Append(string.Concat(f.TagList.Select(t => $"<a class=\"ab-tag\" href=\"{H(AblageUrls.Search(ctx, tag: t))}\">{H(t)}</a> ")));
            sb.Append("</td>");
            if (showFolder) sb.Append("<td><a href=\"").Append(AblageUrls.Folder(ctx, f.FolderId)).Append("\">").Append(H(tree.Get(f.FolderId)?.Name ?? "")).Append("</a></td>");
            sb.Append("<td class=\"r\">").Append(H(Size(ctx, f.Size))).Append("</td><td>").Append(H(Day(ctx, f.Updated))).Append("</td><td class=\"ab-row-actions\"><a href=\"")
              .Append(AblageUrls.Download(ctx, f.Id)).Append("\" title=\"").Append(H(ctx.T("ablage.pub.download"))).Append("\"><i class=\"ti ti-download\" aria-label=\"").Append(H(ctx.T("ablage.pub.download"))).Append("\"></i></a>");
            if (trashFrom > 0)
                sb.Append("<form method=\"post\" class=\"ab-inline\">").Append(ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"trashFile\"><input type=\"hidden\" name=\"id\" value=\"")
                  .Append(I(f.Id)).Append("\"><button class=\"ab-link\" type=\"submit\" title=\"").Append(H(ctx.T("ablage.pub.trashFile"))).Append("\" data-confirm=\"")
                  .Append(H(ctx.T("ablage.pub.trashFileConfirm", f.Name))).Append("\"><i class=\"ti ti-trash\" aria-label=\"").Append(H(ctx.T("ablage.pub.trashFile"))).Append("\"></i></button></form>");
            sb.Append("</td></tr>");
        }
        return sb.Append("</tbody></table></div>").ToString();
    }

    private static string Toolbar(IPluginContext ctx, Viewer v, string q)
    {
        var sb = new StringBuilder("<div class=\"ab-toolbar\"><form class=\"ab-search\" method=\"get\" action=\"").Append(AblageUrls.Base(ctx)).Append("/suche\" role=\"search\">")
            .Append("<input type=\"search\" name=\"q\" value=\"").Append(H(q)).Append("\" placeholder=\"").Append(H(ctx.T("ablage.pub.searchPlaceholder"))).Append("\" aria-label=\"")
            .Append(H(ctx.T("ablage.pub.search"))).Append("\"><button class=\"ab-btn\" type=\"submit\"><i class=\"ti ti-search\" aria-hidden=\"true\"></i><span class=\"ab-sr\">")
            .Append(H(ctx.T("ablage.pub.search"))).Append("</span></button></form>");
        if (v.SignedIn) sb.Append("<span class=\"ab-me\"><i class=\"ti ti-user\" aria-hidden=\"true\"></i> ").Append(H(v.Name)).Append("</span>");
        else if (v.Admin) sb.Append("<span class=\"ab-me\"><i class=\"ti ti-shield\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.asAdmin"))).Append("</span>");
        return sb.Append("</div>").ToString();
    }

    /// <summary>The path to a folder; folders above it the viewer cannot read are left out (their names are not theirs to see).</summary>
    private static string Crumbs(IPluginContext ctx, FolderTree tree, Viewer v, long folderId, bool linkLast)
    {
        var sb = new StringBuilder("<nav class=\"ab-crumbs\" aria-label=\"").Append(H(ctx.T("ablage.pub.path"))).Append("\"><a href=\"").Append(AblageUrls.Base(ctx)).Append("\">")
            .Append(H(AblageSettings.AreaTitle(ctx))).Append("</a>");
        var path = tree.Path(folderId).Where(f => AblageRights.CanRead(tree, v, f.Id) != Access.None).ToList();
        for (var i = 0; i < path.Count; i++)
        {
            sb.Append("<span aria-hidden=\"true\">/</span>");
            if (i < path.Count - 1 || linkLast) sb.Append("<a href=\"").Append(AblageUrls.Folder(ctx, path[i].Id)).Append("\">").Append(H(path[i].Name)).Append("</a>");
            else sb.Append("<span>").Append(H(path[i].Name)).Append("</span>");
        }
        return sb.Append("</nav>").ToString();
    }

    /// <summary>The message after a redirect (<c>?m=</c>, a fixed list — nothing from the address is shown as text) or an error of this request.</summary>
    private static string Notice(IPluginContext ctx, string? error)
    {
        if (error is not null) return $"<div class=\"ab-notice err\" role=\"alert\">{H(error)}</div>";
        var m = ctx.Request.Q("m");
        if (!Messages.Contains(m)) return "";
        var text = m == "uploaded" && long.TryParse(ctx.Request.Q("n"), out var n) ? Count(ctx, "ablage.count.uploaded.", n) : ctx.T("ablage.msg." + m);
        if (m == "uploaded" && long.TryParse(ctx.Request.Q("v"), out var asVersion) && asVersion > 0) text += " " + Count(ctx, "ablage.count.asVersion.", asVersion);
        return $"<div class=\"ab-notice {(m is "nothing" or "docUnchanged" ? "" : "ok")}\" role=\"status\">{H(text)}</div>";
    }

    private static readonly HashSet<string> Messages = new() { "uploaded", "versionUploaded", "versionRestored", "folderCreated", "saved", "trashed", "restored", "nothing",
        "docCreated", "docSaved", "docUnchanged", "pdfStored" };

    /// <summary>The page in the site's layout, in the store's own scoped stylesheet (colours and lines from the site's variables).</summary>
    public static PluginResult Page(IPluginContext ctx, string title, string body) =>
        PluginResult.Page($"<style>{Css}{AblageMarkdown.Css}</style><section class=\"section\"><div class=\"container\"><div class=\"ablage\" data-ab-yes=\"{H(ctx.T("ablage.pub.confirmYes"))}\" data-ab-no=\"{H(ctx.T("ablage.pub.confirmNo"))}\">{body}</div></div></section>{AskScript}", title)
            .WithHeader("X-Robots-Tag", "noindex");

    /// <summary>
    /// The question before trashing a file or folder or restoring an old version: <c>data-confirm</c> on the button. The public site loads no dialog
    /// script of the back office, so without this the question is never asked. A small <c>&lt;dialog&gt;</c> in the area's own look (no browser dialog);
    /// without the script, or without <c>&lt;dialog&gt;</c>, the form is sent as before (everything it does can be taken back from the trash).
    /// </summary>
    private const string AskScript = """
<script>(function(){if(window.__abAsk)return;window.__abAsk=1;
document.addEventListener('submit',function(e){var f=e.target,b=e.submitter;if(!f.closest||!f.closest('.ablage')||f.dataset.abAsked)return;
var q=(b&&b.getAttribute('data-confirm'))||f.getAttribute('data-confirm');if(!q||typeof HTMLDialogElement!=='function')return;e.preventDefault();
var m=f.closest('.ablage'),d=document.createElement('dialog');d.className='ab-dialog';
d.innerHTML='<p></p><div class="ab-actions"><button type="button" class="ab-btn ghost"></button><button type="button" class="ab-btn"></button></div>';
d.querySelector('p').textContent=q;var k=d.querySelectorAll('button');k[0].textContent=m.getAttribute('data-ab-no')||'Abbrechen';k[1].textContent=m.getAttribute('data-ab-yes')||'Ja';
k[0].onclick=function(){d.close();};d.addEventListener('close',function(){d.remove();});
k[1].onclick=function(){d.close();f.dataset.abAsked='1';if(b&&f.requestSubmit)f.requestSubmit(b);else{if(b&&b.name){var h=document.createElement('input');h.type='hidden';h.name=b.name;h.value=b.value;f.appendChild(h);}f.submit();}};
m.appendChild(d);d.showModal();k[1].focus();});})();</script>
""";

    public const string Css = """
        .ablage{--ab-line:var(--ablage-line,var(--line,rgba(127,127,127,.25)));--ab-accent:var(--ablage-accent,var(--accent,#2563eb));--ab-on-accent:var(--ablage-on-accent,#fff);--ab-soft:var(--ablage-soft,rgba(127,127,127,.07));--ab-radius:var(--ablage-radius,10px);--ab-danger:var(--ablage-danger,#b42318);color:inherit}
        .ablage h1,.ablage h2{font-family:var(--font-head,inherit)}.ablage h1{margin:0 0 8px;font-size:clamp(1.5rem,3vw,2.1rem);overflow-wrap:anywhere}.ablage h2{font-size:1.15em;margin:26px 0 10px}
        .ab-muted{opacity:.7}.ab-small{font-size:.88em}.ab-lead{margin:0 0 6px}.ab-sr{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)}
        .ab-toolbar{display:flex;flex-wrap:wrap;gap:12px;align-items:center;justify-content:space-between;margin:0 0 16px;padding:0 0 12px;border-bottom:1px solid var(--ab-line)}
        .ab-search{display:flex;gap:6px;flex:1 1 260px;max-width:440px}.ab-search input{flex:1;min-width:0;padding:8px 12px;border:1px solid var(--ab-line);border-radius:8px;font:inherit;background:transparent;color:inherit}
        .ab-me{font-weight:600;display:inline-flex;gap:6px;align-items:center}
        .ab-btn,.ablage button.ab-btn{display:inline-flex;align-items:center;gap:6px;padding:9px 16px;border-radius:var(--btn-radius,8px);border:1px solid var(--ab-accent);background:var(--ab-accent);color:var(--ab-on-accent);font:inherit;font-weight:600;cursor:pointer;text-decoration:none;white-space:nowrap}
        .ablage a.ab-btn{color:var(--ab-on-accent)}.ab-btn.ghost,.ablage a.ab-btn.ghost,.ablage button.ab-btn.ghost{background:transparent;color:inherit;border-color:var(--ab-line)}.ab-btn.sm{padding:5px 11px;font-size:.9em}
        .ab-btn.danger,.ablage button.ab-btn.danger{background:transparent;color:var(--ab-danger);border-color:color-mix(in srgb,var(--ab-danger) 40%,transparent)}.ab-btn:hover{filter:brightness(.94)}
        .ab-link{border:0;background:none;padding:0 4px;color:inherit;font:inherit;cursor:pointer;text-decoration:underline}
        .ab-crumbs{display:flex;flex-wrap:wrap;gap:8px;align-items:center;font-size:.9em;margin:0 0 12px;opacity:.85}.ab-crumbs a{text-decoration:none}
        .ab-head{display:flex;flex-wrap:wrap;gap:12px 24px;align-items:flex-end;justify-content:space-between;margin:0 0 18px}.ab-head p{margin:0}
        .ab-actions{display:flex;flex-wrap:wrap;gap:8px;align-items:center}.ab-inline{display:inline}
        .ab-folders{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:12px;margin:0 0 20px}
        .ab-folder{display:flex;gap:12px;align-items:flex-start;padding:14px 16px;border:1px solid var(--ab-line);border-radius:var(--ab-radius);text-decoration:none;color:inherit}
        .ab-folder:hover{border-color:var(--ab-accent)}.ab-folder>i{font-size:1.6rem;color:var(--ab-accent)}.ab-folder span{display:flex;flex-direction:column;gap:3px;min-width:0}.ab-folder small{font-size:.85em}
        .ab-table-wrap{overflow-x:auto;border:1px solid var(--ab-line);border-radius:var(--ab-radius);margin:0 0 16px}
        .ab-table{width:100%;border-collapse:collapse}.ab-table th,.ab-table td{padding:10px 14px;border-top:1px solid var(--ab-line);text-align:left;vertical-align:top}
        .ab-table thead th{border-top:0;background:var(--ab-soft);font-size:.86em}.ab-table .r{text-align:right;white-space:nowrap}.ab-name{font-weight:600;text-decoration:none}
        .ab-row-actions{white-space:nowrap;text-align:right}.ab-row-actions a,.ab-row-actions button{font-size:1.1em;text-decoration:none}
        .ab-tag{display:inline-block;padding:1px 8px;margin:2px 2px 0 0;border-radius:99px;font-size:.78em;background:var(--ab-soft);border:1px solid var(--ab-line);text-decoration:none;color:inherit}
        .ab-empty{padding:28px;border:1px dashed var(--ab-line);border-radius:var(--ab-radius);text-align:center}
        .ab-notice{padding:10px 14px;border-radius:8px;margin:0 0 16px;background:var(--ab-soft);border:1px solid var(--ab-line)}.ab-notice.ok{background:rgba(22,163,74,.1);border-color:rgba(22,163,74,.3)}.ab-notice.err{background:rgba(220,38,38,.08);border-color:rgba(220,38,38,.3)}
        .ab-notice ul{margin:6px 0 0}
        .ab-file{display:grid;grid-template-columns:minmax(0,1fr) 260px;gap:18px;margin:0 0 10px}
        .ab-preview{border:1px solid var(--ab-line);border-radius:var(--ab-radius);overflow:hidden;background:var(--ab-soft);min-height:200px}
        .ab-preview iframe{display:block;width:100%;height:72vh;border:0;background:#fff}.ab-preview img{display:block;max-width:100%;height:auto;margin:0 auto}
        .ab-noprev{display:grid;place-items:center;text-align:center;padding:48px 16px}.ab-noprev i{font-size:3rem;opacity:.6}
        .ab-meta dl{display:grid;grid-template-columns:auto 1fr;gap:6px 12px;margin:0}.ab-meta dt{opacity:.7;font-size:.9em}.ab-meta dd{margin:0;overflow-wrap:anywhere}.ab-desc{margin:14px 0 0;line-height:1.55}
        @media(max-width:800px){.ab-file{grid-template-columns:1fr}.ab-preview iframe{height:60vh}}
        .ab-tools{display:grid;gap:12px;margin:22px 0 0}
        .ab-box{border:1px solid var(--ab-line);border-radius:var(--ab-radius);padding:14px 16px}.ab-box h2{margin:0 0 10px}.ab-box summary{cursor:pointer;font-weight:600}
        .ab-box form{margin-top:10px}.ab-box input[type=file]{display:block;margin:0 0 8px;max-width:100%}
        .ab-field{display:block;margin:0 0 10px}.ab-field span{display:block;font-weight:600;margin:0 0 5px;font-size:.92em}
        .ab-field input,.ab-field textarea,.ab-field select{width:100%;box-sizing:border-box;padding:9px 12px;border:1px solid var(--ab-line);border-radius:8px;font:inherit;background:transparent;color:inherit}
        .ab-dialog{max-width:420px;padding:20px 22px;border:1px solid var(--ab-line);border-radius:var(--ab-radius);background:var(--bg,#fff);color:inherit}.ab-dialog::backdrop{background:rgba(0,0,0,.35)}.ab-dialog p{margin:0 0 16px}.ab-dialog .ab-actions{justify-content:flex-end}
        .ab-paper{background:var(--bg,#fff);padding:22px 26px;min-height:0}.ab-file .ab-paper{max-height:none}
        .ab-edit-grid{display:grid;gap:16px}.ab-edit-grid.with-preview{grid-template-columns:minmax(0,1fr) minmax(0,1fr)}.ab-edit-grid .ab-preview{max-height:70vh;overflow:auto}
        @media(max-width:900px){.ab-edit-grid.with-preview{grid-template-columns:1fr}}
        .ablage textarea.ab-code{font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;font-size:.92em;line-height:1.5;min-height:50vh;resize:vertical}
        .ab-help table{margin-top:10px}.ab-help td{padding:6px 10px}.ab-help code{white-space:pre}
        .ab-history{list-style:none;margin:10px 0 0;padding:0;display:grid;gap:6px;font-size:.92em}
        .ab-block h2,.ab-block h3{margin:0 0 10px}.ab-block ul{list-style:none;margin:0;padding:0}.ab-block li{display:flex;gap:10px;align-items:center;padding:8px 0;border-top:1px solid var(--ab-line)}
        .ab-block li:first-child{border-top:0}.ab-block li a{font-weight:600;text-decoration:none}.ab-block li small{margin-left:auto;opacity:.7;white-space:nowrap}
        """;
}
