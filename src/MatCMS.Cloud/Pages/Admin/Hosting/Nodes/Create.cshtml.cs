using MatCMS.Cloud.Services;
using MatCMS.Cloud.Services.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Cloud.Pages.Admin.Hosting.Nodes;

/// <summary>Registers a node. Asks only for the name; the token and the start command are shown ONCE on the
/// node's page afterwards (TempData), everything else is edited there.</summary>
public class CreateModel : PageModel
{
    private readonly NodeService _nodes;
    private readonly Localizer _t;
    public CreateModel(NodeService nodes, Localizer t) { _nodes = nodes; _t = t; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(string? name)
    {
        var (node, token, err) = await _nodes.CreateAsync(name, HttpContext.RequestAborted);
        if (node is null)
        {
            TempData["FlashError"] = err;
            return RedirectToPage();
        }
        TempData["NodeCommand"] = _nodes.AgentCommand(node, token!);
        TempData["NodeCompose"] = _nodes.AgentCompose(node, token!);
        TempData["NodeComposeAgent"] = _nodes.AgentComposeAgentOnly(node, token!);
        TempData["Flash"] = _t["nodes.msg.created", node.Name];
        return RedirectToPage("Details", new { id = node.Id });
    }
}
