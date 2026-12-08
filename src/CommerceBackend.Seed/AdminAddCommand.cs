using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CommerceBackend.Seed;

/// <summary>
/// First admin (or recovery): creates a staff account with the Admin role and prints a SINGLE-USE password setup link.
/// The password is NEVER taken from the command line; the person opens the link and sets it themselves (valid for 24 hours). If the email
/// already exists, the account is made an admin, activated, unlocked and given a new link.
///   CommerceBackend.Seed admin-add --email name@example.com --name "Full Name" [--address https://www.example.com]
///                              [--provider Sqlite|SqlServer] [--connection "..."]
/// Otherwise the environment variables are used: Site__CanonicalAddress, Database__Provider, ConnectionStrings__Commerce (an environment variable is
/// recommended so the connection string does not end up in the shell history).
/// Exit code: 0 link produced, 1 usage or database error.
/// </summary>
static class AdminAddCommand
{
    static readonly string[] Options = ["--email", "--name", "--address", "--provider", "--connection"];

    public static int Run(string[] args)
    {
        var a = Read(args);
        if (a is null) return Usage();
        var email = a.GetValueOrDefault("email");
        var name = a.GetValueOrDefault("name");
        var address = a.GetValueOrDefault("address") ?? Environment.GetEnvironmentVariable("Site__CanonicalAddress");
        var provider = a.GetValueOrDefault("provider") ?? Environment.GetEnvironmentVariable("Database__Provider");
        var connection = a.GetValueOrDefault("connection") ?? Environment.GetEnvironmentVariable("ConnectionStrings__Commerce");
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(name)) return Usage();
        if (string.IsNullOrWhiteSpace(connection))
        {
            Console.Error.WriteLine("No connection string: give --connection or the ConnectionStrings__Commerce environment variable.");
            return 1;
        }
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var root) || (root.Scheme != Uri.UriSchemeHttps && root.Scheme != Uri.UriSchemeHttp))
        {
            Console.Error.WriteLine("The site address is missing or invalid: give --address https://www.example.com or Site__CanonicalAddress.");
            return 1;
        }

        try
        {
            var (result, errors) = RunAsync(email, name, provider, connection).GetAwaiter().GetResult();
            if (result is null)
            {
                foreach (var h in errors) Console.Error.WriteLine("Error: " + h);
                return 1;
            }
            var link = new Uri(new Uri(root.GetLeftPart(UriPartial.Authority) + "/"), result.ConnectionPath.TrimStart('/')).AbsoluteUri;
            Console.WriteLine(result.New
                ? $"Admin added: {result.User.NameSurname} <{result.User.Email}>"
                : $"Account already existed: {result.User.NameSurname} <{result.User.Email}>; now admin, active and unlocked; the old link is invalid.");
            Console.WriteLine($"Password setup link (valid for {PasswordSettingProvider.Validity.TotalHours:0} hours, single use):");
            Console.WriteLine(link);
            Console.WriteLine("Pass the link to the person through a safe channel. In production the panel is opened with Panel__Open=true.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    static async Task<(StaffOperations.AdminResult?, IReadOnlyList<string>)> RunAsync(string email, string name, string? provider, string connection)
    {
        var s = new ServiceCollection();
        s.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        s.AddDbContext<CommerceDb>(o => DataSetup.ProviderSelect(o, provider, connection, null));
        s.AddCommerceIdentityCore();
        await using var sp = new DefaultServiceProviderFactory().CreateServiceProvider(s) as ServiceProvider
                             ?? throw new InvalidOperationException("The service provider could not be built.");
        await using var scope = sp.CreateAsyncScope();
        var m = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        if (!await db.Database.CanConnectAsync())
            throw new InvalidOperationException("Could not connect to the database.");

        return await StaffOperations.AdminPrepareAsync(m, email, name);
    }

    static Dictionary<string, string>? Read(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!Options.Contains(args[i]) || i + 1 >= args.Length) return null;
            d[args[i][2..]] = args[i + 1];
        }
        return d;
    }

    static int Usage()
    {
        Console.Error.WriteLine("""
            Usage:
              CommerceBackend.Seed admin-add --email <email> --name "<Full name>" [--address https://www.example.com]
                                         [--provider Sqlite|SqlServer] [--connection "<connection string>"]
            No password is asked for: a single-use password setup link is printed. Environment variable equivalents:
              Site__CanonicalAddress, Database__Provider, ConnectionStrings__Commerce
            """);
        return 1;
    }
}
