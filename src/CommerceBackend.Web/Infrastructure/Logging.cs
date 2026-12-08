using System.Globalization;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Logging with Serilog. Always to the console; if Operations:LogFolder is set, also to a rolling file (commerce-YYYYMMDD.log).
/// Levels are not read from a separate Serilog section but from the standard Logging:LogLevel section (appsettings does not change).
/// If the disk fills up the site crashes: files are 10 MB each, at most 30 files (about 300 MB at most), and files older than 7 days are deleted.
/// </summary>
public static class Logging
{
    const long FileLimit = 10L * 1024 * 1024;
    const int MaxFiles = 30;
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    const string Template = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    internal static IServiceCollection AddCommerceLogging(this IServiceCollection services) =>
        // preserveStaticLogger: the static Log.Logger is not touched; sites opened at the same time in tests do not close each other's logs.
        services.AddSerilog((sp, lc) =>
        {
            LevelsApply(lc, sp.GetRequiredService<IConfiguration>().GetSection("Logging:LogLevel"));
            lc.Enrich.FromLogContext()
              .WriteTo.Console(outputTemplate: Template, formatProvider: CultureInfo.InvariantCulture);

            var folder = OperationsSetup.FolderResolve(
                sp.GetRequiredService<IOptions<OperationsSettings>>().Value.LogFolder,
                sp.GetRequiredService<IHostEnvironment>().ContentRootPath);
            if (folder is null) return;

            lc.WriteTo.File(
                Path.Combine(folder, "commerce-.log"),
                outputTemplate: Template,
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: FileLimit,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: MaxFiles,
                retainedFileTimeLimit: Retention,
                // When the IIS pool recycles, the old and new process write to the same file for a short time.
                shared: true);
        }, preserveStaticLogger: true);

    /// <summary>Converts Logging:LogLevel ("Default" + category prefixes) into Serilog's minimum level and overrides.</summary>
    internal static void LevelsApply(LoggerConfiguration lc, IConfigurationSection section)
    {
        foreach (var s in section.GetChildren())
        {
            if (!Enum.TryParse<LogLevel>(s.Value, ignoreCase: true, out var level)) continue;
            var counterpart = level switch
            {
                LogLevel.Trace => LogEventLevel.Verbose,
                LogLevel.Debug => LogEventLevel.Debug,
                LogLevel.Information => LogEventLevel.Information,
                LogLevel.Warning => LogEventLevel.Warning,
                LogLevel.Error => LogEventLevel.Error,
                _ => LogEventLevel.Fatal, // Critical and None (Serilog has no "none"; only fatal errors remain)
            };
            if (s.Key == "Default") lc.MinimumLevel.Is(counterpart);
            else lc.MinimumLevel.Override(s.Key, counterpart);
        }
    }
}
