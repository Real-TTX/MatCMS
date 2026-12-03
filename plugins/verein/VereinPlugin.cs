using System.Text;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Verein;

/// <summary>
/// Club management for a MatCMS site: the club's members (site accounts with the club's own record and roles), a member area under /mitglied, documents
/// to confirm or sign with the proof of who answered, meetings with invitations, replies and minutes, events (public ones as a block on the website),
/// templates, and photos and material the members upload.
/// <para>A native plugin, written against <c>MatCMS.Plugin.Abstractions</c> only — no host type, no reflection-based JSON over its own types.</para>
/// </summary>
public sealed class VereinPlugin : IPlugin
{
    public const string EventsBlock = "verein_events";

    /// <inheritdoc />
    public void Configure(IPluginBuilder b)
    {
        VereinStrings.Register(b);
        VereinStore.Declare(b.Data);
        VereinSettings.Declare(b.Settings);
        VereinInstagram.Declare(b.Settings);
        VereinPrint.Declare(b.Settings);
        foreach (var spec in VereinMail.Specs) b.MailTemplate(spec);
        VereinPublic.Configure(b);
        VereinAdmin.Configure(b);
        VereinMenu.Configure(b);
        VereinIcal.Configure(b);
        VereinEvents.Configure(b);
        VereinOps.Configure(b);
        VereinPages.Register(b);

        b.Block(new BlockSpec(EventsBlock, "verein.block.name", "verein.block.description")
        {
            Category = "design",
            IconSvg = "<rect x=\"3\" y=\"5\" width=\"18\" height=\"16\" rx=\"2\"/><path d=\"M3 10h18\"/><path d=\"M8 3v4\"/><path d=\"M16 3v4\"/>",
            // Placeholders stay German: the host shows a block field's placeholder as written (labels, help and options are translated).
            Fields = new[]
            {
                new FieldSpec("heading", "verein.block.heading") { Placeholder = "Kommende Termine", Help = "verein.block.headingHelp" },
                new FieldSpec("intro", "verein.block.intro", FieldKind.Textarea),
                new FieldSpec("count", "verein.block.count", FieldKind.Select)
                {
                    Default = "5", Options = new[] { new FieldOption("3", "3"), new FieldOption("5", "5"), new FieldOption("8", "8"), new FieldOption("12", "12"), new FieldOption("50", "verein.block.countAll") }
                },
                new FieldSpec("kind", "verein.block.kind", FieldKind.Text) { Placeholder = "z. B. Turnier", Help = "verein.block.kindHelp" },
                new FieldSpec("layout", "verein.block.layout", FieldKind.Select) { Default = "list", Options = new[] { new FieldOption("list", "verein.block.layoutList"), new FieldOption("cards", "verein.block.layoutCards") } },
                new FieldSpec("empty", "verein.block.empty") { Placeholder = "Gerade stehen keine Termine an." }
            }
        }, EventsBlockAsync);

        b.On(HostEvents.MemberErase, async (ctx, payload) =>
        {
            var id = IdOf(payload);
            if (id > 0) await new VereinStore(ctx.Data).EraseMemberAsync(id, ctx.Files);
        });
        b.On(HostEvents.MemberExport, ExportAsync);
        // Other plugins (the document store "Ablage") ask which roles an account holds in the club — the convention member.roles {member_id} → {roles}, so
        // neither knows the other. The club's own roles of the ACTIVE person behind the account, plus "mitglied" for every active member and "vorstand" for
        // the board — whoever leaves the club or the board loses them at once, without anybody touching the other plugin.
        b.On("member.roles", MemberRolesAsync);
        b.On("member.roles.list", (ctx, _, _) =>
            Task.FromResult<JsonNode?>(new JsonObject { ["roles"] = new JsonArray(VereinSettings.RoleList(ctx).Append(MemberRole).Append(BoardRole).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) }));

        // A new club starts with templates to adapt — once: a marker row says it happened, so a deleted template stays deleted. On LOAD, not install:
        // a plugin that arrives with a restored backup counts as installed already and would never get them.
        b.Lifecycle.OnLoad(async ctx =>
        {
            var store = new VereinStore(ctx.Data);
            // 1.14 brought the membership type: "passiv" written into a club field before is taken over once (a marker, so a later field value stays)
            if (await store.Meta.FindAsync(DataQuery.Everything.Eq("name", "passive-from-fields"), default) is null)
            {
                var n = await store.TakeOverPassiveFromFieldsAsync();
                await store.Meta.InsertAsync(new Dictionary<string, object?> { ["name"] = "passive-from-fields", ["value"] = n.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                if (n > 0) ctx.Log(n + " Mitglied(er) aus dem Feldwert „passiv“ als Passivmitglied übernommen.");
            }
            if (await store.Meta.FindAsync(DataQuery.Everything.Eq("name", "seeded"), default) is not null) return;
            if (await store.Templates.CountAsync(null) == 0)
                foreach (var (name, kind, title, body) in VereinSeed.Templates)
                    await store.Templates.InsertAsync(new Dictionary<string, object?> { ["name"] = name, ["kind"] = kind, ["title"] = title, ["body"] = body, ["created"] = DateTime.UtcNow });
            await store.Meta.InsertAsync(new Dictionary<string, object?> { ["name"] = "seeded", ["value"] = "1" });
        });
    }

    private static long IdOf(JsonNode? payload) => payload?["id"] is JsonValue v && v.TryGetValue<long>(out var id) ? id : 0;

    /// <summary>The role every active club member holds for other plugins (<c>member.roles</c>).</summary>
    public const string MemberRole = "mitglied";
    /// <summary>The role the board holds for other plugins (<c>member.roles</c>) — whatever the club calls its board roles.</summary>
    public const string BoardRole = "vorstand";

    /// <summary><c>member.roles</c> {member_id} → {roles}: the club roles of the active person behind the account; nothing for a former member or no person.</summary>
    private static async Task<JsonNode?> MemberRolesAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        var id = payload?["member_id"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
        if (id <= 0) return null;
        var p = await new VereinStore(ctx.Data).PersonOfMemberAsync(id, ct);
        if (p is null || !p.Active || p.Child) return null;
        var roles = p.Roles.Append(MemberRole).ToList();
        var board = VereinSettings.BoardList(ctx);
        if (p.Roles.Any(r => board.Contains(r, StringComparer.OrdinalIgnoreCase))) roles.Add(BoardRole);
        return new JsonObject { ["roles"] = new JsonArray(roles.Distinct(StringComparer.OrdinalIgnoreCase).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) };
    }

    /// <summary>The block: upcoming PUBLIC events only (a block is drawn for every visitor; internal dates stay in the member area).</summary>
    private static async Task<PluginResult> EventsBlockAsync(IPluginContext ctx, CancellationToken ct)
    {
        var block = ctx.Block;
        string F(string k) => block?.Get(k) ?? "";
        var count = int.TryParse(F("count"), out var n) ? Math.Clamp(n, 1, 50) : 5;
        var kind = F("kind").Trim();
        var events = (await new VereinStore(ctx.Data).UpcomingAsync(V.Today, publicOnly: true, 500, ct))
            .Where(e => kind.Length == 0 || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase)).Take(count).ToList();
        var heading = F("heading").Trim() is { Length: > 0 } h ? h : VereinSettings.Shown(ctx, VereinSettings.EventsTitle, VereinSettings.DefaultEventsTitle, "verein.block.defaultHeading") is { Length: > 0 } s ? s : ctx.T("verein.block.defaultHeading");
        var sb = new StringBuilder("<style>").Append(VereinCss.Css).Append("</style><section class=\"section verein-events").Append(F("layout") == "cards" ? " cards" : "").Append("\"><div class=\"container\">");
        sb.Append("<div class=\"section__intro\"><h2>").Append(V.H(heading)).Append("</h2>");
        if (F("intro").Trim().Length > 0) sb.Append("<p>").Append(V.H(F("intro").Trim())).Append("</p>");
        sb.Append("</div>");
        sb.Append(events.Count == 0
            ? "<p class=\"vm-muted\" style=\"text-align:center\">" + V.H(F("empty").Trim() is { Length: > 0 } em ? em : ctx.T("verein.block.emptyText")) + "</p>"
            : VereinPublic.EventList(ctx, events, internalBadge: false, publicLinks: true));
        sb.Append("<p class=\"verein-more\"><a href=\"").Append(VereinEvents.ListPath).Append("\"><i class=\"ti ti-list\" aria-hidden=\"true\"></i> ").Append(V.H(ctx.T("verein.events.all"))).Append("</a> · <a href=\"").Append(VereinIcal.PublicFeed)
          .Append("\"><i class=\"ti ti-calendar-plus\" aria-hidden=\"true\"></i> ").Append(V.H(ctx.T("verein.block.subscribe"))).Append("</a></p>");
        sb.Append("</div></section>");
        return PluginResult.Fragment(sb.ToString());
    }

    /// <summary>
    /// The data-protection export: the club's record of the person (with birthday, address, the club's own fields and note), their answers to
    /// documents, their replies to meetings and events — and the replies they gave for their children —, their children and their uploads.
    /// </summary>
    private static async Task<JsonNode?> ExportAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        var id = IdOf(payload);
        if (id <= 0) return null;
        var store = new VereinStore(ctx.Data);
        var people = await store.PeopleAsync(ct);
        var p = people.FirstOrDefault(x => x.MemberId == id);
        var byMember = people.GroupBy(x => x.MemberId).ToDictionary(g => g.Key, g => g.First().Name);
        var docs = (await store.DocsAsync(false, ct)).Concat(await store.DocsAsync(true, ct)).ToDictionary(d => d.Id, d => d.Title);
        var answers = new JsonArray();
        foreach (var a in await store.AnswersOfMemberAsync(id, ct))
            answers.Add(new JsonObject { ["document"] = docs.TryGetValue(a.DocId, out var t) ? t : "#" + a.DocId, ["answer"] = a.Status, ["signature"] = a.Signature, ["at"] = a.At?.ToString("o"), ["address"] = a.Ip });
        var meetings = (await store.MeetingsAsync(ct)).ToDictionary(m => m.Id, m => m.Title);
        var rsvps = new JsonArray();
        foreach (var r in await store.RsvpsOfMemberAsync(id, ct)) rsvps.Add(new JsonObject { ["meeting"] = meetings.GetValueOrDefault(r.MeetingId, ""), ["answer"] = r.Answer, ["at"] = r.At?.ToString("o") });
        var events = (await store.EventsAsync(ct)).ToDictionary(e => e.Id, e => e.Title);
        var replies = new JsonArray();
        foreach (var r in (await store.AllRepliesAsync(ct)).Where(r => r.MemberId == id || r.By == id))
            replies.Add(new JsonObject
            {
                ["event"] = events.GetValueOrDefault(r.EventId, ""), ["for"] = r.MemberId == id ? null : byMember.GetValueOrDefault(r.MemberId, ""),
                ["answer"] = r.Answer, ["note"] = r.Note, ["at"] = r.At?.ToString("o")
            });
        var uploads = new JsonArray();
        foreach (var u in (await store.UploadsAsync(ct: ct)).Where(u => u.MemberId == id)) uploads.Add(new JsonObject { ["title"] = u.Title, ["file"] = u.FileName, ["at"] = u.Created?.ToString("o") });
        JsonObject? person = null;
        if (p is not null)
        {
            var extra = new JsonObject();
            foreach (var (k, v) in p.Extra) extra[k] = v;
            var children = new JsonArray();
            foreach (var c in VereinStore.ChildrenOf(people, p)) children.Add(new JsonObject { ["name"] = c.Name, ["born"] = c.Born });
            person = new JsonObject
            {
                ["first"] = p.First, ["last"] = p.Last, ["email"] = p.Email, ["phone"] = p.Phone, ["roles"] = string.Join(", ", p.Roles), ["joined"] = p.Joined,
                ["born"] = p.Born, ["street"] = p.Street, ["zip"] = p.Zip, ["city"] = p.City, ["fields"] = extra, ["note"] = p.Note,
                ["membership"] = p.Passive ? "passive" : "active", ["former"] = !p.Active, ["photo"] = p.Photo.Length > 0, ["children"] = children
            };
        }
        return new JsonObject
        {
            ["plugin"] = "verein",
            ["data"] = new JsonObject
            {
                ["person"] = person, ["answers"] = answers, ["meetingReplies"] = rsvps, ["eventReplies"] = replies, ["uploads"] = uploads
            }
        };
    }
}
