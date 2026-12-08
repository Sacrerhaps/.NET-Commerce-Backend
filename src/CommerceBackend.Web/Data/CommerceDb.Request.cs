using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Data;

/// <summary>Upper limits of request fields: column length, server validation (RequestValidator) and the maxlength in the form read the same value.</summary>
public static class RequestLimits
{
    public const int Name = 80;
    public const int Phone = 30;
    public const int Email = 254;
    public const int Company = 120;
    public const int Products = 500;
    public const int Message = 2000;
    public const int IpSummary = 32;
}

// Incoming requests schema.
public sealed partial class CommerceDb
{
    static void RequestModel(ModelBuilder m)
    {
        m.Entity<Request>(e =>
        {
            e.ToTable("Requests");
            e.Property(x => x.Name).HasMaxLength(RequestLimits.Name);
            e.Property(x => x.Phone).HasMaxLength(RequestLimits.Phone);
            e.Property(x => x.Email).HasMaxLength(RequestLimits.Email);
            e.Property(x => x.Company).HasMaxLength(RequestLimits.Company);
            e.Property(x => x.Products).HasMaxLength(RequestLimits.Products);
            e.Property(x => x.Message).HasMaxLength(RequestLimits.Message);
            e.Property(x => x.PageAddress).HasMaxLength(PathLength);
            e.Property(x => x.IpSummary).HasMaxLength(RequestLimits.IpSummary);
            e.HasIndex(x => new { x.Status, x.CreationDate }); // panel: new requests and the badge
            e.HasIndex(x => new { x.Type, x.CreationDate });
            e.HasIndex(x => new { x.Anonymization, x.CreationDate }); // those past the retention period
        });
    }
}
