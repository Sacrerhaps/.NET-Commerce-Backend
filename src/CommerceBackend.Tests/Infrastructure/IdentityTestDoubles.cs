using System.Net;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>
/// A password verification counter (delegates to the real PasswordHasher). Cost equality is tested without measuring time:
/// every login attempt must do one full verification. If SearchOperation is given it runs once on the FIRST verification (e.g. someone else
/// changing the record at the same time).
/// </summary>
public sealed class CountingSummarizer : IPasswordHasher<User>
{
    readonly PasswordHasher<User> real = new();
    int validation;
    Action? searchOperation;

    public int Validation => Volatile.Read(ref validation);

    public Action? SearchOperation { set => Volatile.Write(ref searchOperation, value); }

    public string HashPassword(User user, string password) => real.HashPassword(user, password);

    public PasswordVerificationResult VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
    {
        Interlocked.Increment(ref validation);
        Interlocked.Exchange(ref searchOperation, null)?.Invoke();
        return real.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }
}

/// <summary>The test server has no client IP: the address in this header is made the connection address, before all layers.</summary>
public sealed class TestIpAssigner : IStartupFilter
{
    public const string Title = "X-Test-Ip";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((c, next) =>
        {
            if (c.Request.Headers.TryGetValue(Title, out var ip)) c.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
            return next(c);
        });
        next(app);
    };
}

/// <summary>
/// Meets two requests just before the record of a deactivated account is written (AFTER the last admin check): once set up,
/// the first to arrive waits for the second for at most Duration. Without ordering they meet in the audit history (the race
/// is certain to happen); with ordering the second request never gets here, the wait ends by timeout and the first request continues.
/// </summary>
public sealed class CollectingValidator : IUserValidator<User>
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(3);
    TaskCompletionSource? meeting;
    int remaining;

    public void Setup(int participant)
    {
        remaining = participant;
        Volatile.Write(ref meeting, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public async Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user)
    {
        if (Volatile.Read(ref meeting) is { } b && !user.Active)
        {
            if (Interlocked.Decrement(ref remaining) == 0) b.TrySetResult();
            await Task.WhenAny(b.Task, Task.Delay(Duration));
        }
        return IdentityResult.Success;
    }
}
