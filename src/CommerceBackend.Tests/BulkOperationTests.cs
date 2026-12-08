using System.Diagnostics;
using System.Globalization;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CommerceBackend.Tests;

/// <summary>
/// Bulk operation: what the preview shows is exactly what is applied; fields outside the target (primary category included)
/// do not change; a 7745-variant operation finishes in one database transaction. Seed: 10 draft products, each with one
/// variant ("Standard") and two categories.
/// </summary>
public class BulkOperationTests(ITestOutputHelper output)
{
    const string Raise5 = "Operation.Type=price&Operation.Direction=increase&Operation.Unit=percent&Operation.Value=5";
    const string All = "scope=filter";

    static async Task<HttpClient> ContentAsync(CommerceFactory f, string email = "content@example.com")
    {
        await Panel.StaffAddAsync(f, email, Panel.Password, AppRoles.Content);
        return await Panel.LogInAsync(f, email);
    }

    static Dictionary<int, (int ProductId, decimal Price)> Prices(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => (v.ProductId, v.GrossPrice));
    }

    static int ProductId(CommerceFactory f, string slug)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Slug == slug).Id;
    }

    /// <summary>Every catalog row and child row, field by field (to check that non-target fields do not change).</summary>
    static Dictionary<string, string> View(CommerceFactory f)
    {
        using var db = f.Db();
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add<T>(IEnumerable<T> list, Func<T, string> key) where T : class
        {
            var type = db.Model.FindEntityType(typeof(T))!;
            foreach (var x in list)
                foreach (var p in type.GetProperties().Where(p => p.PropertyInfo is not null))
                    d[$"{typeof(T).Name}:{key(x)}:{p.Name}"] = p.PropertyInfo!.GetValue(x) switch
                    {
                        DateTime t => t.ToString("O", CultureInfo.InvariantCulture), // finer than a second so a stamp change is visible
                        var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "∅",
                    };
        }
        Add(db.Products.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        Add(db.Variants.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        Add(db.ProductCategories.AsNoTracking().ToList(), x => $"{x.ProductId}-{x.CategoryId}");
        Add(db.Images.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        Add(db.Categories.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        Add(db.ColorOptions.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        Add(db.Redirects.AsNoTracking().ToList(), x => x.Id.ToString(CultureInfo.InvariantCulture));
        return d;
    }

    static List<string> Difference(Dictionary<string, string> before, Dictionary<string, string> after) =>
        before.Keys.Union(after.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Preview_shows_exactly_what_is_applied()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Prices(f);
        using (var db = f.Db()) Assert.Equal(10, db.Products.Count());

        var (r, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, Raise5));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Preview: price 5% increase", html);
        Assert.DoesNotContain("data-confirmation-write", BulkPage.ApplicationLabel(html)); // 5% and 10 products: CONFIRM is not asked
        var rows = BulkPage.Rows(html);
        Assert.Equal(10, rows.Count);
        foreach (var (product, old, newValue) in rows)
        {
            var v = before.Values.Single(x => x.ProductId == product);
            Assert.Equal(MoneyMath.Show(v.Price), old);
            Assert.Equal(MoneyMath.Show(MoneyMath.PercentAdd(v.Price, 5)), newValue);
        }
        // Preview writes nothing.
        Assert.Equal(before, Prices(f));

        r = await BulkPage.ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/bulk?scope=filter", Panel.Path(r));

        // Applied equals previewed (the visible text matches the database value).
        var after = Prices(f);
        foreach (var (product, _, newValue) in rows)
            Assert.Equal(newValue, MoneyMath.Show(after.Values.Single(x => x.ProductId == product).Price));

        // All variants written: each is 5% above its old price.
        foreach (var (id, (_, price)) in before) Assert.Equal(MoneyMath.PercentAdd(price, 5), after[id].Price);

        var notification = await c.GetStringAsync(Panel.Path(r));
        Assert.Contains("Bulk operation applied: 10 products, 10 variants.", notification);
    }

    [Fact]
    public async Task Amount_decrease_is_rounded_to_whole_lira_and_applied_to_all_variants()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Prices(f);

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, "Operation.Type=price&Operation.Direction=decrease&Operation.Unit=amount&Operation.Value=1.250,50&Operation.FullLira=true"));
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        var applied = Prices(f);
        foreach (var (id, (_, price)) in before)
            Assert.Equal(MoneyMath.FullLira(price - 1250.50m), applied[id].Price);
    }

    [Fact]
    public async Task Fields_outside_the_target_do_not_change_including_the_primary_category()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int aster = ProductId(f, "aster-executive-bundle"), ostra = ProductId(f, "ostra-executive-bundle"), ember = ProductId(f, "ember-mesh-manager-chair");
        int chair;
        using (var db = f.Db()) chair = db.Categories.Single(k => k.Slug == "manager-chairs").Id;

        // 1) Price: only GrossPrice (and the product version stamp) changes.
        var before = View(f);
        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(aster, ostra), Raise5));
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        var difference = Difference(before, View(f));
        Assert.All(difference, k => Assert.Matches("^(ProductVariant:\\d+:(GrossPrice|UpdateDate)|Product:\\d+:UpdateDate)$", k));
        Assert.Equal(6, difference.Count); // 2 products x (price + variant stamp + product stamp)

        // 2) Add to category: only the new link row is added; the primary category does not move.
        before = View(f);
        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(aster, ostra, ember), $"Operation.Type=category&Operation.CategoryOperation=add&Operation.CategoryId={chair}"));
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        difference = Difference(before, View(f));
        Assert.All(difference, k => Assert.Matches($"^(ProductCategory:({aster}|{ostra})-{chair}:\\w+|Product:({aster}|{ostra}):UpdateDate)$", k));
        using (var db = f.Db())
        {
            var bag = db.ProductCategories.AsNoTracking().Where(x => x.ProductId == aster).ToList();
            Assert.Equal(2, bag.Count);
            Assert.True(bag.Single(x => x.CategoryId != chair).Primary); // the old primary stays in place
            Assert.False(bag.Single(x => x.CategoryId == chair).Primary);
        }

        // 3) Removing the primary category is not done: the product is skipped and no field changes.
        before = View(f);
        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(ember), $"Operation.Type=category&Operation.CategoryOperation=remove&Operation.CategoryId={chair}"));
        Assert.Contains("primary category; make another category primary first", html);
        Assert.False(BulkPage.ApplicationVar(html));
        Assert.Empty(Difference(before, View(f)));
    }

    [Fact]
    public async Task Large_change_is_not_applied_without_typing_CONFIRM()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var aster = ProductId(f, "aster-executive-bundle");
        var before = Prices(f);
        var address = BulkPage.Address(BulkPage.Selected(aster), "Operation.Type=price&Operation.Direction=increase&Operation.Unit=percent&Operation.Value=30");

        var (_, html) = await BulkPage.OpenAsync(c, address);
        Assert.Contains("data-confirmation-write=\"CONFIRM\"", BulkPage.ApplicationLabel(html));

        var r = await BulkPage.ApplyAsync(c, html, confirmation: "yes");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("requires typing CONFIRM", await r.Content.ReadAsStringAsync());
        Assert.Equal(before, Prices(f));

        r = await BulkPage.ApplyAsync(c, html, confirmation: "CONFIRM");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(MoneyMath.PercentAdd(520_000m, 30), Prices(f).Values.Single(x => x.ProductId == aster).Price);
    }

    [Fact]
    public async Task If_data_changes_after_the_preview_nothing_is_written_and_the_current_preview_is_shown()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Prices(f);
        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, Raise5));

        int id;
        using (OperationPerformer.System("other-staff"))
        using (var db = f.Db())
        {
            var v = db.Variants.OrderBy(x => x.Id).First();
            v.GrossPrice += 1;
            db.SaveChanges();
            id = v.Id;
        }

        var r = await BulkPage.ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var newValue = await r.Content.ReadAsStringAsync();
        Assert.Contains("The selection or these products changed after the preview", newValue);
        Assert.NotEqual(BulkPage.Fingerprint(html), BulkPage.Fingerprint(newValue)); // current preview

        var now = Prices(f);
        Assert.Equal(before[id].Price + 1, now[id].Price);
        foreach (var (k, v) in before.Where(x => x.Key != id)) Assert.Equal(v, now[k]);

        // Applying with the current preview works.
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, newValue)).StatusCode);
        Assert.Equal(MoneyMath.PercentAdd(before[id].Price + 1, 5), Prices(f)[id].Price);
    }

    [Fact]
    public async Task Operation_that_would_drop_a_price_to_zero_or_below_is_not_performed_at_all()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Prices(f);
        var (r, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, "Operation.Type=price&Operation.Direction=decrease&Operation.Unit=amount&Operation.Value=20.000"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("to 0 or below", WebUtility.HtmlDecode(html));
        Assert.Contains("Use a smaller amount", html);
                Assert.False(BulkPage.ApplicationVar(html));
        Assert.Equal(before, Prices(f));
    }

    [Fact]
    public async Task Stock_status_and_lead_time_change_only_on_selected_products()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int a = ProductId(f, "fjord-mesh-manager-chair"), b = ProductId(f, "solo-upholstered-manager-chair");
        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a, b), "Operation.Type=stock&Operation.StockStatus=SoldOut&Operation.Deadline=assign&Operation.DeadlineDay=21"));
        Assert.Contains("Stock status", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);

        using var db = f.Db();
        foreach (var v in db.Variants.AsNoTracking().ToList())
        {
            if (v.ProductId == a || v.ProductId == b) Assert.Equal((StockStatus.SoldOut, (int?)21), (v.StockStatus, v.DeadlineDay));
            else Assert.Equal((StockStatus.MadeToOrder, (int?)null), (v.StockStatus, v.DeadlineDay));
        }
    }

    [Fact]
    public async Task Make_primary_adds_and_demotes_the_old_primary_and_remove_does_not_touch_the_primary()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int aster = ProductId(f, "aster-executive-bundle"), ember = ProductId(f, "ember-mesh-manager-chair");
        int executive, chair;
        using (var db = f.Db())
        {
            executive = db.Categories.Single(k => k.Slug == "executive-bundles").Id;
            chair = db.Categories.Single(k => k.Slug == "manager-chairs").Id;
        }

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(aster, ember), $"Operation.Type=category&Operation.CategoryOperation=primary&Operation.CategoryId={chair}"));
        Assert.Contains("Manager Chairs (also added to the category)", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        using (var db = f.Db())
        {
            var bag = db.ProductCategories.AsNoTracking().Where(x => x.ProductId == aster).ToDictionary(x => x.CategoryId, x => x.Primary);
            Assert.Equal(new Dictionary<int, bool> { [executive] = false, [chair] = true }, bag);
            Assert.True(db.ProductCategories.AsNoTracking().Single(x => x.ProductId == ember).Primary); // it was already primary
        }

        // A non-primary link is removed; removing the primary link is skipped.
        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(aster, ember), $"Operation.Type=category&Operation.CategoryOperation=remove&Operation.CategoryId={executive}"));
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(aster), $"Operation.Type=category&Operation.CategoryOperation=remove&Operation.CategoryId={chair}"));
        Assert.Contains("Skipped by rule: 1 products", html);
        using (var db = f.Db())
            Assert.Equal(new List<(int, bool)> { (chair, true) }, db.ProductCategories.AsNoTracking().Where(x => x.ProductId == aster)
                .Select(x => new { x.CategoryId, x.Primary }).AsEnumerable().Select(x => (x.CategoryId, x.Primary)).ToList());
    }

    [Fact]
    public async Task Publish_reports_products_failing_the_check_unpublish_redirects_and_republishing_closes_the_redirect()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int a = ProductId(f, "fjord-mesh-manager-chair"), b = ProductId(f, "solo-upholstered-manager-chair"), imageless = ProductId(f, "onyx-mesh-manager-chair");
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            db.Images.RemoveRange(db.Images.Where(x => x.ProductId == imageless));
            db.SaveChanges();
        }

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a, b, imageless), "Operation.Type=publish-take"));
        Assert.Contains("Failed the publication check: At least 1 image required", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        using (var db = f.Db())
        {
            var status = db.Products.AsNoTracking().Where(x => x.Id == a || x.Id == b || x.Id == imageless).ToDictionary(x => x.Id, x => (x.Active, x.Temporary));
            Assert.Equal((true, false), status[a]);
            Assert.Equal((true, false), status[b]);
            Assert.Equal((true, true), status[imageless]); // skipped, unchanged
        }

        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a, b), "Operation.Type=inactive-take&Operation.Target=primary"));
        Assert.Contains("/products/manager-chairs (301)", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        using (var db = f.Db())
        {
            Assert.False(db.Products.AsNoTracking().Single(x => x.Id == a).Active);
            var y = db.Redirects.AsNoTracking().Single(x => x.OldPath == "/product/fjord-mesh-manager-chair");
            Assert.Equal(("/products/manager-chairs", 301, RedirectSource.Manual, true), (y.NewPath, y.Code, y.Source, y.Active));
        }
        var storefront = f.Client();
        var git = await storefront.GetAsync("/product/fjord-mesh-manager-chair");
        Assert.Equal(HttpStatusCode.MovedPermanently, git.StatusCode);
        Assert.Equal("/products/manager-chairs", Panel.Path(git));

        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a), "Operation.Type=publish-take"));
        Assert.Contains("closed", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        using (var db = f.Db())
            Assert.False(db.Redirects.AsNoTracking().Single(x => x.OldPath == "/product/fjord-mesh-manager-chair").Active);
        Assert.NotNull(f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find("fjord-mesh-manager-chair"));
    }

    [Fact]
    public async Task Sales_type_does_not_drop_a_published_product_and_shipping_class_changes_only_that_field()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int a = ProductId(f, "fjord-mesh-manager-chair"), b = ProductId(f, "solo-upholstered-manager-chair");
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            // a: published, quote only, price 0. b: quote only, priced.
            var ua = db.Products.Include(x => x.Variants).Single(x => x.Id == a);
            ua.Temporary = false;
            ua.SalesType = SalesType.QuoteRequest;
            ua.Variants[0].GrossPrice = 0;
            db.Products.Single(x => x.Id == b).SalesType = SalesType.QuoteRequest;
            db.SaveChanges();
        }

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a, b), "Operation.Type=sales-type&Operation.SalesType=Sales"));
        Assert.Contains("Would fail the publication check for a published product", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        using (var db = f.Db())
        {
            Assert.Equal(SalesType.QuoteRequest, db.Products.AsNoTracking().Single(x => x.Id == a).SalesType);
            Assert.Equal(SalesType.Sales, db.Products.AsNoTracking().Single(x => x.Id == b).SalesType);
        }

        var before = View(f);
        (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, "Operation.Type=shipping-class&Operation.ShippingClass=FreightRequired"));
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);
        var difference = Difference(before, View(f));
        Assert.True(difference.Count == 20, string.Join("\n", difference));
        Assert.All(difference, k => Assert.Matches("^Product:\\d+:(ShippingClass|UpdateDate)$", k));
    }

    [Fact]
    public async Task Swatch_group_binding_adds_missing_active_colors_and_leaves_existing_ones()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int a = ProductId(f, "fjord-mesh-manager-chair"), b = ProductId(f, "solo-upholstered-manager-chair");
        int group, gray, black, inactive;
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            var g = new ColorGroup { Name = "Fabric A" };
            g.Colors.Add(new Color { Name = "Gray", SwatchCode = "K-1", Order = 1 });
            g.Colors.Add(new Color { Name = "Black", SwatchCode = "K-2", Order = 2 });
            g.Colors.Add(new Color { Name = "Old", SwatchCode = "K-3", Order = 3, Active = false });
            db.ColorGroups.Add(g);
            db.SaveChanges();
            (group, gray, black, inactive) = (g.Id, g.Colors[0].Id, g.Colors[1].Id, g.Colors[2].Id);
            db.ColorOptions.Add(new ProductColorOption { ProductId = a, ColorGroupId = group, ColorId = gray, Required = true, Default = true, PriceDifference = 500 });
            db.SaveChanges();
        }

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(a, b), $"Operation.Type=swatch&Operation.ColorGroupId={group}"));
        Assert.Contains("Black (K-2)", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);

        using var read = f.Db();
        var option = read.ColorOptions.AsNoTracking().ToList();
        Assert.DoesNotContain(option, x => x.ColorId == inactive);
        var aGray = option.Single(x => x.ProductId == a && x.ColorId == gray);
        Assert.Equal((true, true, 500m), (aGray.Required, aGray.Default, aGray.PriceDifference)); // untouched
        var aBlack = option.Single(x => x.ProductId == a && x.ColorId == black);
        Assert.Equal((true, false, 0m), (aBlack.Required, aBlack.Default, aBlack.PriceDifference)); // the group's required flag
        Assert.Equal(new[] { gray, black }.Order(), option.Where(x => x.ProductId == b).Select(x => x.ColorId).Order());
        Assert.All(option.Where(x => x.ProductId == b), x => Assert.False(x.Required));
    }

    [Fact]
    public async Task Without_a_selection_it_asks_for_one_and_a_wrong_role_or_tokenless_request_cannot_write()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var empty = await c.GetStringAsync("/admin/bulk");
        Assert.Contains("Select products first", empty);
        Assert.DoesNotContain("Draft", empty);
        Assert.Contains("No product selected", await c.GetStringAsync("/admin/bulk?scope=selected"));

        var before = Prices(f);
        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(All, Raise5));
        var address = BulkPage.Address(All, Raise5);

        // A tokenless POST is rejected.
        var r = await c.PostAsync(address, new FormUrlEncodedContent([new("Fingerprint", BulkPage.Fingerprint(html))]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);

        // The Order role cannot open the page or POST.
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var s = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.GetAsync(address)).StatusCode);
        var sStartup = await s.GetStringAsync("/admin");
        r = await s.PostAsync(address, new FormUrlEncodedContent([new("__RequestVerificationToken", Panel.Token(sStartup)), new("Fingerprint", BulkPage.Fingerprint(html))]));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(before, Prices(f));
    }

    /// <summary>Page model without a server (volume test): takes the query string and method; defaults to a 5% increase.</summary>
    static BulkModel Model(CommerceDb db, string query, string method, BulkOperationInput? operation = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.QueryString = new QueryString(query);
        return new BulkModel(db)
        {
            PageContext = new PageContext(new ActionContext(ctx, new RouteData(), new CompiledPageActionDescriptor())),
            Operation = operation ?? new BulkOperationInput { Type = "price", Direction = "increase", Unit = "percent", Value = "5" },
        };
    }

    /// <summary>
    /// Unpublishing at volume: each product's target is verified by following the 301 map. Active products of the 2042 redirect to
    /// their primary category; the last product of each category is skipped (the category page would be left without products).
    /// Apply is one database transaction.
    /// </summary>
    [Fact]
    public async Task Volume_unpublish_verifies_targets_skips_the_last_product_of_a_category_and_finishes_in_one_transaction()
    {
        using var t = new VolumeDb();
        t.Upload(2042, 7745);
        int active;
        using (var db = t.New()) active = db.Products.Count(x => x.Active);
        var operation = new BulkOperationInput { Type = "inactive-take", Target = "primary" };
        var duration = Stopwatch.StartNew();

        string fingerprint;
        using (var db = t.New())
        {
            var m = Model(db, "?scope=filter", "GET", operation);
            await m.OnGetAsync();
            var plan = Assert.IsType<BulkPlan>(m.Plan);
            Assert.Equal(13, plan.Skipped.Count); // the last active product in each of the 13 categories
            Assert.Equal(active - 13, plan.AffectedProduct);
            fingerprint = plan.Fingerprint;
        }
        output.WriteLine($"Unpublish preview: {duration.ElapsedMilliseconds} ms");

        var starting = t.Operations.Starting;
        duration.Restart();
        using (var db = t.New())
        {
            var m = Model(db, "?scope=filter", "POST", operation);
            m.Fingerprint = fingerprint;
            m.Confirmation = "CONFIRM";
            Assert.IsType<RedirectResult>(await m.OnPostAsync());
        }
        output.WriteLine($"Unpublish apply: {duration.ElapsedMilliseconds} ms");
        Assert.Equal(1, t.Operations.Starting - starting);
        using (var db = t.New())
        {
            Assert.Equal(13, db.Products.Count(x => x.Active));
            Assert.Equal(13, db.Categories.Count(k => db.ProductCategories.Any(uk => uk.CategoryId == k.Id && uk.Product.Active)));
            Assert.Equal(active - 13, db.Redirects.Count(x => x.Active && x.NewPath.StartsWith("/products/category-")));
        }
    }

    [Fact]
    public async Task Volume_7745_variant_operation_finishes_in_one_transaction()
    {
        using var t = new VolumeDb();
        t.Upload(2042, 7745);
        Dictionary<int, decimal> before;
        using (var db = t.New()) before = db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => v.GrossPrice);
        Assert.Equal(7745, before.Count);
        var duration = Stopwatch.StartNew();

        string fingerprint;
        using (var db = t.New())
        {
            var m = Model(db, "?scope=filter", "GET");
            await m.OnGetAsync();
            var plan = Assert.IsType<BulkPlan>(m.Plan);
            Assert.Equal((2042, 2042, 7745), (plan.SelectedProduct, plan.AffectedProduct, plan.AffectedVariant));
            Assert.True(plan.ConfirmationMustBeTyped); // more than 500 products
            Assert.Equal(5m, plan.AverageChange);
            Assert.Equal(BulkOperation.MaxCount, plan.Largest.Count);
            fingerprint = plan.Fingerprint;
            Assert.False(db.ChangeTracker.HasChanges());
        }
        output.WriteLine($"Preview: {duration.ElapsedMilliseconds} ms");

        // Without CONFIRM: nothing is written.
        using (var db = t.New())
        {
            var m = Model(db, "?scope=filter", "POST");
            m.Fingerprint = fingerprint;
            m.Confirmation = "yes";
            Assert.IsType<PageResult>(await m.OnPostAsync());
            Assert.Equal(StatusCodes.Status400BadRequest, m.Response.StatusCode);
        }
        using (var db = t.New()) Assert.Equal(before, db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => v.GrossPrice));

        var (starting, confirmed) = (t.Operations.Starting, t.Operations.Confirmed);
        duration.Restart();
        using (var db = t.New())
        {
            var m = Model(db, "?scope=filter", "POST");
            m.Fingerprint = fingerprint;
            m.Confirmation = "CONFIRM";
            var result = Assert.IsType<RedirectResult>(await m.OnPostAsync());
            Assert.Equal("/admin/bulk?scope=filter", result.Url);
            Assert.Equal("Bulk operation applied: 2.042 products, 7.745 variants.", m.Info);
        }
        output.WriteLine($"Apply: {duration.ElapsedMilliseconds} ms");
        Assert.Equal(1, t.Operations.Starting - starting); // one database transaction
        Assert.Equal(1, t.Operations.Confirmed - confirmed);

        using (var db = t.New())
        {
            var after = db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => v.GrossPrice);
            Assert.Equal(7745, after.Count);
            Assert.All(before, x => Assert.Equal(MoneyMath.PercentAdd(x.Value, 5), after[x.Key]));
        }
    }

    [Fact]
    public void Price_calculation_rounds_through_MoneyMath()
    {
        Assert.Equal(1050.00m, MoneyMath.PercentAdd(1000m, 5));
        Assert.Equal(952.38m, MoneyMath.PercentAdd(1000.40m, -4.8m));
        Assert.Equal(13.75m, MoneyMath.PercentAdd(12.50m, 10));
        Assert.Equal(1050m, MoneyMath.FullLira(1049.50m));
        Assert.Equal(1049m, MoneyMath.FullLira(1049.49m));
    }
}
