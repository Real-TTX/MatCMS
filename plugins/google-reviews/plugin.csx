using System.Text;
using System.Net.Http;
using System.Text.Json.Nodes;

// Google Bewertungen — a block with Google reviews in one of three modes: "manual" (typed in on the admin page, no key), "embed"
// (Google's Maps Embed iframe, free key) or "api" (Places API details, key with billing, cached in SiteSettings).
//
// Languages: every text is German and English (GrRows). The back office follows the admin's language, the block the page's; what an
// editor typed (heading, the manual reviews) is shown as typed. The Places API and the embed are asked in the page's language too.

string Enc(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");
const string CfgKey = "plugin.googlereviews.cfg";
const string ManualKey = "plugin.googlereviews.manual";
const string CachePrefix = "plugin.googlereviews.cache.";
const int RetryMinutes = 15;   // after a failed Places API call: ask again at most this often (each try costs the visitor up to 6 s)

// Key, German, English.
(string Key, string De, string En)[] GrRows =
{
    ("gr.nav", "Google Bewertungen", "Google reviews"),
    ("gr.block.name", "Google Bewertungen", "Google reviews"),
    ("gr.block.desc", "Zeigt Google-Rezensionen als Karten (manuell / Embed / Places-API).", "Shows Google reviews as cards (manual / embed / Places API)."),
    ("gr.f.heading", "Überschrift", "Heading"),
    ("gr.f.headingHelp", "Leer lassen = keine Überschrift anzeigen.", "Leave empty = no heading."),
    ("gr.f.headingFont", "Überschrift-Schriftart", "Heading font"),
    ("gr.f.headingFontHelp", "Schriftart nur für die Überschrift.", "Font for the heading only."),
    ("gr.o.fontDefault", "Standard (Template)", "Default (template)"),

    ("gr.stars", "{0} von 5 Sternen", "{0} out of 5 stars"),
    ("gr.empty", "Noch keine Bewertungen.", "No reviews yet."),
    ("gr.attr", "Bewertungen von Google", "Reviews from Google"),
    ("gr.failed", "Google-Bewertungen konnten nicht geladen werden.", "Google reviews could not be loaded."),
    ("gr.embedTitle", "Google Maps mit Bewertungen", "Google Maps with reviews"),
    // Shown only to a signed-in administrator; a visitor sees nothing of a block that is not set up.
    ("gr.hint.manual", "Google-Bewertungen: Bitte unter Plugins → Google Bewertungen Bewertungen eintragen.", "Google reviews: please enter reviews under Plugins → Google reviews."),
    ("gr.hint.embed", "Google-Bewertungen: Bitte unter Plugins → Google Bewertungen Place-ID und Embed-Key hinterlegen.", "Google reviews: please enter a Place ID and an embed key under Plugins → Google reviews."),
    ("gr.hint.api", "Google-Bewertungen: Bitte unter Plugins → Google Bewertungen Place-ID und API-Key hinterlegen.", "Google reviews: please enter a Place ID and an API key under Plugins → Google reviews."),

    ("gr.a.sub", "Modus wählen und Bewertungen bereitstellen – danach den Block „Google Bewertungen“ auf einer Seite einsetzen.", "Choose a mode and provide the reviews – then place the block “Google reviews” on a page."),
    ("gr.a.cfg", "Konfiguration", "Configuration"),
    ("gr.a.mode", "Modus", "Mode"),
    ("gr.a.mode.manual", "Manuell (ohne Key)", "Manual (no key)"),
    ("gr.a.mode.embed", "Google-Embed (kostenloser Key)", "Google embed (free key)"),
    ("gr.a.mode.api", "Places-API (Key + Billing)", "Places API (key + billing)"),
    ("gr.a.modeHelp", "Manuell = ohne Key (Bewertungen unten pflegen). Embed = kostenloser Maps-Embed-Key. Places-API = Key mit Billing (eigene Karten, live).",
        "Manual = no key (maintain the reviews below). Embed = free Maps Embed key. Places API = key with billing (own cards, live)."),
    ("gr.a.finder", "Place-ID Finder öffnen", "Open the Place ID finder"),
    ("gr.a.finderHelp", "Für Embed/Places-API: Ort suchen, die ChIJ…-ID kopieren.", "For embed/Places API: search the place, copy the ChIJ… ID."),
    ("gr.a.placeId", "Place-ID", "Place ID"),
    ("gr.a.placeIdNote", "(Embed + Places-API)", "(embed + Places API)"),
    ("gr.a.embedKey", "Embed-Key", "Embed key"),
    ("gr.a.embedKeyNote", "(Modus Google-Embed, kostenlos)", "(mode Google embed, free)"),
    ("gr.a.embedKeyHelp", "Maps Embed API – kostenlos, ohne Billing.", "Maps Embed API – free, no billing."),
    ("gr.a.apiKey", "API-Key", "API key"),
    ("gr.a.apiKeyNote", "(Modus Places-API)", "(mode Places API)"),
    ("gr.a.apiKeyHelp", "Places API mit aktiviertem Billing.", "Places API with billing enabled."),
    ("gr.a.max", "Max. Bewertungen", "Max. reviews"),
    ("gr.a.min", "Min. Sterne", "Min. stars"),
    ("gr.a.cache", "Cache (Std.)", "Cache (hours)"),
    ("gr.a.save", "Speichern", "Save"),
    ("gr.a.manualTitle", "Bewertungen (manueller Modus)", "Reviews (manual mode)"),
    ("gr.a.name", "Name", "Name"),
    ("gr.a.stars", "Sterne", "Stars"),
    ("gr.a.date", "Datum (optional)", "Date (optional)"),
    ("gr.a.datePh", "Juli 2026", "July 2026"),
    ("gr.a.text", "Text", "Text"),
    ("gr.a.add", "Bewertung hinzufügen", "Add review"),
    ("gr.a.delete", "Löschen", "Delete"),
    ("gr.a.deleteConfirm", "Bewertung wirklich löschen?", "Really delete this review?"),
    ("gr.a.none", "Noch keine manuellen Bewertungen.", "No manual reviews yet."),
};
var GrDe = GrRows.ToDictionary(r => r.Key, r => r.De);
var GrEn = GrRows.ToDictionary(r => r.Key, r => r.En);
// Registered with the host: it translates the menu label and the block's name and fields (all keys of these tables).
Plugin.Strings("de", GrDe);
Plugin.Strings("en", GrEn);
// The request's language: the admin's choice in the back office, the page's language on the site. German or English.
string Lang() => System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("de") ? "de" : "en";
string T(string key, params object[] args)
{
    var v = (Lang() == "en" ? GrEn : GrDe).TryGetValue(key, out var x) ? x : GrDe.TryGetValue(key, out var d) ? d : key;
    return args.Length > 0 ? string.Format(v, args) : v;
}

// The saved configuration (admin page), read once per request; a key it lacks falls back to the plugin's key/value config.
JsonObject LoadCfg(AppDbContext db)
{
    try
    {
        var row = db?.SiteSettings.FirstOrDefault(x => x.Key == CfgKey);
        if (row != null && !string.IsNullOrWhiteSpace(row.Value) && JsonNode.Parse(row.Value) is JsonObject o) return o;
    } catch {}
    return new JsonObject();
}
string CfgOf(JsonObject cfg, string key)
{
    try { var v = cfg?[key]?.GetValue<string>(); if (!string.IsNullOrWhiteSpace(v)) return v; } catch {}
    return Config(key) ?? "";
}
string CacheKey(string pid, string lang) {
    var s = new string((pid ?? "").Where(c => (c>='a'&&c<='z')||(c>='A'&&c<='Z')||(c>='0'&&c<='9')).ToArray());
    if (s.Length > 40) s = s.Substring(0, 40);
    // German keeps the key it always had; English answers are cached beside it.
    return CachePrefix + s + (lang == "en" ? ".en" : "");
}
string Stars(int r) {
    r = r < 0 ? 0 : (r > 5 ? 5 : r);
    var sb = new StringBuilder("<span class='matg-stars' role='img' aria-label='" + Enc(T("gr.stars", r)) + "'>");
    for (int i = 1; i <= 5; i++) sb.Append(i <= r ? "<span class='on'>★</span>" : "<span class='off'>☆</span>");
    sb.Append("</span>");
    return sb.ToString();
}
string Card(string who, string when, int rating, string txt, string photo) {
    var sb = new StringBuilder("<div class='matg-card'><div class='matg-top'>");
    if (!string.IsNullOrWhiteSpace(photo)) sb.Append("<img class='matg-av' src='").Append(Enc(photo)).Append("' alt='' referrerpolicy='no-referrer'>");
    sb.Append("<div><div class='matg-who'>").Append(Enc(who)).Append("</div><div class='matg-when'>").Append(Enc(when)).Append("</div></div></div>");
    sb.Append(Stars(rating));
    if (!string.IsNullOrWhiteSpace(txt)) sb.Append("<p class='matg-text'>").Append(Enc(txt).Replace("\n", "<br>")).Append("</p>");
    sb.Append("</div>");
    return sb.ToString();
}
string HeadStyle(string font) {
    if (string.IsNullOrWhiteSpace(font)) return "";
    var ok = new string(font.Where(c => char.IsLetterOrDigit(c) || c==' ' || c==',' || c=='-' || c=='\'' || c=='.').ToArray());
    return ok.Length == 0 ? "" : " style=\"font-family:" + ok + "\"";
}
string Wrap(string heading, string headingFont, double overall, int total, string cards, bool hasCards) {
    var sb = new StringBuilder("<div class='matg'><div class='matg-head'>");
    if (!string.IsNullOrWhiteSpace(heading)) sb.Append("<h2").Append(HeadStyle(headingFont)).Append(">").Append(Enc(heading)).Append("</h2>");
    if (overall > 0)
    {
        var avg = overall.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        if (Lang() == "de") avg = avg.Replace(".", ",");
        sb.Append("<div class='matg-overall'>").Append(Stars((int)Math.Round(overall, MidpointRounding.AwayFromZero)))
          .Append("<b>").Append(avg).Append("</b>").Append(total > 0 ? "<span>(" + total + ")</span>" : "").Append("</div>");
    }
    sb.Append("</div><div class='matg-list'>").Append(cards).Append("</div>");
    if (!hasCards) sb.Append("<div class='matg-empty'>").Append(Enc(T("gr.empty"))).Append("</div>");
    sb.Append("<div class='matg-attr'>").Append(Enc(T("gr.attr"))).Append("</div></div>");
    return sb.ToString();
}
// A note for an administrator looking at the page; a visitor gets nothing instead of instructions meant for the back office.
string Note(PluginRequest req, string key) => req.IsAdmin ? "<div class='matg'><div class='matg-empty'>" + Enc(T(key)) + "</div></div>" : "";

AddHeadHtml("<style>" +
  ".matg{max-width:var(--max,1140px);margin:0 auto;padding:0 24px;}" +
  ".matg-head{display:flex;align-items:center;gap:14px;flex-wrap:wrap;margin:0 0 20px;}" +
  ".matg-head h2{margin:0;}" +
  ".matg-overall{display:flex;align-items:center;gap:8px;font-size:15px;color:#4a4137;}" +
  ".matg-overall b{font-size:22px;color:#1a1512;}" +
  ".matg-list{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(280px,100%),1fr));gap:20px;}" +
  ".matg-card{background:#fff;border:1px solid #e7ded0;border-radius:12px;padding:18px 18px 16px;box-shadow:0 2px 10px rgba(20,16,14,.05);}" +
  ".matg-top{display:flex;align-items:center;gap:12px;margin-bottom:8px;}" +
  ".matg-av{width:40px;height:40px;border-radius:50%;object-fit:cover;background:#eee;flex:none;}" +
  ".matg-who{font-weight:700;font-size:14px;color:#1a1512;}" +
  ".matg-when{font-size:12px;color:#8a7f72;}" +
  ".matg-stars{font-size:15px;letter-spacing:1px;white-space:nowrap;}.matg-stars .on{color:#e7b41c;}.matg-stars .off{color:#dcd2c2;}" +
  ".matg-text{margin:8px 0 0;font-size:14px;line-height:1.6;color:#3a342e;overflow-wrap:anywhere;}" +
  ".matg-attr{margin:18px 0 0;font-size:12px;color:#8a7f72;}" +
  ".matg-embed{border:0;width:100%;height:480px;border-radius:12px;}" +
  ".matg-empty{color:#8a7f72;font-style:italic;padding:16px 0;}" +
  "</style>");

// Admin page: mode, keys, limits — and the reviews of the manual mode. Every write takes GrGate(), like the operations below.
AddAdminMenu("gr.nav", "/admin/plugin/google-reviews", "ti-brand-google");
AddAdminPage("google-reviews", req =>
{
    var db = req.Service<AppDbContext>();
    if (req.IsPost)
    {
        // The host answers a POST with a redirect back to this page.
        var action = req.Action;
        if (action == "cfg")
        {
            var wanted = (req.F("mode") ?? "").Trim();
            string Num(string k) { var v = (req.F(k) ?? "").Trim(); return int.TryParse(v, out var n) && n >= 0 ? n.ToString() : ""; }
            var cfg = new JsonObject {
                ["mode"] = wanted is "embed" or "api" ? wanted : "manual",
                ["placeId"] = (req.F("placeId") ?? "").Trim(),
                ["apiKey"] = (req.F("apiKey") ?? "").Trim(),
                ["embedKey"] = (req.F("embedKey") ?? "").Trim(),
                ["maxReviews"] = Num("maxReviews"),
                ["minRating"] = Num("minRating"),
                ["refreshHours"] = Num("refreshHours")
            };
            var row = db.SiteSettings.FirstOrDefault(x => x.Key == CfgKey);
            if (row == null) db.SiteSettings.Add(new SiteSetting { Key = CfgKey, Value = cfg.ToJsonString() });
            else row.Value = cfg.ToJsonString();
            // Drop only the API response cache (keep config + manual reviews).
            foreach (var s in db.SiteSettings.Where(x => x.Key.StartsWith(CachePrefix)).ToList()) db.SiteSettings.Remove(s);
            db.SaveChanges();
            req.Log("Google Bewertungen: Konfiguration gespeichert.");
        }
        else if (action == "addrev")
        {
            var name = (req.F("name") ?? "").Trim();
            var text = (req.F("text") ?? "").Trim().Replace("\r\n", "\n");
            var date = (req.F("date") ?? "").Trim();
            int rr = int.TryParse(req.F("rating"), out var x) ? Math.Clamp(x, 1, 5) : 5;
            // The rules of review.create: a name, nothing too long.
            if (GrCheck(name, text, rr, date) == null)
                lock (GrGate())
                {
                    var arr = GrLoad(db);
                    long max = 0;
                    foreach (var n in arr) max = Math.Max(max, GrId(n));
                    arr.Add(new JsonObject { ["id"] = Math.Max(max + 1, DateTime.UtcNow.Ticks), ["name"] = name, ["rating"] = rr, ["text"] = text, ["date"] = date });
                    GrSave(db, arr);
                }
        }
        else if (action == "delrev")
        {
            var rid = req.F("rid");
            lock (GrGate())
            {
                var arr = GrLoad(db);
                for (int i = arr.Count - 1; i >= 0; i--)
                    if ((arr[i]?["id"]?.ToString() ?? "") == rid) arr.RemoveAt(i);
                GrSave(db, arr);
            }
        }
        return "";
    }

    var cfgNow = LoadCfg(db);
    string V(string k) => Enc(CfgOf(cfgNow, k));
    var mode = CfgOf(cfgNow, "mode"); if (string.IsNullOrWhiteSpace(mode)) mode = "manual";
    string Opt(string m) => "<option value='" + m + "'" + (mode == m ? " selected" : "") + ">" + Enc(T("gr.a.mode." + m)) + "</option>";
    string Field(string name, string label, string note, string value, string ph, string help = "", string extra = "") =>
        "<div class='form-field'><label for='gr-" + name + "'>" + Enc(label) + (note.Length > 0 ? " <span class='muted'>" + Enc(note) + "</span>" : "") + "</label>" +
        "<input id='gr-" + name + "' name='" + name + "' value='" + value + "' placeholder='" + Enc(ph) + "'" + extra + ">" +
        (help.Length > 0 ? "<div class='help'>" + Enc(help) + "</div>" : "") + "</div>";
    var cfgInner =
        "<div class='form-field'><label for='gr-mode'>" + Enc(T("gr.a.mode")) + "</label><select id='gr-mode' name='mode'>" + Opt("manual") + Opt("embed") + Opt("api") + "</select>" +
        "<div class='help'>" + Enc(T("gr.a.modeHelp")) + "</div></div>"
        + "<p><a class='btn btn-ghost' href='https://developers.google.com/maps/documentation/places/web-service/place-id' target='_blank' rel='noopener'><i class='ti ti-search' aria-hidden='true'></i> " + Enc(T("gr.a.finder")) + "</a> "
        + "<span class='muted'>" + Enc(T("gr.a.finderHelp")) + "</span></p>"
        + Field("placeId", T("gr.a.placeId"), T("gr.a.placeIdNote"), V("placeId"), "ChIJ…")
        + Field("embedKey", T("gr.a.embedKey"), T("gr.a.embedKeyNote"), V("embedKey"), "AIza…", T("gr.a.embedKeyHelp"), " autocomplete='off' spellcheck='false'")
        + Field("apiKey", T("gr.a.apiKey"), T("gr.a.apiKeyNote"), V("apiKey"), "AIza…", T("gr.a.apiKeyHelp"), " autocomplete='off' spellcheck='false'")
        + "<div class='form-grid'>"
        + Field("maxReviews", T("gr.a.max"), "", V("maxReviews"), "6", "", " type='number' min='1'")
        + Field("minRating", T("gr.a.min"), "", V("minRating"), "0", "", " type='number' min='0' max='5'")
        + Field("refreshHours", T("gr.a.cache"), "", V("refreshHours"), "12", "", " type='number' min='1'")
        + "</div>"
        + "<button type='submit' class='btn'>" + Enc(T("gr.a.save")) + "</button>";

    var addInner =
        "<div class='form-grid'>"
        + "<div class='form-field'><label for='gr-name'>" + Enc(T("gr.a.name")) + "</label><input id='gr-name' name='name' maxlength='80' required></div>"
        + "<div class='form-field'><label for='gr-rating'>" + Enc(T("gr.a.stars")) + "</label><select id='gr-rating' name='rating'>"
        + string.Concat(Enumerable.Range(1, 5).Reverse().Select(i => "<option value='" + i + "'>" + i + "</option>")) + "</select></div>"
        + "<div class='form-field'><label for='gr-date'>" + Enc(T("gr.a.date")) + "</label><input id='gr-date' name='date' maxlength='40' placeholder='" + Enc(T("gr.a.datePh")) + "'></div>"
        + "</div>"
        + "<div class='form-field'><label for='gr-text'>" + Enc(T("gr.a.text")) + "</label><textarea id='gr-text' name='text' rows='3' maxlength='3000'></textarea></div>"
        + "<button type='submit' class='btn'>" + Enc(T("gr.a.add")) + "</button>";

    var manualArr = GrLoad(db);
    var list = new StringBuilder();
    foreach (var n in manualArr) {
        if (n is not JsonObject o) continue;
        list.Append("<tr><td style='white-space:nowrap'>").Append(Stars(GrRating(o))).Append("</td><td><strong>").Append(Enc(GrS(o, "name"))).Append("</strong>");
        if (GrS(o, "date").Length > 0) list.Append("<div class='muted'>").Append(Enc(GrS(o, "date"))).Append("</div>");
        list.Append("</td><td>").Append(Enc(GrS(o, "text")).Replace("\n", "<br>")).Append("</td><td>");
        list.Append(req.Ui.ActionButton(T("gr.a.delete"), new Dictionary<string, string> { ["action"] = "delrev", ["rid"] = o["id"]?.ToString() ?? "" }, "btn-danger", T("gr.a.deleteConfirm")));
        list.Append("</td></tr>");
    }
    if (list.Length == 0) list.Append("<tr><td colspan='4' class='muted'>").Append(Enc(T("gr.a.none"))).Append("</td></tr>");

    var sb = new StringBuilder();
    sb.Append(req.Ui.PageHead(T("gr.a.sub")));
    sb.Append(req.Ui.Card(req.Ui.Form(cfgInner, new Dictionary<string, string> { ["action"] = "cfg" }), T("gr.a.cfg")));
    sb.Append(req.Ui.Card(req.Ui.Form(addInner, new Dictionary<string, string> { ["action"] = "addrev" }) +
        "<table class='data'><thead><tr><th>" + Enc(T("gr.a.stars")) + "</th><th>" + Enc(T("gr.a.name")) + "</th><th>" + Enc(T("gr.a.text")) + "</th><th></th></tr></thead><tbody>" + list + "</tbody></table>",
        T("gr.a.manualTitle")));
    return sb.ToString();
});

// Labels, help texts and option labels are keys of GrRows (the editor shows them in the admin's language). Values never change.
var blockFields = new JsonArray {
    new JsonObject { ["id"] = "heading", ["label"] = "gr.f.heading", ["type"] = "text", ["help"] = "gr.f.headingHelp" },
    new JsonObject { ["id"] = "headingFont", ["label"] = "gr.f.headingFont", ["type"] = "select", ["help"] = "gr.f.headingFontHelp",
        ["options"] = new JsonArray {
            new JsonObject { ["value"] = "", ["label"] = "gr.o.fontDefault" },
            new JsonObject { ["value"] = "'Roboto Slab', serif", ["label"] = "Roboto Slab (Serif)" },
            new JsonObject { ["value"] = "'Manrope', sans-serif", ["label"] = "Manrope (Sans-Serif)" },
            new JsonObject { ["value"] = "Georgia, serif", ["label"] = "Georgia (Serif)" },
            new JsonObject { ["value"] = "Arial, Helvetica, sans-serif", ["label"] = "Arial (Sans-Serif)" },
            new JsonObject { ["value"] = "'Courier New', monospace", ["label"] = "Monospace" }
        } }
}.ToJsonString();

AddBlock("googlereviews", "gr.block.name", "gr.block.desc", req =>
{
    try
    {
        // No default heading: empty = the heading is simply not shown (per-block "heading" field).
        string heading = "";
        string headingFont = "";
        try {
            var d = JsonNode.Parse(req.Data) as JsonObject;
            if (d != null) {
                if (d["heading"] != null) { var h = d["heading"].GetValue<string>(); if (!string.IsNullOrWhiteSpace(h)) heading = h; }
                if (d["headingFont"] != null) { var hf = d["headingFont"].GetValue<string>(); if (!string.IsNullOrWhiteSpace(hf)) headingFont = hf; }
            }
        } catch {}

        var db = req.Service<AppDbContext>();
        var cfg = LoadCfg(db);
        var lang = Lang();
        var mode = CfgOf(cfg, "mode").Trim().ToLowerInvariant();
        var placeId = CfgOf(cfg, "placeId").Trim();
        int maxReviews = int.TryParse(CfgOf(cfg, "maxReviews"), out var mrv) && mrv > 0 ? mrv : 6;
        int minRating = int.TryParse(CfgOf(cfg, "minRating"), out var mnr) ? mnr : 0;
        int refreshHours = int.TryParse(CfgOf(cfg, "refreshHours"), out var rfh) && rfh > 0 ? rfh : 12;
        if (mode.Length == 0) mode = CfgOf(cfg, "apiKey").Trim().Length > 0 ? "api" : "manual";

        // ---- Manual mode: reviews entered in the admin page ----
        if (mode == "manual")
        {
            var arr = GrLoad(db);
            double sum = 0; int cnt = 0, shown = 0;
            var cards = new StringBuilder();
            foreach (var n in arr) {
                if (n is not JsonObject o) continue;
                int rr = GrRating(o);
                sum += rr; cnt++;
                if (rr < minRating) continue;
                if (shown >= maxReviews) continue;
                shown++;
                cards.Append(Card(GrS(o, "name"), GrS(o, "date"), rr, GrS(o, "text"), ""));
            }
            if (cnt == 0) return Note(req, "gr.hint.manual");
            return Wrap(heading, headingFont, sum / cnt, cnt, cards.ToString(), shown > 0);
        }

        // ---- Embed mode: Google Maps Embed API iframe (free key, no billing) ----
        if (mode == "embed")
        {
            var ek = CfgOf(cfg, "embedKey").Trim();
            if (placeId.Length == 0 || ek.Length == 0) return Note(req, "gr.hint.embed");
            var src = "https://www.google.com/maps/embed/v1/place?key=" + Uri.EscapeDataString(ek) + "&q=place_id:" + Uri.EscapeDataString(placeId) + "&language=" + lang;
            var sb2 = new StringBuilder("<div class='matg'>");
            if (!string.IsNullOrWhiteSpace(heading)) sb2.Append("<div class='matg-head'><h2").Append(HeadStyle(headingFont)).Append(">").Append(Enc(heading)).Append("</h2></div>");
            sb2.Append("<iframe class='matg-embed' loading='lazy' referrerpolicy='no-referrer-when-downgrade' title='").Append(Enc(T("gr.embedTitle"))).Append("' src='").Append(Enc(src)).Append("'></iframe>");
            sb2.Append("<div class='matg-attr'>").Append(Enc(T("gr.attr"))).Append("</div></div>");
            return sb2.ToString();
        }

        // ---- Places-API mode: fetch + cache + custom cards ----
        var apiKey = CfgOf(cfg, "apiKey").Trim();
        if (placeId.Length == 0 || apiKey.Length == 0) return Note(req, "gr.hint.api");

        var ckey = CacheKey(placeId, lang);
        var row = db.SiteSettings.FirstOrDefault(x => x.Key == ckey);
        JsonObject cache = null, data = null;
        DateTime at = DateTime.MinValue, tried = DateTime.MinValue;
        if (row != null && !string.IsNullOrWhiteSpace(row.Value)) {
            try {
                cache = JsonNode.Parse(row.Value) as JsonObject;
                if (cache != null) {
                    DateTime.TryParse(GrS(cache, "at"), null, System.Globalization.DateTimeStyles.RoundtripKind, out at);
                    DateTime.TryParse(GrS(cache, "tried"), null, System.Globalization.DateTimeStyles.RoundtripKind, out tried);
                    var b = GrS(cache, "body");
                    if (!string.IsNullOrWhiteSpace(b)) data = (JsonNode.Parse(b) as JsonObject)?["result"] as JsonObject;
                }
            } catch {}
        }
        // Stale: ask Google again — but after a failed try not before RetryMinutes, or every page view would wait for the timeout.
        bool stale = data == null || (DateTime.UtcNow - at).TotalHours >= refreshHours;
        if (stale && (DateTime.UtcNow - tried).TotalMinutes >= RetryMinutes) {
            string failure = null;
            try {
                var http = req.Service<IHttpClientFactory>().CreateClient();
                http.Timeout = TimeSpan.FromSeconds(6);
                var url = "https://maps.googleapis.com/maps/api/place/details/json?place_id=" + Uri.EscapeDataString(placeId)
                        + "&fields=rating,user_ratings_total,reviews&language=" + lang + "&reviews_sort=newest&key=" + Uri.EscapeDataString(apiKey);
                var body = http.GetStringAsync(url).GetAwaiter().GetResult();
                var parsed = JsonNode.Parse(body) as JsonObject;
                var status = parsed?["status"]?.GetValue<string>() ?? "";
                if (status == "OK" && parsed?["result"] is JsonObject res) {
                    data = res;
                    cache = new JsonObject { ["at"] = DateTime.UtcNow.ToString("o"), ["body"] = body };
                } else failure = status;
            } catch (Exception ex) { failure = ex.Message; }
            if (failure != null) {
                req.Log("Google Bewertungen: Places API – " + failure);
                // Keep what was there (an older answer is better than none), remember the try.
                cache ??= new JsonObject { ["at"] = "", ["body"] = "" };
                cache["tried"] = DateTime.UtcNow.ToString("o");
            }
            if (row == null) db.SiteSettings.Add(new SiteSetting { Key = ckey, Value = cache.ToJsonString() });
            else row.Value = cache.ToJsonString();
            db.SaveChanges();
        }

        if (data == null)
            return "<div class='matg'><div class='matg-empty'>" + Enc(T("gr.failed")) + "</div></div>";

        double overall = 0; try { if (data["rating"] != null) overall = data["rating"].GetValue<double>(); } catch {}
        int total = 0; try { if (data["user_ratings_total"] != null) total = data["user_ratings_total"].GetValue<int>(); } catch {}
        var reviews = data["reviews"] as JsonArray ?? new JsonArray();
        var cardsApi = new StringBuilder();
        int shownApi = 0;
        foreach (var rvNode in reviews) {
            if (rvNode is not JsonObject o) continue;
            int rr = GrRating(o);
            if (rr < minRating) continue;
            if (shownApi >= maxReviews) break;
            shownApi++;
            cardsApi.Append(Card(GrS(o, "author_name"), GrS(o, "relative_time_description"), rr, GrS(o, "text"), GrS(o, "profile_photo_url")));
        }
        return Wrap(heading, headingFont, overall, total, cardsApi.ToString(), shownApi > 0);
    }
    catch (Exception ex)
    {
        req.Log("Google Bewertungen: " + ex.Message);
        return "<div class='matg'><div class='matg-empty'>" + Enc(T("gr.failed")) + "</div></div>";
    }
}, blockFields);

// ---- operations: what the cloud, MCP and the site's AI assistant can do with the MANUAL reviews --------------------------------
// Only the reviews typed in on the admin page (ManualKey): the configuration holds API keys and is never read or written here, the
// Places-API cache is Google's data. The rules of the admin's form: stars 1–5, plain text (drawn encoded); a name is required here
// (an empty card helps nobody), name ≤ 80, text ≤ 3000, date is free text ≤ 40 ("Juli 2026"). The cards appear in this order, and
// only while the mode is "Manuell". Every write answers with an undo naming an internal operation (review.remove / review.restore).
object GrGate() => "matcms.plugin.google-reviews.manual";   // interned: the same object for every run of the script
JsonObject GrAnswer(string status, string message, JsonNode data = null, JsonNode undo = null)
{
    var o = new JsonObject { ["status"] = status, ["message"] = message };
    if (data != null) o["data"] = data;
    if (undo != null) o["undo"] = undo;
    return o;
}
JsonObject GrUndo(string name, JsonObject args) => new JsonObject { ["name"] = name, ["args"] = args };
JsonObject GrArgs(JsonNode a) => a as JsonObject ?? new JsonObject();
string GrS(JsonNode n, string k) { try { return n?[k]?.GetValue<string>() ?? ""; } catch { return n?[k]?.ToString() ?? ""; } }
string GrOpt(JsonObject a, string k) => a[k] == null ? null : GrS(a, k);
long GrId(JsonNode n) { try { return n?["id"]?.GetValue<long>() ?? 0; } catch { return long.TryParse(GrS(n, "id"), out var v) ? v : 0; } }
int GrRating(JsonNode n) { try { return n?["rating"]?.GetValue<int>() ?? 0; } catch { return int.TryParse(GrS(n, "rating"), out var v) ? v : 0; } }
int? GrInt(JsonObject a, string k) { if (a[k] == null) return null; try { return a[k].GetValue<int>(); } catch { return int.TryParse(GrS(a, k), out var v) ? v : -1; } }
AppDbContext GrDb(IPluginContext ctx) => (AppDbContext)ctx.Unsafe.Services.GetService(typeof(AppDbContext));
JsonArray GrLoad(AppDbContext db)
{
    var s = db.SiteSettings.FirstOrDefault(x => x.Key == ManualKey);
    if (s == null || string.IsNullOrWhiteSpace(s.Value)) return new JsonArray();
    try { return JsonNode.Parse(s.Value) as JsonArray ?? new JsonArray(); } catch { return new JsonArray(); }
}
void GrSave(AppDbContext db, JsonArray arr)
{
    var s = db.SiteSettings.FirstOrDefault(x => x.Key == ManualKey);
    if (s == null) db.SiteSettings.Add(new SiteSetting { Key = ManualKey, Value = arr.ToJsonString() });
    else s.Value = arr.ToJsonString();
    db.SaveChanges();
}
// The mode as the block reads it (saved config, else the plugin's configuration, else manual) — only the mode, never a key.
string GrMode(AppDbContext db)
{
    try
    {
        var row = db.SiteSettings.FirstOrDefault(x => x.Key == CfgKey);
        var m = row == null ? "" : (JsonNode.Parse(row.Value) as JsonObject)?["mode"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(m)) return m.Trim().ToLowerInvariant();
    } catch { }
    var c = (Config("mode") ?? "").Trim().ToLowerInvariant();
    return c.Length > 0 ? c : "manual";
}
JsonObject GrView(JsonNode r) => new JsonObject { ["id"] = GrId(r), ["name"] = GrS(r, "name"), ["rating"] = GrRating(r), ["text"] = GrS(r, "text"), ["date"] = GrS(r, "date") };
// null = fine, else the reason. A null argument = not sent (update).
string GrCheck(string name, string text, int? rating, string date)
{
    if (name != null && name.Trim().Length == 0) return "Name fehlt.";
    if (name != null && name.Trim().Length > 80) return "Name ist länger als 80 Zeichen.";
    if (text != null && text.Trim().Length > 3000) return "Text ist länger als 3000 Zeichen.";
    if (rating != null && (rating < 1 || rating > 5)) return "Sterne müssen 1 bis 5 sein.";
    if (date != null && date.Trim().Length > 40) return "Datum ist länger als 40 Zeichen (freier Text, z. B. „Juli 2026“).";
    return null;
}

Plugin.Operation(new PluginOperationSpec("review.list",
    "Die von Hand eingetragenen Google-Bewertungen auflisten (in der Reihenfolge der Anzeige): id, Name, Sterne 1–5, Text, Datum (freier Text). " +
    "Sie erscheinen nur im Modus „Manuell“ – die Antwort nennt den Modus.", "{}", Writes: false), (ctx, args, ct) =>
{
    var db = GrDb(ctx);
    var arr = GrLoad(db);
    var mode = GrMode(db);
    return Task.FromResult<JsonNode>(GrAnswer("applied", arr.Count + " eingetragene Bewertungen · Modus: " + mode + (mode == "manual" ? "" : " (sie werden gerade nicht gezeigt)"),
        new JsonArray(arr.Select(n => (JsonNode)GrView(n)).ToArray())));
});

Plugin.Operation(new PluginOperationSpec("review.read", "Eine von Hand eingetragene Google-Bewertung lesen.", """{"id": 638700000000000000}""", Writes: false), (ctx, args, ct) =>
{
    var id = GrId(GrArgs(args));
    var r = GrLoad(GrDb(ctx)).FirstOrDefault(n => GrId(n) == id);
    return Task.FromResult<JsonNode>(r == null ? GrAnswer("failed", "Bewertung nicht gefunden.") : GrAnswer("applied", GrS(r, "name"), GrView(r)));
});

Plugin.Operation(new PluginOperationSpec("review.create",
    "Eine Google-Bewertung von Hand eintragen (von Google abgeschrieben), wie im Admin. name (≤ 80), rating 1–5 (Standard 5), text (≤ 3000, reiner Text), " +
    "date: freier Text wie „Juli 2026“. Gleicher Name und Text wird übersprungen.",
    """{"name": "Maria S.", "rating"?: 5, "text": "…", "date"?: "Juli 2026"}"""), (ctx, args, ct) =>
{
    var a = GrArgs(args);
    var name = GrOpt(a, "name") ?? "";
    var text = GrOpt(a, "text") ?? "";
    var rating = GrInt(a, "rating") ?? 5;
    var date = GrOpt(a, "date") ?? "";
    var bad = GrCheck(name, text, rating, date);
    if (bad != null) return Task.FromResult<JsonNode>(GrAnswer("failed", bad));
    var db = GrDb(ctx);
    long id;
    lock (GrGate())
    {
        var arr = GrLoad(db);
        if (arr.Count >= 500) return Task.FromResult<JsonNode>(GrAnswer("failed", "Es sind schon 500 Bewertungen eingetragen."));
        if (arr.Any(n => GrS(n, "name") == name.Trim() && GrS(n, "text") == text.Trim())) return Task.FromResult<JsonNode>(GrAnswer("skipped-exists", "Diese Bewertung ist schon eingetragen."));
        long max = 0;
        foreach (var n in arr) max = Math.Max(max, GrId(n));
        id = Math.Max(max + 1, DateTime.UtcNow.Ticks);
        arr.Add(new JsonObject { ["id"] = id, ["name"] = name.Trim(), ["rating"] = rating, ["text"] = text.Trim(), ["date"] = date.Trim() });
        GrSave(db, arr);
    }
    ctx.Log("Google-Bewertung eingetragen (Plugin-Aktion): " + name.Trim());
    return Task.FromResult<JsonNode>(GrAnswer("applied", "Bewertung von " + name.Trim() + " eingetragen.", new JsonObject { ["id"] = id },
        GrUndo("review.remove", new JsonObject { ["id"] = id })));
});

Plugin.Operation(new PluginOperationSpec("review.update",
    "Eine von Hand eingetragene Google-Bewertung ändern; nicht genannte Felder bleiben. Regeln wie review.create.",
    """{"id": 638700000000000000, "name"?: "…", "rating"?: 4, "text"?: "…", "date"?: "August 2026"}"""), (ctx, args, ct) =>
{
    var a = GrArgs(args);
    var name = GrOpt(a, "name"); var text = GrOpt(a, "text"); var rating = GrInt(a, "rating"); var date = GrOpt(a, "date");
    var bad = GrCheck(name, text, rating, date);
    if (bad != null) return Task.FromResult<JsonNode>(GrAnswer("failed", bad));
    var db = GrDb(ctx);
    var id = GrId(a);
    JsonObject before;
    lock (GrGate())
    {
        var arr = GrLoad(db);
        if (arr.FirstOrDefault(n => GrId(n) == id) is not JsonObject r) return Task.FromResult<JsonNode>(GrAnswer("failed", "Bewertung nicht gefunden."));
        before = GrView(r);
        if (name != null) r["name"] = name.Trim();
        if (text != null) r["text"] = text.Trim();
        if (rating != null) r["rating"] = rating.Value;
        if (date != null) r["date"] = date.Trim();
        GrSave(db, arr);
    }
    return Task.FromResult<JsonNode>(GrAnswer("applied", "Bewertung " + id + " geändert.", null, GrUndo("review.restore", new JsonObject { ["review"] = before })));
});

Plugin.Operation(new PluginOperationSpec("review.delete", "Eine von Hand eingetragene Google-Bewertung löschen.", """{"id": 638700000000000000}"""), (ctx, args, ct) =>
{
    var db = GrDb(ctx);
    var id = GrId(GrArgs(args));
    JsonObject gone; int at;
    lock (GrGate())
    {
        var arr = GrLoad(db);
        at = arr.ToList().FindIndex(n => GrId(n) == id);
        if (at < 0) return Task.FromResult<JsonNode>(GrAnswer("failed", "Bewertung nicht gefunden."));
        gone = (JsonObject)arr[at].DeepClone();
        arr.RemoveAt(at);
        GrSave(db, arr);
    }
    return Task.FromResult<JsonNode>(GrAnswer("applied", "Bewertung von " + GrS(gone, "name") + " gelöscht.", null,
        GrUndo("review.restore", new JsonObject { ["review"] = gone, ["position"] = at })));
});

// ---- the undos: only the host runs them (Internal), with what an earlier answer recorded
Plugin.Operation(new PluginOperationSpec("review.remove", "Nimmt eine eingetragene Google-Bewertung wieder heraus (Rückgängig).", Internal: true), (ctx, args, ct) =>
{
    var db = GrDb(ctx);
    var id = GrId(GrArgs(args));
    lock (GrGate())
    {
        var arr = GrLoad(db);
        var at = arr.ToList().FindIndex(n => GrId(n) == id);
        if (at < 0) return Task.FromResult<JsonNode>(GrAnswer("skipped-exists", "Bewertung ist schon weg."));
        arr.RemoveAt(at);
        GrSave(db, arr);
    }
    return Task.FromResult<JsonNode>(GrAnswer("applied", "Bewertung wieder herausgenommen."));
});

Plugin.Operation(new PluginOperationSpec("review.restore",
    "Stellt eine Google-Bewertung aus einer Rückgängig-Aufzeichnung wieder her (gelöscht: wieder an ihrem Platz; geändert: alte Werte).", Internal: true), (ctx, args, ct) =>
{
    var a = GrArgs(args);
    if (a["review"] is not JsonObject saved || GrId(saved) <= 0) return Task.FromResult<JsonNode>(GrAnswer("failed", "Keine Bewertung in der Aufzeichnung."));
    var db = GrDb(ctx);
    lock (GrGate())
    {
        var arr = GrLoad(db);
        if (arr.FirstOrDefault(n => GrId(n) == GrId(saved)) is JsonObject r)
            foreach (var kv in saved) r[kv.Key] = kv.Value?.DeepClone();
        else
        {
            var pos = GrInt(a, "position") ?? arr.Count;
            arr.Insert(Math.Clamp(pos, 0, arr.Count), saved.DeepClone());
        }
        GrSave(db, arr);
    }
    return Task.FromResult<JsonNode>(GrAnswer("applied", "Bewertung von " + GrS(saved, "name") + " wiederhergestellt."));
});
