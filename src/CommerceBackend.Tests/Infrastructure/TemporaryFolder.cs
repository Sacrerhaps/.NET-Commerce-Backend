namespace CommerceBackend.Tests.Infrastructure;

/// <summary>A temporary folder deleted at the end of the test.</summary>
public sealed class TemporaryFolder : IDisposable
{
    public string FolderRoot { get; } = Path.Combine(Path.GetTempPath(), "commerce-test-" + Guid.NewGuid().ToString("N"));

    public TemporaryFolder() => Directory.CreateDirectory(FolderRoot);

    public string Alt(params string[] parts) => Path.Combine([FolderRoot, .. parts]);

    public void Dispose()
    {
        try { Directory.Delete(FolderRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
