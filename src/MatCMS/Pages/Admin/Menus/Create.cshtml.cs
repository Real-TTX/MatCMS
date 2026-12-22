using MatCMS.Data;
using MatCMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PageEntity = MatCMS.Models.Page;

namespace MatCMS.Pages.Admin.Menus;

public class CreateModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly MatCMS.Services.Localizer _t;
    public CreateModel(AppDbContext db, MatCMS.Services.Localizer t) { _db = db; _t = t; }

    [BindProperty] public string Menu { get; set; } = "header";
    [BindProperty] public string? Locale { get; set; }
    [BindProperty] public string? Label { get; set; }
    [BindProperty] public string? Url { get; set; }
    [BindProperty] public string? Icon { get; set; }
    [BindProperty] public bool OpenInNewTab { get; set; }
    [BindProperty] public string? Visibility { get; set; }
    [BindProperty] public int? ParentId { get; set; }

    /// <summary>The resolved content language the new item is created in (route/hidden value, else default).</summary>
    public string TargetLocale =>
        MatCMS.Services.Localizer.IsSupported(Locale) ? Locale!.Trim().ToLowerInvariant() : MatCMS.Services.Localizer.DefaultCulture;

    public List<PageEntity> Pages { get; private set; } = new();
    public List<Menu> Menus { get; private set; } = new();
    public List<MenuItem> ParentOptions { get; private set; } = new();
    public Dictionary<int, int> ParentDepths { get; private set; } = new();
    public int? MenuId { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(string? menu, string? locale)
    {
        await LoadListsAsync();
        if (!string.IsNullOrEmpty(menu) && Menus.Any(m => m.Key == menu)) Menu = menu;
        if (MatCMS.Services.Localizer.IsSupported(locale)) Locale = locale;
        MenuId = Menus.FirstOrDefault(m => m.Key == Menu)?.Id;
        await LoadParentOptionsAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadListsAsync();
        var label = (Label ?? "").Trim();
        var url = (Url ?? "").Trim();
        if (!Menus.Any(m => m.Key == Menu)) Menu = Menus.FirstOrDefault()?.Key ?? "header";
        MenuId = Menus.FirstOrDefault(m => m.Key == Menu)?.Id;
        await LoadParentOptionsAsync();

        if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(url))
        {
            Error = _t["menus.errLabelTarget"];
            return Page();
        }
        // "plugin:shop.cart" stands for a piece a plugin offers; it must be one that exists, else the item would silently never show.
        if (url.StartsWith("plugin:", StringComparison.Ordinal) && !HttpContext.RequestServices.GetRequiredService<MatCMS.Services.Plugins.PluginContributions>().HasMenuElement(url["plugin:".Length..]))
        {
            Error = _t["menus.errElement"];
            return Page();
        }

        var max = await _db.MenuItems.Where(m => m.Menu == Menu)
            .Select(m => (int?)m.SortOrder).MaxAsync() ?? -1;

        // Only accept a parent that is a real item in this same menu (locale defaults to the new item's).
        var parent = ParentId is int pid ? ParentOptions.FirstOrDefault(o => o.Id == pid) : null;

        _db.MenuItems.Add(new MenuItem
        {
            Menu = Menu,
            Label = label,
            Url = url,
            Icon = MatCMS.Content.MenuIcons.IsValid(Icon) ? Icon : null,
            OpenInNewTab = OpenInNewTab,
            Visibility = MenuItem.NormaliseVisibility(Visibility),
            ParentId = parent?.Id,
            SortOrder = max + 1,
            Locale = TargetLocale
        });
        await _db.SaveChangesAsync();

        TempData["Flash"] = _t["menus.itemAdded"];
        return MenuId is int mid ? RedirectToPage("EditMenu", new { id = mid, locale = TargetLocale }) : RedirectToPage("Index");
    }

    private async Task LoadListsAsync()
    {
        Pages = await _db.Pages.OrderBy(p => p.Title).ToListAsync();
        Menus = await _db.Menus.OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToListAsync();
    }

    // Offer the target locale's items as parents, whatever their level (a new item nests only under its own language), in tree order.
    private async Task LoadParentOptionsAsync()
    {
        var items = await _db.MenuItems.Where(m => m.Menu == Menu && m.Locale == TargetLocale).OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToListAsync();
        var choices = MatCMS.Content.MenuTree.ParentChoices(items);
        ParentOptions = choices.Select(c => c.Item).ToList();
        ParentDepths = choices.ToDictionary(c => c.Item.Id, c => c.Depth);
    }
}
