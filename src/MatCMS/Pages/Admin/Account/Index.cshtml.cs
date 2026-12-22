using System.Security.Claims;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Pages.Admin.Account;

/// <summary>
/// The signed-in user's own account: identity, self-service password change, and a link to two-factor
/// setup. This is where PERSONAL settings live — Users/* is the admin managing OTHER accounts, and a
/// password change there does not require the current password. Here it does: the current password is
/// re-checked so a hijacked cookie alone cannot silently rotate the password (there is no security
/// stamp in v1, so the check is the guard).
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

    /// <summary>The user's own appearance: colour scheme (light/dark/system) and admin bar ("" = like the
    /// site, "on", "off").</summary>
    public async Task<IActionResult> OnPostAppearanceAsync(string? theme, string? adminBar)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Redirect("/login");
        user.Theme = theme is "dark" or "system" ? theme : null;
        user.AdminBar = adminBar is "on" or "off" ? adminBar : null;
        await _db.SaveChangesAsync();
        TempData["Flash"] = _t["account.appearanceSaved"];
        return RedirectToPage();
    }

    /// <summary>"Gesehen" in the dialog the admin layout shows when somebody else changed the maintenance mode (<see cref="MaintenanceNotice"/>).
    /// Back to the page the dialog was on; a state that changed meanwhile is not confirmed and the dialog comes again.</summary>
    public async Task<IActionResult> OnPostMaintenanceSeenAsync(string? fingerprint, string? returnUrl, string? go)
    {
        await HttpContext.RequestServices.GetRequiredService<MaintenanceNotice>().AcknowledgeAsync(User, fingerprint);
        if (go == "settings") return RedirectToPage("/Admin/Settings/Index", new { tab = "maintenance" });
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl!) : RedirectToPage("/Admin/Index");
    }

    /// <summary>The theme button at the foot of the menu (system → light → dark): saves the colour scheme
    /// alone, by fetch, and leaves the admin bar setting as it is (OnPostAppearance writes both).</summary>
    public async Task<IActionResult> OnPostThemeAsync(string? theme)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        user.Theme = theme is "dark" or "system" ? theme : null;
        await _db.SaveChangesAsync();
        return new NoContentResult();
    }
}
