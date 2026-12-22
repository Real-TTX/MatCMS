using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Pages.Admin.Users;

public class EditModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuthService _auth;
    private readonly TwoFactorService _twoFactor;
    private readonly Localizer _t;

    public EditModel(AppDbContext db, AuthService auth, TwoFactorService twoFactor, Localizer t)
    {
        _db = db;
        _auth = auth;
        _twoFactor = twoFactor;
        _t = t;
    }

    public User Current { get; private set; } = default!;

    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? NewPassword { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var user = await _db.Users.FindAsync(id);
        if (user is null) return NotFound();

        Current = user;
        DisplayName = user.DisplayName;
        Email = user.Email;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        var user = await _db.Users.FindAsync(id);
        if (user is null) return NotFound();

        user.DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName!.Trim();
        user.Email = string.IsNullOrWhiteSpace(Email) ? null : Email!.Trim();
        if (!string.IsNullOrWhiteSpace(NewPassword))
            user.PasswordHash = _auth.HashPassword(NewPassword!);

        await _db.SaveChangesAsync();
        TempData["Flash"] = _t["users.saved"];
        return RedirectToPage("Index");
    }

    /// <summary>Admin resets a colleague's two-factor auth (lost device). Clears the secret + recovery
    /// codes; the user can enrol again. Enrolment itself is never done by an admin — only the reset.</summary>
    public async Task<IActionResult> OnPostResetTwoFactorAsync(int id)
    {
        var user = await _db.Users.FindAsync(id);
        if (user is null) return NotFound();

        await _twoFactor.DisableAsync(user);
        TempData["Flash"] = _t["users.2faResetDone"];
        return RedirectToPage("Edit", new { id });
    }
}
