using System.Globalization;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Email + password attempt, the core of panel login. Which piece of information was wrong is not revealed:
/// an unknown email, an inactive, locked or passwordless account all return Faulty and cost the same (every attempt runs
/// a full password verification; the response time does not reveal the account state). The real reason is kept in Reason. 5 failed
/// attempts lock the account for 15 minutes.
/// Concurrency: attempts for the same email are processed in order (OperationOrder), and every attempt reads the record fresh; if the record was changed elsewhere
/// in the meantime (stamp conflict) the attempt is repeated from the start, at most a few times. So concurrent attempts cannot overwrite each other's counter
/// and get around the lockout, and no attempt returns 500.
/// </summary>
public sealed class LoginAudit(UserManager<User> users, IUserConfirmation<User> confirmation, IPasswordHasher<User> summarizer,
    CommerceDb db, OperationOrder order, TimeProvider clock)
{
    public enum Status { Successful, Faulty, Locked }

    public sealed record Result(Status Status, User? User, string Reason);

    /// <summary>The hash used for verification when there is no real hash (same algorithm and length: same cost).</summary>
    static readonly Lazy<string> FakeSummary = new(() => new PasswordHasher<User>().HashPassword(new User(), Guid.NewGuid().ToString()));

    /// <summary>If the record cannot be written (stamp conflict) the attempt is made at most this many times, each with a fresh record.</summary>
    const int WritingAttempt = 3;

    static readonly string LockReason =
        $"Locked for {IdentitySetup.LockDuration.TotalMinutes.ToString(CultureInfo.InvariantCulture)} min after {IdentitySetup.LockAttempt} failed attempts";

    public async Task<Result> TryAsync(string email, string password)
    {
        using var _ = await order.TakeAsync(OperationOrder.Login(users.NormalizeEmail(email) ?? email));
        Attempt d;
        var attempt = 0;
        do
        {
            db.ChangeTracker.Clear(); // every round reads the record fresh from the database
            d = await SingleAttemptAsync(email, password);
        } while (d.WriteFailed && ++attempt < WritingAttempt);
        return d.Result;
    }

    readonly record struct Attempt(Result Result, bool WriteFailed = false);

    static Attempt Conclude(Status status, User? k, string reason, bool writefailed = false) => new(new Result(status, k, reason), writefailed);

    /// <summary>One attempt: reads the record, verifies the password (or a fake hash) exactly once, writes the result to the record.</summary>
    async Task<Attempt> SingleAttemptAsync(string email, string password)
    {
        var k = await users.FindByEmailAsync(email);
        if (k is null)
        {
            FakeValidate(password);
            return Conclude(Status.Faulty, null, "Unknown email: " + email);
        }
        // Same order as SignInManager.PreSignInCheck: active check first, then lockout. The counter does not increase for these.
        var active = await confirmation.IsConfirmedAsync(users, k);
        if (!active)
        {
            FakeValidate(password);
            return Conclude(Status.Faulty, k, "Inactive account");
        }
        if (await users.IsLockedOutAsync(k))
        {
            FakeValidate(password);
            return Conclude(Status.Faulty, k, "Attempt on a locked account");
        }

        bool correct;
        if (k.PasswordHash is null)
        {
            FakeValidate(password); // no password set yet: counted like a wrong password
            correct = false;
        }
        else correct = await users.CheckPasswordAsync(k, password);

        if (correct)
        {
            // Counter reset and last login are written together; if it cannot be written there is no login (so the counter cannot be bypassed), and the attempt is repeated.
            k.AccessFailedCount = 0;
            k.LastLogin = clock.GetUtcNow().UtcDateTime;
            if (!(await users.UpdateAsync(k)).Succeeded)
                return Conclude(Status.Faulty, k, "Record write failed (concurrent change), not logged in", writefailed: true);
            return Conclude(Status.Successful, k, "");
        }

        if (!(await users.AccessFailedAsync(k)).Succeeded)
            return Conclude(Status.Faulty, k, "Wrong password; counter write failed (concurrent change)", writefailed: true);
        return await users.IsLockedOutAsync(k)
            ? Conclude(Status.Locked, k, LockReason)
            : Conclude(Status.Faulty, k, "Wrong password");
    }

    /// <summary>A validation at the same cost even without a real hash: so the response time does not reveal whether the account exists or its state.</summary>
    void FakeValidate(string password) => summarizer.VerifyHashedPassword(new User(), FakeSummary.Value, password);
}
