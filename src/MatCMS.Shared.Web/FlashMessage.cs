using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace MatCMS.Shared.Web;

/// <summary>
/// What a redirect after a POST says (<c>TempData["Flash"]</c> / <c>TempData["FlashError"]</c>), drawn once for both back offices and the page editor
/// (MatUi SHELL-12): a short "done" is a toast that goes by itself (<c>data-toast</c>, built by matui.js), a longer report — a restore's summary — an alert
/// at the top of the page, and so is every error: a person has to read those.
/// </summary>
public static class FlashMessage
{
    /// <summary>Longer than this, and a message is read, not glanced at.</summary>
    public const int ToastLength = 110;

    public static IHtmlContent Render(object? done, object? error)
    {
        var html = new HtmlContentBuilder();
        if (done is string ok && !string.IsNullOrWhiteSpace(ok))
        {
            if (ok.Length <= ToastLength && !ok.Contains('\n'))
                html.AppendHtml("<div hidden data-toast=\"").AppendHtml(HtmlEncoder.Default.Encode(ok)).AppendHtml("\" data-tone=\"success\"></div><noscript><div class=\"alert alert-success\">").Append(ok).AppendHtml("</div></noscript>");
            else
                html.AppendHtml("<div class=\"alert alert-success\" role=\"status\"><i class=\"ti ti-circle-check alert-icon\" aria-hidden=\"true\"></i><div>").Append(ok).AppendHtml("</div></div>");
        }
        if (error is string bad && !string.IsNullOrWhiteSpace(bad))
            html.AppendHtml("<div class=\"alert alert-error\" role=\"alert\"><i class=\"ti ti-alert-circle alert-icon\" aria-hidden=\"true\"></i><div>").Append(bad).AppendHtml("</div></div>");
        return html;
    }
}
