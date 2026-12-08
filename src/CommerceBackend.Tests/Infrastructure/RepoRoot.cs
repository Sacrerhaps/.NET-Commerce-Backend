namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Repository root for tests that read files in the repository (searched upward from the test output folder).</summary>
public static class RepoRoot
{
    public static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "src", "CommerceBackend.Web", "CommerceBackend.Web.csproj")))
                return d.FullName;
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
