using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

/// <summary>
/// Page section schema: server-side validation, preserving fields that are not in the schema, view options, schema version
/// converters, rich text cleaning. Section JSON has the format described in Infrastructure/Content/SectionSchema.cs.
/// </summary>
public class SectionSchemaTests
{
    static readonly SectionSchema Site = SectionSchema.Site;

    sealed class References(int[] categories, int[] products, string[] partners) : IContentReferences
    {
        public bool CategoryVar(int id) => categories.Contains(id);
        public bool ProductVar(int id) => products.Contains(id);
        public bool SharedPageVar(string key) => partners.Contains(key);
    }

    static JsonObject Slide(Action<JsonObject>? setting = null)
    {
        var s = new JsonObject
        {
            ["image"] = "/img/hero/a.jpg", ["placement"] = "left", ["row1"] = "Title",
        };
        setting?.Invoke(s);
        return s;
    }

    static JsonArray Cover(Action<JsonObject>? field = null, params JsonObject[] slides)
    {
        var fields = new JsonObject
        {
            ["transitionDuration"] = 6.2,
            ["slides"] = new JsonArray((slides.Length == 0 ? [Slide()] : slides).Select(x => (JsonNode?)x).ToArray()),
        };
        field?.Invoke(fields);
        return new JsonArray(new JsonObject { ["id"] = "cover", ["type"] = "cover_slide", ["version"] = 1, ["fields"] = fields });
    }

    static SectionValidationResult Validate(JsonArray b, PageType type = PageType.Home, IContentReferences? r = null) => Site.Validate(b, type, r);

    static string Errors(SectionValidationResult s) => string.Join(" | ", s.Errors.Select(h => $"{h.SectionId}/{h.Field}: {h.Message}"));

    [Fact]
    public void Site_section_types_are_the_home_sections_the_shared_section_and_the_page_sections()
    {
        Assert.Equal(
            ["cover_slide", "category_banner", "product_storefront", "reference_banner", "shared",
             "page_entry", "text", "image_text", "gallery", "features", "faq", "cta", "downloads", "contact_box", "form", "contact_card", "gap",
             "related_products"],
            Site.Types.Select(t => t.Key));
        foreach (var t in Site.Types)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Label));
            if (t.Key != "gap") Assert.NotEmpty(t.Fields);              // the gap section has no fields, only a view
            Assert.NotEmpty(t.AllowedPages);
            foreach (var a in t.Fields.Concat(t.Fields.SelectMany(x => x.RowFields)))
                Assert.False(string.IsNullOrWhiteSpace(a.Empty), $"{t.Key}.{a.Key}: the empty behavior must be written");
        }
    }

    [Fact]
    public void All_sections_in_the_initial_content_pass_the_schema_without_errors()
    {
        Assert.Empty(ContentSeed.Audit());
    }

    [Fact]
    public void A_valid_section_is_normalized_a_number_given_as_text_is_read_and_whitespace_is_trimmed()
    {
        var b = Cover(a => a["transitionDuration"] = "6,2", Slide(s => { s["row1"] = "  Title  "; s["text"] = "  Hello\r\nWorld "; }));
        var s = Validate(b);
        Assert.True(s.Valid, Errors(s));
        var cover = (JsonObject)s.Sections[0]!;
        var fields = (JsonObject)cover["fields"]!;
        Assert.Equal(6.2m, fields["transitionDuration"]!.GetValue<decimal>());
        var slide = (JsonObject)fields["slides"]![0]!;
        Assert.Equal("Title", slide["row1"]!.GetValue<string>());
        Assert.Equal("Hello\nWorld", slide["text"]!.GetValue<string>());
        Assert.False(cover["hidden"]!.GetValue<bool>());
        Assert.Equal("cover", cover["id"]!.GetValue<string>());
        Assert.NotNull(cover["view"]);
    }

    [Fact]
    public void The_input_is_not_changed_and_the_result_is_a_copy()
    {
        var b = Cover(a => a["transitionDuration"] = "6,2");
        var before = b.ToJsonString();
        _ = Validate(b);
        Assert.Equal(before, b.ToJsonString());
    }

    [Fact]
    public void A_missing_required_field_is_rejected_and_the_error_is_tied_to_the_field()
    {
        var s = Validate(Cover(a => a.Remove("transitionDuration")));
        Assert.Contains(s.Errors, h => h.Field == "transitionDuration" && h.SectionId == "cover");

        s = Validate(Cover(a => a["slides"] = new JsonArray()));
        Assert.Contains(s.Errors, h => h.Field == "slides");

        s = Validate(Cover(null, Slide(x => x.Remove("image"))));
        Assert.Contains(s.Errors, h => h.Field == "slides[0].image");

        s = Validate(Cover(null, Slide(), Slide(x => x["row1"] = "  ")));
        Assert.Contains(s.Errors, h => h.Field == "slides[1].row1");
        Assert.DoesNotContain(s.Errors, h => h.Field == "slides[0].row1");
    }

    [Fact]
    public void A_conditionally_required_field_asks_for_a_link_while_there_is_button_text()
    {
        var s = Validate(Cover(null, Slide(x => x["buttonText"] = "Explore")));
        Assert.Contains(s.Errors, h => h.Field == "slides[0].buttonLink");
        s = Validate(Cover(null, Slide(x => { x["buttonText"] = "Explore"; x["buttonLink"] = "/products"; })));
        Assert.True(s.Valid, Errors(s));
        s = Validate(Cover(null, Slide())); // without button text no link is needed
        Assert.True(s.Valid, Errors(s));
    }

    [Fact]
    public void Number_text_and_item_limits()
    {
        Assert.Contains(Validate(Cover(a => a["transitionDuration"] = 2)).Errors, h => h.Field == "transitionDuration");
        Assert.Contains(Validate(Cover(a => a["transitionDuration"] = 31)).Errors, h => h.Field == "transitionDuration");
        Assert.Contains(Validate(Cover(a => a["transitionDuration"] = "fifty")).Errors, h => h.Field == "transitionDuration");
        Assert.True(Validate(Cover(a => a["transitionDuration"] = 3)).Valid);

        Assert.Contains(Validate(Cover(null, Slide(x => x["row1"] = new string('a', 41)))).Errors, h => h.Field == "slides[0].row1");
        Assert.Contains(Validate(Cover(null, Slide(x => x["row1"] = "two\nlines"))).Errors, h => h.Field == "slides[0].row1");

        var seven = Enumerable.Range(0, 7).Select(_ => Slide()).ToArray();
        Assert.Contains(Validate(Cover(null, seven)).Errors, h => h.Field == "slides" && h.Message.Contains("at most 6"));
    }

    [Fact]
    public void An_invalid_selection_value_is_rejected()
    {
        var s = Validate(Cover(null, Slide(x => x["placement"] = "parent")));
        Assert.Contains(s.Errors, h => h.Field == "slides[0].placement");
    }

    [Theory]
    [InlineData("/img/hero/a.jpg", true)]
    [InlineData("/media/ab/0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef-1200.jpg", true)]
    [InlineData("/img/logo.svg", true)]
    [InlineData("https://other.com/a.jpg", false)]   // an external image: only images inside the site are allowed
    [InlineData("//other.com/a.jpg", false)]
    [InlineData("/img/a.jpg?x=1", false)]
    [InlineData("/img/../hidden.jpg", false)]
    [InlineData("/img/a b.jpg", false)]
    [InlineData("/img/a.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("img/a.jpg", false)]
    [InlineData("/img/a\".jpg", false)]
    public void An_image_path_must_be_an_image_file_inside_the_site(string path, bool valid)
    {
        Assert.Equal(valid, SectionSchema.ImagePathValid(path));
        var s = Validate(Cover(null, Slide(x => x["image"] = path)));
        Assert.Equal(valid, s.Valid);
    }

    [Theory]
    [InlineData("/products", true)]
    [InlineData("https://www.example.com/a?b=c", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,<script>", false)]
    [InlineData("//bad.example", false)]
    [InlineData("products", false)]
    [InlineData("/a b", false)]
    public void A_link_address_is_a_path_inside_the_site_or_http_s(string address, bool valid)
    {
        var s = Validate(Cover(null, Slide(x => { x["buttonText"] = "Git"; x["buttonLink"] = address; })));
        Assert.Equal(valid, s.Valid);
    }

    [Theory]
    [InlineData("/contact", true)]
    [InlineData("https://www.example.com/stores", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("//bad.example", false)]
    public void A_trust_banner_line_takes_a_link_and_a_store_icon(string address, bool valid)
    {
        var band = new JsonArray(new JsonObject
        {
            ["id"] = "r", ["type"] = "reference_banner",
            ["fields"] = new JsonObject
            {
                ["signals"] = new JsonArray(new JsonObject { ["icon"] = "dealer", ["title"] = "Find a store near you", ["connection"] = address }),
            },
        });
        var s = Validate(band, PageType.Shared);
        Assert.Equal(valid, s.Valid);
        var row = SectionTypes.ReferenceBannerType.Fields.Single(x => x.Key == "signals").RowFields;
        Assert.Contains(row.Single(x => x.Key == "icon").Options, x => x.Value == "dealer");
        var connection = row.Single(x => x.Key == "connection");
        Assert.False(connection.Required);
        Assert.Equal("The line is shown without a link.", connection.Empty);
    }

    [Fact]
    public void Allowed_page_types_and_the_per_page_maximum_rule()
    {
        // A cover slide cannot be used on a shared section page; the trust banner can.
        Assert.Contains(Validate(Cover(), PageType.Shared).Errors, h => h.Message.Contains("cannot be used on this page type"));
        var band = new JsonArray(new JsonObject { ["id"] = "r", ["type"] = "reference_banner", ["fields"] = new JsonObject() });
        Assert.True(Validate(band, PageType.Shared).Valid);

        // The home page cannot have two covers.
        var two = new JsonArray(Cover()[0]!.DeepClone(), Cover()[0]!.DeepClone());
        ((JsonObject)two[1]!)["id"] = "cover2";
        Assert.Contains(Validate(two).Errors, h => h.Message.Contains("at most 1"));

        // A shared section page has exactly one section.
        var twoBand = new JsonArray(band[0]!.DeepClone(), band[0]!.DeepClone());
        ((JsonObject)twoBand[1]!)["id"] = "r2";
        Assert.Contains(Validate(twoBand, PageType.Shared).Errors, h => h.Message.Contains("exactly one section"));
    }

    [Fact]
    public void An_unknown_placeholder_is_rejected_and_a_hard_coded_amount_is_a_warning()
    {
        JsonArray Band(string title) => new(new JsonObject
        {
            ["id"] = "r", ["type"] = "reference_banner",
            ["fields"] = new JsonObject { ["signals"] = new JsonArray(new JsonObject { ["icon"] = "shipping", ["title"] = title }) },
        });
        var s = Validate(Band("{NoSuchPlaceholder} shipping"), PageType.Shared);
        Assert.Contains(s.Errors, h => h.Message.Contains("{NoSuchPlaceholder}"));

        s = Validate(Band("Free shipping over 30.000₺"), PageType.Shared);
        Assert.True(s.Valid);                 // saving is not blocked
        Assert.Contains(s.Warnings, u => u.Message.Replace(" ", "").Contains("placeholder", StringComparison.OrdinalIgnoreCase));

        s = Validate(Band("Free shipping over {FreeShippingThreshold}"), PageType.Shared);
        Assert.True(s.Valid);
        Assert.Empty(s.Warnings);
    }

    [Fact]
    public void Fields_outside_the_schema_are_preserved_at_every_level()
    {
        var b = Cover(a => a["futureField"] = new JsonObject { ["x"] = 1 }, Slide(x => x["newRowField"] = "protected"));
        var root = (JsonObject)b[0]!;
        root["sectionExtra"] = "section-level";
        root["view"] = new JsonObject { ["custom"] = "view-extra" };
        var s = Validate(b);
        Assert.True(s.Valid, Errors(s));
        var json = s.Json;
        foreach (var part in new[] { "\"futureField\":{\"x\":1}", "\"newRowField\":\"protected\"", "\"sectionExtra\":\"section-level\"", "\"custom\":\"view-extra\"" })
            Assert.Contains(part, json);
    }

    [Fact]
    public void An_unrecognized_section_type_is_kept_as_it_is_with_a_warning_and_no_error()
    {
        var b = new JsonArray(
            new JsonObject { ["id"] = "mysterious", ["type"] = "future_type", ["version"] = 9, ["fields"] = new JsonObject { ["a"] = new JsonArray(1, 2) } },
            Cover()[0]!.DeepClone());
        var s = Validate(b);
        Assert.True(s.Valid, Errors(s));
        Assert.Contains(s.Warnings, u => u.SectionId == "mysterious");
        Assert.Contains("\"future_type\"", s.Json);
        Assert.Contains("\"a\":[1,2]", s.Json);
    }

    [Fact]
    public void A_missing_section_id_is_generated_and_a_duplicate_id_is_rejected()
    {
        var b = Cover();
        ((JsonObject)b[0]!).Remove("id");
        var s = Validate(b);
        Assert.True(s.Valid, Errors(s));
        Assert.Matches("^b[0-9a-f]{8}$", ((JsonObject)s.Sections[0]!)["id"]!.GetValue<string>());

        var band = new JsonObject { ["id"] = "same", ["type"] = "reference_banner", ["fields"] = new JsonObject() };
        var two = new JsonArray(band.DeepClone(), band.DeepClone());
        Assert.Contains(Validate(two, PageType.Free).Errors, h => h.Message.Contains("used twice"));
    }

    [Fact]
    public void Broken_json_and_non_array_input_return_an_error_instead_of_throwing()
    {
        var s = Site.Validate("{", PageType.Home);
        Assert.False(s.Valid);
        Assert.Contains("broken JSON", s.Errors[0].Message);
        Assert.False(Site.Validate("{\"a\":1}", PageType.Home).Valid);
        Assert.True(Site.Validate("", PageType.Home).Valid);               // an empty page is valid
        Assert.False(Validate(new JsonArray("plain-text")).Valid);               // a section must be an object
    }

    [Fact]
    public void The_view_has_choices_only_an_invalid_option_is_rejected_and_the_default_is_added()
    {
        var b = Cover();
        var band = new JsonObject { ["id"] = "kat", ["type"] = "category_banner", ["fields"] = new JsonObject { ["source"] = "all" } };
        b.Add(band);
        var s = Validate(b);
        Assert.True(s.Valid, Errors(s));
        var view = (JsonObject)((JsonObject)s.Sections[1]!)["view"]!;
        Assert.Equal("open", view["background"]!.GetValue<string>());
        Assert.Equal("normal", view["gap"]!.GetValue<string>());

        band["view"] = new JsonObject { ["background"] = "red" };
        Assert.Contains(Validate(b).Errors, h => h.Field == "view.background");

        band["view"] = new JsonObject { ["background"] = "mint", ["gap"] = "wide" };
        var type = Site.Find("category_banner")!;
        Assert.Equal(" k-background--mint k-gap--wide", SectionSchema.Classes(type, (JsonObject)band["view"]!));
        Assert.Equal("", SectionSchema.Classes(type, new JsonObject { ["background"] = "open", ["gap"] = "normal" })); // the default option adds no class
        Assert.Equal("", SectionSchema.Classes(type, null));
    }

    [Fact]
    public void Category_product_and_shared_section_references_are_checked()
    {
        var r = new References([1, 2, 3], [10, 11], ["reference-banner"]);
        JsonArray Section(string type, JsonObject fields) => new(new JsonObject { ["id"] = "x", ["type"] = type, ["fields"] = fields });

        var s = Validate(Section("category_banner", new JsonObject { ["source"] = "selected", ["categories"] = new JsonArray(3, 1, 3, 99) }), PageType.Home, r);
        Assert.Contains(s.Errors, h => h.Message.Contains("category 99 does not exist"));

        s = Validate(Section("category_banner", new JsonObject { ["source"] = "selected", ["categories"] = new JsonArray(3, 1, 3) }), PageType.Home, r);
        Assert.True(s.Valid, Errors(s));
        Assert.Equal([3, 1], ((JsonArray)((JsonObject)((JsonObject)s.Sections[0]!)["fields"]!)["categories"]!).Select(x => x!.GetValue<int>())); // order is kept, repeats are dropped

        s = Validate(Section("category_banner", new JsonObject { ["source"] = "selected" }), PageType.Home, r);
        Assert.Contains(s.Errors, h => h.Field == "categories");     // the list is required while "selected" is chosen

        s = Validate(Section("product_storefront", new JsonObject { ["source"] = "manual", ["products"] = new JsonArray(10, 404), ["productCount"] = 5 }), PageType.Home, r);
        Assert.Contains(s.Errors, h => h.Message.Contains("product 404 does not exist"));

        s = Validate(Section("shared", new JsonObject { ["page"] = "no-such-page" }), PageType.Home, r);
        Assert.Contains(s.Errors, h => h.Message.Contains("the shared section \"no-such-page\" does not exist"));
        s = Validate(Section("shared", new JsonObject { ["page"] = "reference-banner" }), PageType.Home, r);
        Assert.True(s.Valid, Errors(s));

        // Without references the references are not checked (format only).
        s = Validate(Section("category_banner", new JsonObject { ["source"] = "selected", ["categories"] = new JsonArray(99) }));
        Assert.True(s.Valid, Errors(s));
    }

    // --- Category banner: priority categories (schema version 2) ------------------------------------------------------------------

    [Fact]
    public void Schema_version_2_has_three_optional_new_fields_and_an_old_band_moves_to_the_new_version_unchanged()
    {
        var type = SectionTypes.CategoryBannerType;
        Assert.Equal(2, type.SchemaVersion);
        Assert.True(type.Converters.ContainsKey(1));

        var priority = type.Fields.Single(a => a.Key == "priority");
        Assert.Equal(FieldType.Categories, priority.Tip);
        Assert.False(priority.Required);
        Assert.Equal(8, priority.MaxItems);
        Assert.Null(priority.ConditionField);                                                       // also used while source is "all"
        Assert.Contains("separate row at the start of the band", priority.Help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("in the order you give", priority.Help);
        Assert.Contains("no priority row", priority.Empty, StringComparison.OrdinalIgnoreCase);
        foreach (var (key, defaultValue) in new[] { ("priorityTitle", "Priority categories"), ("allTitle", "All categories") })
        {
            var a = type.Fields.Single(x => x.Key == key);
            Assert.Equal(FieldType.Text, a.Tip);
            Assert.False(a.Required);
            Assert.Equal(60, a.MaxLength);
            Assert.Equal($"\"{defaultValue}\" is written.", a.Empty);
        }

        // An old (version 1) band: on conversion only the version number moves up; no field is added, changed or removed.
        var old = new JsonObject
        {
            ["id"] = "collections", ["type"] = SectionTypes.CategoryBanner, ["version"] = 1, ["hidden"] = false,
            ["fields"] = new JsonObject { ["parentLabel"] = "Collections", ["title"] = "Featured", ["source"] = "selected", ["categories"] = new JsonArray(3, 1), ["extra"] = "remains" },
        };
        var before = old["fields"]!.ToJsonString();
        Assert.True(Site.Convert(old));
        Assert.Equal(2, old["version"]!.GetValue<int>());
        Assert.Equal(before, old["fields"]!.ToJsonString());
        Assert.False(Site.Convert(old));                                          // it is not converted a second time

        // Validation does the same: the old band is valid and no new fields are written (the saved JSON does not grow for nothing).
        var s = Site.Validate(new JsonArray(new JsonObject
        {
            ["id"] = "k", ["type"] = SectionTypes.CategoryBanner, ["version"] = 1, ["fields"] = new JsonObject { ["source"] = "all" },
        }), PageType.Home);
        Assert.True(s.Valid, string.Join("|", s.Errors.Select(h => h.Message)));
        var fields = (JsonObject)((JsonObject)s.Sections[0]!)["fields"]!;
        Assert.Equal(2, ((JsonObject)s.Sections[0]!)["version"]!.GetValue<int>());
        Assert.Null(fields["priority"]);
        Assert.Null(fields["priorityTitle"]);
        Assert.Null(fields["allTitle"]);

        // A band added in the panel starts at the new version; the band in the initial content is at version 2 too.
        Assert.Equal(2, SectionForm.Default(type, "new")["version"]!.GetValue<int>());
        var seed = JsonNode.Parse(File.ReadAllText(Path.Combine(Infrastructure.RepoRoot.Root(), "src", "CommerceBackend.Web", "Data", "Seed", "content-seed.json")))!;
        var band = seed["pages"]!.AsArray().Single(x => x!["key"]!.GetValue<string>() == "home")!["sections"]!.AsArray()
            .Single(b => b!["type"]!.GetValue<string>() == SectionTypes.CategoryBanner)!;
        Assert.Equal(2, band["version"]!.GetValue<int>());
    }

    [Fact]
    public void The_priority_field_takes_at_most_8_categories_ids_are_checked_repeats_are_dropped_and_an_empty_list_is_valid()
    {
        JsonArray Band(JsonNode? priority) => new(new JsonObject
        {
            ["id"] = "k", ["type"] = SectionTypes.CategoryBanner,
            ["fields"] = new JsonObject { ["source"] = "all", ["priority"] = priority },
        });
        var schema = Site;

        var nine = schema.Validate(Band(new JsonArray(1, 2, 3, 4, 5, 6, 7, 8, 9)), PageType.Home);
        Assert.Contains(nine.Errors, h => h.Field == "priority" && h.Message.Contains("at most 8 items"));
        var eight = schema.Validate(Band(new JsonArray(1, 2, 3, 4, 5, 6, 7, 8)), PageType.Home);
        Assert.True(eight.Valid, string.Join("|", eight.Errors.Select(h => h.Message)));
        Assert.Empty(schema.Validate(Band(new JsonArray()), PageType.Home).Errors);        // an empty list is valid (not required)

        var repeating = schema.Validate(Band(new JsonArray(3, 1, 3)), PageType.Home);
        Assert.Equal([3, 1], ((JsonArray)((JsonObject)((JsonObject)repeating.Sections[0]!)["fields"]!)["priority"]!).Select(x => x!.GetValue<int>()));

        var bad = schema.Validate(Band(new JsonArray(3, 0)), PageType.Home);
        Assert.Contains(bad.Errors, h => h.Field == "priority" && h.Message.Contains("invalid id"));

        // Reference check: a category id that does not exist is rejected (when saving in the panel).
        var r = new References([1, 2, 3], [], []);
        var none = schema.Validate(Band(new JsonArray(1, 99)), PageType.Home, r);
        Assert.Contains(none.Errors, h => h.Field == "priority" && h.Message.Contains("category 99 does not exist"));
        Assert.True(schema.Validate(Band(new JsonArray(2, 1)), PageType.Home, r).Valid);

        // The title fields are limited to 60 characters.
        var longValue = schema.Validate(new JsonArray(new JsonObject
        {
            ["id"] = "k", ["type"] = SectionTypes.CategoryBanner,
            ["fields"] = new JsonObject { ["source"] = "all", ["priorityTitle"] = new string('a', 61), ["allTitle"] = new string('b', 61) },
        }), PageType.Home);
        Assert.Contains(longValue.Errors, h => h.Field == "priorityTitle");
        Assert.Contains(longValue.Errors, h => h.Field == "allTitle");
    }

    // --- Schema version and converter; rich text (not in the current site types: tested with a test schema) -------------------------

    static SectionType TestType(int version = 1, IReadOnlyDictionary<int, Action<JsonObject>>? converter = null) => new("test_type", "Test", "")
    {
        AllowedPages = new HashSet<PageType> { PageType.Home, PageType.Free },
        SchemaVersion = version,
        Converters = converter ?? new Dictionary<int, Action<JsonObject>>(),
        Fields =
        [
            new("title", "Title", FieldType.Text) { Required = true, MaxLength = 50, Empty = "Cannot be saved." },
            new("body", "Body", FieldType.RichText) { Empty = "The body is not shown." },
        ],
    };

    [Fact]
    public void When_the_schema_changes_an_old_section_is_brought_to_the_new_version_by_a_converter_and_unknown_fields_are_left_alone()
    {
        // v1: "oldTitle"; v2: "title". The converter moves the name and leaves the other fields alone.
        var schema = new SectionSchema([TestType(2, new Dictionary<int, Action<JsonObject>>
        {
            [1] = a => { if (a.Remove("oldTitle", out var d)) a["title"] = d; },
        })]);
        var old = new JsonArray(new JsonObject
        {
            ["id"] = "d", ["type"] = "test_type", ["version"] = 1,
            ["fields"] = new JsonObject { ["oldTitle"] = "Hello", ["extra"] = "remains" },
        });
        var s = schema.Validate(old, PageType.Home);
        Assert.True(s.Valid, Errors(s));
        var b = (JsonObject)s.Sections[0]!;
        Assert.Equal(2, b["version"]!.GetValue<int>());
        Assert.Equal("Hello", ((JsonObject)b["fields"]!)["title"]!.GetValue<string>());
        Assert.Null(((JsonObject)b["fields"]!)["oldTitle"]);
        Assert.Equal("remains", ((JsonObject)b["fields"]!)["extra"]!.GetValue<string>());

        // Reading also converts (without manually changing the saved JSON).
        var read = (JsonObject)old[0]!.DeepClone();
        Assert.True(schema.Convert(read));
        Assert.False(schema.Convert(read));       // it is not converted a second time
    }

    [Fact]
    public void An_old_version_without_a_converter_and_a_newer_version()
    {
        var schema = new SectionSchema([TestType(3)]);
        var old = new JsonObject { ["id"] = "d", ["type"] = "test_type", ["version"] = 1, ["fields"] = new JsonObject { ["title"] = "x" } };
        Assert.Throws<InvalidOperationException>(() => schema.Convert(old));

        var newValue = new JsonArray(new JsonObject { ["id"] = "d", ["type"] = "test_type", ["version"] = 4, ["fields"] = new JsonObject { ["title"] = "x" } });
        var s = schema.Validate(newValue, PageType.Home);
        Assert.Contains(s.Errors, h => h.Message.Contains("schema version this site does not know"));
    }

    [Fact]
    public void Rich_text_removes_script_on_events_and_javascript_links_and_keeps_allowed_tags()
    {
        var schema = new SectionSchema([TestType()]);
        var dirty = "<p onclick=\"run()\">Hello <strong>world</strong><script>alert(1)</script></p>" +
                    "<a href=\"javascript:alert(2)\" onmouseover=\"x()\">click</a><img src=\"x\" onerror=\"y()\">" +
                    "<a href=\"https://example.com/a\">safe</a>";
        var b = new JsonArray(new JsonObject
        {
            ["id"] = "d", ["type"] = "test_type", ["fields"] = new JsonObject { ["title"] = "t", ["body"] = dirty },
        });
        var s = schema.Validate(b, PageType.Home);
        Assert.True(s.Valid, Errors(s));
        var clean = ((JsonObject)((JsonObject)s.Sections[0]!)["fields"]!)["body"]!.GetValue<string>();
        Assert.DoesNotContain("script", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<strong>world</strong>", clean);
        Assert.Contains("https://example.com/a", clean);
    }

    [Fact]
    public void JSON_output_does_not_escape_non_ASCII_letters_and_a_round_trip_is_identical()
    {
        // Turkish-locale input: Turkish letters must be written as they are, not as \u escapes.
        var s = Validate(Cover(null, Slide(x => x["row1"] = "Seçkin parts")));
        Assert.Contains("Seçkin parts", s.Json);
        Assert.DoesNotContain("\\u", s.Json);
        var second = Validate(SectionSchema.Parse(s.Json));
        Assert.Equal(s.Json, second.Json);               // validation does not change its own output
        Assert.Empty(SectionSchema.Parse(null));
    }

    [Fact]
    public void A_blog_post_accepts_post_sections_and_rejects_home_and_contact_sections()
    {
        foreach (var t in new[] { "text", "image_text", "gallery", "features", "faq", "cta", "gap", "shared", "related_products" })
            Assert.Contains(PageType.Blog, Site.Find(t)!.AllowedPages);
        foreach (var t in new[] { "cover_slide", "category_banner", "product_storefront", "reference_banner", "page_entry", "contact_box", "form", "contact_card" })
        {
            Assert.DoesNotContain(PageType.Blog, Site.Find(t)!.AllowedPages);
            var b = new JsonArray(SectionForm.Default(Site.Find(t)!, "b1"));
            Assert.Contains(Validate(b, PageType.Blog).Errors, h => h.Message.EndsWith("section cannot be used on this page type.", StringComparison.Ordinal));
        }
    }

    static JsonObject RelatedProducts(string id, params int[] products)
    {
        var b = SectionForm.Default(SectionTypes.RelatedProductsType, id);
        b["fields"]!["products"] = new JsonArray(products.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        return b;
    }

    [Fact]
    public void Related_products_are_blog_only_once_per_post_at_most_eight_and_a_missing_product_is_rejected()
    {
        var r = new References([], [1, 2, 3, 4, 5, 6, 7, 8, 9], []);
        var valid = Validate(new JsonArray(RelatedProducts("i1", 3, 1, 3)), PageType.Blog, r);
        Assert.True(valid.Valid, Errors(valid));
        Assert.Equal([3, 1], ((JsonArray)valid.Sections[0]!["fields"]!["products"]!).Select(x => x!.GetValue<int>()));   // a repeat is counted once

        foreach (var type in new[] { PageType.Home, PageType.Fixed, PageType.Free, PageType.Shared })
            Assert.Contains(Validate(new JsonArray(RelatedProducts("i1", 1)), type, r).Errors, h => h.Message == "A Related products section cannot be used on this page type.");
        Assert.Contains(Validate(new JsonArray(RelatedProducts("i1", 1), RelatedProducts("i2", 2)), PageType.Blog, r).Errors,
            h => h.Message == "A page can have at most 1 Related products section(s).");
        Assert.Contains(Validate(new JsonArray(RelatedProducts("i1", 1, 2, 3, 4, 5, 6, 7, 8, 9)), PageType.Blog, r).Errors,
            h => h.Message == "Products: can have at most 8 items.");
        Assert.Contains(Validate(new JsonArray(RelatedProducts("i1")), PageType.Blog, r).Errors, h => h.Message == "Products: add at least one item.");
        Assert.Contains(Validate(new JsonArray(RelatedProducts("i1", 1, 42)), PageType.Blog, r).Errors, h => h.Message == "Products: product 42 does not exist.");
        Assert.Equal("2 products", SectionForm.Summary(SectionTypes.RelatedProductsType, (JsonObject)RelatedProducts("i1", 1, 2)["fields"]!));
    }
}
