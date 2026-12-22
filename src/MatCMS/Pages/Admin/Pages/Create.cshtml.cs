using MatCMS.Data;
using MatCMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PageEntity = MatCMS.Models.Page;

namespace MatCMS.Pages.Admin.Pages;

public class CreateModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly Localizer _t;
    public CreateModel(AppDbContext db, Localizer t) { _db = db; _t = t; }

    [BindProperty] public string? Title { get; set; }
    [BindProperty] public string? Slug { get; set; }
    public string? Error { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        var title = (Title ?? "").Trim();
        var slug = IndexModel.Slugify(string.IsNullOrWhiteSpace(Slug) ? title : Slug!);

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(slug))
        {
            Error = _t["pages.errTitle"];
            return Page();
        }
        if (IndexModel.IsReserved(slug))
        {
            Error = _t["pages.errSlugReserved", slug];
            return Page();
        }
        if (await _db.Pages.AnyAsync(p => p.Slug == slug && p.Locale == Localizer.DefaultCulture))
        {
            Error = _t["pages.errSlugTaken", slug];
            return Page();
        }

        var page = new PageEntity
        {
            Title = title,
            Slug = slug,
            IsPublished = false,
            Locale = Localizer.DefaultCulture,
            TranslationGroup = Guid.NewGuid().ToString("N")
        };
        _db.Pages.Add(page);
        await _db.SaveChangesAsync();

        TempData["Flash"] = _t["pages.created"];
        return RedirectToPage("Editor", new { id = page.Id });
    }
}
