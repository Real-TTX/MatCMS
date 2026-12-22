using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Pages.Admin.Members;

/// <summary>Create (no id) or edit one site member. Password is required when creating and optional
/// when editing (left blank = keep the current one). Roles are ticked from the managed role list.</summary>
public class EditModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly MemberService _members;
    private readonly Localizer _t;
    public EditModel(AppDbContext db, MemberService members, Localizer t) { _db = db; _members = members; _t = t; }

    [BindProperty] public InputModel Input { get; set; } = new();
    public List<string> AllRoles { get; private set; } = new();
    public bool IsNew => Input.Id == 0;
    /// <summary>The member signs in with a second factor (only the owner turns it on; here it can only be switched off).</summary>
    public bool TwoFactorEnabled { get; private set; }
    public string? Error { get; private set; }

    public class InputModel
    {
        public int Id { get; set; }
        public string Username { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string? Email { get; set; }
        public string? Password { get; set; }
        public bool IsActive { get; set; } = true;
        public List<string> Roles { get; set; } = new();
    }

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        AllRoles = await _db.SiteRoles.AsNoTracking().OrderBy(r => r.Name).Select(r => r.Name).ToListAsync();
        if (id is int mid)
        {
            var m = await _db.SiteMembers.FindAsync(mid);
            if (m is null) return RedirectToPage("/Admin/Users/Index", new { tab = "members" });
            Input = new InputModel
            {
                Id = m.Id, Username = m.Username, DisplayName = m.DisplayName, Email = m.Email,
                IsActive = m.IsActive, Roles = m.Roles.ToList()
            };
            TwoFactorEnabled = m.TwoFactorEnabled;
        }
        return Page();
    }

    /// <summary>Lost phone: switches the member's second factor off; they sign in with the password and may set it up again.</summary>
    public async Task<IActionResult> OnPostResetTwoFactorAsync(int id, [FromServices] MemberTwoFactorService twoFactor)
    {
        var m = await _db.SiteMembers.FindAsync(id);
        if (m is null) return RedirectToPage("/Admin/Users/Index", new { tab = "members" });
        await twoFactor.DisableAsync(m);
        TempData["Flash"] = _t["members.twofaResetDone", string.IsNullOrWhiteSpace(m.DisplayName) ? m.Username : m.DisplayName];
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAsync()
    {
        AllRoles = await _db.SiteRoles.AsNoTracking().OrderBy(r => r.Name).Select(r => r.Name).ToListAsync();

        var username = (Input.Username ?? "").Trim();
        if (username.Length == 0)
        {
            Error = _t["members.errUsername"];
            return Page();
        }
        if (await _db.SiteMembers.AnyAsync(m => m.Username == username && m.Id != Input.Id))
        {
            Error = _t["members.errUsernameTaken", username];
            return Page();
        }

        var email = MemberService.NormalizeEmail(Input.Email);
        if (email.Length > 0 && !MemberService.IsValidEmail(email))
        {
            Error = _t["members.errEmail"];
            return Page();
        }
        if (email.Length > 0 && await _db.SiteMembers.AnyAsync(m => m.Email == email && m.Id != Input.Id))
        {
            Error = _t["members.errEmailTaken", email];
            return Page();
        }

        // Only roles that actually exist survive — a stale tick cannot invent a role.
        var roles = (Input.Roles ?? new()).Where(r => AllRoles.Contains(r)).Distinct();
        var rolesCsv = string.Join(",", roles);

        if (IsNew)
        {
            if (string.IsNullOrEmpty(Input.Password))
            {
                Error = _t["members.errPassword"];
                return Page();
            }
            _db.SiteMembers.Add(new SiteMember
            {
                Username = username,
                DisplayName = (Input.DisplayName ?? "").Trim(),
                // An address an administrator types in is vouched for by them: no confirmation mail needed.
                Email = email, EmailConfirmedAt = email.Length > 0 ? DateTime.UtcNow : null,
                PasswordHash = _members.HashPassword(Input.Password!),
                RolesCsv = rolesCsv,
                IsActive = Input.IsActive
            });
        }
        else
        {
            var m = await _db.SiteMembers.FindAsync(Input.Id);
            if (m is null) return RedirectToPage("/Admin/Users/Index", new { tab = "members" });
            m.Username = username;
            m.DisplayName = (Input.DisplayName ?? "").Trim();
            if (m.Email != email) { m.Email = email; m.EmailConfirmedAt = email.Length > 0 ? DateTime.UtcNow : null; }
            m.RolesCsv = rolesCsv;
            m.IsActive = Input.IsActive;
            // Blank password on edit = keep the existing one.
            if (!string.IsNullOrEmpty(Input.Password)) m.PasswordHash = _members.HashPassword(Input.Password!);
        }

        await _db.SaveChangesAsync();
        TempData["Flash"] = _t["members.saved"];
        return RedirectToPage("/Admin/Users/Index", new { tab = "members" });
    }
}
