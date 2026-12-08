using System.Collections.Frozen;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// A single-use, expiring link token (registered as Identity's password reset, email validation and email change provider;
/// staff email changes use the "EmailChange" purpose). The token itself exists only in the link; the database
/// (AspNetUserTokens, one row per purpose) stores the end time and a SHA-256 hash.
/// It does not depend on the DataProtection key: the CommerceBackend.Seed console can also produce a link the site will accept.
///   - Expiring: duration (Validity, 24 hours).
///   - Single use: the hash is taken together with the security stamp; once a password is set the stamp changes and the record is deleted.
///   - One valid link per user: when a new one is produced it overwrites the old record.
/// </summary>
public sealed class PasswordSettingProvider(TimeProvider clock) : IUserTwoFactorTokenProvider<User>
{
    public const string Name = "CommercePassword";
    /// <summary>AspNetUserTokens.LoginProvider value (one record per purpose, Name = purpose).</summary>
    public const string Source = "Commerce";
    public static readonly TimeSpan Validity = TimeSpan.FromHours(24);

    /// <summary>Lifetime of the link.</summary>
    public static TimeSpan Duration(string purpose, User k) => Validity;

    public async Task<string> GenerateAsync(string purpose, UserManager<User> manager, User user)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var end = clock.GetUtcNow().Add(Duration(purpose, user)).UtcTicks;
        var stamp = await manager.GetSecurityStampAsync(user);
        var result = await manager.SetAuthenticationTokenAsync(user, Source, purpose,
            end.ToString(CultureInfo.InvariantCulture) + "." + Summary(token, stamp));
        if (!result.Succeeded) throw new InvalidOperationException("Could not save the password setup token: " + string.Join(" ", result.Errors.Select(e => e.Description)));
        return token;
    }

    public async Task<bool> ValidateAsync(string purpose, string token, UserManager<User> manager, User user)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var record = await manager.GetAuthenticationTokenAsync(user, Source, purpose);
        var nokta = record?.IndexOf('.') ?? -1;
        if (nokta <= 0 || !long.TryParse(record![..nokta], NumberStyles.None, CultureInfo.InvariantCulture, out var end)) return false;
        if (clock.GetUtcNow().UtcTicks > end) return false;
        var expected = Encoding.ASCII.GetBytes(record[(nokta + 1)..]);
        var incoming = Encoding.ASCII.GetBytes(Summary(token, await manager.GetSecurityStampAsync(user)));
        return CryptographicOperations.FixedTimeEquals(expected, incoming);
    }

    /// <summary>End time of the record ("end ticks.hash") in UTC; null if there is no record or it is malformed.</summary>
    public static DateTime? End(string? record)
    {
        var nokta = record?.IndexOf('.') ?? -1;
        return nokta > 0 && long.TryParse(record![..nokta], NumberStyles.None, CultureInfo.InvariantCulture, out var end)
            && end <= DateTime.MaxValue.Ticks
            ? new DateTime(end, DateTimeKind.Utc)
            : null;
    }

    /// <summary>Not used for two-factor verification.</summary>
    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<User> manager, User user) => Task.FromResult(false);

    /// <summary>Deletes the record of a used link (the stamp has already changed; this cleans up what is left in the table).</summary>
    public static Task<IdentityResult> DeleteAsync(UserManager<User> m, User k) =>
        DeleteAsync(m, k, UserManager<User>.ResetPasswordTokenPurpose);

    /// <summary>Deletes the record of the link for the given purpose (single use: a used link cannot be opened again).</summary>
    public static Task<IdentityResult> DeleteAsync(UserManager<User> m, User k, string purpose) =>
        m.RemoveAuthenticationTokenAsync(k, Source, purpose);

    static string Summary(string token, string stamp) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token + "|" + stamp)));
}

/// <summary>
/// Inactive accounts cannot sign in (SignIn.RequireConfirmedAccount asks this class).
/// The login flows also check this explicitly (LoginAudit); this is the second line of defense.
/// </summary>
public sealed class UserConfirmation : IUserConfirmation<User>
{
    public Task<bool> IsConfirmedAsync(UserManager<User> manager, User user) =>
        Task.FromResult(user.Active);
}

/// <summary>
/// Password length: at least 12, at most 128 characters (so the hashing cost
/// stays bounded). The common password rule is separately in CommonPasswordValidator.
/// </summary>
public sealed class PasswordLengthValidator : IPasswordValidator<User>
{
    public const int StaffMin = 12;
    public const int Max = 128;

    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user, string? password)
    {
        var length = password?.Length ?? 0;
        var min = StaffMin;
        if (length < min) return Task.FromResult(IdentityResult.Failed(manager.ErrorDescriber.PasswordTooShort(min)));
        if (length > Max)
            return Task.FromResult(IdentityResult.Failed(new IdentityError { Code = "PasswordManyLong", Description = $"The password can be at most {Max} characters." }));
        return Task.FromResult(IdentityResult.Success);
    }
}

/// <summary>
/// On every panel request (interval zero) also checks, together with the security stamp, that the account is still an active staff member: deactivating
/// already renews the stamp; this extra check also ends the open session of an account deactivated manually in the database.
/// </summary>
public sealed class ActiveStaffStampValidator(IOptions<SecurityStampValidatorOptions> option, SignInManager<User> session, ILoggerFactory log)
    : SecurityStampValidator<User>(option, session, log)
{
    protected override async Task<User?> VerifySecurityStamp(ClaimsPrincipal? principal) =>
        await base.VerifySecurityStamp(principal) is { Active: true } k ? k : null;
}

/// <summary>Adds first name, last name and account type to the session cookie (so the menu and policies read them without going to the database).</summary>
public sealed class UserRequestFactory(UserManager<User> users, RoleManager<IdentityRole<int>> roles, IOptions<IdentityOptions> option)
    : UserClaimsPrincipalFactory<User, IdentityRole<int>>(users, roles, option)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(User user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(IdentityClaims.Name, user.NameSurname));
        return identity;
    }
}

/// <summary>
/// Length (12 for staff) is in PasswordLengthValidator; this class rejects common and guessable passwords:
/// a known list, a repeat of one or two characters, sequences, a password containing the email user name or "commerce".
/// The list is deliberately short; larger leak lists are future work.
/// </summary>
public sealed class CommonPasswordValidator : IPasswordValidator<User>
{
    static readonly FrozenSet<string> Common = new[]
    {
        "123456789012", "1234567890123", "12345678901234", "123456789123", "1234567891011", "123123123123", "121212121212",
        "password1234", "password12345", "passwordpassword", "passw0rd1234", "p@ssw0rd1234", "p@ssword1234", "iloveyou1234",
        "qwertyuiop12", "qwertyuiopas", "qwerty123456", "1q2w3e4r5t6y", "1qaz2wsx3edc", "q1w2e3r4t5y6", "qazwsxedcrfv",
        "asdfghjkl123", "zxcvbnm12345", "abc123abc123", "abcd12345678", "admin1234567", "administrator", "adminadmin123",
        "welcome12345", "letmein12345", "changeme1234", "password1234567", "sifresifre12", "password12345678", "password123456",
        "parolaparola", "admin1234", "admin12345", "galatasaray1905", "galatasaray12", "fenerbahce1907", "fenerbahce123",
        "besiktas1903", "besiktas12345", "trabzonspor61", "istanbul1234", "istanbul1453", "ankara123456", "turkey12345",
        "turkey1923", "mustafakemal", "ataturk1881", "ataturk1938",
        // Common 10 to 11 character passwords.
        "1234567890", "12345678901", "0123456789", "password12", "password123", "password12345", "password1234", "galatasaray",
        "fenerbahce", "besiktas123", "trabzonspor", "istanbul34", "turkey123", "iloveyou12", "admin12345", "welcome123", "abc1234567",
        "qwerty1234", "qwerty12345", "1q2w3e4r5t", "1qaz2wsx3edc4rfv", "password123456", "password12345", "1234554321", "1122334455",
    }.ToFrozenSet();

    static readonly string[] Arrays = ["01234567890123456789", "abcdefghijklmnopqrstuvwxyz", "qwertyuiopasdfghjklzxcvbnm"];

    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user, string? password)
    {
        if (string.IsNullOrEmpty(password)) return Task.FromResult(IdentityResult.Success);
        var s = password.Trim().ToLowerInvariant();
        var local = (user.Email ?? user.UserName ?? "").Split('@')[0].ToLowerInvariant();

        var weak = Common.Contains(s)
            || s.Distinct().Count() <= 2
            || Arrays.Any(d => d.Contains(s, StringComparison.Ordinal) || Reverse(d).Contains(s, StringComparison.Ordinal))
            || s.Contains("commerce", StringComparison.Ordinal)
            || (local.Length >= 4 && s.Contains(local, StringComparison.Ordinal));

        return Task.FromResult(weak
            ? IdentityResult.Failed(new IdentityError
            {
                Code = "CommonPassword",
                Description = "This password is too common or easy to guess (a known password, repetition, a sequence, the site name or your email). Choose a different password.",
            })
            : IdentityResult.Success);
    }

    static string Reverse(string d) => new([.. d.Reverse()]);
}
