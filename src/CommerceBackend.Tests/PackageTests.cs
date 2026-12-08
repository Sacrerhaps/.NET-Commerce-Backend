using CommerceBackend.Tests.Infrastructure;

namespace CommerceBackend.Tests;

/// <summary>Package list rules.</summary>
public class PackageTests
{
    [Fact]
    public void Package_list_does_not_reference_SixLabors()
    {
        var root = RepoRoot.Root();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "src", "Directory.Packages.props"));
        foreach (var d in files)
            Assert.DoesNotContain("SixLabors", File.ReadAllText(d), StringComparison.OrdinalIgnoreCase);
    }
}
