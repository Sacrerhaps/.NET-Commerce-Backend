namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Per-key ordering within the process: jobs with the same key run one at a time, different keys do not wait for each other.
///   Login(email): concurrent login attempts on one account cannot overwrite each other's counter and bypass the lockout.
///   Admin       : staff management is serialized, so two admins cannot deactivate each other and leave no administrator.
/// A key's record is removed when nothing is waiting, so attempts with unknown emails do not grow memory.
/// Meant for a single process (IIS in-process, one worker). With several processes the last line of defense is the database:
/// the row version conflict (login retries) and the audit inside the transaction.
/// </summary>
public sealed class OperationOrder
{
    public const string Admin = "admin";

    public static string Login(string normalizeEmail) => "login:" + normalizeEmail;

    sealed class Record
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        /// <summary>Holders plus waiters; guarded by the dictionary lock.</summary>
        public int Using;
    }

    readonly Dictionary<string, Record> records = new(StringComparer.Ordinal);

    /// <summary>Takes the turn; Dispose releases it.</summary>
    public async Task<IDisposable> TakeAsync(string key)
    {
        Record k;
        lock (records)
        {
            if (!records.TryGetValue(key, out k!)) records[key] = k = new Record();
            k.Using++;
        }
        await k.Lock.WaitAsync();
        return new Dropper(this, key, k);
    }

    /// <summary>Number of records in the dictionary (test: drops to zero when work finishes).</summary>
    internal int RecordCount
    {
        get
        {
            lock (records) return records.Count;
        }
    }

    void Drop(string key, Record k)
    {
        k.Lock.Release();
        lock (records)
            if (--k.Using == 0) records.Remove(key);
    }

    sealed class Dropper(OperationOrder order, string key, Record k) : IDisposable
    {
        int dropped;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref dropped, 1) == 0) order.Drop(key, k);
        }
    }
}
