using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>Logout is POST only (with a form token); GET goes back to the panel.</summary>
public sealed class LogoutModel(SignInManager<User> session) : PageModel
{
    public IActionResult OnGet() => Redirect(IdentitySetup.PanelPath);

    public async Task<IActionResult> OnPostAsync()
    {
        await session.SignOutAsync();
        return Redirect(IdentitySetup.PanelPath + "/login");
    }
}
