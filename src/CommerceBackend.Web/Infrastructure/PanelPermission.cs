using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Authorization;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// The SINGLE place for the panel's role matrix: page permissions (the Razor Pages rules in IdentitySetup) and the links visible in the menu
/// (_PanelLayout) are read from here. A page under /Admin that is not listed here only requires "being staff";
/// Login and PasswordSet are open to everyone.
/// </summary>
public static class PanelPermission
{
    public const string Staff = "PanelStaff";
    public const string Content = "PanelContent";
    public const string Order = "PanelOrder";
    public const string Admin = "PanelAdmin";

    /// <summary>
    /// Razor page path to policy. A new panel page is also written here (the permission test and the guide test walk this list).
    /// Price lists are not uploaded from the panel: the import is done by an external tool.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Pages = new Dictionary<string, string>
    {
        ["/Admin/Index"] = Staff,
        // Catalog
        ["/Admin/Products/Index"] = Content,
        ["/Admin/Products/New"] = Content,
        ["/Admin/Products/Edit"] = Content,
        ["/Admin/Products/Basic"] = Content,
        ["/Admin/Products/Variants"] = Content,
        ["/Admin/Products/Images"] = Content,
        ["/Admin/Products/Colors"] = Content,
        ["/Admin/Products/Bundle"] = Content,
        ["/Admin/Products/Seo"] = Content,
        ["/Admin/Products/Csv"] = Content,
        ["/Admin/Categories"] = Content,
        ["/Admin/Swatch"] = Content,
        ["/Admin/Media"] = Content,
        ["/Admin/Bulk"] = Content,
        // Site content. The Settings page is open to Content; the groups of settings with their own role are tied
        // to that role (SettingSchema.Groups): Content neither sees nor writes those groups (direct POST included).
        ["/Admin/Settings"] = Content,
        ["/Admin/Pages"] = Content,
        ["/Admin/Page"] = Content,
        // A blog post is a page: the editor and preview are /Admin/Page and /Admin/Preview/Page.
        ["/Admin/Blog"] = Content,
        ["/Admin/Preview/Page"] = Content,
        ["/Admin/Menus"] = Content,
        ["/Admin/Legal"] = Admin,
        // Redirects are open to Content; changing approved mapping rows requires Admin inside the page.
        ["/Admin/Redirects"] = Content,
        // Incoming requests: contact and quote requests from the site's forms; sales work, seen by Sales and Admin.
        ["/Admin/Requests"] = Order,
        ["/Admin/Users"] = Admin,
    };

    /// <summary>Panel pages open to everyone (login, forgot password and password setup).</summary>
    public static readonly string[] Open = ["/Admin/Login", "/Admin/ForgotPassword", "/Admin/PasswordSet"];

    internal static void PoliciesAdd(AuthorizationBuilder b)
    {
        static AuthorizationPolicyBuilder Base(AuthorizationPolicyBuilder p) => p.RequireAuthenticatedUser();

        b.AddPolicy(Staff, p => Base(p));
        b.AddPolicy(Content, p => Base(p).RequireRole(AppRoles.Admin, AppRoles.Content));
        b.AddPolicy(Order, p => Base(p).RequireRole(AppRoles.Admin, AppRoles.Order));
        b.AddPolicy(Admin, p => Base(p).RequireRole(AppRoles.Admin));
    }
}
