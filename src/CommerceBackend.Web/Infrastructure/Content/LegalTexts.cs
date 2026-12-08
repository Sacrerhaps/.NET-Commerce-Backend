using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Published legal text version (storefront cache and panel display).</summary>
public sealed record LegalVersion(LegalTextType Type, int Version, string Title, string Content, string? VersionNote, DateTime EffectiveDate, string Performer);

