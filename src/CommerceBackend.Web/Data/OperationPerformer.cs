using System.Reflection;

namespace CommerceBackend.Web.Data;

/// <summary>
/// Who is making the change: the "performer" fields (PageVersion, LegalText, LegalTextDraft, MediaFile.Uploader) are filled from here.
/// It is ambient information that flows with AsyncLocal, so it also applies to contexts created separately through IDbContextFactory.
///   HTTP request : a middleware in Infrastructure/IdentitySetup sets the signed-in staff user ("anonymous" without a session).
///   Console/tool : using (OperationPerformer.System("match-upload")) { ... } gives "system:match-upload".
///   Otherwise    : "system:" + the running program name (for example system:CommerceBackend.Seed).
/// </summary>
public sealed record OperationPerformer(string Name)
{
    static readonly AsyncLocal<OperationPerformer?> valid = new();
    static readonly OperationPerformer Default = new("system:" + (Assembly.GetEntryAssembly()?.GetName().Name ?? "unknown"));

    public const string Anonymous = "anonymous";

    public static OperationPerformer Valid => valid.Value ?? Default;

    /// <summary>Sets the performer for this flow (and jobs started from it); Dispose restores the previous one.</summary>
    public static IDisposable Start(OperationPerformer performer)
    {
        var previous = valid.Value;
        valid.Value = performer;
        return new Back(previous);
    }

    /// <summary>Console command or batch job: performer "system:&lt;command&gt;".</summary>
    public static IDisposable System(string command) => Start(new OperationPerformer("system:" + command));

    sealed class Back(OperationPerformer? previous) : IDisposable
    {
        public void Dispose() => valid.Value = previous;
    }
}
