using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// The Media screen and the product Images tab: two-step upload, the same file is not added twice, sorting, alt text,
/// focus point (0 to 1) and object-position on the storefront, removing an image (the file stays), picking from the library,
/// unused files older than 30 days and the Admin's trash.
/// </summary>
public class MediaPanelTests
{
    /// <summary>Media folder configured, panel open factory.</summary>
    static CommerceFactory Factory(TemporaryFolder k)
    {
        var f = Panel.Factory();
        Directory.CreateDirectory(k.Alt("media"));
        f.Settings["Media:Folder"] = k.Alt("media");
        return f;
    }

    static string Token(string html) => Panel.Token(html);

    /// <summary>Opens the page, gets the token and sends the file to the "Prepare" handler.</summary>
    static async Task<HttpResponseMessage> PrepareAsync(HttpClient c, string page, byte[] data, string name, string? token = null)
    {
        token ??= Token(await c.GetStringAsync(page));
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        return await c.PostAsync(page + "?handler=Prepare", form);
    }

    static async Task<string> HashAsync(HttpClient c, string page, byte[] data, string name)
    {
        var r = await PrepareAsync(c, page, data, name);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var j = await r.Content.ReadFromJsonAsync<ReadyReply>();
        return j!.Hash!;
    }

    sealed record ReadyReply(string? Hash, string? Name, int Width, int Height, string? Error);

    /// <summary>The no-JavaScript path: the files go straight to "Upload" (a multipart form).</summary>
    static async Task<HttpResponseMessage> UploadWithFileAsync(HttpClient c, string page, IEnumerable<(byte[] Data, string Name)> files,
        IEnumerable<KeyValuePair<string, string>>? fields = null)
    {
        var html = await c.GetStringAsync(page);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Token(html)), "__RequestVerificationToken");
        foreach (var (a, d) in fields ?? []) form.Add(new StringContent(d), a);
        foreach (var (data, name) in files) form.Add(new ByteArrayContent(data), "Upload.Files", name);
        return await c.PostAsync(page + "?handler=Upload", form);
    }

    static string Version(string html) => Regex.Match(html, "name=\"Version\" value=\"(\\d+)\"").Groups[1].Value;

    static string Summary(string html)
    {
        var m = Regex.Match(html, "class=\"p-alert p-alert--ok\"[^>]*>(.*?)</div>", RegexOptions.Singleline);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : "";
    }

    static string S(int i) => i.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task On_the_Media_screen_two_step_upload_works_and_the_same_file_is_not_added_twice()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");

        var page = await c.GetStringAsync("/admin/media");
        Assert.DoesNotContain("class=\"p-draft\"", page);
        Assert.Contains("data-guide=\"media\"", page);
        Assert.Contains("data-media-upload", page);
        Assert.DoesNotContain("Image upload is closed", page);

        var data = ExampleImage.Generate(ImageType.Jpeg, 2400, 1600);
        var hash = await HashAsync(c, "/admin/media", data, "desk.jpg");

        // Preparation does not write to the database; for a rejected file it returns the reason.
        using (var db = f.Db()) Assert.Empty(db.MediaFiles);
        var svg = await PrepareAsync(c, "/admin/media", Encoding.UTF8.GetBytes("<svg onload=\"alert(1)\"/>"), "drawing.png");
        Assert.Equal(HttpStatusCode.BadRequest, svg.StatusCode);
        Assert.Contains("SVG", (await svg.Content.ReadFromJsonAsync<ReadyReply>())!.Error);

        // A request without a token is rejected.
        using (var tokenless = new MultipartFormDataContent { { new ByteArrayContent(data), "file", "desk.jpg" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/admin/media?handler=Prepare", tokenless)).StatusCode);

        var r = await Panel.SendAsync(c, "/admin/media",
        [
            new("Upload.ReadyHash", hash), new("Upload.ReadyName", "desk.jpg"),
            new("Upload.Red", "drawing.png: SVG is not accepted"),
        ], "/admin/media?handler=Upload");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);

        int id;
        using (var db = f.Db())
        {
            var m = db.MediaFiles.Single();
            id = m.Id;
            Assert.Equal(hash, m.Hash);
            Assert.Equal("desk.jpg", m.OriginalName);
            Assert.Equal((2400, 1600), (m.Width, m.Height));
            Assert.Equal("image/jpeg", m.Type);
            Assert.Equal(data.Length, m.Size);
            Assert.Equal("content@example.com", m.Uploader);
            Assert.Equal((0.5, 0.5), (m.FocusX, m.FocusY));
        }
        Assert.Equal($"/admin/media?select={S(id)}", Panel.Path(r));
        var result = await c.GetStringAsync(Panel.Path(r));
        Assert.Contains("Images uploaded: 1.", Summary(result));
        Assert.Contains("Not uploaded: drawing.png: SVG is not accepted", Summary(result));
        Assert.Contains("p-focus__box--square", result);   // focus picker and the crop previews
        Assert.Contains("p-focus__box--vertical", result);
        Assert.Contains("p-focus__box--horizontal", result);
        Assert.Contains("Not used anywhere", result);

        // Generated sizes are served from /media with a 1-year cache; the original is not served.
        var webp = await c.GetAsync(MediaPath.Webp(hash, 960));
        Assert.Equal(HttpStatusCode.OK, webp.StatusCode);
        Assert.Equal("image/webp", webp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TimeSpan.FromDays(365), webp.Headers.CacheControl?.MaxAge);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(MediaPath.Jpeg(hash))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/media/{hash[..2]}/{hash}.jpg")).StatusCode);

        // The same file (through the no-JavaScript path, under another name) is not saved twice.
        var r2 = await UploadWithFileAsync(c, "/admin/media", [(data, "desk-copy.jpg"), (ExampleImage.Generate(ImageType.Png, 800, 600), "chair.png")]);
        Assert.Equal(HttpStatusCode.Redirect, r2.StatusCode);
        using (var db = f.Db())
        {
            Assert.Equal(2, db.MediaFiles.Count());
            Assert.Equal("desk.jpg", db.MediaFiles.Single(x => x.Hash == hash).OriginalName);
        }
        var summary2 = Summary(await c.GetStringAsync(Panel.Path(r2)));
        Assert.Contains("Images uploaded: 1.", summary2);
        Assert.Contains("Already in the library: 1", summary2);

        // Search: by name and by #number.
        Assert.Contains("chair.png", await c.GetStringAsync("/admin/media?search=chair"));
        Assert.DoesNotContain("chair.png", await c.GetStringAsync($"/admin/media?search=%23{S(id)}"));
    }

    [Fact]
    public async Task With_no_valid_file_it_returns_400_and_writes_nothing()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");

        var r = await UploadWithFileAsync(c, "/admin/media", [(Encoding.ASCII.GetBytes("%PDF-1.7"), "catalog.pdf")]);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("catalog.pdf: A PDF is not accepted as an image", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        using var db = f.Db();
        Assert.Empty(db.MediaFiles);
    }

    [Fact]
    public async Task When_the_media_folder_is_not_set_uploads_are_closed_and_the_reason_is_shown()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");
        var html = await c.GetStringAsync("/admin/media");
        Assert.Contains("Image upload is closed", html);
        Assert.Contains("Media:Folder", html);

        var r = await PrepareAsync(c, "/admin/media", ExampleImage.Generate(ImageType.Jpeg, 100, 100), "a.jpg", Token(html));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task The_Sales_role_cannot_upload()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var content = await Panel.LogInAsync(f, "content@example.com");
        var order = await Panel.LogInAsync(f, "order@example.com");
        // The token comes from the Sales session's own page (the sign-out form on the overview): even with a valid token the page permission rejects it.
        var token = Token(await order.GetStringAsync("/admin"));
        var r = await PrepareAsync(order, "/admin/media", ExampleImage.Generate(ImageType.Jpeg, 100, 100), "a.jpg", token);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Empty(Directory.GetFiles(k.Alt("media"), "*", SearchOption.AllDirectories));
        Assert.Equal(HttpStatusCode.OK, (await content.GetAsync("/admin/media")).StatusCode);
    }

    [Fact]
    public async Task Alt_text_and_focus_are_saved_and_an_out_of_range_focus_is_rejected()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");
        var hash = await HashAsync(c, "/admin/media", ExampleImage.Generate(ImageType.Webp, 1200, 900), "chair.webp");
        var r = await Panel.SendAsync(c, "/admin/media", [new("Upload.ReadyHash", hash)], "/admin/media?handler=Upload");
        var address = Panel.Path(r)!;
        int id;
        using (var db = f.Db()) id = db.MediaFiles.Single().Id;

        var html = await c.GetStringAsync(address);
        var version = Version(html);
        var target = $"/admin/media?handler=Save&id={S(id)}&select={S(id)}";

        foreach (var (x, y) in new[] { ("1.5", "0.4"), ("0.3", "-0.1"), ("abc", "0.4") })
        {
            var red = await Panel.SendAsync(c, address, [new("Version", version), new("Form.AltText", "Leather chair"), new("Form.FocusX", x), new("Form.FocusY", y)], target);
            Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
            Assert.Contains("between 0 and 1", await red.Content.ReadAsStringAsync());
        }
        using (var db = f.Db())
        {
            var m = db.MediaFiles.Single();
            Assert.Equal((0.5, 0.5, (string?)null), (m.FocusX, m.FocusY, m.AltText));
        }

        var ok = await Panel.SendAsync(c, address, [new("Version", version), new("Form.AltText", " Leather chair, side view "), new("Form.FocusX", "0,3"), new("Form.FocusY", "0.4")], target);
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        using (var db = f.Db())
        {
            var m = db.MediaFiles.Single();
            Assert.Equal((0.3, 0.4, "Leather chair, side view"), (m.FocusX, m.FocusY, m.AltText));
        }

        // A second save with the old version conflicts and the data is not overwritten.
        var old = await Panel.SendAsync(c, address, [new("Version", version), new("Form.AltText", "Overriding"), new("Form.FocusX", "0.9"), new("Form.FocusY", "0.9")], target);
        Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
        using (var db = f.Db()) Assert.Equal("Leather chair, side view", db.MediaFiles.Single().AltText);
    }

    /// <summary>The product Images tab: upload, sorting, focus (object-position on the storefront), alt text and removal.</summary>
    [Fact]
    public async Task The_Images_tab_uploads_sorts_applies_focus_to_the_storefront_and_removes()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");

        // The category cover (if none was picked in the panel) is the cover of the first product shown on the storefront.
        var catalog = f.Services.GetRequiredService<Catalog>();
        var category = catalog.Categories().First();
        var card = catalog.Category(category.Slug).First();
        Assert.Equal(card.Cover, category.Image);
        var (productId, slug) = (card.Id, card.Slug);
        var tab = $"/admin/products/{S(productId)}/images";
        var before = await c.GetStringAsync(tab);
        Assert.DoesNotContain("class=\"p-draft\"", before);
        Assert.Contains("data-guide=\"product-images\"", before);
        Assert.Contains("data-sort-up", before);
        Assert.Contains("data-sort-down", before);
        int oldNumber;
        using (var db = f.Db()) oldNumber = db.Images.Count(g => g.ProductId == productId);

        // Upload: it enters the library and is added at the end of the product.
        var hash = await HashAsync(c, tab, ExampleImage.Generate(ImageType.Jpeg, 2000, 1500), "storefront.jpg");
        var r = await Panel.SendAsync(c, tab, [new("Version", Version(before)), new("Upload.ReadyHash", hash), new("Upload.ReadyName", "storefront.jpg")], tab + "?handler=Upload");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(tab, Panel.Path(r));
        int newId, mediaId;
        using (var db = f.Db())
        {
            var images = db.Images.Where(g => g.ProductId == productId).OrderBy(g => g.Order).ThenBy(g => g.Id).ToList();
            Assert.Equal(oldNumber + 1, images.Count);
            var newValue = images[^1];
            (newId, mediaId) = (newValue.Id, newValue.MediaId!.Value);
            Assert.Equal(MediaPath.Webp(hash, 1440), newValue.Path);
            Assert.Equal(hash, db.MediaFiles.Single(x => x.Id == mediaId).Hash);
        }
        Assert.Contains("1 image added", Summary(await c.GetStringAsync(tab)));

        // The same file is not added to this product twice.
        var repeat = await UploadWithFileAsync(c, tab, [(ExampleImage.Generate(ImageType.Jpeg, 2000, 1500), "storefront-2.jpg")],
            [new("Version", Version(await c.GetStringAsync(tab)))]);
        Assert.Equal(HttpStatusCode.Redirect, repeat.StatusCode);
        Assert.Contains("already on this product", Summary(await c.GetStringAsync(tab)));
        using (var db = f.Db()) Assert.Equal(oldNumber + 1, db.Images.Count(g => g.ProductId == productId));

        // Sort (so the new image becomes the cover), alt text and focus.
        var html = await c.GetStringAsync(tab);
        var ids = Regex.Matches(html, "name=\"Images\\[(\\d+)\\]\\.Id\" value=\"(\\d+)\"").Select(m => m.Groups[2].Value).ToList();
        Assert.Equal(oldNumber + 1, ids.Count);
        var i = ids.IndexOf(S(newId));
        var mediaVersion = Regex.Match(html, $"name=\"Images\\[{i}\\]\\.MediaVersion\" value=\"(\\d+)\"").Groups[1].Value;
        var children = Regex.Matches(html, "name=\"Images\\[(\\d+)\\]\\.AltText\" value=\"([^\"]*)\"")
            .ToDictionary(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m => WebUtility.HtmlDecode(m.Groups[2].Value));
        var fields = new List<KeyValuePair<string, string>> { new("Version", Version(html)), new("Order", S(newId)) };
        fields.AddRange(ids.Where(x => x != S(newId)).Select(x => new KeyValuePair<string, string>("Order", x)));
        for (var j = 0; j < ids.Count; j++)
        {
            fields.Add(new($"Images[{j}].Id", ids[j]));
            if (j != i) fields.Add(new($"Images[{j}].AltText", children.GetValueOrDefault(j, ""))); // the browser sends all fields of the form
        }
        fields.AddRange([
            new($"Images[{i}].AltText", "Front view"), new($"Images[{i}].FocusX", "0.3"), new($"Images[{i}].FocusY", "0.4"),
            new($"Images[{i}].FocusXFirst", "0.5"), new($"Images[{i}].FocusYFirst", "0.5"), new($"Images[{i}].MediaVersion", mediaVersion),
        ]);
        var save = await Panel.SendAsync(c, tab, fields, tab + "?handler=Save");
        Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
        using (var db = f.Db())
        {
            var first = db.Images.Where(g => g.ProductId == productId).OrderBy(g => g.Order).ThenBy(g => g.Id).First();
            Assert.Equal(newId, first.Id);
            Assert.Equal("Front view", first.AltText);
            var m = db.MediaFiles.Single(x => x.Id == mediaId);
            Assert.Equal((0.3, 0.4), (m.FocusX, m.FocusY));
        }

        // Catalog (read model): the focus point is kept in the catalog for places where the image is cropped.
        Assert.Equal("30% 40%", catalog.Focus(MediaPath.Webp(hash, 1440)));

        // The Media screen shows where the image is used.
        var detail = await c.GetStringAsync($"/admin/media?select={S(mediaId)}");
        Assert.Contains("Product image", detail);
        Assert.Contains($"href=\"{tab}\"", detail);

        // Remove: the row is deleted and the media stays in the library.
        var remove = await Panel.SendAsync(c, tab, [new("Version", Version(await c.GetStringAsync(tab))), new("ImageId", S(newId))], tab + "?handler=Remove");
        Assert.Equal(HttpStatusCode.Redirect, remove.StatusCode);
        using (var db = f.Db())
        {
            Assert.False(db.Images.Any(g => g.Id == newId));
            Assert.True(db.MediaFiles.Any(x => x.Id == mediaId));
        }
        Assert.True(File.Exists(k.Alt("media", hash[..2], hash + "-1440.webp")));
    }

    [Fact]
    public async Task On_the_Images_tab_saving_with_an_old_version_conflicts_and_nothing_is_deleted()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "alice@example.com", Panel.Password, AppRoles.Content);
        await Panel.StaffAddAsync(f, "bob@example.com", Panel.Password, AppRoles.Content);
        var alice = await Panel.LogInAsync(f, "alice@example.com");
        var bob = await Panel.LogInAsync(f, "bob@example.com");
        int productId, imageId;
        using (var db = f.Db())
        {
            var g = db.Images.OrderBy(x => x.ProductId).ThenBy(x => x.Order).First();
            (productId, imageId) = (g.ProductId, g.Id);
        }
        var tab = $"/admin/products/{S(productId)}/images";
        var aliceVersion = Version(await alice.GetStringAsync(tab));

        // Bob saves the product (alt text), then Alice tries to remove an image from the old form.
        var bobHtml = await bob.GetStringAsync(tab);
        var ok = await Panel.SendAsync(bob, tab, [new("Version", Version(bobHtml)), new("Images[0].Id", S(imageId)), new("Images[0].AltText", "Written by Bob")], tab + "?handler=Save");
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);

        var r = await Panel.SendAsync(alice, tab, [new("Version", aliceVersion), new("ImageId", S(imageId))], tab + "?handler=Remove");
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains(PanelPageModel.ConflictMessage, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        using var db2 = f.Db();
        Assert.True(db2.Images.Any(x => x.Id == imageId));
        Assert.Equal("Written by Bob", db2.Images.Single(x => x.Id == imageId).AltText); // Bob's record was not overwritten
    }

    [Fact]
    public async Task An_image_picked_from_the_library_is_linked_to_another_product_but_not_twice()
    {
        using var k = new TemporaryFolder();
        using var f = Factory(k);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");
        var hash = await HashAsync(c, "/admin/media", ExampleImage.Generate(ImageType.Png, 900, 900), "shared.png");
        await Panel.SendAsync(c, "/admin/media", [new("Upload.ReadyHash", hash)], "/admin/media?handler=Upload");
        int mediaId, productId;
        using (var db = f.Db())
        {
            mediaId = db.MediaFiles.Single().Id;
            productId = db.Products.OrderByDescending(x => x.Id).First().Id;
        }
        var tab = $"/admin/products/{S(productId)}/images";

        var picker = await c.GetStringAsync(tab + "?media=1");
        Assert.Contains($"name=\"MediaIds\" value=\"{S(mediaId)}\"", picker);

        var r = await Panel.SendAsync(c, tab + "?media=1", [new("Version", Version(picker)), new("MediaIds", S(mediaId))], tab + "?handler=Bind");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db())
        {
            var g = db.Images.Single(x => x.ProductId == productId && x.MediaId == mediaId);
            Assert.Equal(MediaPath.Webp(hash, 1440), g.Path);
        }

        var second = await Panel.SendAsync(c, tab + "?media=1", [new("Version", Version(await c.GetStringAsync(tab + "?media=1"))), new("MediaIds", S(mediaId))], tab + "?handler=Bind");
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("already on this product", await second.Content.ReadAsStringAsync());
        using (var db = f.Db()) Assert.Single(db.Images.Where(x => x.ProductId == productId && x.MediaId == mediaId));
        Assert.Contains("On this product", await c.GetStringAsync(tab + "?media=1"));
    }

    /// <summary>Unused for 30 days and the trash: Admin only, files go to the trash folder, the record is not deleted, and it can be restored.</summary>
    [Fact]
    public async Task Only_an_Admin_moves_unused_media_to_the_trash_and_restores_it()
    {
        using var k = new TemporaryFolder();
        using var main = Factory(k);
        var clock = new FakeClock(DateTimeOffset.UtcNow.AddDays(31)); // uploads are written with the real clock: 31 days later
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        var content = await Panel.LogInAsync(f, "content@example.com");
        var admin = await Panel.LogInAsync(f, "admin@example.com");

        var empty = await HashAsync(content, "/admin/media", ExampleImage.Generate(ImageType.Jpeg, 800, 600, seed: 1), "empty.jpg");
        var used = await HashAsync(content, "/admin/media", ExampleImage.Generate(ImageType.Jpeg, 800, 600, seed: 2), "used.jpg");
        await Panel.SendAsync(content, "/admin/media", [new("Upload.ReadyHash", empty), new("Upload.ReadyName", "empty.jpg"), new("Upload.ReadyHash", used), new("Upload.ReadyName", "used.jpg")], "/admin/media?handler=Upload");
        int emptyId, usedId;
        using (var db = Panel.Db(f))
        {
            emptyId = db.MediaFiles.Single(x => x.Hash == empty).Id;
            usedId = db.MediaFiles.Single(x => x.Hash == used).Id;
            using (OperationPerformer.System("test"))
            {
                db.Images.Add(new ProductImage { ProductId = db.Products.First().Id, MediaId = usedId, Path = MediaPath.Webp(used, 1440), Order = 99 });
                db.SaveChanges();
            }
        }

        var list = await admin.GetStringAsync("/admin/media?status=unused");
        Assert.Contains("empty.jpg", list);
        Assert.DoesNotContain("used.jpg", list);
        Assert.Contains("Move all to trash (1)", list);
        // Content editors see the list but there is no move to trash button, and the POST is 403 too.
        Assert.DoesNotContain("Move all to trash (", await content.GetStringAsync("/admin/media?status=unused"));
        var forbidden = await Panel.SendAsync(content, "/admin/media", [], $"/admin/media?handler=TrashMove&id={S(emptyId)}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Used media cannot be moved to the trash.
        var red = await Panel.SendAsync(admin, "/admin/media", [], $"/admin/media?handler=TrashMove&id={S(usedId)}");
        Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
        Assert.Contains("cannot be moved to the trash", await red.Content.ReadAsStringAsync());

        var r = await Panel.SendAsync(admin, "/admin/media", [], $"/admin/media?handler=TrashMove&id={S(emptyId)}");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("Moved to the trash: empty.jpg", Summary(await admin.GetStringAsync(Panel.Path(r)))); // read the notification
        using (var db = Panel.Db(f))
        {
            var m = db.MediaFiles.Single(x => x.Id == emptyId); // the record is not deleted
            Assert.True(m.Unused);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(MediaPath.Webp(empty, 480))).StatusCode);
        Assert.False(File.Exists(k.Alt("media-original", empty[..2], empty + ".jpg")));
        Assert.True(File.Exists(k.Alt("media-trash", empty[..2], empty + ".jpg")));
        Assert.DoesNotContain("empty.jpg", await admin.GetStringAsync("/admin/media"));
        Assert.Contains("empty.jpg", await admin.GetStringAsync("/admin/media?status=trash"));
        // Media in the trash is hidden in the picker.
        int firstProduct;
        using (var db = Panel.Db(f)) firstProduct = db.Products.OrderBy(x => x.Id).First().Id;
        var picker = await content.GetStringAsync($"/admin/products/{S(firstProduct)}/images?media=1");
        Assert.Contains($"name=\"MediaIds\" value=\"{S(usedId)}\"", picker);
        Assert.DoesNotContain($"name=\"MediaIds\" value=\"{S(emptyId)}\"", picker);

        // Restore: the files go back in place.
        var back = await Panel.SendAsync(admin, $"/admin/media?select={S(emptyId)}", [], $"/admin/media?handler=BackFetch&id={S(emptyId)}");
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        using (var db = Panel.Db(f)) Assert.False(db.MediaFiles.Single(x => x.Id == emptyId).Unused);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(MediaPath.Webp(empty, 480))).StatusCode);

        // Moving all to the trash asks for confirmation.
        var unconfirmed = await Panel.SendAsync(admin, "/admin/media?status=unused", [], "/admin/media?handler=AllTrashMove");
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        var all = await Panel.SendAsync(admin, "/admin/media?status=unused", [new("Confirmation", "yes")], "/admin/media?handler=AllTrashMove");
        Assert.Equal(HttpStatusCode.Redirect, all.StatusCode);
        using (var db = Panel.Db(f))
        {
            Assert.True(db.MediaFiles.Single(x => x.Id == emptyId).Unused);
            Assert.False(db.MediaFiles.Single(x => x.Id == usedId).Unused);
        }

        // If a file in the trash is uploaded again it returns to the library (the same record).
        var again = await UploadWithFileAsync(content, "/admin/media", [(ExampleImage.Generate(ImageType.Jpeg, 800, 600, seed: 1), "empty-again.jpg")]);
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        using (var db = Panel.Db(f))
        {
            Assert.False(db.MediaFiles.Single(x => x.Id == emptyId).Unused);
            Assert.Equal(2, db.MediaFiles.Count());
        }
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(MediaPath.Webp(empty, 480))).StatusCode);
    }

    [Fact]
    public async Task Media_used_as_a_blog_cover_or_a_page_share_image_counts_as_used()
    {
        using var t = new TestDb();
        int cover, share, empty;
        using (OperationPerformer.System("test"))
        using (var db = t.New())
        {
            MediaFile Media(char c) => new() { Hash = new string(c, 64), OriginalPath = $"{c}{c}/x.jpg", Type = "image/jpeg" };
            var (m1, m2, m3) = (Media('d'), Media('e'), Media('f'));
            db.MediaFiles.AddRange(m1, m2, m3);
            db.SaveChanges();
            (cover, share, empty) = (m1.Id, m2.Id, m3.Id);
            var post = BlogHelper.PostAdd(db, "covered-post", "Covered post", DateTime.UtcNow.AddDays(-1), cover: MediaPath.Webp(m1.Hash, 1440));
            db.Pages.Single(x => x.Id == post).ShareImage = MediaPath.Webp(m2.Hash, 1440);
            db.SaveChanges();
        }

        using var read = t.New();
        var forward = DateTime.UtcNow.AddDays(1);
        var unused = MediaLibrary.UnusedQuery(read, forward).Select(x => x.Id).ToList();
        Assert.Equal([empty], unused);
        Assert.Equal([new MediaLibrary.Usage("Blog cover", "Covered post", $"/admin/page/{read.Pages.Single().Id}")],
            await MediaLibrary.UsagesAsync(read, cover));
        Assert.Equal("Share image", Assert.Single(await MediaLibrary.UsagesAsync(read, share)).Type);
        Assert.Empty(await MediaLibrary.UsagesAsync(read, empty));
    }

    [Fact]
    public void Media_with_no_links_counts_as_unused_if_its_upload_is_older_than_the_threshold()
    {
        using var t = new TestDb();
        var product = t.ProductAdd();
        int mediaId;
        using (OperationPerformer.System("test"))
        using (var db = t.New())
        {
            var m = new MediaFile { Hash = new string('c', 64), OriginalPath = "cc/x.jpg", Type = "image/jpeg" };
            db.MediaFiles.Add(m);
            db.Images.Add(new ProductImage { ProductId = product, Media = m, Path = "/media/cc/x-1440.webp" });
            db.SaveChanges();
            mediaId = m.Id;
            db.Images.Remove(db.Images.Single(x => x.MediaId == mediaId));
            db.SaveChanges();
        }

        using var read = t.New();
        // A file uploaded less than 30 days ago is not in the list; it enters once the threshold passes its upload date.
        Assert.Empty(MediaLibrary.UnusedQuery(read, DateTime.UtcNow.AddDays(-30)).ToList());
        var forward = DateTime.UtcNow.AddDays(1);
        Assert.Equal(new[] { mediaId }, MediaLibrary.UnusedQuery(read, forward).Select(x => x.Id).ToList());
    }
}
