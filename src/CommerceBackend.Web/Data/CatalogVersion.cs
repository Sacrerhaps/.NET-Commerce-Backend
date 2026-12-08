using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CommerceBackend.Web.Data;

/// <summary>Counter that increases on every successful save affecting the storefront. The catalog cache refreshes by watching it.</summary>
public sealed class CatalogVersion
{
    long value;
    public long Value => Interlocked.Read(ref value);
    public void Increase() => Interlocked.Increment(ref value);
}

/// <summary>
/// The version is increased after the save succeeds (increasing it before could cache old data under the new version).
/// If the save is inside a database transaction opened by the caller (the panel runs every POST in a transaction), the increase
/// happens when the transaction COMMITS: a storefront request arriving before the commit cannot build the catalog from old data
/// and store it under the new version, and a rolled-back transaction does not bump the version for nothing.
/// </summary>
public sealed class CatalogChangeInterceptor(CatalogVersion version) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Saved(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context);
        return ValueTask.FromResult(result);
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

    void Saved(DbContext? context)
    {
        if (context is not CommerceDb { CatalogChanged: true } db) return;
        db.CatalogChanged = false;
        // A transaction EF opened itself is already committed here (CurrentTransaction is empty); the caller's is not.
        if (db.Database.CurrentTransaction is null) version.Increase();
        else db.CatalogConfirmationPending = true;
    }

    void Confirmed(DbContext? context)
    {
        if (context is not CommerceDb { CatalogConfirmationPending: true } db) return;
        db.CatalogConfirmationPending = false;
        version.Increase();
    }

    static void Abandoned(DbContext? context)
    {
        if (context is CommerceDb db) db.CatalogConfirmationPending = false;
    }
}
