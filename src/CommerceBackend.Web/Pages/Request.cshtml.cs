using System.Text.RegularExpressions;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CommerceBackend.Web.Pages;

/// <summary>
/// Where the forms on the site are posted: POST /request (form token required). A scripted form sends "Accept: application/json"
/// and the reply is JSON ({ done, message, fields }); the page does not reload. For a form without scripts, success is POST-redirect-GET:
/// the user returns to the form's page and the success message is shown once in place of the form (TempData, carries no personal data). On an error without scripts
/// this page redraws the form with what was typed. Order: IP limit (429), invisible trap field (if filled, a success-like reply is given
/// without recording so the robot does not learn), start stamp (too fast or broken: 400), validation (400), record.
/// No GET (404).
/// </summary>
public sealed partial class RequestModel(CommerceDb db, RequestRecord record, RequestProtection protection, ILogger<RequestModel> log) : PageModel
{
    public const string ResultKey = "RequestSent";

    [BindProperty(Name = "type")] public string? Type { get; set; }
    [BindProperty(Name = "name")] public string? Name { get; set; }
    [BindProperty(Name = "phone")] public string? Phone { get; set; }
    [BindProperty(Name = "email")] public string? Email { get; set; }
    [BindProperty(Name = "company")] public string? Company { get; set; }
    [BindProperty(Name = "product")] public string? Products { get; set; }
    [BindProperty(Name = "message")] public string? MessageField { get; set; }
    /// <summary>Invisible trap field (honeypot): a human leaves it empty.</summary>
    [BindProperty(Name = "web")] public string? Web { get; set; }
    [BindProperty(Name = "stamp")] public string? Stamp { get; set; }
    [BindProperty(Name = "source")] public string? Source { get; set; }
    [BindProperty(Name = "return")] public string? Return { get; set; }

    /// <summary>Error screen without scripts: the general message and (on a validation error) the form to redraw.</summary>
    public string? ErrorMessage { get; private set; }
    public string ReturnPath { get; private set; } = "/";

    public static string SuccessMessage(RequestType type) => type == RequestType.Quote
        ? "Your quote request has reached us, thank you. Our team will get back to you shortly."
        : "Your message has reached us, thank you. Our team will get back to you shortly.";

    [GeneratedRegex("^k-[a-z0-9-]{1,80}$")]
    private static partial Regex SourcePattern();

    bool JsonRequested => Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        ReturnPath = SiteWithinPath(Return);
        var source = Source is { } k && SourcePattern().IsMatch(k) ? k : null;
        var type = RequestValidator.TypeResolve(Type) ?? RequestType.Contact;

        var ip = IdentitySetup.AttemptKey(HttpContext.Connection.RemoteIpAddress);
        if (!protection.IpPermissionVar(ip))
        {
            log.LogWarning("Request form: IP submission limit exceeded.");
            Response.Headers.RetryAfter = ((int)RequestProtection.IpWindow.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Error(StatusCodes.Status429TooManyRequests,
                "Too many submissions in a short time. Please try again in a few minutes or call us.");
        }

        if (!string.IsNullOrEmpty(Web))
        {
            log.LogInformation("Request form: trap field was filled, not recorded.");
            return Success(type, source);
        }

        switch (protection.StampAudit(Stamp))
        {
            case RequestProtection.StampResult.Broken:
                return Error(StatusCodes.Status400BadRequest, "The form may have expired. Reload the page and send it again.");
            case RequestProtection.StampResult.ManyFast:
                return Error(StatusCodes.Status400BadRequest, "The form was sent too fast. Please wait a few seconds and send it again.");
        }

        var (data, errors) = RequestValidator.Validate(new RequestInput(Type, Name, Phone, Email, Company, Products, MessageField));
        if (data is null)
            return Error(StatusCodes.Status400BadRequest, errors.GetValueOrDefault("") ?? "The form has a missing or faulty field; fix the marked fields and send it again.",
                errors);

        var t = await record.SaveAsync(db, data, ReturnPath, protection.IpSummary(ip), ct);
        log.LogInformation("New request #{Id} ({Type}).", t.Id, t.Type);
        return Success(t.Type, source);
    }

    IActionResult Success(RequestType type, string? source)
    {
        if (JsonRequested) return new JsonResult(new { done = true, message = SuccessMessage(type) });
        if (source is not null) TempData[ResultKey] = source;
        return LocalRedirect(ReturnPath + (source is null ? "" : "#" + source));
    }

    IActionResult Error(int code, string message, IReadOnlyDictionary<string, string>? errors = null)
    {
        var fields = errors?.Where(x => x.Key.Length > 0).ToDictionary(x => x.Key, x => x.Value) ?? [];
        if (JsonRequested) return new JsonResult(new { done = false, message, fields }) { StatusCode = code };

        Response.StatusCode = code;
        ErrorMessage = message;
        ViewData["Title"] = "Your message could not be sent";
        ViewData["Robots"] = "noindex";
        return Page();
    }

    /// <summary>The page to return to: only a site path ("/contact"); the query and fragment are dropped, and the home page is used for an invalid address.</summary>
    public static string SiteWithinPath(string? returnValue)
    {
        if (string.IsNullOrWhiteSpace(returnValue)) return "/";
        var path = returnValue.Trim();
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal)
            || path.Length > CommerceDb.PathLength || path.Any(char.IsControl) || path.Any(char.IsWhiteSpace))
            return "/";
        return path;
    }
}
