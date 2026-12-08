using System.Data.Common;
using System.Runtime.CompilerServices;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>Counter that increases on every successful save to the Redirect table (counterpart of CatalogVersion).</summary>
public sealed class RedirectVersion
{
    long value;
    public long Value => Interlocked.Read(ref value);
    public void Increase() => Interlocked.Increment(ref value);
}

/// <summary>
/// Checks before the save whether a Redirect row changes, and bumps the version when the save SUCCEEDS
/// (after the save the rows are Unchanged, so this information is kept here per context).
/// If the save is inside a database transaction opened by the user (every panel POST runs inside one), the bump happens when the
/// transaction is COMMITTED (same rule as CatalogChangeInterceptor): so a request arriving before the commit cannot build the map from old data and
/// store the new version, and the version does not bump for nothing if the transaction is rolled back.
/// Writes outside SaveChanges (ExecuteUpdate, another process, manual SQL) are caught by the cache's 5 minute maximum lifetime.
/// </summary>
public sealed class RedirectChangeInterceptor(RedirectVersion version) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    static readonly object Marker = new();
    readonly ConditionalWeakTable<DbContext, object> pending = new();
    readonly ConditionalWeakTable<DbContext, object> confirmationPending = new();

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Mark(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Mark(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Notify(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Notify(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context is { } c) pending.Remove(c);
    }

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } c) pending.Remove(c);
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Confirmed(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Confirmed(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Abandoned(eventData.Context);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Abandoned(eventData.Context);
        return Task.CompletedTask;
    }

    void Mark(DbContext? context)
    {
        if (context is CommerceDb db && db.ChangeTracker.Entries<Redirect>()
                .Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            pending.AddOrUpdate(db, Marker);
    }

    void Notify(DbContext? context)
    {
        if (context is null || !pending.Remove(context)) return;
        // A transaction opened by EF itself has already been committed here (CurrentTransaction is empty); the user's has not yet.
        if (context.Database.CurrentTransaction is null) version.Increase();
        else confirmationPending.AddOrUpdate(context, Marker);
    }

    void Confirmed(DbContext? context)
    {
        if (context is not null && confirmationPending.Remove(context)) version.Increase();
    }

    void Abandoned(DbContext? context)
    {
        if (context is not null) confirmationPending.Remove(context);
    }
}
