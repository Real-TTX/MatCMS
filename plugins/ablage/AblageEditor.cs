using System.Text;
using System.Text.Json.Nodes;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// The document editor — ONE markup for the member area and the back office: a formatting bar, the text and the preview as two sheets on a desk
/// (write | side by side | preview), a footer with the state, the note on the version and the buttons. Only the controls' classes differ: the back
/// office draws them with MatUi's own (<c>mat-toolbar</c>, <c>mat-btn</c>, <c>mat-seg</c>, the admin's <c>btn</c>), the public site — which loads
/// no admin toolkit — with the area's own <c>ab-</c> look that follows the site's variables.
/// <para>The page works without script: a plain text area and a "Vorschau" button that asks the server. The script
/// (<c>Resources/ablage-editor.js</c>, embedded in the DLL and written into the page, so an update never meets a cached old copy) adds the bar, the
/// shortcuts, lists that continue on Enter, the view switch and the live preview — which the SERVER draws (<see cref="Live"/>), with the one
/// renderer the file page and the PDF use.</para>
/// </summary>
internal static class AblageEditor
{
    /// <summary>What the editor shows.</summary>
    /// <param name="SavedState">The line in the footer while nothing has changed ("Version 3 · 2. Dezember 2026, 14:05").</param>
    /// <param name="Dirty">The text on screen is not the saved one (a refused save): the page asks before leaving from the start.</param>
    /// <param name="ServerPreview">The visitor asked for the preview without script: show text and preview side by side.</param>
    public sealed record Model(string Text, string Note, long BaseVersion, string SavedState, string CancelUrl, bool Dirty, bool ServerPreview);

    private sealed record Skin(string Form, string Bar, string Tool, string ToolText, string Seg, string SegBtn, string Primary, string Ghost, string Note);

    private static readonly Skin Back = new("abe abe--admin", "mat-toolbar abe-bar", "mat-btn mat-btn--sm mat-btn--icon mat-toolbar__btn abe-tool",
        "mat-btn mat-btn--sm mat-toolbar__btn abe-tool abe-tool--text", "mat-seg abe-seg", "mat-seg__btn abe-seg__btn", "btn", "btn btn-ghost", "mat-input abe-note");

    private static readonly Skin Site = new("abe abe--site", "abe-bar", "abe-tool", "abe-tool abe-tool--text", "abe-seg", "abe-seg__btn", "ab-btn", "ab-btn ghost",
        "abe-note");

    /// <summary>The answer to the script's live preview (<c>live=1</c>), or null for an ordinary post. Called only after the caller checked the right to write.</summary>
    public static PluginResult? Live(IPluginContext ctx, string text) =>
        ctx.Request.IsPost && ctx.Request.Action == "preview" && ctx.Request.F("live") == "1"
            ? PluginResult.Json(new JsonObject { ["html"] = AblageMarkdown.Html(text) })
            : null;

    public static string Render(IPluginContext ctx, Model m, bool backOffice)
    {
        var k = backOffice ? Back : Site;
        var words = new JsonObject
        {
            ["unsaved"] = ctx.T("ablage.ed.unsaved"), ["word"] = ctx.T("ablage.ed.word"), ["words"] = ctx.T("ablage.ed.words"),
            ["previewFailed"] = ctx.T("ablage.ed.previewFailed"), ["linkText"] = ctx.T("ablage.ed.linkText"), ["column"] = ctx.T("ablage.ed.column"),
            ["bold"] = ctx.T("ablage.fmt.bold"), ["italic"] = ctx.T("ablage.fmt.italic"), ["code"] = ctx.T("ablage.ed.codeWord")
        };
        var sb = new StringBuilder();
        sb.Append("<form method=\"post\" class=\"").Append(k.Form).Append("\" data-abe").Append(m.Dirty ? " data-abe-dirty" : "")
          .Append(" data-words=\"").Append(H(words.ToJsonString())).Append("\">").Append(ctx.Antiforgery)
          .Append("<input type=\"hidden\" name=\"base\" value=\"").Append(I(m.BaseVersion)).Append("\">")
          // Enter in a single-line field (the note) presses the form's FIRST submit button — hidden or not. Without this it was "Vorschau".
          .Append("<button type=\"submit\" name=\"action\" value=\"save\" hidden tabindex=\"-1\" aria-hidden=\"true\"></button>");

        // ---- the bar (only with script: without it its buttons could do nothing)
        sb.Append("<div class=\"").Append(k.Bar).Append("\" role=\"toolbar\" aria-label=\"").Append(H(ctx.T("ablage.ed.toolbar"))).Append("\" data-abe-js hidden>");
        sb.Append("<div class=\"abe-group\">");
        Text(sb, k, "h1", "H1", ctx.T("ablage.ed.h1"));
        Text(sb, k, "h2", "H2", ctx.T("ablage.ed.h2"));
        Text(sb, k, "h3", "H3", ctx.T("ablage.ed.h3"));
        sb.Append("</div><span class=\"abe-sep\" aria-hidden=\"true\"></span><div class=\"abe-group\">");
        Tool(sb, k, "bold", "ti-bold", ctx.T("ablage.ed.bold"));
        Tool(sb, k, "italic", "ti-italic", ctx.T("ablage.ed.italic"));
        Tool(sb, k, "code", "ti-code", ctx.T("ablage.ed.code"));
        sb.Append("</div><span class=\"abe-sep\" aria-hidden=\"true\"></span><div class=\"abe-group\">");
        Tool(sb, k, "ul", "ti-list", ctx.T("ablage.ed.ul"));
        Tool(sb, k, "ol", "ti-list-numbers", ctx.T("ablage.ed.ol"));
        Tool(sb, k, "task", "ti-list-check", ctx.T("ablage.ed.task"));
        Tool(sb, k, "quote", "ti-blockquote", ctx.T("ablage.ed.quote"));
        sb.Append("</div><span class=\"abe-sep\" aria-hidden=\"true\"></span><div class=\"abe-group\">");
        Tool(sb, k, "link", "ti-link", ctx.T("ablage.ed.link"));
        Tool(sb, k, "table", "ti-table", ctx.T("ablage.ed.table"));
        Tool(sb, k, "rule", "ti-separator-horizontal", ctx.T("ablage.ed.rule"));
        sb.Append("</div><span class=\"abe-grow\"></span>");
        sb.Append("<div class=\"").Append(k.Seg).Append("\" role=\"group\" aria-label=\"").Append(H(ctx.T("ablage.ed.view"))).Append("\">");
        View(sb, k, "write", "ti-pencil", ctx.T("ablage.ed.write"));
        View(sb, k, "split", "ti-layout-columns", ctx.T("ablage.ed.split"));
        View(sb, k, "preview", "ti-eye", ctx.T("ablage.pub.preview"));
        sb.Append("</div>");
        sb.Append("<button type=\"button\" class=\"").Append(k.Tool).Append("\" data-abe-help aria-expanded=\"false\" title=\"").Append(H(ctx.T("ablage.pub.formatHelp")))
          .Append("\" aria-label=\"").Append(H(ctx.T("ablage.pub.formatHelp"))).Append("\"><i class=\"ti ti-help\" aria-hidden=\"true\"></i></button>");
        sb.Append("</div>");

        // ---- the desk: text and preview as two sheets
        var preview = AblageMarkdown.Html(m.Text);
        sb.Append("<div class=\"abe-desk\" data-abe-desk data-view=\"").Append(m.ServerPreview ? "split" : "write").Append("\">");
        sb.Append("<div class=\"abe-pane abe-pane--write\" data-abe-pane=\"write\"><div class=\"abe-sheet abe-sheet--write\">")
          .Append("<label class=\"abe-sr\" for=\"abe-text\">").Append(H(ctx.T("ablage.pub.text"))).Append("</label>")
          .Append("<textarea id=\"abe-text\" name=\"text\" class=\"abe-text\" rows=\"24\" spellcheck=\"true\" maxlength=\"").Append(I(AblageDocs.MaxTextChars))
          .Append("\" placeholder=\"").Append(H(ctx.T("ablage.ed.placeholder"))).Append("\">").Append(H(m.Text)).Append("</textarea></div></div>");
        sb.Append("<div class=\"abe-pane abe-pane--show\" data-abe-pane=\"show\"><div class=\"abe-sheet abe-sheet--show\">")
          .Append("<div class=\"abe-sheet-label\" aria-hidden=\"true\"><i class=\"ti ti-eye\"></i> ").Append(H(ctx.T("ablage.pub.preview"))).Append("</div>")
          .Append("<p class=\"abe-prevnote\" data-abe-prevnote role=\"status\" hidden></p>")
          .Append("<div data-abe-show>").Append(preview).Append("</div></div></div>");
        sb.Append("</div>");

        // ---- the footer: state, note, buttons
        sb.Append("<div class=\"abe-foot\"><div class=\"abe-state\"><span class=\"abe-dot\" aria-hidden=\"true\"></span><span data-abe-status aria-live=\"polite\">")
          .Append(H(m.Dirty ? ctx.T("ablage.ed.unsaved") : m.SavedState)).Append("</span><span class=\"abe-count\" data-abe-count></span></div>")
          .Append("<input type=\"text\" name=\"note\" class=\"").Append(k.Note).Append("\" maxlength=\"200\" value=\"").Append(H(m.Note)).Append("\" placeholder=\"")
          .Append(H(ctx.T("ablage.pub.notePlaceholder"))).Append("\" aria-label=\"").Append(H(ctx.T("ablage.field.note"))).Append("\">")
          .Append("<div class=\"abe-actions\"><a class=\"").Append(k.Ghost).Append("\" href=\"").Append(H(m.CancelUrl)).Append("\">").Append(H(ctx.T("ablage.pub.cancel"))).Append("</a>")
          .Append("<button type=\"submit\" name=\"action\" value=\"preview\" class=\"").Append(k.Ghost).Append("\" data-abe-nojs><i class=\"ti ti-eye\" aria-hidden=\"true\"></i> ")
          .Append(H(ctx.T("ablage.pub.preview"))).Append("</button>")
          .Append("<button type=\"submit\" name=\"action\" value=\"save\" class=\"").Append(k.Primary).Append("\" data-abe-save title=\"").Append(H(ctx.T("ablage.ed.saveKey")))
          .Append("\"><i class=\"ti ti-device-floppy\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("ablage.pub.save"))).Append("</button></div></div>");

        // ---- the formatting help: a panel the bar's "?" opens (without script it stands open under the editor)
        sb.Append(Help(ctx));
        sb.Append("</form>");
        sb.Append("<style>").Append(Css).Append(backOffice ? AdminCss : SiteCss).Append(AblageMarkdown.Css).Append("</style>");
        sb.Append("<script>").Append(Script.Value).Append("</script>");
        return sb.ToString();
    }

    private static void Tool(StringBuilder sb, Skin k, string cmd, string icon, string label) =>
        sb.Append("<button type=\"button\" class=\"").Append(k.Tool).Append("\" data-abe-cmd=\"").Append(cmd).Append("\" title=\"").Append(H(label))
          .Append("\" aria-label=\"").Append(H(label)).Append("\"><i class=\"ti ").Append(icon).Append("\" aria-hidden=\"true\"></i></button>");

    private static void Text(StringBuilder sb, Skin k, string cmd, string text, string label) =>
        sb.Append("<button type=\"button\" class=\"").Append(k.ToolText).Append("\" data-abe-cmd=\"").Append(cmd).Append("\" title=\"").Append(H(label))
          .Append("\" aria-label=\"").Append(H(label)).Append("\">").Append(text).Append("</button>");

    private static void View(StringBuilder sb, Skin k, string view, string icon, string label) =>
        sb.Append("<button type=\"button\" class=\"").Append(k.SegBtn).Append("\" data-abe-view=\"").Append(view).Append("\" aria-pressed=\"false\" title=\"").Append(H(label))
          .Append("\"><i class=\"ti ").Append(icon).Append("\" aria-hidden=\"true\"></i><span>").Append(H(label)).Append("</span></button>");

    /// <summary>What can be written — the examples are shown as code, so they are seen and not drawn.</summary>
    private static string Help(IPluginContext ctx)
    {
        var rows = new (string Syntax, string Key)[]
        {
            ("# …   ## …   ### …", "ablage.fmt.heading"), ("**…**", "ablage.fmt.bold"), ("*…*", "ablage.fmt.italic"), ("- …", "ablage.fmt.list"),
            ("1. …", "ablage.fmt.numbered"), ("- [ ] …   - [x] …", "ablage.fmt.task"), ("> …", "ablage.fmt.quote"), ("[…](https://…)", "ablage.fmt.link"),
            ("| A | B |\n| --- | --- |\n| 1 | 2 |", "ablage.fmt.table"), ("---", "ablage.fmt.rule"), ("`…`", "ablage.fmt.code"), ("… \\", "ablage.fmt.break")
        };
        var sb = new StringBuilder("<div class=\"abe-help\" data-abe-helppanel><div class=\"abe-help-head\"><strong>").Append(H(ctx.T("ablage.pub.formatHelp")))
            .Append("</strong></div><table><tbody>");
        foreach (var (syntax, key) in rows)
            sb.Append("<tr><td><code>").Append(H(syntax).Replace("\n", "<br>")).Append("</code></td><td>").Append(H(ctx.T(key))).Append("</td></tr>");
        return sb.Append("</tbody></table><p>").Append(H(ctx.T("ablage.ed.keys"))).Append("</p><p>").Append(H(ctx.T("ablage.fmt.placeholders"))).Append("</p></div>").ToString();
    }

    private static readonly Lazy<string> Script = new(() =>
    {
        using var s = typeof(AblageEditor).Assembly.GetManifestResourceStream("MatCMS.Plugin.Ablage.Resources.ablage-editor.js");
        if (s is null) return "";
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd().Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>The layout, the same in both places. Colours come from variables each place sets (<see cref="SiteCss"/>, <see cref="AdminCss"/>).</summary>
    private const string Css = """
        .abe{position:relative;display:flex;flex-direction:column;border:1px solid var(--abe-line);border-radius:var(--abe-radius-lg);background:var(--abe-desk);overflow:hidden;margin:0 0 18px}
        .abe-bar{display:flex;flex-wrap:wrap;align-items:center;gap:2px;padding:6px 8px;margin:0;border:0;border-bottom:1px solid var(--abe-line);border-radius:0;box-shadow:none;background:var(--abe-surface)}
        .abe-group{display:inline-flex;align-items:center;gap:2px}
        .abe-sep{width:1px;height:22px;margin:0 6px;background:var(--abe-line)}
        .abe-grow{flex:1 1 12px}
        .abe .abe-tool--text{font-weight:700;font-size:.85em;letter-spacing:.02em;min-width:34px;padding:0 8px}
        .abe-seg__btn span{display:inline}
        .abe-desk{display:grid;grid-template-columns:minmax(0,1fr);gap:0}
        .abe-desk[data-view=split]{grid-template-columns:minmax(0,1fr) minmax(0,1fr)}
        .abe-desk[data-view=write] .abe-pane--show,.abe-desk[data-view=preview] .abe-pane--write{display:none}
        .abe-pane{height:clamp(420px,calc(100vh - 290px),1400px);padding:18px;box-sizing:border-box;min-width:0}
        .abe-pane--show{overflow:auto}
        .abe-desk[data-view=split] .abe-pane--write{padding-right:9px}.abe-desk[data-view=split] .abe-pane--show{padding-left:9px}
        .abe-desk[data-view=write] .abe-sheet,.abe-desk[data-view=preview] .abe-sheet{max-width:860px;margin-left:auto;margin-right:auto}
        .abe-sheet{box-sizing:border-box;border-radius:6px;box-shadow:0 1px 2px rgba(15,23,42,.06),0 6px 22px rgba(15,23,42,.07);border:1px solid var(--abe-sheet-line)}
        .abe-sheet--write{height:100%;display:flex;background:var(--abe-sheet);color:var(--abe-sheet-text)}
        .abe-sheet--show{min-height:100%;padding:34px 44px 40px;background:var(--abe-paper);color:var(--abe-paper-text);position:relative;transition:opacity .15s}
        .abe.is-rendering .abe-sheet--show{opacity:.82}
        .abe-sheet-label{position:absolute;top:10px;right:14px;font-size:.72em;font-weight:600;letter-spacing:.06em;text-transform:uppercase;opacity:.45}
        .abe-prevnote{margin:0 0 12px;padding:8px 12px;border-radius:6px;font-size:.88em;background:rgba(217,119,6,.12)}
        textarea.abe-text{flex:1;display:block;width:100%;height:100%;min-height:0;box-sizing:border-box;margin:0;padding:34px 44px 40px;border:0;border-radius:6px;outline:none;resize:none;
          background:transparent;color:inherit;font:inherit;font-size:1rem;line-height:1.75;tab-size:4;box-shadow:none}
        textarea.abe-text::placeholder{opacity:.45}
        .abe-sheet--write:focus-within{box-shadow:0 0 0 2px color-mix(in srgb,var(--abe-accent) 35%,transparent),0 6px 22px rgba(15,23,42,.07)}
        .abe-foot{display:flex;flex-wrap:wrap;align-items:center;gap:10px 14px;padding:10px 12px;border-top:1px solid var(--abe-line);background:var(--abe-surface)}
        .abe-state{display:flex;align-items:center;gap:8px;font-size:.88em;color:var(--abe-muted);min-width:0}
        .abe-dot{flex:none;width:8px;height:8px;border-radius:50%;background:var(--abe-ok)}
        .abe.is-dirty .abe-dot{background:var(--abe-warn)}
        .abe-count::before{content:"·";margin-right:8px}.abe-count:empty{display:none}
        .abe .abe-note{flex:1 1 220px;max-width:460px;margin-left:auto;min-width:0}
        .abe-actions{display:flex;flex-wrap:wrap;gap:8px;align-items:center}
        .abe-help{margin:0;padding:14px 16px;border-top:1px solid var(--abe-line);background:var(--abe-surface);font-size:.9em}
        .abe-help-head{margin:0 0 8px}.abe-help table{border-collapse:collapse;width:100%}.abe-help td{padding:5px 8px;border-top:1px solid var(--abe-line);vertical-align:top}
        .abe-help tr:first-child td{border-top:0}.abe-help code{white-space:pre;font-family:var(--abe-mono);font-size:.92em}.abe-help p{margin:10px 0 0;color:var(--abe-muted)}
        .abe-js .abe-help{position:absolute;z-index:5;top:52px;right:10px;width:min(380px,calc(100% - 20px));max-height:calc(100% - 120px);overflow:auto;border:1px solid var(--abe-line);
          border-radius:var(--abe-radius-lg);box-shadow:0 12px 32px rgba(15,23,42,.18)}
        .abe-js .abe-help[hidden]{display:none}
        .abe [hidden]{display:none!important}
        .abe-sr{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap}
        .abe-sheet--show .ab-doc{font-size:1rem}.abe-sheet--show .ab-doc h2{font-size:1.6em;margin-top:0}
        @media(max-width:1100px){.abe-seg__btn span{display:none}}
        @media(max-width:900px){.abe .abe-seg__btn[data-abe-view=split]{display:none}.abe-pane{padding:10px;height:clamp(360px,calc(100vh - 240px),1000px)}
          textarea.abe-text,.abe-sheet--show{padding:20px 18px}.abe .abe-note{max-width:none;margin-left:0;flex-basis:100%;order:3}.abe-actions{margin-left:auto}}
        @media(max-width:560px){.abe-sep{display:none}.abe-bar{gap:0}}
        """;

    /// <summary>The member area: the site's own variables (the area's <c>--ab-*</c>), and the controls drawn here, since the public site has no toolkit.</summary>
    private const string SiteCss = """
        .abe--site{--abe-line:var(--ab-line);--abe-accent:var(--ab-accent);--abe-radius-lg:var(--ab-radius);--abe-desk:var(--ab-soft);--abe-surface:var(--bg,#fff);
          --abe-sheet:var(--bg,#fff);--abe-sheet-text:inherit;--abe-sheet-line:var(--ab-line);--abe-paper:var(--bg,#fff);--abe-paper-text:inherit;--abe-muted:inherit;
          --abe-ok:#16a34a;--abe-warn:#d97706;--abe-mono:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace}
        .abe--site .abe-state{opacity:.75}
        .abe--site .abe-tool{display:inline-flex;align-items:center;justify-content:center;width:34px;height:34px;padding:0;border:0;border-radius:8px;background:transparent;color:inherit;
          font:inherit;cursor:pointer}
        .abe--site .abe-tool:hover,.abe--site .abe-tool.is-active{background:var(--ab-soft)}.abe--site .abe-tool .ti{font-size:18px}
        .abe--site .abe-tool--text{width:auto}
        .abe--site .abe-tool:focus-visible,.abe--site .abe-seg__btn:focus-visible{outline:2px solid var(--ab-accent);outline-offset:1px}
        .abe--site .abe-seg{display:inline-flex;gap:2px;padding:3px;border-radius:9px;background:var(--ab-soft)}
        .abe--site .abe-seg__btn{display:inline-flex;align-items:center;gap:6px;height:28px;padding:0 10px;border:0;border-radius:7px;background:transparent;color:inherit;font:inherit;
          font-size:.88em;font-weight:600;cursor:pointer;opacity:.75}
        .abe--site .abe-seg__btn[aria-pressed=true]{background:var(--bg,#fff);opacity:1;color:var(--ab-accent);box-shadow:0 1px 3px rgba(0,0,0,.12)}
        .abe--site .abe-note{padding:8px 12px;border:1px solid var(--ab-line);border-radius:8px;font:inherit;background:transparent;color:inherit}
        """;

    /// <summary>The back office: MatUi's tokens, so light and dark follow the user's choice. The preview stays white paper (it is the printed page).</summary>
    private const string AdminCss = """
        .abe--admin{--abe-line:var(--mat-border);--abe-accent:var(--mat-accent);--abe-radius-lg:var(--mat-radius-lg);--abe-desk:var(--mat-surface-2);--abe-surface:var(--mat-surface);
          --abe-sheet:var(--mat-surface);--abe-sheet-text:var(--mat-text);--abe-sheet-line:var(--mat-border);--abe-paper:#fff;--abe-paper-text:#1f2937;--abe-muted:var(--mat-text-muted);
          --abe-ok:var(--mat-success);--abe-warn:var(--mat-warning);--abe-mono:var(--mat-mono)}
        .abe--admin .abe-tool.is-active{background:var(--mat-accent-soft-strong,var(--mat-surface-3));color:var(--mat-accent-text,var(--mat-accent))}
        .abe--admin .abe-sheet--show{--bg:#fff}
        .abe--admin .abe-sheet--show .ab-doc :is(h2,h3,h4,h5,h6,p,li,td,th,strong,em,blockquote,code,pre){color:inherit}
        .abe--admin .abe-sheet--show .ab-doc a{color:#2563eb}
        """;
}
