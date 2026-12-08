using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Panel sign-in: email + password, no "remember me". Which piece of information was wrong is not revealed: an unknown email, a wrong password,
/// a locked, inactive or passwordless account all get the same message and cost the same. Attempt, lockout and
/// concurrency rules are in LoginAudit; POST is limited to 5 per minute per IP (IdentitySetup).
/// </summary>
public sealed class LoginModel(SignInManager<User> session, LoginAudit audit) : PageModel
{
    public static readonly string SingleTipError =
        $"Could not sign in: the email or password is wrong. After {IdentitySetup.LockAttempt} failed attempts in a row the account is locked for " +
        $"{IdentitySetup.LockDuration.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes.";

    [BindProperty] public LoginForm Form { get; set; } = new();
    [BindProperty(SupportsGet = true, Name = "returnUrl")] public string? ReturnUrl { get; set; }
    public string? Error { get; private set; }
    public bool Determined { get; private set; }

    public IActionResult OnGet(bool determined = false)
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(Return());
        Determined = determined;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var email = Form.Email?.Trim() ?? "";
        var password = Form.Password ?? "";
        if (email.Length == 0 || password.Length == 0)
        {
            Error = "Email and password are required.";
            return Page();
        }

        var d = await audit.TryAsync(email, password);
        if (d.Status == LoginAudit.Status.Successful)
        {
            await session.SignInAsync(d.User!, isPersistent: false);
            return LocalRedirect(Return());
        }
        return Failed();
    }

    IActionResult Failed()
    {
        Error = SingleTipError;
        Form.Password = null;
        return Page();
    }

    /// <summary>The return address can only be inside the panel (no open redirect).</summary>
    string Return() =>
        !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
        && ReturnUrl.StartsWith(IdentitySetup.PanelPath, StringComparison.Ordinal)
        && !ReturnUrl.StartsWith(IdentitySetup.PanelPath + "/login", StringComparison.OrdinalIgnoreCase)
            ? ReturnUrl
            : IdentitySetup.PanelPath;

    public sealed class LoginForm
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
    }
}
