using MatCMS.Cloud.Services;
using MatCMS.Shared;
using MatCMS.Shared.Ai;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatCMS.Cloud.Pages.Admin.Settings;

/// <summary>
/// One AI profile of the cloud (Einstellungen → KI → profile): create or edit. "Modelle laden" and "Testen" use the values in the
/// form, falling back to the stored key when the key field is empty (it is never sent to the page). The list, activating and
/// deleting are on the KI tab.
/// </summary>
public class AiProfileModel : PageModel
{
    private readonly AiProfileService _profiles;
    private readonly ChatGptAccounts _accounts;
    private readonly IHttpClientFactory _http;
    private readonly Localizer _t;

    public AiProfileModel(AiProfileService profiles, ChatGptAccounts accounts, IHttpClientFactory http, Localizer t)
    {
        _profiles = profiles; _accounts = accounts; _http = http; _t = t;
    }

    /// <summary>The sign-in of THIS profile (null while it is not saved yet).</summary>
    public ChatGptAuthService.Status? ChatGpt { get; private set; }

    private ChatGptAuthService? AccountOf(string? id) =>
        id is not null && _profiles.Get().Profiles.FirstOrDefault(p => p.Id == id) is { } p ? _accounts.For(AiProfileService.AccountOf(p)) : null;

    public AiProfileService.Profile Profile { get; private set; } = new();
    public bool IsNew { get; private set; }
    public bool IsActive { get; private set; }
    public bool HasKey => Profile.Key.Length > 0;
    public bool ChatGptConnected { get; private set; }
    public IReadOnlyList<ChatGptAuthService.ModelInfo> ChatGptModels { get; private set; } = Array.Empty<ChatGptAuthService.ModelInfo>();

    /// <summary>Starting points for the address — the providers people actually use, plus "own server".</summary>
    public static readonly (string Id, string Label, string Url, string ModelHint)[] Presets = MatCMS.Shared.Ai.AiPresets.All;

    public async Task<IActionResult> OnGetAsync(string? id)
    {
        var set = _profiles.Get();
        if (id is not null)
        {
            if (set.Profiles.FirstOrDefault(p => p.Id == id) is not { } found) return NotFound();
            Profile = found;
            IsActive = found.Id == set.ActiveId;
        }
        else IsNew = true;
        if (AccountOf(id) is { } account)
        {
            ChatGpt = await account.GetStatusAsync(poll: false, HttpContext.RequestAborted);
            ChatGptConnected = ChatGpt.Connected;
            if (ChatGptConnected) ChatGptModels = await account.ListModelsAsync(HttpContext.RequestAborted);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? id, string? name, string? kind, string? baseUrl, string? model, string? chatgptModel,
        string? apiKey, bool clearKey, bool activate)
    {
        if (id is not null && _profiles.Get().Profiles.All(p => p.Id != id)) return NotFound();
        var chat = kind == "chatgpt";
        var p = await _profiles.SaveAsync(new AiProfileService.Profile
        {
            Id = id ?? "", Name = name ?? "", Kind = chat ? "chatgpt" : "openai", BaseUrl = baseUrl ?? "", Model = (chat ? chatgptModel : model) ?? "",
        }, apiKey, clearKey, activate);
        TempData["Flash"] = activate ? _t["aiprof.savedActivated", p.Name] : _t["aiprof.saved", p.Name];
        // A ChatGPT profile that is not signed in yet comes back here: the sign-in is the next step, and it lives on this page.
        if (p.Kind == "chatgpt" && AccountOf(p.Id) is { } acc && !await acc.IsConnectedAsync(HttpContext.RequestAborted)) return RedirectToPage(new { id = p.Id });
        return RedirectToPage("Index", new { tab = "ai" });
    }

    // ---- the ChatGPT sign-in of this profile (device code; the page's chatgpt-login.js drives it) ----

    public async Task<IActionResult> OnPostChatGptStartAsync(string? id)
    {
        if (AccountOf(id) is not { } account) return new JsonResult(new { ok = false, error = _t["aiprof.errSaveFirst"] });
        var (pending, error) = await account.StartLoginAsync(HttpContext.RequestAborted);
        if (pending is null) return new JsonResult(new { ok = false, error });
        return new JsonResult(new { ok = true, status = ChatGptAuthService.StatusJson(await account.GetStatusAsync(poll: false, HttpContext.RequestAborted)) });
    }

    public async Task<IActionResult> OnGetChatGptStatusAsync(string? id) =>
        AccountOf(id) is { } account ? new JsonResult(ChatGptAuthService.StatusJson(await account.GetStatusAsync(poll: true, HttpContext.RequestAborted))) : new JsonResult(new { connected = false });

    public async Task<IActionResult> OnPostChatGptLogoutAsync(string? id)
    {
        if (AccountOf(id) is { } account) await account.LogoutAsync(HttpContext.RequestAborted);
        TempData["Flash"] = _t["aiprof.signedOut"];
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostModelsAsync(string? id, string? baseUrl, string? apiKey)
    {
        var key = string.IsNullOrWhiteSpace(apiKey) ? _profiles.KeyOf(id) : apiKey.Trim();
        var (models, error) = await ChatCompletionsClient.ListModelsAsync(_http.CreateClient(), baseUrl ?? "", key, HttpContext.RequestAborted);
        return new JsonResult(new { ok = models is not null, error, models = models?.Select(m => new { id = m.Id, name = m.Name, free = m.Free }) });
    }

    public async Task<IActionResult> OnPostTestAsync(string? id, string? kind, string? baseUrl, string? model, string? chatgptModel, string? apiKey)
    {
        var req = new AiRequest
        {
            Purpose = "test", MaxTokens = 1500,
            Messages =
            {
                new AiMessage { Role = "system", Content = "Antworte in einem kurzen deutschen Satz." },
                new AiMessage { Role = "user", Content = "Sag Hallo und nenne den Namen des Modells, das gerade antwortet." },
            },
        };
        AiResponse r;
        if (kind == "chatgpt")
            r = string.IsNullOrWhiteSpace(chatgptModel)
                ? new AiResponse { Ok = false, Error = _t["aiprof.errChatGptModel"] }
                : AccountOf(id) is { } account ? await account.CompleteAsync(chatgptModel.Trim(), req.Messages, HttpContext.RequestAborted)
                : new AiResponse { Ok = false, Error = _t["aiprof.errSignIn"] };
        else
        {
            var key = string.IsNullOrWhiteSpace(apiKey) ? _profiles.KeyOf(id) : apiKey.Trim();
            r = key.Length == 0 || string.IsNullOrWhiteSpace(model)
                ? new AiResponse { Ok = false, Error = _t["aiprof.errKeyModel"] }
                : await ChatCompletionsClient.CompleteAsync(_http.CreateClient(), baseUrl ?? "", key, model.Trim(), req, 16000, null, HttpContext.RequestAborted);
        }
        return new JsonResult(new { ok = r.Ok, text = r.Text, error = r.Error, model = r.Model });
    }
}
