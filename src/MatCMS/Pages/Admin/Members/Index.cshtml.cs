using MatCMS.Data;
using MatCMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Pages.Admin.Members;

/// <summary>What <c>_List.cshtml</c> draws; without a heading it is the tab of Admin → Benutzer, and Delete returns there.</summary>
public sealed record MembersList(IReadOnlyList<SiteMember> Items, bool Heading);

public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly MatCMS.Services.MemberService _members;
    private readonly MatCMS.Services.Localizer _t;
    public IndexModel(AppDbContext db, MatCMS.Services.MemberService members, MatCMS.Services.Localizer t) { _db = db; _members = members; _t = t; }

    public List<SiteMember> Items { get; private set; } = new();

    public async Task OnGetAsync() =>
        Items = await _db.SiteMembers.AsNoTracking().OrderBy(m => m.Username).ToListAsync();

    public async Task<IActionResult> OnPostDeleteAsync(int id, string? back)
    {
        // Through the service, not a bare Remove: the plugins (a shop's orders) are told first and anonymise what they hold.
        if (await _members.DeleteAsync(id, HttpContext.RequestAborted)) TempData["Flash"] = _t["members.deleted"];
        return back == "users" ? RedirectToPage("/Admin/Users/Index", new { tab = "members" }) : RedirectToPage();
    }
}
