using System.Reflection;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Panel;

/// <summary>The in-panel guide article of the screen (the "key" in Guide/*.md). Present on every panel page.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class GuideAttribute(string key) : Attribute
{
    public string Key { get; } = key;

    public static string? Find(Type? type) => type?.GetCustomAttribute<GuideAttribute>(inherit: false)?.Key;
}

/// <summary>
/// Base class of panel screens. A POST:
///   1. runs in a single database transaction: on error or conflict nothing is written;
///   2. on success PRG: redirects to the same page and shows the notification once;
///   3. concurrency: the form carries the version (UpdateDate) from when it was opened; if someone else wrote in between, nothing is saved and
///      the "Changed after you opened it" message is shown;
///   4. gives the guide key from the [Guide("...")] attribute; the panel layout links the Guide button at the bottom right to it.
/// </summary>
public abstract class PanelPageModel(CommerceDb db) : PageModel
{
    protected CommerceDb Db { get; } = db;

    public string? GuideKey => GuideAttribute.Find(GetType());

    /// <summary>PRG notification (shown once after the redirect).</summary>
    [TempData] public string? Info { get; set; }

    /// <summary>Error shown in the same response (validation, rule). While set, nothing has been written.</summary>
    public string? Error { get; protected set; }

    /// <summary>Message of a concurrency conflict (while set, nothing has been written).</summary>
    public string? Conflict { get; private set; }

    /// <summary>The version from when the form was opened (hidden field "Version"; the value is written with VersionValue).</summary>
    [BindProperty] public long? Version { get; set; }

    /// <summary>The value sent by the confirmation dialog ("yes" or the text that had to be typed).</summary>
    [BindProperty(Name = "Confirmation")] public string? Confirmation { get; set; }

    /// <summary>The value to write into the form's hidden "Version" field.</summary>
    public static long VersionValue(ITimeStamped entity) => entity.UpdateDate.Ticks;

    /// <summary>Whether the confirmation dialog was sent (exactly the required text if one had to be typed).</summary>
    protected bool ConfirmationGiven(string? towrite = null) =>
        towrite is null ? Confirmation is "yes" : string.Equals(Confirmation?.Trim(), towrite, StringComparison.Ordinal);

    /// <summary>
    /// Runs the POST inside a database transaction.
    /// <paramref name="apply"/>: reads data (the ChangeTracker starts empty; on a retry it is called again from the start), checks the version with VersionAudit,
    /// changes things, calls SaveChangesAsync and returns the success message. On a rule violation it fills Error (or
    /// ModelState) and returns null: the operation is rolled back.
    /// <paramref name="againShow"/>: on error or conflict redraws the form (loads the view data and returns Page());
    /// the status code is set to 400 (error) or 409 (conflict).
    /// <paramref name="after"/>: redirect after success (the same page with the same route values if not given).
    /// </summary>
    protected async Task<IActionResult> OperationAsync(Func<Task<string?>> apply, Func<Task<IActionResult>> againShow, Func<IActionResult>? after = null)
    {
        var strategy = Db.Database.CreateExecutionStrategy();
        var (message, conflicted) = await strategy.ExecuteAsync(async () =>
        {
            Db.ChangeTracker.Clear();
            Error = null;
            await using var operation = await Db.Database.BeginTransactionAsync();
            try
            {
                var m = await apply();
                if (m is null || Error is not null || !ModelState.IsValid)
                {
                    await operation.RollbackAsync();
                    return new OperationResult(null, false);
                }
                await operation.CommitAsync();
                return new OperationResult(m, false);
            }
            catch (Exception ex) when (ex is PanelConflict or DbUpdateConcurrencyException)
            {
                await operation.RollbackAsync();
                return new OperationResult(null, true);
            }
            catch (PanelFormBroken)
            {
                await operation.RollbackAsync();
                Error = "The form arrived missing or broken; nothing was saved. Refresh the page and try again.";
                return new OperationResult(null, false);
            }
        });

        if (conflicted)
        {
            Db.ChangeTracker.Clear();
            Conflict = ConflictMessage;
            Response.StatusCode = StatusCodes.Status409Conflict;
            return await againShow();
        }
        if (message is null)
        {
            Db.ChangeTracker.Clear();
            if (Error is null && ModelState.IsValid) Error = "The operation could not be completed; nothing was saved.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return await againShow();
        }

        Info = message;
        return after?.Invoke() ?? RedirectToPage();
    }

    sealed record OperationResult(string? Message, bool Conflicted);

    public const string ConflictMessage = "The record changed after you opened this page. Your changes were not saved; refresh the page and enter them again.";

    /// <summary>
    /// Compares the form's version with the record's version. If different it throws PanelConflict (OperationAsync catches it, nothing
    /// is written). If the same it advances the record's version: even if child rows (images, variants...) change, the record itself is updated,
    /// and if someone else writes before the save the database rejects it (DbUpdateConcurrencyException, the same conflict screen).
    /// On product tabs the version is the product itself: VersionAudit(product).
    /// </summary>
    protected void VersionAudit<T>(T entity, long? version = null) where T : class, ITimeStamped
    {
        if ((version ?? Version) is not { } s)
        {
            // The field arrived but could not be read as a number (a broken or hand-modified form): nothing is saved, the form is redrawn with 400.
            if (version is null && ModelState.ContainsKey(nameof(Version))) throw new PanelFormBroken();
            throw new InvalidOperationException("No version in the form: a hidden \"Version\" field must be added.");
        }
        var login = Db.Entry(entity);
        var startup = new DateTime(s, DateTimeKind.Utc);
        if (entity.UpdateDate.Ticks != s) throw new PanelConflict();
        var p = login.Property(nameof(ITimeStamped.UpdateDate));
        p.OriginalValue = startup;
        p.IsModified = true;
    }
}

/// <summary>The error VersionAudit throws when the hidden "Version" field arrives but cannot be read (OperationAsync catches it, the form is redrawn with 400).</summary>
public sealed class PanelFormBroken() : Exception("The form's version field could not be read.");

/// <summary>The conflict VersionAudit throws (OperationAsync catches it).</summary>
public sealed class PanelConflict() : Exception("The record changed after the form was opened.");
