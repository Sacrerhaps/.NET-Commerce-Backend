using System.Text;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

// CommerceBackend.Seed: data import console. No DI or hosting; the context is created directly and the schema is not touched.
//   dotnet run --project src/CommerceBackend.Seed -- redirect-upload <file.csv> --provider SqlServer --connection "..."
//   dotnet run --project src/CommerceBackend.Seed -- admin-add --email ... --name "..."
//   dotnet run --project src/CommerceBackend.Seed -- content-seed [--provider SqlServer --connection "..."]
//   dotnet run --project src/CommerceBackend.Seed -- placeholder-images --products <products.json> --out <wwwroot>
// Exit code: 0 ok, 1 usage/file/database error, 2 some rows were rejected (the valid ones are written).

namespace CommerceBackend.Seed;

// A named class instead of top-level statements: tests reference both the site (global Program) and this assembly.
static class Program
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        return args switch
        {
            ["redirect-upload", var csv, .. var option] => RedirectUpload(csv, option),
            ["admin-add", .. var option] => AdminAddCommand.Run(option),
            [ContentSeedCommand.Name, .. var option] => ContentSeedCommand.Run(option, Console.Out, Console.Error),
            [PlaceholderImagesCommand.Name, .. var option] => PlaceholderImagesCommand.Run(option, Console.Out, Console.Error),
            _ => Usage(),
        };
    }

    static int Usage()
    {
        Console.Error.WriteLine("""
            Usage:
              CommerceBackend.Seed redirect-upload <file.csv> [--provider Sqlite|SqlServer] --connection "<connection string>"
                CSV: UTF-8, header row "old_path,new_path,code,source". Details: CommerceBackend.Web/Infrastructure/RedirectInTransferer.cs
              CommerceBackend.Seed admin-add --email <email> --name "<Full name>" [...]
              CommerceBackend.Seed content-seed [--provider Sqlite|SqlServer] [--connection "<connection string>"]
                Initial content (settings, pages, menus); only missing items are written and changes made in the panel are not overwritten.
                Without options, ConnectionStrings__Commerce and Database__Provider are read.
              CommerceBackend.Seed placeholder-images --products <products.json> [--content <content-seed.json>] --out <wwwroot folder>
                Draws the flat placeholder pictures used by the development seed.
            """);
        return 1;
    }

    static int RedirectUpload(string csv, string[] option)
    {
        var setting = Options(option);
        if (setting is null || !setting.TryGetValue("connection", out var connection)) return Usage();
        if (!File.Exists(csv))
        {
            Console.Error.WriteLine($"File not found: {csv}");
            return 1;
        }

        try
        {
            var o = new DbContextOptionsBuilder<CommerceDb>();
            DataSetup.ProviderSelect(o, setting.GetValueOrDefault("provider"), connection, null);
            using var db = new CommerceDb(o.Options);
            using var reader = new StreamReader(csv, Encoding.UTF8);
            var summary = RedirectInTransferer.Upload(db, reader);

            Console.WriteLine($"Added {summary.Added}, updated {summary.Updated}, unchanged {summary.Unchanged}, deactivated {summary.InactiveTaken}, rejected {summary.Rejected.Count}.");
            foreach (var (row, reason) in summary.Rejected)
                Console.WriteLine($"  row {row}: {reason}");
            if (summary.Rejected.Count == 0) return 0;
            Console.WriteLine("Rejected rows were not written; fix them and upload the same file again (the import is idempotent).");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    // "--name value" pairs; an unrecognized option or a missing value is a usage error.
    static Dictionary<string, string>? Options(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            var name = args[i];
            if (name is not ("--provider" or "--connection") || i + 1 >= args.Length) return null;
            d[name[2..]] = args[i + 1];
        }
        return d;
    }
}
