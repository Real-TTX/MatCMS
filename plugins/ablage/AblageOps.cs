using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// The store for other programs — the site's AI assistant, the cloud's MCP, the site's own MCP server — as described operations. They act with the BACK
/// OFFICE's rights (the caller's key or the assistant decides who may call them at all) and go through <see cref="AblageActions"/>, the same code as the
/// admin's forms. Folders are structure; FILES are marked personal data: names and contents of a board's papers are often about people, and every answer
/// to the assistant goes to an outside model — so the assistant can lay out folders but never sees files, and an MCP key needs <c>ablage:personal</c>.
/// </summary>
public static class AblageOps
{
    public static readonly PluginOperationSpec FolderList = new("folder.list",
        "Alle Ordner der Ablage als Baum (in Lesereihenfolge): id, parent (0 = oberste Ebene), path, name, description, Zahl der Dateien und die Rechte — " +
        "eigene Einstellung (read_mode/read_roles, write_mode/write_roles; leer = geerbt) und was tatsächlich gilt (read/write). Lesen: public (alle), members " +
        "(angemeldete Mitglieder), roles (Mitglieder mit einer der Rollen), none (nur Backoffice). Schreiben: roles oder none.",
        "{}", Writes: false);
    public static readonly PluginOperationSpec FolderCreate = new("folder.create",
        "Legt einen Ordner an. name (Pflicht), parent (id, 0 = oberste Ebene), description. Rechte optional: read_mode (\"\" = erben, public, members, roles, none), " +
        "read_roles (Rollen mit Komma), write_mode (\"\", roles, none), write_roles. Ein Ordner auf oberster Ebene ohne Rechte ist nur im Backoffice sichtbar.",
        """{"name":"Protokolle","parent":3,"read_mode":"roles","read_roles":"vorstand","write_mode":"roles","write_roles":"vorstand"}""");
    public static readonly PluginOperationSpec FolderUpdate = new("folder.update",
        "Ändert einen Ordner (id): name, description, parent (verschieben; nicht unter sich selbst), read_mode, read_roles, write_mode, write_roles. Nicht genannte Felder bleiben.",
        """{"id":5,"read_mode":"members"}""");
    public static readonly PluginOperationSpec FolderDelete = new("folder.delete",
        "Legt einen Ordner (id) mit allem, was darin ist, in den Papierkorb (Rückgängig holt ihn zurück; endgültig löscht erst der Papierkorb).", """{"id":5}""");
    public static readonly PluginOperationSpec FolderRemove = new("folder.remove", "Entfernt einen eben angelegten, noch leeren Ordner (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec FolderRestore = new("folder.restore", "Stellt einen Ordner wieder her, wie er vor einer Änderung war (Rückgängig).", Internal: true);

    public static readonly PluginOperationSpec FileList = new("file.list",
        "Dateien der Ablage: in einem Ordner (folder), per Suche (q: Name, Titel, Schlagwort, Beschreibung) oder mit einem Schlagwort (tag); ohne Angabe die zuletzt " +
        "geänderten. Je Datei id, folder, path, name, title, tags, size, version, updated. Höchstens limit (Standard 100, max 500).",
        """{"folder":5}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec FileRead = new("file.read",
        "Eine Datei (id) mit allen Angaben und ihren Versionen (Nummer, Datum, wer, Größe, Notiz). Der Inhalt selbst wird nicht geliefert.",
        """{"id":12}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec FileCreate = new("file.create",
        "Legt eine Datei in einem Ordner an: folder (id), name mit Endung (pdf, docx, xlsx, pptx, odt, ods, odp, doc, xls, ppt, jpg, png, webp, gif, txt, csv, md, zip), " +
        "content_base64 (höchstens 10 MB), optional title, tags (Komma), description. Gibt es den Namen im Ordner schon, wird nichts angelegt.",
        """{"folder":5,"name":"Notizen.md","content_base64":"IyBOb3RpemVu","tags":"Vorstand"}""", PersonalData: true);
    public static readonly PluginOperationSpec FileUpdate = new("file.update",
        "Ändert eine Datei (id): name (die Endung bleibt), title, description, tags (Komma, ersetzt die alten), folder (verschieben). Nicht genannte Felder bleiben.",
        """{"id":12,"tags":"Protokoll, 2026"}""", PersonalData: true);
    public static readonly PluginOperationSpec FileDelete = new("file.delete",
        "Legt eine Datei (id) in den Papierkorb (Rückgängig holt sie zurück).", """{"id":12}""", PersonalData: true);
    public static readonly PluginOperationSpec FileRemove = new("file.remove", "Entfernt eine eben angelegte Datei endgültig (Rückgängig).", Internal: true, PersonalData: true);
    public static readonly PluginOperationSpec FileRestore = new("file.restore", "Stellt eine Datei wieder her, wie sie vor einer Änderung war (Rückgängig).", Internal: true, PersonalData: true);

    public static readonly PluginOperationSpec ActivityList = new("activity.list",
        "Das Protokoll der Ablage, neueste zuerst: wann, wer (Name), was (upload, version, rename, move, edit, trash, restore, purge, folder.*), welcher Ordner/welche Datei. " +
        "Optional file oder folder (id) und limit (Standard 100, max 1000).", """{"limit":50}""", Writes: false, PersonalData: true);

    public static readonly PluginOperationSpec TemplateList = new("template.list",
        "Die Vorlagen für neue Dokumente (Markdown-Dateien in Ordnern, die als Vorlagen-Ordner markiert sind): id, name, folder, path.", "{}", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec DocRead = new("doc.read",
        "Der Text eines geschriebenen Dokuments (Datei mit Endung .md, id) als Markdown, mit version (für doc.update als base_version). Optional version für eine ältere Fassung.",
        """{"id":12}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec DocCreate = new("doc.create",
        "Schreibt ein neues Dokument in einen Ordner: folder (id), title (wird auch der Dateiname, „Titel.md“), text (Markdown: # Überschrift, **fett**, *kursiv*, " +
        "- Liste, 1. Liste, - [ ] Aufgabe, > Zitat, [Text](https://…), Tabellen mit |, ---) ODER template (id aus template.list; Platzhalter wie {{datum}} werden " +
        "gefüllt). Gibt es den Namen im Ordner schon, wird nichts angelegt.",
        """{"folder":5,"title":"Protokoll 12.03.2026","template":31}""", PersonalData: true);
    public static readonly PluginOperationSpec DocUpdate = new("doc.update",
        "Speichert einen neuen Text für ein Dokument (id) als nächste Version (die alte bleibt): text (Markdown, der GANZE Text), optional note (Notiz zur Version) und " +
        "base_version (die Version, die gelesen wurde — hat inzwischen jemand anderes gespeichert, wird nichts geschrieben).",
        """{"id":12,"text":"# Protokoll\n\n…","base_version":3,"note":"Beschlüsse ergänzt"}""", PersonalData: true);
    public static readonly PluginOperationSpec DocRevert = new("doc.revert", "Macht eine frühere Version eines Dokuments wieder aktuell (Rückgängig).", Internal: true, PersonalData: true);

    public const long MaxCreateBytes = 10 * 1024 * 1024;

    public static void Register(IPluginBuilder b)
    {
        b.Operation(FolderList, (ctx, _, ct) => FolderListAsync(ctx, ct));
        b.Operation(FolderCreate, (ctx, a, ct) => FolderCreateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FolderUpdate, (ctx, a, ct) => FolderUpdateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FolderDelete, (ctx, a, ct) => FolderDeleteAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FolderRemove, (ctx, a, ct) => FolderRemoveAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FolderRestore, (ctx, a, ct) => FolderRestoreAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileList, (ctx, a, ct) => FileListAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileRead, (ctx, a, ct) => FileReadAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileCreate, (ctx, a, ct) => FileCreateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileUpdate, (ctx, a, ct) => FileUpdateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileDelete, (ctx, a, ct) => FileDeleteAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileRemove, (ctx, a, ct) => FileRemoveAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(FileRestore, (ctx, a, ct) => FileRestoreAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(ActivityList, (ctx, a, ct) => ActivityListAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(TemplateList, (ctx, _, ct) => TemplateListAsync(ctx, ct));
        b.Operation(DocRead, (ctx, a, ct) => DocReadAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(DocCreate, (ctx, a, ct) => DocCreateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(DocUpdate, (ctx, a, ct) => DocUpdateAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
        b.Operation(DocRevert, (ctx, a, ct) => DocRevertAsync(ctx, a as JsonObject ?? new JsonObject(), ct));
    }

    // ---- answers ------------------------------------------------------------------------------------------------------

    private static JsonObject Answer(string status, string message, JsonNode? data = null, string? undo = null, JsonObject? undoArgs = null)
    {
        var o = new JsonObject { ["status"] = status, ["message"] = message };
        if (data is not null) o["data"] = data;
        if (undo is not null) o["undo"] = new JsonObject { ["name"] = undo, ["args"] = undoArgs ?? new JsonObject() };
        return o;
    }

    private static JsonObject Failed(string message) => Answer("failed", message);

    private static string Str(JsonObject a, string key) => a[key] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString().Trim('"'),
        _ => ""
    };

    private static bool Has(JsonObject a, string key) => a.ContainsKey(key) && a[key] is not null;

    private static long Num(JsonObject a, string key) => long.TryParse(Str(a, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string Iso(DateTime? d) => d?.ToString("o", CultureInfo.InvariantCulture) ?? "";

    private static JsonObject RuleJson(AblageRights.Rule r) =>
        new() { ["mode"] = r.Mode, ["roles"] = new JsonArray(r.RoleList.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()), ["inherited_from"] = r.From };

    // ---- folders ------------------------------------------------------------------------------------------------------

    private static async Task<JsonNode?> FolderListAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var list = new JsonArray();
        foreach (var (f, depth) in tree.Flat())
            list.Add(new JsonObject
            {
                ["id"] = f.Id, ["parent"] = f.ParentId, ["depth"] = depth, ["path"] = tree.PathText(f.Id), ["name"] = f.Name, ["description"] = f.Description,
                ["files"] = await store.CountFilesAsync(f.Id, ct),
                ["read_mode"] = f.ReadMode, ["read_roles"] = f.ReadRoles, ["write_mode"] = f.WriteMode, ["write_roles"] = f.WriteRoles,
                ["read"] = RuleJson(AblageRights.Read(tree, f.Id)), ["write"] = RuleJson(AblageRights.Write(tree, f.Id))
            });
        return Answer("applied", $"{list.Count} Ordner", new JsonObject { ["folders"] = list });
    }

    /// <summary>A folder row as the undo carries it — every field the operations may change.</summary>
    private static JsonObject FolderState(Folder f) => new()
    {
        ["id"] = f.Id, ["name"] = f.Name, ["description"] = f.Description, ["parent"] = f.ParentId, ["sort"] = f.Sort,
        ["read_mode"] = f.ReadMode, ["read_roles"] = f.ReadRoles, ["write_mode"] = f.WriteMode, ["write_roles"] = f.WriteRoles, ["trashed"] = f.IsTrashed
    };

    private static AblageActions.Rights RightsOf(JsonObject a, Folder? current) => AblageActions.Rights.Clean(
        Has(a, "read_mode") ? Str(a, "read_mode") : current?.ReadMode, Has(a, "read_roles") ? Str(a, "read_roles") : current?.ReadRoles,
        Has(a, "write_mode") ? Str(a, "write_mode") : current?.WriteMode, Has(a, "write_roles") ? Str(a, "write_roles") : current?.WriteRoles);

    private static async Task<JsonNode?> FolderCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        foreach (var key in new[] { "read_mode", "write_mode" })
            if (Has(a, key) && !(key == "read_mode" ? AblageRights.ReadModes : AblageRights.WriteModes).Contains(Str(a, key)))
                return Failed($"Unbekannter Wert für {key}: '{Str(a, key)}'.");
        var tree = await store.TreeAsync(ct);
        var parent = Num(a, "parent");
        var name = AblageText.Line(Str(a, "name"), 120);
        if (tree.Children(parent).FirstOrDefault(f => !f.IsTrashed && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing)
            return Answer("skipped-exists", $"Den Ordner „{existing.Name}“ gibt es dort schon (id {existing.Id}).", new JsonObject { ["id"] = existing.Id });
        var (id, error) = await AblageActions.CreateFolderAsync(ctx, store, Actor.Op(ctx), parent, name, Str(a, "description"), RightsOf(a, null), ct);
        if (error is not null) return Failed(error);
        return Answer("applied", $"Ordner „{name}“ angelegt (id {id}).", new JsonObject { ["id"] = id }, FolderRemove.Name, new JsonObject { ["id"] = id });
    }

    private static async Task<JsonNode?> FolderUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FolderAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diesen Ordner gibt es nicht.");
        foreach (var key in new[] { "read_mode", "write_mode" })
            if (Has(a, key) && !(key == "read_mode" ? AblageRights.ReadModes : AblageRights.WriteModes).Contains(Str(a, key)))
                return Failed($"Unbekannter Wert für {key}: '{Str(a, key)}'.");
        var before = FolderState(f);
        var error = await AblageActions.UpdateFolderAsync(ctx, store, Actor.Op(ctx), f,
            Has(a, "name") ? Str(a, "name") : f.Name, Has(a, "description") ? Str(a, "description") : f.Description,
            Has(a, "parent") ? Num(a, "parent") : f.ParentId, RightsOf(a, f), ct: ct);
        if (error is not null) return Failed(error);
        return Answer("applied", $"Ordner „{f.Name}“ geändert.", new JsonObject { ["id"] = f.Id }, FolderRestore.Name, before);
    }

    private static async Task<JsonNode?> FolderDeleteAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FolderAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diesen Ordner gibt es nicht.");
        if (f.IsTrashed) return Answer("skipped-exists", $"Der Ordner „{f.Name}“ liegt schon im Papierkorb.");
        var before = FolderState(f);
        await AblageActions.TrashFolderAsync(store, Actor.Op(ctx), f, ct);
        return Answer("applied", $"Ordner „{f.Name}“ liegt im Papierkorb.", new JsonObject { ["id"] = f.Id }, FolderRestore.Name, before);
    }

    private static async Task<JsonNode?> FolderRemoveAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FolderAsync(Num(a, "id"), ct);
        if (f is null) return Answer("skipped-exists", "Der Ordner ist schon weg.");
        var tree = await store.TreeAsync(ct);
        if (tree.Children(f.Id).Any() || await store.Files.CountAsync(DataQuery.Everything.Eq("folder_id", f.Id), ct) > 0)
            return Failed($"Der Ordner „{f.Name}“ ist nicht mehr leer und bleibt.");
        await store.Folders.DeleteAsync(f.Id, ct);
        await AblageActions.LogAsync(store, Actor.Op(ctx), "purge", "folder", f.Id, f.Name, "", ct);
        return Answer("applied", $"Ordner „{f.Name}“ entfernt.");
    }

    private static async Task<JsonNode?> FolderRestoreAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FolderAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diesen Ordner gibt es nicht mehr.");
        var tree = await store.TreeAsync(ct);
        var parent = Num(a, "parent");
        if (parent != 0 && (!tree.Exists(parent) || tree.WouldLoop(f.Id, parent))) parent = f.ParentId;
        var values = new Dictionary<string, object?>
        {
            ["name"] = AblageText.Line(Str(a, "name"), 120) is { Length: > 0 } n ? n : f.Name, ["description"] = AblageText.Para(Str(a, "description"), 1000), ["parent_id"] = parent,
            ["sort"] = Num(a, "sort"), ["read_mode"] = AblageRights.CleanRead(Str(a, "read_mode")), ["read_roles"] = AblageText.JoinTags(AblageRights.CleanRoles(Str(a, "read_roles"))),
            ["write_mode"] = AblageRights.CleanWrite(Str(a, "write_mode")), ["write_roles"] = AblageText.JoinTags(AblageRights.CleanRoles(Str(a, "write_roles"))),
            ["updated"] = DateTime.UtcNow
        };
        if (a["trashed"] is JsonValue t && t.TryGetValue<bool>(out var trashed) && !trashed && f.IsTrashed)
        {
            values["deleted"] = null; values["deleted_by"] = null; values["deleted_name"] = null;
        }
        await store.Folders.UpdateAsync(f.Id, values, ct);
        await AblageActions.LogAsync(store, Actor.Op(ctx), "restore", "folder", f.Id, (string)values["name"]!, "", ct);
        return Answer("applied", $"Ordner „{values["name"]}“ wiederhergestellt.");
    }

    // ---- files --------------------------------------------------------------------------------------------------------

    private static JsonObject FileJson(FolderTree tree, FileItem f) => new()
    {
        ["id"] = f.Id, ["folder"] = f.FolderId, ["path"] = tree.Exists(f.FolderId) ? tree.PathText(f.FolderId) : "", ["name"] = f.Name, ["title"] = f.Title,
        ["tags"] = f.Tags, ["size"] = f.Size, ["version"] = f.Version, ["updated"] = Iso(f.Updated), ["trashed"] = f.IsTrashed
    };

    private static async Task<JsonNode?> FileListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var limit = (int)Math.Clamp(Num(a, "limit") is var l and > 0 ? l : 100, 1, 500);
        var live = tree.All.Where(f => !tree.IsGone(f.Id)).Select(f => f.Id).ToList();
        IReadOnlyList<FileItem> files;
        if (Has(a, "folder"))
        {
            var folder = Num(a, "folder");
            if (!tree.Exists(folder)) return Failed("Diesen Ordner gibt es nicht.");
            files = await store.FilesInAsync(folder, ct);
        }
        else if (Str(a, "tag").Trim().Length > 0) files = await store.TaggedAsync(Str(a, "tag"), live, ct);
        else if (Str(a, "q").Trim().Length > 0) files = await store.SearchAsync(Str(a, "q"), live, limit, ct);
        else files = await store.RecentAsync(live, limit, ct);
        var list = new JsonArray(files.Take(limit).Select(f => (JsonNode)FileJson(tree, f)).ToArray());
        return Answer("applied", $"{list.Count} Datei(en)", new JsonObject { ["files"] = list, ["more"] = files.Count > limit });
    }

    private static async Task<JsonNode?> FileReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht.");
        var tree = await store.TreeAsync(ct);
        var o = FileJson(tree, f);
        o["description"] = f.Description;
        o["type"] = f.Type;
        o["downloads"] = f.Downloads;
        o["created"] = Iso(f.Created);
        o["created_by"] = f.CreatedName;
        o["updated_by"] = f.UpdatedName;
        o["url"] = AblageUrls.Root + "/datei/" + AblageText.I(f.Id);
        o["versions"] = new JsonArray((await store.VersionsOfAsync(f.Id, ct)).Select(v => (JsonNode)new JsonObject
        {
            ["version"] = v.Version, ["created"] = Iso(v.Created), ["by"] = v.CreatedName, ["size"] = v.Size, ["ext"] = v.Ext, ["note"] = v.Note
        }).ToArray());
        return Answer("applied", f.Name, o);
    }

    private static async Task<JsonNode?> FileCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var folder = Num(a, "folder");
        var name = AblageText.CleanName(Str(a, "name"));
        if (name.Length == 0) return Failed("Ein Dateiname mit Endung fehlt.");
        if (await store.FileByNameAsync(folder, name, ct) is { } existing)
            return Answer("skipped-exists", $"„{existing.Name}“ gibt es in diesem Ordner schon (id {existing.Id}).", new JsonObject { ["id"] = existing.Id });
        byte[] bytes;
        try { bytes = Convert.FromBase64String(Str(a, "content_base64").Trim()); }
        catch (FormatException) { return Failed("content_base64 ist kein gültiges Base64."); }
        if (bytes.Length > MaxCreateBytes) return Failed("Die Datei ist größer als 10 MB.");
        var who = Actor.Op(ctx);
        using var stream = new MemoryStream(bytes, writable: false);
        var r = await AblageActions.UploadAsync(ctx, store, who, folder, name, stream, null, "", MaxCreateBytes, ct);
        if (r.Error is not null) return Failed(r.Error);
        var file = r.File!;
        if (Has(a, "title") || Has(a, "tags") || Has(a, "description"))
            await AblageActions.UpdateFileAsync(ctx, store, who, file, file.Name, Str(a, "title"), Str(a, "description"), Str(a, "tags"), file.FolderId, ct);
        return Answer("applied", $"Datei „{file.Name}“ angelegt (id {file.Id}).", new JsonObject { ["id"] = file.Id }, FileRemove.Name, new JsonObject { ["id"] = file.Id });
    }

    private static JsonObject FileState(FileItem f) => new()
    {
        ["id"] = f.Id, ["name"] = f.Name, ["title"] = f.Title, ["description"] = f.Description, ["tags"] = f.Tags, ["folder"] = f.FolderId, ["trashed"] = f.IsTrashed
    };

    private static async Task<JsonNode?> FileUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht.");
        var before = FileState(f);
        var error = await AblageActions.UpdateFileAsync(ctx, store, Actor.Op(ctx), f,
            Has(a, "name") ? Str(a, "name") : f.Name, Has(a, "title") ? Str(a, "title") : f.Title, Has(a, "description") ? Str(a, "description") : f.Description,
            Has(a, "tags") ? Str(a, "tags") : f.Tags, Has(a, "folder") ? Num(a, "folder") : f.FolderId, ct);
        if (error is not null) return Failed(error);
        return Answer("applied", $"Datei „{f.Name}“ geändert.", new JsonObject { ["id"] = f.Id }, FileRestore.Name, before);
    }

    private static async Task<JsonNode?> FileDeleteAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht.");
        if (f.IsTrashed) return Answer("skipped-exists", $"„{f.Name}“ liegt schon im Papierkorb.");
        var before = FileState(f);
        await AblageActions.TrashFileAsync(store, Actor.Op(ctx), f, ct);
        return Answer("applied", $"„{f.Name}“ liegt im Papierkorb.", new JsonObject { ["id"] = f.Id }, FileRestore.Name, before);
    }

    private static async Task<JsonNode?> FileRemoveAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Answer("skipped-exists", "Die Datei ist schon weg.");
        await AblageActions.PurgeFileAsync(ctx, store, Actor.Op(ctx), f, ct);
        return Answer("applied", $"„{f.Name}“ entfernt.");
    }

    private static async Task<JsonNode?> FileRestoreAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht mehr.");
        var tree = await store.TreeAsync(ct);
        var folder = Num(a, "folder");
        if (!tree.Exists(folder)) folder = f.FolderId;
        var name = AblageText.CleanName(Str(a, "name"));
        var values = new Dictionary<string, object?>
        {
            ["name"] = name.Length > 0 ? name : f.Name, ["title"] = AblageText.Line(Str(a, "title"), 200), ["description"] = AblageText.Para(Str(a, "description"), 2000),
            ["tags"] = AblageText.JoinTags(AblageText.SplitTags(Str(a, "tags"))), ["folder_id"] = folder, ["updated"] = DateTime.UtcNow
        };
        if (a["trashed"] is JsonValue t && t.TryGetValue<bool>(out var trashed) && !trashed && f.IsTrashed)
        {
            values["deleted"] = null; values["deleted_by"] = null; values["deleted_name"] = null;
        }
        await store.Files.UpdateAsync(f.Id, values, ct);
        await AblageActions.LogAsync(store, Actor.Op(ctx), "restore", "file", f.Id, (string)values["name"]!, "", ct);
        return Answer("applied", $"„{values["name"]}“ wiederhergestellt.");
    }

    // ---- log ----------------------------------------------------------------------------------------------------------

    private static async Task<JsonNode?> ActivityListAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var limit = (int)Math.Clamp(Num(a, "limit") is var l and > 0 ? l : 100, 1, 1000);
        var lines = Has(a, "file") ? await store.ActivityAsync("file", Num(a, "file"), limit, ct)
            : Has(a, "folder") ? await store.ActivityAsync("folder", Num(a, "folder"), limit, ct)
            : await store.ActivityAsync(null, 0, limit, ct);
        var list = new JsonArray(lines.Select(x => (JsonNode)new JsonObject
        {
            ["at"] = Iso(x.At), ["by"] = x.ByName, ["action"] = x.Action, ["kind"] = x.Kind, ["id"] = x.ItemId, ["item"] = x.ItemName, ["detail"] = x.Detail
        }).ToArray());
        return Answer("applied", $"{list.Count} Einträge", new JsonObject { ["activity"] = list });
    }

    // ---- written documents --------------------------------------------------------------------------------------------

    private static async Task<JsonNode?> TemplateListAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var list = (await AblageDocs.TemplatesAsync(store, tree, Viewer.Backoffice, ct))
            .Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["name"] = AblagePrint.StripExt(t.Shown), ["folder"] = t.FolderId, ["path"] = tree.PathText(t.FolderId) }).ToArray();
        return Answer("applied", $"{list.Length} Vorlage(n)", new JsonObject { ["templates"] = new JsonArray(list) });
    }

    private static async Task<JsonNode?> DocReadAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht.");
        if (!AblageDocs.IsDoc(f)) return Failed($"„{f.Name}“ ist kein geschriebenes Dokument (.md) — der Inhalt anderer Dateien wird nicht gelesen.");
        var version = Num(a, "version");
        var text = await AblageDocs.ReadTextAsync(ctx, store, f, version, ct);
        if (text is null) return Failed("Diese Version gibt es nicht.");
        return Answer("applied", f.Name, new JsonObject
        {
            ["id"] = f.Id, ["name"] = f.Name, ["title"] = f.Title, ["folder"] = f.FolderId, ["version"] = version > 0 ? version : f.Version,
            ["current_version"] = f.Version, ["updated"] = Iso(f.Updated), ["updated_by"] = f.UpdatedName, ["text"] = text
        });
    }

    private static async Task<JsonNode?> DocCreateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var tree = await store.TreeAsync(ct);
        var folder = Num(a, "folder");
        if (!tree.Exists(folder) || tree.IsGone(folder)) return Failed("Diesen Ordner gibt es nicht.");
        var title = AblageText.Line(Str(a, "title"), 120);
        if (title.Length == 0) return Failed("title fehlt.");
        var name = AblageDocs.NameFor(ctx, title);
        if (await store.FileByNameAsync(folder, name, ct) is { } existing)
            return Answer("skipped-exists", $"„{existing.Name}“ gibt es in diesem Ordner schon (id {existing.Id}).", new JsonObject { ["id"] = existing.Id });
        var who = Actor.Op(ctx);
        (FileItem? Doc, string? Error) r = Str(a, "template").Trim().Length > 0
            ? await AblagePublic.NewDocAsync(ctx, store, tree, Viewer.Backoffice, who, folder, title, Str(a, "template"), ct)
            : await AblageDocs.CreateAsync(ctx, store, who, folder, title, Str(a, "text"), ct);
        if (r.Error is not null || r.Doc is null) return Failed(r.Error ?? "Das Dokument konnte nicht angelegt werden.");
        return Answer("applied", $"Dokument „{r.Doc.Name}“ angelegt (id {r.Doc.Id}).", new JsonObject { ["id"] = r.Doc.Id, ["version"] = r.Doc.Version },
            FileRemove.Name, new JsonObject { ["id"] = r.Doc.Id });
    }

    private static async Task<JsonNode?> DocUpdateAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht.");
        if (f.IsTrashed) return Failed($"„{f.Name}“ liegt im Papierkorb.");
        if (!Has(a, "text")) return Failed("text fehlt (der ganze neue Text).");
        var before = f.Version;
        var r = await AblageDocs.SaveAsync(ctx, store, Actor.Op(ctx), f, Str(a, "text"), Num(a, "base_version"), Str(a, "note"), ct);
        if (r.Error is not null) return Failed(r.Error);
        if (!r.Changed) return Answer("skipped-exists", $"Der Text von „{f.Name}“ ist unverändert.", new JsonObject { ["id"] = f.Id, ["version"] = f.Version });
        return Answer("applied", $"„{f.Name}“ gespeichert (Version {r.File!.Version}).", new JsonObject { ["id"] = f.Id, ["version"] = r.File.Version },
            DocRevert.Name, new JsonObject { ["id"] = f.Id, ["version"] = before });
    }

    private static async Task<JsonNode?> DocRevertAsync(IPluginContext ctx, JsonObject a, CancellationToken ct)
    {
        var store = new AblageStore(ctx.Data);
        var f = await store.FileAsync(Num(a, "id"), ct);
        if (f is null) return Failed("Diese Datei gibt es nicht mehr.");
        if (f.IsTrashed) return Failed($"„{f.Name}“ liegt im Papierkorb – erst zurückholen.");
        var error = await AblageActions.RestoreVersionAsync(ctx, store, Actor.Op(ctx), f, Num(a, "version"), ct);
        return error is null ? Answer("applied", $"Version {Num(a, "version")} von „{f.Name}“ ist wieder aktuell.") : Failed(error);
    }
}
