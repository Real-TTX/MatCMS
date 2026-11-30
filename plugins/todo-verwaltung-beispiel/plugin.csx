using System.Text;
using System.Text.Json.Nodes;

// Todo-Verwaltung — the example of a script plugin on the older PluginContext API: an admin page, a block and operations, all on
// ONE settings row ("plugin.todos"). What it shows on purpose:
//   * every text in German AND English: one table of (key, German, English); Plugin.Strings hands it to the host, which translates
//     the menu label and the block's name in the editor. A plugin text in one language only is a bug.
//   * admin forms through req.Ui.Form / req.Ui.ActionButton — they carry the antiforgery token. A hand-written <form> does not,
//     and the back office refuses its POST.
//   * ONE lock for every write (admin page and operations alike), so two writers never lose each other's change. It is a string
//     literal: the script runs again on every reload, and an object created here would exist once per run and lock nothing.

(string Key, string De, string En)[] TodoRows =
{
    ("todo.nav", "Todos", "Todos"),
    ("todo.block.name", "Todo-Liste", "Todo list"),
    ("todo.block.desc", "Zeigt die offenen Todos (Beispiel-Plugin).", "Shows the open todos (example plugin)."),
    ("todo.block.heading", "Offene Todos", "Open todos"),
    ("todo.block.none", "Keine offenen Todos.", "No open todos."),
    ("todo.sub", "Beispiel-Plugin: eine einfache Aufgabenliste.", "Example plugin: a simple task list."),
    ("todo.new", "Neues Todo", "New todo"),
    ("todo.add", "Hinzufügen", "Add"),
    ("todo.list", "Liste", "List"),
    ("todo.done", "Erledigt", "Done"),
    ("todo.reopen", "Wieder öffnen", "Reopen"),
    ("todo.delete", "Löschen", "Delete"),
    ("todo.deleteConfirm", "Dieses Todo löschen?", "Delete this todo?"),
    ("todo.empty", "Noch keine Todos.", "No todos yet."),
};
var TodoDe = TodoRows.ToDictionary(r => r.Key, r => r.De);
var TodoEn = TodoRows.ToDictionary(r => r.Key, r => r.En);
Plugin.Strings("de", TodoDe);
Plugin.Strings("en", TodoEn);
// The request's language: the admin's choice in the back office, the page's language on the site.
string T(string key) => (System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("de") ? TodoDe : TodoEn).TryGetValue(key, out var v) ? v : key;
string Enc(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");

Log("Todo-Plugin geladen.");
AddAdminMenu("todo.nav", "/admin/plugin/todos", "ti-checklist");

AddAdminPage("todos", req =>
{
    var db = req.Service<AppDbContext>();
    if (req.IsPost)
    {
        var action = req.Action;
        var id = int.TryParse(req.F("id"), out var pid) ? pid : 0;
        lock (TodoGate())
        {
            var todos = LoadDb(db);
            if (action == "add")
            {
                var text = req.F("text").Trim();
                if (CheckText(text) == null)
                    todos.Add(new JsonObject { ["id"] = todos.Select(IdOf).DefaultIfEmpty(0).Max() + 1, ["text"] = text, ["done"] = false });
            }
            else if (todos.FirstOrDefault(x => IdOf(x) == id) is JsonObject t)
            {
                if (action == "toggle") t["done"] = !DoneOf(t);
                else if (action == "delete") todos.Remove(t);
            }
            SaveDb(db, todos);
        }
        Log($"Todo: {action} (id {id})");
        return "";   // the host answers a POST with a redirect back to the page (a reload does not send it again)
    }

    var sb = new StringBuilder();
    // The top bar already shows the plugin's title ("Todos") — no second heading here.
    sb.Append(req.Ui.PageHead(T("todo.sub")));
    sb.Append(req.Ui.Card(req.Ui.Form(
        "<div class='form-row' style='align-items:end'><div class='form-field' style='flex:1'><label for='todo-text'>" + Enc(T("todo.new")) + "</label>" +
        "<input id='todo-text' name='text' maxlength='500' required></div><div><button class='btn' type='submit'>" + Enc(T("todo.add")) + "</button></div></div>",
        new Dictionary<string, string> { ["action"] = "add" })));
    var rows = new StringBuilder();
    foreach (var t in LoadDb(db))
    {
        var f = new Dictionary<string, string> { ["id"] = IdOf(t).ToString() };
        var done = DoneOf(t);
        rows.Append("<tr><td>" + (done ? "<s class='muted'>" + Enc(TextOf(t)) + "</s>" : Enc(TextOf(t))) + "</td><td><div class='actions'>" +
            req.Ui.ActionButton(T(done ? "todo.reopen" : "todo.done"), new Dictionary<string, string>(f) { ["action"] = "toggle" }, "btn-ghost") +
            req.Ui.ActionButton(T("todo.delete"), new Dictionary<string, string>(f) { ["action"] = "delete" }, "btn-danger", T("todo.deleteConfirm")) +
            "</div></td></tr>");
    }
    if (rows.Length == 0) rows.Append("<tr><td colspan='2' class='muted'>" + Enc(T("todo.empty")) + "</td></tr>");
    sb.Append(req.Ui.Card("<table class='data'><tbody>" + rows + "</tbody></table>", T("todo.list")));
    return sb.ToString();
});

AddBlock("todo-list", "todo.block.name", "todo.block.desc", req =>
{
    var open = LoadDb(req.Service<AppDbContext>()).Where(t => !DoneOf(t)).ToList();
    var sb = new StringBuilder("<section class='section'><div class='container'><h2>" + Enc(T("todo.block.heading")) + "</h2>");
    if (open.Count == 0) sb.Append("<p>" + Enc(T("todo.block.none")) + "</p>");
    else sb.Append("<ul>" + string.Concat(open.Select(t => "<li>" + Enc(TextOf(t)) + "</li>")) + "</ul>");
    return sb.Append("</div></section>").ToString();
});

// ---- operations: the same list for the cloud, MCP and the site's AI assistant -------------------------------------------------
// The example of how a plugin describes its data (rule: plugins/OPERATIONS.md). Every write answers with an "undo" naming an
// INTERNAL operation — only the host runs it, when the user presses "Rückgängig". The text is plain (the block encodes it).
object TodoGate() => "matcms.plugin.todo-verwaltung-beispiel";   // interned: the same object for every run of the script
JsonArray LoadDb(AppDbContext db)
{
    var s = db.SiteSettings.FirstOrDefault(x => x.Key == "plugin.todos");
    if (s == null || string.IsNullOrWhiteSpace(s.Value)) return new JsonArray();
    try { return JsonNode.Parse(s.Value) as JsonArray ?? new JsonArray(); } catch { return new JsonArray(); }
}
void SaveDb(AppDbContext db, JsonArray todos)
{
    var s = db.SiteSettings.FirstOrDefault(x => x.Key == "plugin.todos");
    if (s == null) db.SiteSettings.Add(new SiteSetting { Key = "plugin.todos", Value = todos.ToJsonString() });
    else s.Value = todos.ToJsonString();
    db.SaveChanges();
}
AppDbContext OpDb(IPluginContext ctx) => (AppDbContext)ctx.Unsafe.Services.GetService(typeof(AppDbContext));
JsonObject Answer(string status, string message, JsonNode data = null, JsonNode undo = null)
{
    var o = new JsonObject { ["status"] = status, ["message"] = message };
    if (data != null) o["data"] = data;
    if (undo != null) o["undo"] = undo;
    return o;
}
JsonObject Undo(string name, JsonObject args) => new JsonObject { ["name"] = name, ["args"] = args };
int IdOf(JsonNode n) { try { return n?["id"]?.GetValue<int>() ?? 0; } catch { return int.TryParse(n?["id"]?.ToString(), out var v) ? v : 0; } }
string TextOf(JsonNode n) { try { return n?["text"]?.GetValue<string>() ?? ""; } catch { return n?["text"]?.ToString() ?? ""; } }
bool DoneOf(JsonNode n) { try { return n?["done"]?.GetValue<bool>() ?? false; } catch { return false; } }
bool? Flag(JsonNode n, string k) { try { return n?[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null; } catch { return null; } }
JsonObject View(JsonNode t) => new JsonObject { ["id"] = IdOf(t), ["text"] = TextOf(t), ["done"] = DoneOf(t) };
// null = fine, else the reason. The admin's form needs a text; 500 characters are plenty for a todo.
string CheckText(string text) => text.Trim().Length == 0 ? "Text fehlt." : text.Trim().Length > 500 ? "Text ist länger als 500 Zeichen." : null;

Plugin.Operation(new PluginOperationSpec("todo.list", "Todos auflisten: id, Text, erledigt. open: true = nur offene.", """{"open"?: true}""", Writes: false), (ctx, args, ct) =>
{
    var openOnly = Flag(args, "open") ?? false;
    var all = LoadDb(OpDb(ctx)).Where(t => !openOnly || !DoneOf(t)).Select(t => (JsonNode)View(t)).ToArray();
    return Task.FromResult<JsonNode>(Answer("applied", all.Length + " Todos", new JsonArray(all)));
});

Plugin.Operation(new PluginOperationSpec("todo.read", "Ein Todo lesen.", """{"id": 3}""", Writes: false), (ctx, args, ct) =>
{
    var t = LoadDb(OpDb(ctx)).FirstOrDefault(x => IdOf(x) == IdOf(args));
    return Task.FromResult<JsonNode>(t == null ? Answer("failed", "Todo nicht gefunden.") : Answer("applied", TextOf(t), View(t)));
});

Plugin.Operation(new PluginOperationSpec("todo.create", "Ein Todo anlegen (offen). text: reiner Text, höchstens 500 Zeichen.", """{"text": "Fenster putzen"}"""), (ctx, args, ct) =>
{
    var text = args?["text"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    if (CheckText(text) is { } bad) return Task.FromResult<JsonNode>(Answer("failed", bad));
    var db = OpDb(ctx);
    int id;
    lock (TodoGate())
    {
        var todos = LoadDb(db);
        id = todos.Select(IdOf).DefaultIfEmpty(0).Max() + 1;
        todos.Add(new JsonObject { ["id"] = id, ["text"] = text.Trim(), ["done"] = false });
        SaveDb(db, todos);
    }
    ctx.Log("Todo: add (id " + id + ", Plugin-Aktion)");
    return Task.FromResult<JsonNode>(Answer("applied", "Todo " + id + " angelegt.", new JsonObject { ["id"] = id }, Undo("todo.remove", new JsonObject { ["id"] = id })));
});

Plugin.Operation(new PluginOperationSpec("todo.update", "Ein Todo ändern; nicht genannte Felder bleiben. done: true = erledigt.",
    """{"id": 3, "text"?: "…", "done"?: true}"""), (ctx, args, ct) =>
{
    var text = args?["text"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    if (text != null && CheckText(text) is { } bad) return Task.FromResult<JsonNode>(Answer("failed", bad));
    var done = Flag(args, "done");
    var db = OpDb(ctx);
    JsonObject before;
    lock (TodoGate())
    {
        var todos = LoadDb(db);
        var t = todos.FirstOrDefault(x => IdOf(x) == IdOf(args));
        if (t == null) return Task.FromResult<JsonNode>(Answer("failed", "Todo nicht gefunden."));
        before = View(t);
        if (text != null) t["text"] = text.Trim();
        if (done != null) t["done"] = done.Value;
        SaveDb(db, todos);
    }
    return Task.FromResult<JsonNode>(Answer("applied", "Todo " + before["id"] + " geändert.", null, Undo("todo.restore", new JsonObject { ["todo"] = before })));
});

Plugin.Operation(new PluginOperationSpec("todo.delete", "Ein Todo löschen.", """{"id": 3}"""), (ctx, args, ct) =>
{
    var db = OpDb(ctx);
    JsonObject gone; int at;
    lock (TodoGate())
    {
        var todos = LoadDb(db);
        at = todos.ToList().FindIndex(x => IdOf(x) == IdOf(args));
        if (at < 0) return Task.FromResult<JsonNode>(Answer("failed", "Todo nicht gefunden."));
        gone = View(todos[at]);
        todos.RemoveAt(at);
        SaveDb(db, todos);
    }
    return Task.FromResult<JsonNode>(Answer("applied", "Todo " + gone["id"] + " gelöscht.", null, Undo("todo.restore", new JsonObject { ["todo"] = gone, ["position"] = at })));
});

// ---- the undos: only the host runs them (Internal)
Plugin.Operation(new PluginOperationSpec("todo.remove", "Nimmt ein angelegtes Todo wieder heraus (Rückgängig).", Internal: true), (ctx, args, ct) =>
{
    var db = OpDb(ctx);
    lock (TodoGate())
    {
        var todos = LoadDb(db);
        var t = todos.FirstOrDefault(x => IdOf(x) == IdOf(args));
        if (t == null) return Task.FromResult<JsonNode>(Answer("skipped-exists", "Todo ist schon weg."));
        todos.Remove(t);
        SaveDb(db, todos);
    }
    return Task.FromResult<JsonNode>(Answer("applied", "Todo wieder herausgenommen."));
});

Plugin.Operation(new PluginOperationSpec("todo.restore", "Stellt ein Todo aus einer Rückgängig-Aufzeichnung wieder her.", Internal: true), (ctx, args, ct) =>
{
    if (args?["todo"] is not JsonObject saved || IdOf(saved) <= 0) return Task.FromResult<JsonNode>(Answer("failed", "Kein Todo in der Aufzeichnung."));
    var db = OpDb(ctx);
    lock (TodoGate())
    {
        var todos = LoadDb(db);
        var t = todos.FirstOrDefault(x => IdOf(x) == IdOf(saved));
        if (t != null) { t["text"] = TextOf(saved); t["done"] = DoneOf(saved); }
        else
        {
            int pos = todos.Count;
            try { pos = args["position"]?.GetValue<int>() ?? todos.Count; } catch { }
            todos.Insert(Math.Clamp(pos, 0, todos.Count), View(saved));
        }
        SaveDb(db, todos);
    }
    return Task.FromResult<JsonNode>(Answer("applied", "Todo " + IdOf(saved) + " wiederhergestellt."));
});
