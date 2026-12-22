using MatCMS.Cloud.Data;
using MatCMS.Cloud.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace MatCMS.Cloud.Pages;

/// <summary>
/// Second step of a two-factor login: the password was already verified by <see cref="LoginModel"/>,
/// which parked the pending identity in the <see cref="TwoFactorLoginCookie"/> and redirected here.
/// Turns a valid authenticator code (or a recovery code) into the real session. Anonymous and
/// rate-limited exactly like the password form.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting("login")]
public class Login2faModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuthService _auth;
    private readonly TwoFactorService _twoFactor;
    private readonly IDataProtectionProvider _dp;
    private readonly ILogger<Login2faModel> _log;
    private readonly Localizer _t;

    public Login2faModel(AppDbContext db, AuthService auth, TwoFactorService twoFactor, IDataProtectionProvider dp, ILogger<Login2faModel> log, Localizer t)
    {
        _db = db;
        _auth = auth;
        _twoFactor = twoFactor;
        _dp = dp;
        _log = log;
        _t = t;
    }

    [BindProperty] public string Code { get; set; } = "";
    public string? Error { get; private set; }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true) return Redirect("/admin");
        if (TwoFactorLoginCookie.Read(HttpContext, _dp) is null) return Redirect("/login?twofa=expired");
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var pending = TwoFactorLoginCookie.Read(HttpContext, _dp);
        if (pending is null) return Redirect("/login?twofa=expired");

        var user = await _db.Users.FindAsync(pending.UserId);
        if (user is null || !user.TwoFactorEnabled)
        {
            TwoFactorLoginCookie.Delete(HttpContext);
            return Redirect("/login");
        }

        // Too many wrong codes for this account recently (server-side, so a replayed cookie can't reset
        // it) → back to the password step.
        if (_twoFactor.IsLockedOut(user.Id))
        {
            TwoFactorLoginCookie.Delete(HttpContext);
            return Redirect("/login?twofa=locked");
        }

        if (string.IsNullOrWhiteSpace(Code) || !await _twoFactor.VerifySecondFactorAsync(user, Code))
        {
            _twoFactor.RegisterFailure(user.Id);
            if (_twoFactor.IsLockedOut(user.Id))
            {
                TwoFactorLoginCookie.Delete(HttpContext);
                return Redirect("/login?twofa=locked");
            }
            Error = _t["login.2fa.errCode"];
            return Page();
        }

        _twoFactor.ClearFailures(user.Id);
        TwoFactorLoginCookie.Delete(HttpContext);
        // A pending link of MatIdentity is taken only now, after the account's second factor.
        var identity = await LoginModel.TakeLinkAsync(HttpContext, _db, user, _log);
        await _auth.SignInAsync(HttpContext, user, pending.Remember, identity);
        return Redirect(Url.IsLocalUrl(pending.ReturnUrl) ? pending.ReturnUrl : "/admin");
    }
}
