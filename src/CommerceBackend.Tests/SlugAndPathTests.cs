using CommerceBackend.Web.Shared;

namespace CommerceBackend.Tests;

public class SlugAndPathTests
{
    [Theory]
    [InlineData("Manager Chair", "manager-chair")]
    // Turkish-locale input: dotted/dotless I and s-cedilla
    [InlineData("IŞIK PEARL WORK DESK", "isik-pearl-work-desk")]
    [InlineData("  Executive -- Bundle  ", "executive-bundle")]
    [InlineData("Café Ötesi", "cafe-otesi")]
    [InlineData("Desk 180×90 cm", "desk-180-90-cm")]
    [InlineData("Aster / Luxury", "aster-luxury")]
    [InlineData("---", "")]
    [InlineData(null, "")]
    public void Slug_maps_Turkish_letters_independent_of_culture(string? input, string expected) =>
        Assert.Equal(expected, SlugManufacturer.Generate(input));

    [Fact]
    public void Slug_is_the_same_when_the_current_culture_is_Turkish()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.Equal("inner-architectural-scaffold", SlugManufacturer.Generate("INNER ARCHITECTURAL SCAFFOLD"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Collisions_get_a_numeric_suffix()
    {
        var full = new HashSet<string> { "desk", "desk-2" };
        Assert.Equal("desk-3", SlugManufacturer.Unique("desk", full.Contains));
        Assert.Equal("sidetable", SlugManufacturer.Unique("sidetable", full.Contains));
    }

    [Theory]
    [InlineData("https://www.example.com/u/Executive-Bundle/?ref=1#x", "/u/executive-bundle")]
    // percent-encoded Turkish dotless i
    [InlineData("/k/Office%20Chair%C4%B1//", "/k/office chairı")]
    [InlineData("/U/PEARL", "/u/pearl")]
    [InlineData("u//a///b/", "/u/a/b")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    public void Old_path_is_normalized(string input, string expected) =>
        Assert.Equal(expected, Paths.Normalize(input));
}

public class PathNormalizationRepeatTest
{
    [Theory]
    [InlineData("/a%2541")]
    [InlineData("/k/Office%20Chair%C4%B1//")]
    [InlineData("/u/%25%25x")]
    [InlineData("/U/PEARL?x=1")]
    public void Applying_twice_gives_the_same_result(string path)
    {
        var one = Paths.Normalize(path);
        Assert.Equal(one, Paths.Normalize(one));
    }
}
