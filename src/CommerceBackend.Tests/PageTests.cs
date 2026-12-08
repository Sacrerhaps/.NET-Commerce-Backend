using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

public class PageTests(CommerceFactory f) : IClassFixture<CommerceFactory>
{
    [Fact]
    public void Seed_loads_all_temporary_products()
    {
        var k = f.Services.GetRequiredService<Catalog>();
        Assert.Equal(10, k.Products.Count);
        Assert.All(k.Products, u => Assert.True(u.Temporary));
        Assert.Equal(520_000m, k.Products[0].Price);  // most expensive first
    }
}

public class SearchTests(CommerceFactory f) : IClassFixture<CommerceFactory>
{
    Catalog K => f.Services.GetRequiredService<Catalog>();

    [Theory]
    [InlineData("upholstered", 2)]
    [InlineData("UPHOLSTERED", 2)]
    [InlineData("manager chair", 5)]
    [InlineData("mesh fjord", 1)]
    [InlineData("executive", 5)]
    [InlineData("nonexistent-thing", 0)]
    [InlineData("   ", 10)]
    public void Search_ignores_Turkish_letter_and_case_differences(string query, int expected) =>
        Assert.Equal(expected, K.Search(query).Count());
}
