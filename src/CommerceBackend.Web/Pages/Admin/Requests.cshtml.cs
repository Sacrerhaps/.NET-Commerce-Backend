using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>List row (not the full text, a short summary).</summary>
public sealed record RequestRow(int Id, RequestType Type, RequestStatus Status, string Name, string? Company, string? Phone, string? Email,
    string? Summary, DateTime Date, bool Anonymous);

/// <summary>Notification e-mail of a request (queue row): recipient, status, attempts, last error.</summary>
public sealed record RequestEmailRow(string Recipient, EmailStatus Status, int Attempt, string? LastError, DateTime Time, DateTime? SendingTime);

/// <summary>
/// Incoming requests: contact messages and corporate quote requests from the forms on the site. List (new ones
/// highlighted, type and status filter, pagination), detail (/admin/requests/{id}: all fields, status of the notification e-mail,
/// "Reply by e-mail" and "Call"), status change (New, Read, Replied) and deletion. Deletion cannot be undone, and the copy of the request in the e-mail queue rows
/// is emptied too (an e-mail that already reached the recipient's mailbox is not in our hands and must be deleted by hand). Roles: Sales and Admin.
/// </summary>
[Guide("requests")]
public sealed class RequestsModel(CommerceDb db) : PanelPageModel(db)
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    [BindProperty(SupportsGet = true, Name = "id")] public int? Id { get; set; }
    [BindProperty(SupportsGet = true, Name = "type")] public string? TypeFilter { get; set; }
    [BindProperty(SupportsGet = true, Name = "status")] public string? StatusFilter { get; set; }
    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int PageNo { get; set; } = 1;
    [BindProperty] public string? NewStatus { get; set; }

    public PagedList<RequestRow>? List { get; private set; }
    public IReadOnlyDictionary<string, int> Numbers { get; private set; } = new Dictionary<string, int>();
    public Request? Selected { get; private set; }
    public IReadOnlyList<RequestEmailRow> Emails { get; private set; } = [];

    public static string Time(DateTime utc) => Clock.TurkeyClock(utc).ToString("d MMM yyyy HH:mm", Tr);

    public static string TypeName(RequestType t) => t == RequestType.Quote ? "Corporate quote" : "Contact";

    public static string StatusName(RequestStatus d) => d switch
    {
        RequestStatus.New => "New",
        RequestStatus.Read => "Read",
        _ => "Replied",
    };

    public static string EmailStatusName(EmailStatus d) => d switch
    {
        EmailStatus.Pending => "Waiting to be sent",
        EmailStatus.Sent => "Sent",
        EmailStatus.Failed => "Will be retried",
        _ => "Failed",
    };

    static RequestType? TypeRead(string? s) => s switch { "contact" => RequestType.Contact, "quote" => RequestType.Quote, _ => null };

    static RequestStatus? StatusRead(string? s) => s switch
    {
        "new" => RequestStatus.New,
        "read" => RequestStatus.Read,
        "replied" => RequestStatus.Replied,
        _ => null,
    };

    public static string StatusValue(RequestStatus d) => d switch
    {
        RequestStatus.New => "new",
        RequestStatus.Read => "read",
        _ => "replied",
    };

    public async Task<IActionResult> OnGetAsync() => await UploadAsync() ? Page() : NotFound();

    async Task<bool> UploadAsync()
    {
        if (Id is { } id)
        {
            Selected = await Db.Requests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
            if (Selected is null) return false;
            var key = RequestRecord.RelatedEntity(id);
            Emails = await Db.EmailQueue.AsNoTracking().Where(x => x.RelatedEntity == key).OrderBy(x => x.Id)
                .Select(x => new RequestEmailRow(x.Recipient, x.Status, x.Attempt, x.LastError, x.Time, x.SendingTime)).ToListAsync();
        }

        var numbers = await Db.Requests.AsNoTracking().GroupBy(x => new { x.Type, x.Status })
            .Select(g => new { g.Key.Type, g.Key.Status, Quantity = g.Count() }).ToListAsync();
        Numbers = new Dictionary<string, int>
        {
            ["all"] = numbers.Sum(x => x.Quantity),
            ["contact"] = numbers.Where(x => x.Type == RequestType.Contact).Sum(x => x.Quantity),
            ["quote"] = numbers.Where(x => x.Type == RequestType.Quote).Sum(x => x.Quantity),
            ["new"] = numbers.Where(x => x.Status == RequestStatus.New).Sum(x => x.Quantity),
            ["read"] = numbers.Where(x => x.Status == RequestStatus.Read).Sum(x => x.Quantity),
            ["replied"] = numbers.Where(x => x.Status == RequestStatus.Replied).Sum(x => x.Quantity),
        };

        var q = Db.Requests.AsNoTracking();
        if (TypeRead(TypeFilter) is { } type) q = q.Where(x => x.Type == type);
        if (StatusRead(StatusFilter) is { } status) q = q.Where(x => x.Status == status);
        var sorted = q.OrderByDescending(x => x.CreationDate).ThenByDescending(x => x.Id)
            .Select(x => new RequestRow(x.Id, x.Type, x.Status, x.Name, x.Company, x.Phone, x.Email,
                x.Type == RequestType.Quote ? x.Products : x.Message, x.CreationDate, x.Anonymization != null));
        List = await PagedList<RequestRow>.CreateAsync(sorted, PageNo);
        return true;
    }

    /// <summary>After a status change the user returns to the detail page (list filters are not kept; there is a link from the detail to the list).</summary>
    public async Task<IActionResult> OnPostStatusAsync(int id)
    {
        if (StatusRead(NewStatus) is not { } newValue) return BadRequest();
        return await OperationAsync(async () =>
            {
                var t = await Db.Requests.SingleOrDefaultAsync(x => x.Id == id);
                if (t is null) { Error = "Request not found; it may have been deleted."; return null; }
                if (t.Status == newValue) return $"Request #{id} is already {StatusName(newValue).ToLower(Tr)}.";
                VersionAudit(t);
                t.Status = newValue;
                await Db.SaveChangesAsync();
                return $"Request #{id} marked as {StatusName(newValue).ToLower(Tr)}.";
            },
            againShow: async () => { Id = id; return await UploadAsync() ? Page() : NotFound(); },
            after: () => LocalRedirect("/admin/requests/" + id.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Deletes the request (personal data; a data protection deletion request or an unwanted message). Cannot be undone.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int id) =>
        await OperationAsync(async () =>
            {
                var t = await Db.Requests.SingleOrDefaultAsync(x => x.Id == id);
                if (t is null) return $"Request #{id} is already deleted.";
                VersionAudit(t);
                Db.Requests.Remove(t);
                await RequestRecord.EmailsClearAsync(Db, [id], "request deleted");
                await Db.SaveChangesAsync();
                return $"Request #{id} deleted. The record on the site and the copy in the e-mail queue were cleaned; the notification e-mail that reached the recipients' mailboxes must be deleted by hand.";
            },
            againShow: async () => { Id = id; return await UploadAsync() ? Page() : NotFound(); },
            after: () => LocalRedirect("/admin/requests"));
}
