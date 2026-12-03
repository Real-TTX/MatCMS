using System.Text;
using System.Text.Json.Nodes;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// The store for documents and files ("Ablage") — a general plugin for any site: a folder tree with read and write rights per folder by the roles of the
/// site's member accounts, files kept PRIVATE in the plugin's own files (never under /uploads) and served only through a route that checks the rights on
/// every request, versions, a trash, search, a log of who did what, a member area at <c>/ablage</c> and a block for public downloads. Design:
/// <c>docs/ablage-plugin.md</c>.
/// <para>Other plugins' roles count too, without either knowing the other: the event <c>member.roles</c> {member_id} → {roles} (the club plugin answers with
/// the roles of the person behind the account and "vorstand").</para>
/// <para>A native plugin, written against <c>MatCMS.Plugin.Abstractions</c> only.</para>
/// </summary>
public sealed class AblagePlugin : IPlugin
{
    public const string FolderBlock = "ablage_folder";

    /// <inheritdoc />
    public void Configure(IPluginBuilder b)
    {
        AblageStrings.Register(b);
        AblageStore.Declare(b.Data);
        AblageSettings.Declare(b.Settings);
        AblagePrint.Declare(b.Settings);
        AblagePublic.Register(b);
        AblageAdmin.Register(b);
        AblageOps.Register(b);

        b.OptionsSource("folders", async (ctx, ct) =>
        {
            var tree = await new AblageStore(ctx.Data).TreeAsync(ct);
            return tree.Flat().Select(x => new FieldOption(I(x.Folder.Id), new string(' ', x.Depth * 3) + x.Folder.Name)).ToList();
        });
        b.Block(new BlockSpec(FolderBlock, "ablage.block.name", "ablage.block.description")
        {
            Category = "media", IconSvg = SvgFolder,
            Fields = new[]
            {
                new FieldSpec("folder", "ablage.block.folder", FieldKind.Select) { OptionsSource = "folders" },
                new FieldSpec("heading", "ablage.block.heading") { Placeholder = "ablage.block.headingPlaceholder" },
                new FieldSpec("show", "ablage.block.show", FieldKind.Select)
                {
                    Default = "list", Options = new[] { new FieldOption("list", "ablage.block.showList"), new FieldOption("details", "ablage.block.showDetails") }
                }
            }
        }, FolderBlockAsync);

        b.LinkTargets("ablage.links.group", LinksAsync);
        b.On(HostEvents.MemberErase, async (ctx, payload) =>
        {
            if (IdOf(payload) is var id and > 0) await AblageActions.EraseMemberAsync(ctx, id);
        });
        b.On(HostEvents.MemberExport, async (ctx, payload, ct) => IdOf(payload) is var id and > 0 ? await AblageActions.ExportMemberAsync(ctx, id, ct) : null);
        b.On("site.search", SiteSearchAsync);
        b.Job("trash-purge", JobSchedule.EveryInterval(TimeSpan.FromHours(6)), async (ctx, ct) => await AblageActions.PurgeExpiredAsync(ctx, ct));
    }

    private static long IdOf(JsonNode? payload) => payload?["id"] is JsonValue v && v.TryGetValue<long>(out var id) ? id : 0;

    /// <summary>The member area and every folder that is public (one for members is no target for a link anyone may follow — but it may be linked: it asks to sign in).</summary>
    private static async Task<IEnumerable<LinkTarget>> LinksAsync(IPluginContext ctx, CancellationToken ct)
    {
        var tree = await new AblageStore(ctx.Data).TreeAsync(ct);
        var list = new List<LinkTarget> { new(AblageSettings.AreaTitle(ctx), AblageUrls.Root) };
        list.AddRange(tree.Flat().Select(x => new LinkTarget(ctx.T("ablage.links.folder", tree.PathText(x.Folder.Id)), AblageUrls.Root + "/ordner/" + I(x.Folder.Id))));
        return list;
    }

    /// <summary>
    /// The site's search and the visitors' chat bot ask every plugin: <c>{q,max}</c> → <c>{items}</c>. The question carries no visitor, so only files in
    /// PUBLIC folders answer — nothing for members may come out here.
    /// </summary>
    private static async Task<JsonNode?> SiteSearchAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        var q = payload?["q"] is JsonValue qv && qv.TryGetValue<string>(out var qs) ? qs : "";
        var max = payload?["max"] is JsonValue m && m.TryGetValue<int>(out var n) ? Math.Clamp(n, 1, 20) : 5;
        if (q.Trim().Length < 2) return null;
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var open = AblagePublic.Readable(tree, Viewer.Anonymous);
        var hits = await store.SearchAsync(q, open, max, ct);
        if (hits.Count == 0) return null;
        var items = new JsonArray();
        foreach (var f in hits)
            items.Add(new JsonObject
            {
                ["title"] = f.Shown, ["url"] = AblageUrls.Root + "/datei/" + I(f.Id), ["kind"] = ctx.T("ablage.search.kind"),
                ["text"] = f.Description.Length > 0 ? f.Description : tree.PathText(f.FolderId), ["score"] = 0.8
            });
        return new JsonObject { ["items"] = items };
    }

    /// <summary>
    /// The block: the files of one folder — exactly what THIS visitor may read (the Satzung on the public club page; the minutes on a members-only page).
    /// Nothing at all for somebody who may not read the folder; the editor's preview says why.
    /// </summary>
    private static async Task<PluginResult> FolderBlockAsync(IPluginContext ctx, CancellationToken ct)
    {
        var block = ctx.Block!;
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var v = await AblageActions.ViewerAsync(ctx, ct);
        if (!long.TryParse(block.Get("folder"), out var id) || !tree.Exists(id) || tree.IsGone(id))
            return PluginResult.Fragment(ctx.IsEditorPreview ? Hint(ctx.T("ablage.block.choose")) : "");
        if (AblageRights.CanRead(tree, v, id) != Access.Allowed)
            return PluginResult.Fragment(ctx.IsEditorPreview ? Hint(ctx.T("ablage.block.hidden")) : "");
        var files = await store.FilesInAsync(id, ct);
        var heading = block.Get("heading").Trim();
        if (heading.Length == 0) heading = tree.Get(id)!.Name;
        var details = block.Get("show") == "details";
        var sb = new StringBuilder("<style>").Append(AblagePublic.Css).Append("</style><section class=\"section\"><div class=\"container\"><div class=\"ablage ab-block\"><h2>")
            .Append(H(heading)).Append("</h2>");
        if (files.Count == 0) sb.Append("<p class=\"ab-muted\">").Append(H(ctx.T("ablage.pub.emptyFolder"))).Append("</p>");
        else
        {
            sb.Append("<ul>");
            foreach (var f in files)
            {
                sb.Append("<li><i class=\"ti ").Append(Icon(f.Ext)).Append("\" aria-hidden=\"true\"></i><a href=\"").Append(AblageUrls.Download(ctx, f.Id)).Append("\">")
                  .Append(H(f.Shown)).Append("</a>");
                if (details && f.Description.Length > 0) sb.Append("<span class=\"ab-muted ab-small\">").Append(H(f.Description)).Append("</span>");
                sb.Append("<small>").Append(H(f.Ext.TrimStart('.').ToUpperInvariant())).Append(" · ").Append(H(Size(ctx, f.Size)));
                if (details) sb.Append(" · ").Append(H(Day(ctx, f.Updated)));
                sb.Append("</small></li>");
            }
            sb.Append("</ul>");
        }
        return PluginResult.Fragment(sb.Append("</div></div></section>").ToString());
    }

    private static string Hint(string text) =>
        $"<section class=\"section\"><div class=\"container\"><p style=\"padding:16px;border:1px dashed rgba(127,127,127,.4);border-radius:8px;opacity:.8\">{H(text)}</p></div></section>";

    private const string SvgFolder = "<path d=\"M5 4h4l3 3h7a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-11a2 2 0 0 1 2 -2\"/><path d=\"M12 11v5\"/><path d=\"M9.5 13.5l2.5 2.5l2.5 -2.5\"/>";
}
