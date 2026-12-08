using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Seed;

/// <summary>
/// Writes the initial content (settings, pages, menus; CommerceBackend.Web/Data/ContentSeed.cs). In production it is run once after the
/// migration script; running it again is harmless: existing settings, pages and menus are not touched (a setting that was removed from the seed
/// and still holds its old value is cleared only once).
///   CommerceBackend.Seed content-seed [--provider Sqlite|SqlServer] [--connection "..."]
/// Without a connection string the environment variables are used: ConnectionStrings__Commerce, Database__Provider. The Performer of page versions
/// is "system:content-seed"; the running site sees the change within 5 minutes at the latest.
/// Exit code: 0 ok, 1 usage/database error.
/// </summary>
public static class ContentSeedCommand
{
    public const string Name = "content-seed";

    /// <param name="environment">Environment variable reader (replaced in tests; by default the process environment variables).</param>
    public static int Run(string[] option, TextWriter output, TextWriter error, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var setting = Read(option);
        if (setting is null) return Usage(error);
        var connection = setting.GetValueOrDefault("connection") ?? environment("ConnectionStrings__Commerce");
        var provider = setting.GetValueOrDefault("provider") ?? environment("Database__Provider");
        if (string.IsNullOrWhiteSpace(connection))
        {
            error.WriteLine("No connection string: give --connection or the ConnectionStrings__Commerce environment variable.");
            return 1;
        }

        try
        {
            var o = new DbContextOptionsBuilder<CommerceDb>();
            DataSetup.ProviderSelect(o, provider, connection, null);
            using var db = new CommerceDb(o.Options);
            using var _ = OperationPerformer.System(Name);
            var result = ContentSeed.UploadAsync(db).GetAwaiter().GetResult();
            output.WriteLine(result.Empty
                ? "The content seed is already written; no changes."
                : $"Written: {result.Setting} settings, {result.SitePage} pages, {result.Menu} menus; cleared (removed from the seed) settings: {result.Cleared}. The site sees the change within 5 minutes at the latest.");
            return 0;
        }
        catch (Exception ex)
        {
            error.WriteLine($"Error: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    // "--name value" pairs; an unrecognized option or a missing value is a usage error.
    static Dictionary<string, string>? Read(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (name is "--provider" or "--connection" && i + 1 < args.Length) d[name[2..]] = args[++i];
            else return null;
        }
        return d;
    }

    static int Usage(TextWriter error)
    {
        error.WriteLine($"""
            Usage:
              CommerceBackend.Seed {Name} [--provider Sqlite|SqlServer] [--connection "<connection string>"]
                Initial content (settings, pages, menus); only missing items are written. Without options the connection is read from
                ConnectionStrings__Commerce and the provider from Database__Provider.
            """);
        return 1;
    }
}
