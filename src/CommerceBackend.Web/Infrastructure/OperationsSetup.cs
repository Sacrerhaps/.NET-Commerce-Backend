using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Infrastructure;

// Configuration (appsettings / environment variables, e.g. Operations__KeyFolder):
//   Operations:KeyFolder   DataProtection keys (session, antiforgery cookies). REQUIRED in production and must be OUTSIDE the
//                            application folder; if empty in development, App_Data/keys.
//   Operations:LogFolder    Log files (Logging.cs). If empty, console only.
//   Media:Folder             Product images, served under /media (Media.cs).
// Relative paths are resolved against the content root (application folder); in production give a full path.
public static class OperationsSetup
{
    /// <summary>DataProtection key store + log (Serilog) + /health checks.</summary>
    public static IServiceCollection AddCommerceOperations(this IServiceCollection services)
    {
        // Settings are read on first use (tests change the configuration during Build).
        services.AddOptions<OperationsSettings>()
            .BindConfiguration("Operations")
            .Validate<IHostEnvironment>((a, env) => !env.IsProduction() || !string.IsNullOrWhiteSpace(a.KeyFolder),
                "Operations:KeyFolder is required in the Production environment (e.g. the environment variable Operations__KeyFolder, a path outside the application folder). " +
                "If keys stay in the application folder they are deleted on every publish or pool recycle; sessions and form tokens are lost.")
            .ValidateOnStart();

        services.AddDataProtection().SetApplicationName("Commerce");
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>, KeyStoreSetting>();

        services.AddCommerceLogging();
        services.AddCommerceHealth();
        return services;
    }

    /// <summary>Null if the setting is empty; resolves a relative path to a full path against the content root.</summary>
    internal static string? FolderResolve(string? setting, string contentRoot) =>
        string.IsNullOrWhiteSpace(setting) ? null : Path.GetFullPath(setting.Trim(), contentRoot);

    /// <summary>Whether the folder is inside the application folder (if so it can be deleted during publishing).</summary>
    internal static bool ApplicationInside(string folder, string contentRoot)
    {
        static string Finite(string y) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(y)) + Path.DirectorySeparatorChar;
        return Finite(folder).StartsWith(Finite(contentRoot), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Same job as PersistKeysToFileSystem; the only difference is that the folder is read on first use, not at registration time.</summary>
    sealed class KeyStoreSetting(IOptions<OperationsSettings> settings, IHostEnvironment environment, ILoggerFactory log)
        : IConfigureOptions<KeyManagementOptions>
    {
        public void Configure(KeyManagementOptions o)
        {
            var root = environment.ContentRootPath;
            var folder = FolderResolve(settings.Value.KeyFolder, root);
            if (folder is null)
            {
                if (environment.IsProduction()) return; // ValidateOnStart already stops startup
                folder = Path.Combine(root, "App_Data", "keys");
            }
            else if (environment.IsProduction() && ApplicationInside(folder, root))
            {
                log.CreateLogger("Commerce.Operations").LogWarning(
                    "Operations:KeyFolder is inside the application folder ({Folder}); if it is deleted on publish, sessions are lost. Move it outside the application.", folder);
            }
            o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(folder), log);
        }
    }
}

/// <summary>The "Operations" section. Details: the description above OperationsSetup.</summary>
public sealed class OperationsSettings
{
    public string? KeyFolder { get; set; }
    public string? LogFolder { get; set; }
}
