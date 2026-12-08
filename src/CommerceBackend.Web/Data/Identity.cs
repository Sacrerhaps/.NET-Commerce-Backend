using Microsoft.AspNetCore.Identity;

namespace CommerceBackend.Web.Data;

// Identity: ASP.NET Core Identity on CommerceDb with int keys. Tables use Identity's standard names (AspNetUsers...).
// Failed login count and lockout end map to Identity's AccessFailedCount / LockoutEnd fields.
// Users are never deleted, only deactivated (consent and permission records stay linked to the user).

/// <summary>
/// Panel staff. The user name is the email itself; the phone number is in Identity's PhoneNumber field.
/// </summary>
public sealed class User : IdentityUser<int>
{
    /// <summary>Display name.</summary>
    public string NameSurname { get; set; } = "";
    /// <summary>An inactive account cannot sign in; deactivating also ends the open session (the security stamp is renewed).</summary>
    public bool Active { get; set; } = true;
    public DateTime CreationDate { get; set; }
    public DateTime? LastLogin { get; set; }
}

/// <summary>Panel roles. The permission matrix is in Infrastructure/PanelPermission.cs.</summary>
public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Content = "Content";
    public const string Order = "Order";

    public static readonly string[] All = [Admin, Content, Order];

    public static string Label(string role) => role switch
    {
        Admin => "Admin",
        Content => "Content editor",
        Order => "Sales",
        _ => role,
    };

    /// <summary>AppRoles are added to the database through model seeding (EnsureCreated and the first migration create the same rows).</summary>
    internal static readonly IdentityRole<int>[] Seed =
    [
        new() { Id = 1, Name = Admin, NormalizedName = "ADMIN", ConcurrencyStamp = "role-admin" },
        new() { Id = 2, Name = Content, NormalizedName = "CONTENT", ConcurrencyStamp = "role-content" },
        new() { Id = 3, Name = Order, NormalizedName = "ORDER", ConcurrencyStamp = "role-order" },
    ];
}

/// <summary>Commerce claims written to the session cookie (in addition to Identity's identity, name and role claims).</summary>
public static class IdentityClaims
{
    public const string Name = "commerce:name";
}
