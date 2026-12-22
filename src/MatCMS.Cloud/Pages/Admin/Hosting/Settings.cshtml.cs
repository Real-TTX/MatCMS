using MatCMS.Cloud.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Cloud.Pages.Admin.Hosting;

/// <summary>
/// Hosting → Einstellungen: what applies to hosting as a whole — the module switch and automatic updates. What
/// belongs to one machine (proxy, ports, naming, Docker) is on that host's page under Hosting → Hosts.
/// </summary>
public class SettingsModel : PageModel
{
    private readonly CloudContext _cloud;
    private readonly Localizer _t;
    public SettingsModel(CloudContext cloud, Localizer t) { _cloud = cloud; _t = t; }

    public bool ModuleEnabled => _cloud.Flag(SettingKeys.HostingEnabled);
    public bool AutoUpdate => _cloud.Flag(SettingKeys.AutoUpdateLocal);

    public void OnGet() { }

    /// <summary>The module switch. Off hides provisioning, nodes, Domains and the edge proxy; the container actions,
    /// updates and "Dieser Host"'s page stay, because they predate the module.</summary>
    public async Task<IActionResult> OnPostModuleAsync(bool hostingEnabled)
    {
        await _cloud.SaveAsync(new Dictionary<string, string?> { [SettingKeys.HostingEnabled] = hostingEnabled ? "1" : "0" });
        TempData["Flash"] = _t[hostingEnabled ? "hosting.msg.moduleOn" : "hosting.msg.moduleOff"];
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAutoAsync(bool autoUpdate)
    {
        await _cloud.SaveAsync(new Dictionary<string, string?> { [SettingKeys.AutoUpdateLocal] = autoUpdate ? "1" : "0" });
        TempData["Flash"] = _t[autoUpdate ? "hosting.msg.autoOn" : "hosting.msg.autoOff"];
        return RedirectToPage();
    }
}
