using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CommerceBackend.Web.Data;

/// <summary>
/// A separate migration set per provider (EF docs: "Migrations with Multiple Providers"). SQLite (local and test) and
/// SQL Server (production candidate) produce different SQL from the same model, so each has its own migrations and its own
/// model snapshot:
///   Data/Migrations/Sqlite     namespace CommerceBackend.Web.Data.Migrations.Sqlite     snapshot SqliteModelSnapshot
///   Data/Migrations/SqlServer  namespace CommerceBackend.Web.Data.Migrations.SqlServer  snapshot SqlServerModelSnapshot
/// To keep a single context type (CommerceDb) instead of separate context subclasses, EF's migrations assembly service is replaced
/// (CommerceDb.OnConfiguring): Migrate, GetPendingMigrations and dotnet ef see the set that belongs to the context's provider.
/// Both sets progress with the same names in the same order (test: MigrationTests). A new migration is generated for both providers:
///   COMMERCE_PROVIDER=Sqlite dotnet ef migrations add Name -p src/CommerceBackend.Web -o Data/Migrations/Sqlite --namespace CommerceBackend.Web.Data.Migrations.Sqlite
///   COMMERCE_PROVIDER=SqlServer dotnet ef migrations add Name -p src/CommerceBackend.Web -o Data/Migrations/SqlServer --namespace CommerceBackend.Web.Data.Migrations.SqlServer
/// The snapshot classes have different names: dotnet ef looks up the snapshot file by name, and with two files of the same name
/// it could write one snapshot into the other's folder.
/// </summary>
public sealed class ProviderMigrations(ICurrentDbContext context, IMigrationsIdGenerator ids) : IMigrationsAssembly
{
    public const string SqliteNameField = "CommerceBackend.Web.Data.Migrations.Sqlite";
    public const string SqlServerNameField = "CommerceBackend.Web.Data.Migrations.SqlServer";

    sealed record Set(IReadOnlyDictionary<string, TypeInfo> Migrations, Type? View);

    static readonly ConcurrentDictionary<string, Set> sets = new(StringComparer.Ordinal);

    /// <summary>Migration namespace by provider name (DatabaseFacade.ProviderName).</summary>
    public static string NameField(string? provider) => provider switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => SqliteNameField,
        "Microsoft.EntityFrameworkCore.SqlServer" => SqlServerNameField,
        _ => throw new InvalidOperationException($"No migration set for this provider: {provider}"),
    };

    Set Find() => sets.GetOrAdd(NameField(context.Context.Database.ProviderName), Tara);

    static Set Tara(string nameField)
    {
        var types = typeof(CommerceDb).Assembly.GetTypes()
            .Where(t => t.Namespace == nameField && !t.IsAbstract && t.GetCustomAttribute<DbContextAttribute>()?.ContextType == typeof(CommerceDb))
            .ToList();
        var migrationlar = new SortedList<string, TypeInfo>(StringComparer.Ordinal);
        foreach (var t in types.Where(t => t.IsSubclassOf(typeof(Migration))))
            if (t.GetCustomAttribute<MigrationAttribute>()?.Id is { } id)
                migrationlar.Add(id, t.GetTypeInfo());
        var view = types.SingleOrDefault(t => t.IsSubclassOf(typeof(ModelSnapshot)));
        return new Set(migrationlar, view);
    }

    public IReadOnlyDictionary<string, TypeInfo> Migrations => Find().Migrations;

    public ModelSnapshot? ModelSnapshot => Find().View is { } t ? (ModelSnapshot)Activator.CreateInstance(t)! : null;

    public Assembly Assembly => typeof(CommerceDb).Assembly;

    public string? FindMigrationId(string nameOrId) => Migrations.Keys.FirstOrDefault(ids.IsValidId(nameOrId)
        ? id => string.Equals(id, nameOrId, StringComparison.OrdinalIgnoreCase)
        : id => string.Equals(ids.GetName(id), nameOrId, StringComparison.OrdinalIgnoreCase));

    public Migration CreateMigration(TypeInfo migrationClass, string activeProvider)
    {
        var m = (Migration)Activator.CreateInstance(migrationClass.AsType())!;
        m.ActiveProvider = activeProvider;
        return m;
    }
}
