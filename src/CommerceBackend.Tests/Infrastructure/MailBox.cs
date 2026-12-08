using System.Text.RegularExpressions;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Test helper that reads the outgoing email queue.</summary>
public static class MailBox
{
    /// <summary>The latest email (of the given type) queued for this address.</summary>
    public static async Task<EmailQueue?> LastEmailAsync(WebApplicationFactory<Program> f, string recipient, string? type = null)
    {
        using var db = Panel.Db(f);
        return await db.EmailQueue.AsNoTracking().Where(x => x.Recipient == recipient && (type == null || x.Type == type))
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
    }

    public static string Connection(string? body, string path)
    {
        var m = Regex.Match(body ?? "", "https?://[^/\\s]+(" + Regex.Escape(path) + "\\?token=[0-9]+\\.[A-Za-z0-9_%-]+)");
        Assert.True(m.Success, $"No {path} link in the email.");
        return m.Groups[1].Value;
    }
}
