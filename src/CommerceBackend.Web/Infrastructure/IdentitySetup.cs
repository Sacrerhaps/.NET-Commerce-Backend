using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading.RateLimiting;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CommerceBackend.Web.Infrastructure;

// Panel identity: ASP.NET Core Identity (no UI package, pages written by hand under Pages/Admin).
// Configuration (appsettings / environment variables, e.g. Panel__Open):
//   Panel:Open               whether /admin is open (default false). While closed, every panel address including the login page returns 404.
//                            Read on every request.
//   Panel:LoginMinuteLimit  Requests per minute per IP (per /64 for IPv6) for login and password setup POSTs
//                            (default 5); above it the response is 429.
// Rules: 5 failed logins lock the account for 15 minutes; session cookie is HttpOnly, SameSite=Lax, Secure in Production, 8 hours sliding,
// sent only for the /admin path; no "remember me". Role matrix: PanelPermission.cs.
public static class IdentitySetup
{
    public const string LoginLimit = "login";
    public const string CookieName = "commerce.panel";
    /// <summary>Path of the session cookie. Cookie paths are case sensitive; panel addresses are normalized to this spelling (PanelGate).</summary>
    public const string PanelPath = "/admin";
    public static readonly TimeSpan SessionDuration = TimeSpan.FromHours(8);
    public const int LockAttempt = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    /// <summary>The site and the console use the same identity rules.</summary>
    internal static void Options(IdentityOptions o)
    {
        o.User.RequireUniqueEmail = true;
        // Length is checked in PasswordLengthValidator (staff 12, at most 128): Identity's single minimum-length rule
        // is turned off here so it does not add a second, conflicting error.
        o.Password.RequiredLength = 1;
        o.Password.RequiredUniqueChars = 1;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = LockAttempt;
        o.Lockout.DefaultLockoutTimeSpan = LockDuration;
        o.Lockout.AllowedForNewUsers = true;
        o.SignIn.RequireConfirmedAccount = true; // UserConfirmation: an inactive account cannot sign in
        o.Tokens.PasswordResetTokenProvider = PasswordSettingProvider.Name;
        // Email validation and email change links use the same single-use, expiring token (not tied to DataProtection).
        o.Tokens.EmailConfirmationTokenProvider = PasswordSettingProvider.Name;
        o.Tokens.ChangeEmailTokenProvider = PasswordSettingProvider.Name;
    }

    /// <summary>EF store, password length and common password rule, active-account confirmation, password setup token.</summary>
    static IdentityBuilder IdentityParts(this IdentityBuilder b) => b
        .AddEntityFrameworkStores<CommerceDb>()
        .AddPasswordValidator<PasswordLengthValidator>()
        .AddPasswordValidator<CommonPasswordValidator>()
        .AddUserConfirmation<UserConfirmation>()
        .AddTokenProvider<PasswordSettingProvider>(PasswordSettingProvider.Name);

    /// <summary>
    /// Identity core without a session (UserManager, RoleManager): for tools such as CommerceBackend.Seed. The caller saves through CommerceDb.
    /// </summary>
    public static IServiceCollection AddCommerceIdentityCore(this IServiceCollection s)
    {
        s.TryAddSingleton(TimeProvider.System);
        s.AddIdentityCore<User>(Options).AddRoles<IdentityRole<int>>().IdentityParts();
        return s;
    }

    /// <summary>Panel: Identity + session cookie + role policies + page rules + login attempt limit.</summary>
    public static IServiceCollection AddCommerceIdentity(this IServiceCollection s)
    {
        s.AddSingleton<OperationOrder>();
        s.AddIdentity<User, IdentityRole<int>>(Options)
            .IdentityParts()
            .AddClaimsPrincipalFactory<UserRequestFactory>();

        // The stamp is checked on every request: an open session of a deactivated staff member ends on the next request, and a role change
        // takes effect immediately. The cookie only goes to /admin, so the cost is limited to panel requests.
        s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        s.AddScoped<ISecurityStampValidator, ActiveStaffStampValidator>();

        s.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme).Configure<IHostEnvironment>((o, environment) =>
        {
            o.Cookie.Name = CookieName;
            o.Cookie.Path = PanelPath;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = SafeCookie(environment);
            o.ExpireTimeSpan = SessionDuration;
            o.SlidingExpiration = true;
            o.LoginPath = PanelPath + "/login";
            o.LogoutPath = PanelPath + "/logout";
            // Same spelling as the "/*?returnUrl=" rule.
            o.ReturnUrlParameter = "returnUrl";
            // Unauthorized: redirect, not a direct 403; the StatusCodePages middleware renders the not-found page (Pages/NotFound).
            o.Events.OnRedirectToAccessDenied = c =>
            {
                c.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });
        s.AddOptions<AntiforgeryOptions>().Configure<IHostEnvironment>((o, environment) => o.Cookie.SecurePolicy = SafeCookie(environment));
        s.AddOptions<CookieTempDataProviderOptions>().Configure<IHostEnvironment>((o, environment) => o.Cookie.SecurePolicy = SafeCookie(environment));

        s.AddScoped<LoginAudit>();
        PanelPermission.PoliciesAdd(s.AddAuthorizationBuilder());

        s.Configure<RazorPagesOptions>(o =>
        {
            var k = o.Conventions;
            // The panel gate is tied to the page folder: whatever the letter case of the address, the marker is at the entry point.
            k.AddFolderApplicationModelConvention("/Admin", m => m.EndpointMetadata.Add(PanelPage.Marker));
            k.AuthorizeFolder("/Admin", PanelPermission.Staff);
            foreach (var (page, policy) in PanelPermission.Pages)
                if (policy != PanelPermission.Staff) k.AuthorizePage(page, policy);
            foreach (var page in PanelPermission.Open)
            {
                k.AllowAnonymousToPage(page);
                k.AddPageApplicationModelConvention(page, m => m.EndpointMetadata.Add(new EnableRateLimitingAttribute(LoginLimit)));
            }
        });

        s.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (r, ct) =>
            {
                var c = r.HttpContext;
                var log = c.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Commerce.Identity");
                log.LogWarning("Login attempt limit exceeded: {Ip} {Path}", c.Connection.RemoteIpAddress, c.Request.Path.Value);
                c.Response.Headers.RetryAfter = "60";
                c.Response.ContentType = "text/html; charset=utf-8";
                await c.Response.WriteAsync(ManyMostAttempt, ct);
            };
            // Only POST is counted (opening the form is unlimited). The key is the client's IP (/64 prefix for IPv6, see AttemptKey);
            // Site:TrustedProxies is required behind a proxy.
            o.AddPolicy(LoginLimit, c => HttpMethods.IsPost(c.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(AttemptKey(c.Connection.RemoteIpAddress), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = c.RequestServices.GetRequiredService<IConfiguration>().GetValue("Panel:LoginMinuteLimit", 5),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                })
                : RateLimitPartition.GetNoLimiter("reading"));
        });
        return s;
    }

    /// <summary>
    /// After UseRouting and before UseAuthorization: panel gate (Panel:Open), login attempt limit, session,
    /// operation performer context.
    /// </summary>
    public static IApplicationBuilder UseCommercePanel(this IApplicationBuilder app)
    {
        app.UseMiddleware<PanelGate>();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseMiddleware<OperationPerformerSearchLayer>();
        return app;
    }

    /// <summary>
    /// Key of the login attempt limit. IPv4: the address itself. IPv6: the /64 prefix; a single subscriber is usually given a whole /64,
    /// so the limit cannot be bypassed by changing addresses. An IPv4 embedded in IPv6 (::ffff:a.b.c.d, dual-stack socket) is counted as IPv4: otherwise
    /// all IPv4 visitors would fall into the same /64 and lock each other out.
    /// </summary>
    internal static string AttemptKey(IPAddress? ip)
    {
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();
        Span<byte> b = stackalloc byte[16];
        ip.TryWriteBytes(b, out _);
        b[8..].Clear(); // interface id (last 64 bits) and scope (%3) are dropped
        return new IPAddress(b) + "/64";
    }

    internal static CookieSecurePolicy SafeCookie(IHostEnvironment environment) =>
        environment.IsProduction() ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

    const string ManyMostAttempt = """
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="robots" content="noindex">
        <meta name="viewport" content="width=device-width,initial-scale=1"><title>Too many attempts</title></head>
        <body style="font-family:system-ui,sans-serif;max-width:560px;margin:15vh auto;padding:0 16px">
        <h1>Too many attempts</h1><p>Too many login attempts in a short time. Please wait a minute and try again.</p>
        <p><a href="/admin/login">Login page</a></p></body></html>
        """;
}

/// <summary>Panel entry point marker (Razor page folder /Admin).</summary>
public sealed class PanelPage
{
    public static readonly PanelPage Marker = new();
}

/// <summary>
/// If Panel:Open is false the panel pages return 404 (StatusCodePages renders the "notfound" page; including the login page, before identity and
/// the attempt limit). If open, different spellings such as /Admin redirect to /admin (the session cookie path is case sensitive;
/// without the redirect the session would be invisible and login would loop), and panel responses are not cached.
/// </summary>
internal sealed class PanelGate(RequestDelegate next, IConfiguration setting)
{
    public Task InvokeAsync(HttpContext c)
    {
        if (c.GetEndpoint()?.Metadata.GetMetadata<PanelPage>() is null) return next(c);
        if (!setting.GetValue<bool>("Panel:Open"))
        {
            c.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        var path = c.Request.Path.ToUriComponent();
        if (!path.StartsWith(IdentitySetup.PanelPath, StringComparison.Ordinal))
        {
            var reading = HttpMethods.IsGet(c.Request.Method) || HttpMethods.IsHead(c.Request.Method);
            c.Response.StatusCode = reading ? StatusCodes.Status301MovedPermanently : StatusCodes.Status308PermanentRedirect;
            c.Response.Headers.Location = IdentitySetup.PanelPath + path[IdentitySetup.PanelPath.Length..] + c.Request.QueryString;
            return Task.CompletedTask;
        }

        c.Response.Headers.CacheControl = "no-store";
        return next(c);
    }
}

/// <summary>Sets who made the request (the staff member in the session) in the ambient information.</summary>
internal sealed class OperationPerformerSearchLayer(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext c)
    {
        var u = c.User;
        int? id = u.Identity?.IsAuthenticated == true
                  && int.TryParse(u.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.None, CultureInfo.InvariantCulture, out var i)
            ? i
            : null;
        var name = id is null ? OperationPerformer.Anonymous : u.Identity?.Name ?? "staff:" + id.Value.ToString(CultureInfo.InvariantCulture);
        using (OperationPerformer.Start(new OperationPerformer(name)))
            await next(c);
    }
}
