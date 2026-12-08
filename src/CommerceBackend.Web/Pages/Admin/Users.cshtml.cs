using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Staff management (Admin only): add (passwordless + single-use link), change roles, deactivate / activate,
/// unlock, generate a new link. Rules: a person cannot deactivate themselves or remove their own Admin role; the last active admin
/// cannot be deactivated or lose the Admin role. Accounts are never deleted.
/// Concurrency: every change runs in order (OperationOrder.Admin) and in a single database transaction (Sorted); another admin's
/// operation cannot slip in between the last admin check and the change.
/// </summary>
[Guide("users")]
public sealed class UsersModel(UserManager<User> users, CommerceDb db, SiteAddress site, OperationOrder order, TimeProvider clock)
    : PageModel
{
    public sealed record Row(int Id, string NameSurname, string Email, List<string> AppRoles, bool Active, DateTimeOffset? LockEnd,
        bool Locked, bool PasswordVar, DateTime? LastLogin, bool Ben);

    public sealed class NewStaff
    {
        public string? Email { get; set; }
        public string? NameSurname { get; set; }
        public List<string> AppRoles { get; set; } = [];
    }

    public List<Row> List { get; private set; } = [];
    [BindProperty] public NewStaff New { get; set; } = new();
    /// <summary>Info shown after the redirect (once).</summary>
    [TempData] public string? Info { get; set; }
    /// <summary>Info shown in the same response (operations that generate a link do not redirect: the link is not stored anywhere).</summary>
    public string? Message { get; private set; }
    public string? Error { get; private set; }
    public string? Connection { get; private set; }
    public string? ConnectionWhom { get; private set; }
    public double ValidityClock => PasswordSettingProvider.Validity.TotalHours;

    int MineId => int.Parse(users.GetUserId(User)!, CultureInfo.InvariantCulture);

    public Task OnGetAsync() => UploadAsync();

    public Task<IActionResult> OnPostAddAsync() => SortedAsync(AddAsync);

    async Task<IActionResult> AddAsync()
    {
        var email = New.Email?.Trim() ?? "";
        var name = New.NameSurname?.Trim() ?? "";
        if (name.Length == 0 || name.Length > 128 || email.Length == 0 || !new EmailAddressAttribute().IsValid(email))
            return await RejectAsync("A name and a valid email are required.");

        var (k, result) = await StaffOperations.StaffAddAsync(users, email, name, New.AppRoles);
        if (k is null) return await RejectAsync(string.Join(" ", result.Errors.Select(e => e.Description)));

        await ConnectionPrepareAsync(k);
        Message = $"{k.NameSurname} was added. The password setup link is being emailed; if it does not arrive, pass on the link below.";
        New = new();
        await UploadAsync();
        return Page();
    }

    public Task<IActionResult> OnPostConnectionAsync(int id) => SortedAsync(() => ConnectionAsync(id));

    async Task<IActionResult> ConnectionAsync(int id)
    {
        if (await FindAsync(id) is not { } k) return NotFound();
        if (!k.Active) return await RejectAsync("A link cannot be generated for an inactive account; activate it first.");
        await ConnectionPrepareAsync(k);
        Message = $"A new link is being emailed to {k.NameSurname}; the previous link no longer works.";
        await UploadAsync();
        return Page();
    }

    public Task<IActionResult> OnPostInactiveAsync(int id) => SortedAsync(() => InactiveAsync(id));

    async Task<IActionResult> InactiveAsync(int id)
    {
        if (await FindAsync(id) is not { } k) return NotFound();
        if (k.Id == MineId) return await RejectAsync("You cannot deactivate your own account.");
        if (await StaffOperations.LastActiveAdminIsAsync(users, k))
            return await RejectAsync("The last active admin cannot be deactivated; add another admin first.");
        if (k.Active)
        {
            k.Active = false;
            if (await users.UpdateAsync(k) is { Succeeded: false } r) return await RejectAsync(Errors(r));
            // Ends the open session and invalidates a pending password link.
            if (await users.UpdateSecurityStampAsync(k) is { Succeeded: false } d) return await RejectAsync(Errors(d));
        }
        Info = $"{k.NameSurname} was deactivated; their open session was closed.";
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostActiveAsync(int id) => SortedAsync(() => ActiveAsync(id));

    async Task<IActionResult> ActiveAsync(int id)
    {
        if (await FindAsync(id) is not { } k) return NotFound();
        if (!k.Active)
        {
            k.Active = true;
            if (await users.UpdateAsync(k) is { Succeeded: false } r) return await RejectAsync(Errors(r));
        }
        Info = $"{k.NameSurname} was activated.";
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostLockOpenAsync(int id) => SortedAsync(() => LockOpenAsync(id));

    async Task<IActionResult> LockOpenAsync(int id)
    {
        if (await FindAsync(id) is not { } k) return NotFound();
        // If a concurrent login attempt changed the record (stamp conflict) this is not a 500; the error says "try again".
        if (await users.SetLockoutEndDateAsync(k, null) is { Succeeded: false } r1) return await RejectAsync(Errors(r1));
        if (await users.ResetAccessFailedCountAsync(k) is { Succeeded: false } r2) return await RejectAsync(Errors(r2));
        Info = $"{k.NameSurname} was unlocked.";
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostRolesAsync(int id, List<string> roles) => SortedAsync(() => RolesAsync(id, roles));

    async Task<IActionResult> RolesAsync(int id, List<string> roles)
    {
        if (await FindAsync(id) is not { } k) return NotFound();
        var newValue = roles.Where(AppRoles.All.Contains).Distinct().ToList();
        var old = (await users.GetRolesAsync(k)).ToList();
        if (old.Contains(AppRoles.Admin) && !newValue.Contains(AppRoles.Admin))
        {
            if (k.Id == MineId)
                return await RejectAsync("You cannot remove your own Admin role; another admin can do it.");
            if (await StaffOperations.LastActiveAdminIsAsync(users, k))
                return await RejectAsync("The Admin role of the last active admin cannot be removed; add another admin first.");
        }

        var removed = old.Except(newValue).ToList();
        var entering = newValue.Except(old).ToList();
        if (removed.Count > 0 && await users.RemoveFromRolesAsync(k, removed) is { Succeeded: false } r1) return await RejectAsync(Errors(r1));
        if (entering.Count > 0 && await users.AddToRolesAsync(k, entering) is { Succeeded: false } r2) return await RejectAsync(Errors(r2));
        Info = removed.Count + entering.Count > 0 ? $"Roles saved for {k.NameSurname}." : "No change in roles.";
        return RedirectToPage();
    }

    /// <summary>
    /// Runs changes one at a time and in a single transaction: take the turn, open the transaction, read the record fresh, check, write, commit. A rejected operation (Error
    /// set) is rolled back. SQL Server's retry strategy accepts a user transaction only this way; on a retry
    /// everything is read again from the start.
    /// </summary>
    async Task<IActionResult> SortedAsync(Func<Task<IActionResult>> operation)
    {
        using var _ = await order.TakeAsync(OperationOrder.Admin);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            Error = null;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var result = await operation();
            if (Error is null) await tx.CommitAsync();
            return result;
        });
    }

    async Task<User?> FindAsync(int id) =>
        await users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture)) is { } k ? k : null;

    async Task ConnectionPrepareAsync(User k)
    {
        Connection = site.Absolute(await StaffOperations.ConnectionGenerateAsync(users, k));
        ConnectionWhom = $"{k.NameSurname} <{k.Email}>";
        var clock = ValidityClock.ToString("0", CultureInfo.InvariantCulture);
        OutgoingEmail.Enqueue(db, k.Email!, "Commerce panel: set your password",
            $"Hello {k.NameSurname},\n\nYour account for the Commerce admin panel is ready. Set your password using the link below. "
            + $"The link is valid for {clock} hours and can be used only once.\n\n{Connection}\n\n"
            + "If you were not expecting this email, ignore it.",
            StaffEmails.StaffInvite, $"Staff:{k.Id.ToString(CultureInfo.InvariantCulture)}");
        await db.SaveChangesAsync();
    }

    async Task<IActionResult> RejectAsync(string error)
    {
        Error = error;
        // A half-finished change is rolled back; the list should show the real state.
        if (db.Database.CurrentTransaction is { } tx) await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        Response.StatusCode = StatusCodes.Status400BadRequest;
        await UploadAsync();
        return Page();
    }

    static string Errors(IdentityResult r) => string.Join(" ", r.Errors.Select(e => e.Description));

    async Task UploadAsync()
    {
        var now = clock.GetUtcNow();
        var roles = await StaffOperations.RolesAsync(db);
        var ben = MineId;
        var contacts = await db.Users.AsNoTracking().ToListAsync();
        List = contacts
            .OrderByDescending(x => x.Active).ThenBy(x => x.NameSurname, StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), true))
            .Select(x => new Row(x.Id, x.NameSurname, x.Email ?? "", roles.GetValueOrDefault(x.Id) ?? [], x.Active, x.LockoutEnd,
                x.LockoutEnd > now, x.PasswordHash is not null, x.LastLogin, x.Id == ben))
            .ToList();
    }
}
