using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CommerceBackend.Tests;

/// <summary>
/// PanelPageModel: every POST runs in a single database transaction, PRG + notification, concurrency (two sessions
/// open the same product, the second save gets a conflict, data is not overwritten).
/// </summary>
public class PanelPageModelTests
{
    /// <summary>The smallest panel screen that saves a product name.</summary>
    [Guide("product-basic")]
    sealed class NameModel(CommerceDb db) : PanelPageModel(db)
    {
        public int ProductId { get; set; }
        public string NewName { get; set; } = "";
        public bool RuleViolation { get; set; }
        /// <summary>Runs just before saving (a race where someone else writes in between).</summary>
        public Action<CommerceDb>? Between { get; set; }
        public int AgainDrawing { get; private set; }

        public Task<IActionResult> SaveAsync() => OperationAsync(async () =>
        {
            var u = await Db.Products.SingleAsync(x => x.Id == ProductId);
            VersionAudit(u);
            u.Name = NewName;
            Between?.Invoke(Db);
            await Db.SaveChangesAsync();
            if (RuleViolation)
            {
                Error = "Rule violation.";
                return null;
            }
            return "Product saved.";
        }, () =>
        {
            AgainDrawing++;
            return Task.FromResult<IActionResult>(Page());
        });

        public bool ConfirmationVar(string? towrite = null) => ConfirmationGiven(towrite);
    }

    static NameModel Model(CommerceDb db, int productId, long version, string newName) => new(db)
    {
        PageContext = new PageContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new CompiledPageActionDescriptor())),
        ProductId = productId,
        Version = version,
        NewName = newName,
    };

    static long Version(TestDb t, int id)
    {
        using var db = t.New();
        return PanelPageModel.VersionValue(db.Products.Single(x => x.Id == id));
    }

    [Fact]
    public async Task A_successful_save_redirects_with_PRG_and_a_notification()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();

        using var db = t.New();
        var m = Model(db, id, Version(t, id), "Ostra Desk");
        var result = await m.SaveAsync();

        Assert.IsType<RedirectToPageResult>(result); // PRG
        Assert.Equal("Product saved.", m.Info);
        Assert.Null(m.Error);
        Assert.Null(m.Conflict);
        using var read = t.New();
        Assert.Equal("Ostra Desk", read.Products.Single().Name);
        Assert.Equal("product-basic", m.GuideKey);
    }

    [Fact]
    public async Task Two_sessions_open_the_same_product_the_second_save_conflicts_a_message_is_shown_and_data_is_not_overwritten()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        var startup = Version(t, id); // both opened the form at the same time

        using (var db = t.New())
            Assert.IsType<RedirectToPageResult>(await Model(db, id, startup, "Alice's name").SaveAsync());
        var firstRecord = Version(t, id);

        using var db2 = t.New();
        var m = Model(db2, id, startup, "Bob's name");
        var result = await m.SaveAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, m.Response.StatusCode);
        Assert.Equal(1, m.AgainDrawing);
        Assert.Null(m.Info);
        Assert.Equal(PanelPageModel.ConflictMessage, m.Conflict);

        using var read = t.New();
        Assert.Equal("Alice's name", read.Products.Single().Name); // not overwritten
        Assert.Equal(firstRecord, Version(t, id));                 // Bob's save was not written: the version did not advance
    }

    [Fact]
    public async Task If_someone_writes_in_between_at_save_time_the_database_rejects_it_with_the_same_conflict_screen()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        using var db = t.New();
        var m = Model(db, id, Version(t, id), "Mine");
        // The version check passed; just before saving someone else writes the same row (a READ COMMITTED race on SQL Server).
        m.Between = mine =>
        {
            using var other = t.New();
            other.Database.UseTransaction(mine.Database.CurrentTransaction!.GetDbTransaction());
            other.Products.Single(x => x.Id == id).Name = "Written in between";
            other.SaveChanges();
        };

        var result = await m.SaveAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, m.Response.StatusCode);
        Assert.NotNull(m.Conflict);
        using var read = t.New();
        Assert.Equal("example-desk", read.Products.Single().Name); // both were in the same transaction: neither was written
        Assert.Equal(m.Version, Version(t, id));
    }

    [Fact]
    public async Task A_rule_violation_writes_nothing_returns_400_and_redraws_the_form()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        using var db = t.New();
        var m = Model(db, id, Version(t, id), "New name");
        m.RuleViolation = true;

        var result = await m.SaveAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, m.Response.StatusCode);
        Assert.Equal("Rule violation.", m.Error);
        Assert.Equal(1, m.AgainDrawing);
        using var read = t.New();
        Assert.Equal("example-desk", read.Products.Single().Name); // SaveChanges was called but the operation was rolled back
        Assert.Equal(m.Version, Version(t, id));
    }

    [Fact]
    public async Task With_no_change_there_is_a_notification_but_the_version_does_not_advance()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        using var db = t.New();
        var m = Model(db, id, Version(t, id), "example-desk"); // the same name

        Assert.IsType<RedirectToPageResult>(await m.SaveAsync());
        Assert.Equal("Product saved.", m.Info);
        // An empty save does not advance the version: someone else with the form open at the same time does not get a pointless conflict.
        Assert.Equal(m.Version, Version(t, id));
    }

    [Fact]
    public async Task A_missing_version_in_the_form_gives_a_clear_error()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        using var db = t.New();
        var m = Model(db, id, 0, "x");
        m.Version = null;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(m.SaveAsync);
        Assert.Contains("Version", ex.Message);
    }

    [Fact]
    public void The_confirmation_dialog_value_is_checked_on_the_server()
    {
        using var t = new TestDb();
        using var db = t.New();
        var m = Model(db, 0, 0, "");
        Assert.False(m.ConfirmationVar());
        m.Confirmation = "yes";
        Assert.True(m.ConfirmationVar());
        Assert.False(m.ConfirmationVar("CONFIRM"));
        m.Confirmation = " CONFIRM ";
        Assert.True(m.ConfirmationVar("CONFIRM"));
        m.Confirmation = "confirm";
        Assert.False(m.ConfirmationVar("CONFIRM"));
    }

    /// <summary>
    /// The panel runs every POST inside a transaction: if the storefront version rose before the commit, a storefront request in between would build the
    /// catalog from old data and store it under the new version (after a save the storefront must show the new price).
    /// </summary>
    [Fact]
    public void The_storefront_version_rises_after_the_commit_in_a_user_transaction_and_does_not_rise_if_it_is_rolled_back()
    {
        using var t = new TestDb();
        t.ProductAdd();
        var s0 = t.Version.Value;
        using (var db = t.New())
        {
            using var operation = db.Database.BeginTransaction();
            db.Products.Single().Name = "x";
            db.SaveChanges();
            Assert.Equal(s0, t.Version.Value);
            operation.Rollback();
        }
        Assert.Equal(s0, t.Version.Value);

        using (var db = t.New())
        {
            using var operation = db.Database.BeginTransaction();
            db.Products.Single().Name = "y";
            db.SaveChanges();
            Assert.Equal(s0, t.Version.Value); // not committed yet
            operation.Commit();
        }
        Assert.Equal(s0 + 1, t.Version.Value);

        using (var db = t.New())
        {
            db.Products.Single().Name = "z"; // a save without a transaction: immediately
            db.SaveChanges();
        }
        Assert.Equal(s0 + 2, t.Version.Value);
    }

    [Fact]
    public void In_the_data_layer_when_two_contexts_write_the_same_row_the_second_is_rejected()
    {
        using var t = new TestDb();
        t.ProductAdd();
        using var a = t.New();
        using var b = t.New();
        var ua = a.Products.Single();
        var ub = b.Products.Single();
        ua.Name = "A";
        a.SaveChanges();
        ub.Name = "B";
        Assert.Throws<DbUpdateConcurrencyException>(() => b.SaveChanges());
        using var read = t.New();
        Assert.Equal("A", read.Products.Single().Name);
    }
}
