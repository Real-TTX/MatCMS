using System.Security.Claims;
using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Cloud.Pages.Admin.Account;

/// <summary>
/// The signed-in cloud account's own page (Admin or Operator alike): identity, self-service password
/// change, and a link to two-factor setup. Personal settings live here — Users/* is an Admin managing
/// OTHER accounts. The current password is re-checked before a change so a hijacked cookie alone cannot
/// rotate it (no security stamp in v1, so the check is the guard). The folder is only "AdminOrOperator",
/// not "Admin", so an Operator can reach its own account.
/// </summary>
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuthService _auth;
    private readonly Localizer _t;

    public IndexModel(AppDbContext db, AuthService auth, Localizer t)
    {
        _db = db;
        _auth = auth;
        _t = t;
    }

    public User Account { get; private set; } = default!;
    public bool TwoFactorEnabled { get; private set; }

    [BindProperty] public string CurrentPassword { get; set; } = "";
    [BindProperty] public string NewPassword { get; set; } = "";
    [BindProperty] public string ConfirmPassword { get; set; } = "";

    private async Task<User?> CurrentUserAsync()
    {
        var id = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(id, out var uid) ? await _db.Users.FindAsync(uid) : null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await CurrentUserAsync();
        if (user is null) return Redirect("/login");
        Account = user;
        TwoFactorEnabled = user.TwoFactorEnabled;
        return Page();
    }

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        var user = await CurrentUserAsync();
        if (user is null) return Redirect("/login");

        // Passwords are never trimmed — leading/trailing spaces are legitimate characters.
        var next = NewPassword ?? "";
        if (!_auth.VerifyPassword(user, CurrentPassword ?? ""))
            TempData["FlashError"] = _t["account.errCurrentPassword"];
        else if (next.Length < 8)
            TempData["FlashError"] = _t["account.errPasswordShort"];
        else if (next != (ConfirmPassword ?? ""))
            TempData["FlashError"] = _t["account.errPasswordConfirm"];
        else if (_auth.VerifyPassword(user, next))
            TempData["FlashError"] = _t["account.errPasswordSame"];
        else
        {
            user.PasswordHash = _auth.HashPassword(next);
            await _db.SaveChangesAsync();
            TempData["Flash"] = _t["account.passwordChanged"];
        }
        return RedirectToPage();
    }

    /// <summary>The user's own colour scheme for the cloud's back office: light / dark / system.</summary>
    public async Task<IActionResult> OnPostAppearanceAsync(string? theme)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Redirect("/login");
        user.Theme = theme is "dark" or "system" ? theme : null;
        await _db.SaveChangesAsync();
        TempData["Flash"] = _t["account.appearanceSaved"];
        return RedirectToPage();
    }

    /// <summary>The theme button at the foot of the menu (system → light → dark): saves the colour scheme by fetch.</summary>
    public async Task<IActionResult> OnPostThemeAsync(string? theme)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        user.Theme = theme is "dark" or "system" ? theme : null;
        await _db.SaveChangesAsync();
        return new NoContentResult();
    }

}
