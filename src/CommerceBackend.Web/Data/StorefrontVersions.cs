using System.Collections.Frozen;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CommerceBackend.Web.Data;

/// <summary>Counter that increases on every successful save to the setting table (the counterpart of CatalogVersion). SettingReader watches it.</summary>
public sealed class SettingVersion
{
    long value;
    public long Value => Interlocked.Read(ref value);
    public void Increase() => Interlocked.Increment(ref value);
}

/// <summary>
/// Counter that increases on every successful save of panel content shown on the storefront (pages and versions, menus, legal texts).
/// StorefrontContent buna bakar.
/// </summary>
public sealed class ContentVersion
{
    long value;
    public long Value => Interlocked.Read(ref value);
    public void Increase() => Interlocked.Increment(ref value);
}

/// <summary>
/// Before saving, it checks whether a setting or content row is changing, and after a SUCCESSFUL save it increases the related
/// version (same rule as CatalogChangeInterceptor and RedirectChangeInterceptor). If the save is inside a database transaction
/// opened by the caller (the panel runs every POST in a transaction), the increase happens when the transaction COMMITS: a
/// storefront request arriving before the commit cannot build its cache from old data and store it under the new version, and
/// a rolled-back transaction does not bump the version for nothing.
/// Writes made outside SaveChanges (another process, for example CommerceBackend.Seed) are picked up by the caches' 5 minute maximum age.
/// When a new storefront data type is added: a setting goes in SettingTypes, content such as a page or menu goes in ContentTypes.
/// </summary>
public sealed class StorefrontChangeInterceptor(SettingVersion setting, ContentVersion content) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    internal static readonly FrozenSet<Type> SettingTypes = new[] { typeof(Setting) }.ToFrozenSet();

    internal static readonly FrozenSet<Type> ContentTypes = new[]
    {
        typeof(SitePage), typeof(PageVersion), typeof(Menu), typeof(MenuItem), typeof(LegalText),
    }.ToFrozenSet();

    /// <summary>Pending increases per context (kept here because rows are Unchanged after the save).</summary>
    sealed class Flag
    {
        public bool Setting;
        public bool Content;
        public bool Empty => !Setting && !Content;
    }

    readonly ConditionalWeakTable<DbContext, Flag> pending = new();
    readonly ConditionalWeakTable<DbContext, Flag> confirmationPending = new();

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
        if (context is null) return;
        var b = new Flag();
        foreach (var e in context.ChangeTracker.Entries())
        {
            if (e.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            var t = e.Metadata.ClrType;
            b.Setting |= SettingTypes.Contains(t);
            b.Content |= ContentTypes.Contains(t);
        }
        if (b.Empty) pending.Remove(context);
        else pending.AddOrUpdate(context, b);
    }

    void Notify(DbContext? context)
    {
        if (context is null || !pending.TryGetValue(context, out var b)) return;
        pending.Remove(context);
        // A transaction EF opened itself is already committed here (CurrentTransaction is empty); the caller's is not.
        if (context.Database.CurrentTransaction is null)
        {
            Increase(b);
            return;
        }
        var previous = confirmationPending.GetValue(context, _ => new Flag());
        previous.Setting |= b.Setting;
        previous.Content |= b.Content;
    }

    void Confirmed(DbContext? context)
    {
        if (context is null || !confirmationPending.TryGetValue(context, out var b)) return;
        confirmationPending.Remove(context);
        Increase(b);
    }

    void Abandoned(DbContext? context)
    {
        if (context is not null) confirmationPending.Remove(context);
    }

    void Increase(Flag b)
    {
        if (b.Setting) setting.Increase();
        if (b.Content) content.Increase();
    }
}
