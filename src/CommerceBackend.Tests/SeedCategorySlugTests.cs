using System.Text.Json.Nodes;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

/// <summary>
/// In the first-setup seed, section fields name a category by slug (ids are specific to an installation): a found slug becomes
/// an id, a slug not found in a list is skipped, and a section whose single category is not found is not written. The home seed
/// carries the priority categories and the Sofas storefront.
/// </summary>
public class SeedCategorySlugTests
{
    static readonly Dictionary<string, int> Categories = new() { ["manager-chairs"] = 7, ["sofas"] = 9 };
    static int? Resolve(string slug) => Categories.TryGetValue(slug, out var id) ? id : null;

    static JsonObject Section(string id, string type, JsonObject fields) =>
        new() { ["id"] = id, ["type"] = type, ["version"] = 1, ["hidden"] = false, ["fields"] = fields, ["view"] = new JsonObject() };

    [Fact]
    public void A_slug_becomes_an_id_a_missing_one_in_a_list_is_skipped_and_an_id_stays_as_it_is()
    {
        var sections = new JsonArray(
            Section("band", SectionTypes.CategoryBanner, new JsonObject { ["source"] = "all", ["priority"] = new JsonArray("manager-chairs", "nonexistent", "sofas", 3) }),
            Section("storefront", SectionTypes.ProductStorefront, new JsonObject { ["source"] = "category", ["category"] = "sofas", ["productCount"] = 5 }));

        var output = ContentSeed.CategorySlugsResolve(sections, Resolve);

        Assert.Equal(2, output.Count);
        Assert.Equal("[7,9,3]", output[0]!["fields"]!["priority"]!.ToJsonString());
        Assert.Equal(9, output[1]!["fields"]!["category"]!.GetValue<int>());
        Assert.Equal("sofas", sections[1]!["fields"]!["category"]!.GetValue<string>());     // the input is not changed
    }

    [Fact]
    public void A_section_whose_only_category_is_missing_is_dropped_and_the_others_stay()
    {
        var sections = new JsonArray(
            Section("storefront", SectionTypes.ProductStorefront, new JsonObject { ["source"] = "categories", ["categoryCount"] = 3, ["productCount"] = 5 }),
            Section("none", SectionTypes.ProductStorefront, new JsonObject { ["source"] = "category", ["category"] = "nonexistent", ["productCount"] = 5 }));

        var output = ContentSeed.CategorySlugsResolve(sections, Resolve);

        Assert.Equal(["storefront"], output.Select(b => b!["id"]!.GetValue<string>()));
    }

    [Fact]
    public void The_home_seed_carries_priority_categories_and_the_sofas_storefront_by_slug_and_is_valid()
    {
        Assert.Empty(ContentSeed.Audit());
        var seed = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "Data", "Seed", "content-seed.json")))!;
        var main = seed["pages"]!.AsArray().Single(s => s!["key"]!.GetValue<string>() == PageKeys.Home)!["sections"]!.AsArray();
        var band = main.Single(b => b!["type"]!.GetValue<string>() == SectionTypes.CategoryBanner)!["fields"]!;
        Assert.Equal("""["manager-chairs","meeting-chairs","work-chairs","sofas"]""", band["priority"]!.ToJsonString());
        var storefronts = main.Where(b => b!["type"]!.GetValue<string>() == SectionTypes.ProductStorefront).Select(b => b!["fields"]!).ToList();
        Assert.Equal(2, storefronts.Count);
        Assert.Equal("sofas", storefronts[1]["category"]!.GetValue<string>());
        Assert.Null(storefronts[0]["altButtonText"]);                                                // "All products" is in the bottom storefront
        Assert.Equal("All products", storefronts[1]["altButtonText"]!.GetValue<string>());
    }
}
