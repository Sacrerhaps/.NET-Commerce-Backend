using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

/// <summary>An old address arriving over http or the bare domain gets the host fix and the 301 map in a SINGLE step.</summary>
public class SingleStepRedirectTest
{
    [Theory]
    [InlineData("http://example.com/u/ada-01")]
    [InlineData("https://example.com/u/ada-01/")]
    [InlineData("http://www.example.com/U/Ada-01")]
    [InlineData("https://www.example.com/u/ada-01")]
    public async Task Old_address_reaches_the_target_in_one_hop_from_any_entry(string address)
    {
        const string Root = "https://www.example.com";
        using var f = new CommerceFactory { Environment = "Production", Settings = { ["Site:CanonicalAddress"] = Root } };
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/u/ada-01", NewPath = "/products/executive-bundles" });
            db.SaveChanges();
        }

        var c = f.Client();
        var r = await c.GetAsync(address);
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        var target = r.Headers.Location!.ToString();
        Assert.Equal(Root + "/products/executive-bundles", target.StartsWith('/') ? Root + target : target);
    }
}
