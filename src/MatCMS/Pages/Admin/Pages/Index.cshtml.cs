using System.Text;
using System.Text.Json.Nodes;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PageEntity = MatCMS.Models.Page;

namespace MatCMS.Pages.Admin.Pages;

public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AiService _ai;
    private readonly Localizer _t;
    public IndexModel(AppDbContext db, AiService ai, Localizer t)
    {
        _db = db;
        _ai = ai;
        _t = t;
    }

    /// <summary>True when AI is switched on for this site (shows the way to the AI assistant).</summary>
    public bool AiEnabled { get; private set; }

    /// <summary>One language version of a logical page (with its own public URL).</summary>
    public record Version(int Id, string Locale, bool IsPublished, string Url, string Title);

    /// <summary>A logical page and all its language versions (the "versions" of one page).</summary>
    public record Group(PageEntity Primary, string Url, IReadOnlyList<Version> Versions);

    public List<Group> Groups { get; private set; } = new();

    public async Task OnGetAsync()
    {
        AiEnabled = _ai.Enabled;
        var pages = await _db.Pages
            .OrderBy(p => p.NavOrder).ThenBy(p => p.FooterOrder).ThenBy(p => p.Title)
            .ToListAsync();

        // Group pages by their translation group (languages = versions of one logical page).
        // A page without a group is its own singleton. The default-locale page is the "primary".
        int localeRank(string loc) { var i = Array.IndexOf(Localizer.SupportedCultures.ToArray(), loc); return i < 0 ? 99 : i; }

        Groups = pages
            .GroupBy(p => string.IsNullOrWhiteSpace(p.TranslationGroup) ? $"__single:{p.Id}" : p.TranslationGroup!)
            .Select(g =>
            {
                var ordered = g.OrderBy(p => localeRank(p.Locale)).ThenBy(p => p.Id).ToList();
                var primary = ordered.FirstOrDefault(p => p.Locale == Localizer.DefaultCulture) ?? ordered[0];
                var versions = ordered
                    .Select(p => new Version(p.Id, p.Locale, p.IsPublished, MatCMS.Services.SiteContext.LocalizedUrl(p.Locale, p.Slug), p.Title))
                    .ToList();
                var url = versions.FirstOrDefault(v => v.Id == primary.Id)?.Url ?? "/";
                return new Group(primary, url, versions);
            })
            .OrderBy(g => g.Primary.NavOrder).ThenBy(g => g.Primary.FooterOrder).ThenBy(g => g.Primary.Title)
            .ToList();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var page = await _db.Pages.FindAsync(id);
        // A plugin's page belongs to the plugin: it is laid out here, but it stays (the plugin draws it); "back to default" is in its editor.
        if (page?.OwnerPlugin is not null)
        {
            TempData["FlashError"] = _t["pages.errPluginPage"];
            return RedirectToPage();
        }
        if (page is not null)
        {
            // Delete the whole logical page — all its language versions (same translation group).
            var toDelete = string.IsNullOrWhiteSpace(page.TranslationGroup)
                ? new List<PageEntity> { page }
                : await _db.Pages.Where(p => p.TranslationGroup == page.TranslationGroup).ToListAsync();
            _db.Pages.RemoveRange(toDelete);
            await _db.SaveChangesAsync();
            TempData["Flash"] = toDelete.Count > 1
                ? _t["pages.deletedVersions", page.Title, toDelete.Count]
                : _t["pages.deleted", page.Title];
        }
        return RedirectToPage();
    }

    private static readonly HashSet<string> ReservedSlugs =
        new(StringComparer.OrdinalIgnoreCase) { "admin", "login", "logout", "error" };

    /// <summary>Slugs that collide with fixed application routes and would be unreachable.</summary>
    public static bool IsReserved(string slug) => ReservedSlugs.Contains(slug);

    /// <summary>One implementation for host and plugins: <see cref="MatCMS.Plugin.PluginText.Slugify"/>.</summary>
    public static string Slugify(string input) => MatCMS.Plugin.PluginText.Slugify(input);
}
