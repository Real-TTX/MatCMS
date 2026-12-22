using MatCMS.Data;
using MatCMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PagesIndex = MatCMS.Pages.Admin.Pages.IndexModel;

namespace MatCMS.Pages.Admin.Forms;

public class CreateModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly MatCMS.Services.Localizer _t;
    public CreateModel(AppDbContext db, MatCMS.Services.Localizer t) { _db = db; _t = t; }

    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Slug { get; set; }
    public string? Error { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        var name = (Name ?? "").Trim();
        var slug = PagesIndex.Slugify(string.IsNullOrWhiteSpace(Slug) ? name : Slug!);

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(slug))
        {
            Error = _t["forms.errName"];
            return Page();
        }
        if (await _db.Forms.AnyAsync(f => f.Slug == slug))
        {
            Error = _t["forms.errSlugTaken", slug];
            return Page();
        }

        var form = new Form { Name = name, Slug = slug, DefinitionJson = "[]" };
        _db.Forms.Add(form);
        await _db.SaveChangesAsync();

        TempData["Flash"] = _t["forms.created"];
        return RedirectToPage("Edit", new { id = form.Id });
    }
}
