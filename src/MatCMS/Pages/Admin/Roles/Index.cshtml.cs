using MatCMS.Data;
using MatCMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Pages.Admin.Roles;

/// <summary>The role vocabulary for the members area (e.g. "Familie", "Trauzeugen"). Kept on one page
/// — a role is only a name — with an inline add and per-row delete.</summary>
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly MatCMS.Services.Localizer _t;
    public IndexModel(AppDbContext db, MatCMS.Services.Localizer t) { _db = db; _t = t; }

    public List<SiteRole> Items { get; private set; } = new();

    public async Task OnGetAsync() =>
        Items = await _db.SiteRoles.AsNoTracking().OrderBy(r => r.Name).ToListAsync();

    public async Task<IActionResult> OnPostAddAsync(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            TempData["FlashError"] = _t["roles.errName"];
            return RedirectToPage();
        }
        if (await _db.SiteRoles.AnyAsync(r => r.Name == trimmed))
        {
            TempData["FlashError"] = _t["roles.errTaken", trimmed];
            return RedirectToPage();
        }
        _db.SiteRoles.Add(new SiteRole { Name = trimmed });
        await _db.SaveChangesAsync();
        TempData["Flash"] = _t["roles.added"];
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var role = await _db.SiteRoles.FindAsync(id);
        if (role is not null)
        {
            _db.SiteRoles.Remove(role);
            await _db.SaveChangesAsync();
            // Members keep the (now unknown) role string in their CSV — harmless: a page can only
            // require a role that exists, so an orphaned tick simply never grants anything.
            TempData["Flash"] = _t["roles.deleted"];
        }
        return RedirectToPage();
    }
}
