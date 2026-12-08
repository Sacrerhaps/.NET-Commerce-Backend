using System.Globalization;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Staff account operations: the panel's Users page and the admin-add command of CommerceBackend.Seed use the same code.
/// A password is never entered by anyone else: the account is created without a password, and the person sets it through a single-use link.
/// </summary>
public static class StaffOperations
{
    public const string PasswordPage = "/admin/password-set";

    /// <summary>The token in the link: "&lt;user id&gt;.&lt;token&gt;" (token is base64url, contains no dot).</summary>
    public static string ConnectionPath(int userId, string token) =>
        PasswordPage + "?token=" + userId.ToString(CultureInfo.InvariantCulture) + "." + token;

    public static (int UserId, string Token)? TokenResolve(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var nokta = token.IndexOf('.');
        if (nokta <= 0 || nokta == token.Length - 1) return null;
        return int.TryParse(token.AsSpan(0, nokta), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? (id, token[(nokta + 1)..])
            : null;
    }

    /// <summary>New password setup link (path relative to the site root). The previous link becomes invalid.</summary>
    public static async Task<string> ConnectionGenerateAsync(UserManager<User> m, User k) =>
        ConnectionPath(k.Id, await m.GeneratePasswordResetTokenAsync(k));

    /// <summary>
    /// Forgot password: if the address belongs to an active staff member and the rate limit (StaffEmails.SendableAsync) allows it,
    /// a new single-use link is queued by email; the previous link becomes invalid, the existing password does not change.
    /// In every other case nothing is written. The result is for tests only: the screen gives the same response in every case.
    /// </summary>
    public static async Task<bool> PasswordLinkSendAsync(UserManager<User> m, CommerceDb db, SiteAddress site, string email,
        DateTime now, CancellationToken ct = default)
    {
        if (await m.FindByEmailAsync(email.Trim()) is not { Active: true } k) return false;
        if (!await StaffEmails.SendableAsync(db, k.Email!, now, ct)) return false;
        var connection = site.Absolute(await ConnectionGenerateAsync(m, k));
        var clock = PasswordSettingProvider.Validity.TotalHours.ToString("0", CultureInfo.InvariantCulture);
        var row = OutgoingEmail.Enqueue(db, k.Email!, "Commerce panel: your password reset link",
            $"Hello {k.NameSurname},\n\nA password reset was requested for the Commerce admin panel. Set your new password using the link below. "
            + $"The link is valid for {clock} hours and can be used only once.\n\n{connection}\n\n"
            + "If you did not make this request, ignore this email; your password will not change.",
            StaffEmails.PanelPassword, "Staff:" + k.Id.ToString(CultureInfo.InvariantCulture));
        row.Time = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Creates a staff account without a password and assigns the roles. On failure the user is null and the errors are in the result.</summary>
    public static async Task<(User? User, IdentityResult Result)> StaffAddAsync(
        UserManager<User> m, string email, string nameSurname, IEnumerable<string> roles)
    {
        var k = new User
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            NameSurname = nameSurname.Trim(),
            Active = true,
        };
        var result = await m.CreateAsync(k);
        if (!result.Succeeded) return (null, result);
        var selected = roles.Where(r => AppRoles.All.Contains(r)).Distinct().ToList();
        if (selected.Count > 0)
        {
            result = await m.AddToRolesAsync(k, selected);
            if (!result.Succeeded) return (null, result);
        }
        return (k, IdentityResult.Success);
    }

    /// <summary>Number of active staff in the Admin role (the last admin is protected).</summary>
    public static async Task<int> ActiveAdminCountAsync(UserManager<User> m) =>
        (await m.GetUsersInRoleAsync(AppRoles.Admin)).Count(x => x.Active);

    public static async Task<bool> LastActiveAdminIsAsync(UserManager<User> m, User k) =>
        k.Active && await m.IsInRoleAsync(k, AppRoles.Admin) && await ActiveAdminCountAsync(m) <= 1;

    /// <summary>Admin-add result: the link path and whether the account was newly created.</summary>
    public sealed record AdminResult(User User, bool New, string ConnectionPath);

    /// <summary>
    /// First admin (or recovery): creates the account with the Admin role if the email does not exist; otherwise makes the staff account an Admin if needed,
    /// activates it and unlocks it. In both cases it produces a new single-use link (invalidating the previous one).
    /// </summary>
    public static async Task<(AdminResult? Result, IReadOnlyList<string> Errors)> AdminPrepareAsync(
        UserManager<User> m, string email, string nameSurname)
    {
        var k = await m.FindByEmailAsync(email.Trim());
        var newValue = k is null;
        if (k is null)
        {
            var (added, result) = await StaffAddAsync(m, email, nameSurname, [AppRoles.Admin]);
            if (added is null) return (null, result.Errors.Select(e => e.Description).ToList());
            k = added;
        }
        else
        {
            if (!await m.IsInRoleAsync(k, AppRoles.Admin))
            {
                var r = await m.AddToRoleAsync(k, AppRoles.Admin);
                if (!r.Succeeded) return (null, r.Errors.Select(e => e.Description).ToList());
            }
            if (!k.Active)
            {
                k.Active = true;
                var r = await m.UpdateAsync(k);
                if (!r.Succeeded) return (null, r.Errors.Select(e => e.Description).ToList());
            }
            if (k.LockoutEnd is not null || k.AccessFailedCount > 0)
            {
                await m.SetLockoutEndDateAsync(k, null);
                await m.ResetAccessFailedCountAsync(k);
            }
        }

        var path = await ConnectionGenerateAsync(m, k);
        return (new AdminResult(k, newValue, path), []);
    }

    /// <summary>Staff list + roles (in a single query).</summary>
    public static async Task<Dictionary<int, List<string>>> RolesAsync(CommerceDb db) =>
        (await (from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                select new { ur.UserId, r.Name }).ToListAsync())
        .GroupBy(x => x.UserId)
        .ToDictionary(g => g.Key, g => g.Select(x => x.Name!).OrderBy(x => Array.IndexOf(AppRoles.All, x)).ToList());
}
