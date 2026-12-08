using System.ComponentModel.DataAnnotations;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Forgot password for the panel. Whatever the address, the same "we sent it" screen is shown: an unknown, inactive or rate-limited
/// address gets no link but does not reveal it. The link is the single-use link that PasswordSet accepts.
/// POST is limited to 5 per minute per IP (PanelPermission.Open, login limit); for the same address one email per 2 minutes, at most 5 per day.
/// </summary>
public sealed class ForgotPasswordModel(UserManager<User> users, CommerceDb db, SiteAddress site, OperationOrder order, TimeProvider clock)
    : PageModel
{
    const string SentKey = "PanelPasswordSent";

    [BindProperty] public string? Email { get; set; }
    public bool Sent { get; private set; }
    public string? Error { get; private set; }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(IdentitySetup.PanelPath);
        Sent = TempData[SentKey] is true;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var e = Email?.Trim() ?? "";
        if (e.Length == 0 || e.Length > 256 || !new EmailAddressAttribute().IsValid(e))
        {
            Error = "Enter a valid email address.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        // The same order as when an admin generates a link from the panel, so that it does not touch the same account's token.
        using (await order.TakeAsync(OperationOrder.Admin))
            await StaffOperations.PasswordLinkSendAsync(users, db, site, e, clock.GetUtcNow().UtcDateTime, ct);

        TempData[SentKey] = true;
        return LocalRedirect(IdentitySetup.PanelPath + "/forgot-password");
    }
}
