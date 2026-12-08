using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Password setup through a single-use, expiring link (/admin/password-set?token=&lt;id&gt;.&lt;token&gt;).
/// The link is produced from the admin panel, or for the first admin by CommerceBackend.Seed admin-add. An invalid link returns 400.
/// </summary>
public sealed class PasswordSetModel(UserManager<User> users) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Token { get; set; }
    [BindProperty] public PasswordForm Form { get; set; } = new();
    public bool Invalid { get; private set; }
    public string NameSurname { get; private set; } = "";
    public List<string> Errors { get; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ValidAsync() is not var (k, _)) return InvalidPage();
        NameSurname = k.NameSurname;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await ValidAsync() is not var (k, token)) return InvalidPage();
        NameSurname = k.NameSurname;
        if (string.IsNullOrEmpty(Form.Password))
            Errors.Add("A password is required.");
        else if (Form.Password != Form.Repeat)
            Errors.Add("The two passwords do not match.");
        else
        {
            // The token is verified again; the password rules apply here. On success the security stamp changes: the link is consumed.
            var result = await users.ResetPasswordAsync(k, token, Form.Password);
            Errors.AddRange(result.Errors.Select(e => e.Description));
        }
        if (Errors.Count > 0)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        await PasswordSettingProvider.DeleteAsync(users, k);
        await users.SetLockoutEndDateAsync(k, null);
        await users.ResetAccessFailedCountAsync(k);
        return Redirect(IdentitySetup.PanelPath + "/login?determined=true");
    }

    /// <summary>Whether the link belongs to an active staff member, has not expired and has not been used.</summary>
    async Task<(User User, string Token)?> ValidAsync()
    {
        if (StaffOperations.TokenResolve(Token) is not var (id, token)) return null;
        var k = await users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        if (k is null || !k.Active) return null;
        var valid = await users.VerifyUserTokenAsync(k, users.Options.Tokens.PasswordResetTokenProvider,
            UserManager<User>.ResetPasswordTokenPurpose, token);
        return valid ? (k, token) : null;
    }

    IActionResult InvalidPage()
    {
        Invalid = true;
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return Page();
    }

    public sealed class PasswordForm
    {
        public string? Password { get; set; }
        public string? Repeat { get; set; }
    }
}
