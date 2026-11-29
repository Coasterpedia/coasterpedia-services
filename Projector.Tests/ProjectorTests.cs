using System.Text.Json;
using System.Text.Json.Nodes;
using CoasterpediaServices.Projector.Data;
using CoasterpediaServices.Projector.Mapping;
using CoasterpediaServices.Projector.Model;
using CoasterpediaServices.Projector.Options;
using CoasterpediaServices.Projector.Vocabulary;
using Xunit;

namespace CoasterpediaServices.Projector.Tests;

public class ProjectorTests
{
    // TemplateData as the wiki served it on 2026-10-11.
    private static readonly JsonNode TemplateData =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "templatedata.json")))!;

    private static readonly Vocabularies Vocab = VocabularySource.Parse(TemplateData, new ProjectorConfig().AttractionTemplates);

    private static readonly Dictionary<string, int> Resolved = new()
    {
        ["Arrow Dynamics"] = 1829,
        ["Bolliger & Mabillard"] = 543,
        ["SkyRide Technology"] = 9001,
        ["Zierer"] = 77,
        ["Boomerang (Vekoma product)"] = 3213,
        ["SkyBOX (ProSlide product)"] = 58664,
        ["TWISTER (ProSlide product)"] = 58307,
        ["Wild mouse"] = 4100,
        ["Carnival Horizon"] = 67009,
    };

    private static readonly HashSet<int> ProductIds = [3213, 58664, 58307];
    private static readonly HashSet<int> ParkIds = [67009];

    private static AttractionRow Row(string type = "coaster", int id = 171, string page = "Gold Rusher (Six Flags Magic Mountain)",
        string? name = "Gold Rusher", string? status = "operating", string? country = "USA",
        string? manufacturer = "[[Arrow Dynamics|Arrow Development]]", double? lat = 34.4234906, double? lon = -118.598881,
        string? product = null, string? variant = null, string? kind = "park", string? park = "[[Six Flags Magic Mountain]]") =>
        new()
        {
            Type = type, PageId = id, PageName = page, Revision = 123456, Name = name, Status = status, Country = country,
            Manufacturer = manufacturer, Product = product, ProductVariant = variant, Lat = lat, Lon = lon,
            LocationKind = kind, OnLoan = kind == null ? null : false, Park = park,
        };

    private static AttractionContent Map(AttractionRow row, List<DataIssue>? issues = null) =>
        AttractionMapper.Map(row, Vocab, Resolved, ProductIds, ParkIds, "https://coasterpedia.net", issues ?? []);

    [Fact]
    public void Vocabularies_come_from_each_types_templates()
    {
        foreach (var type in new[] { "coaster", "ride", "water_slide" })
        {
            Assert.Equal("standing but not operating", Vocab.Match(type, "status", "Standing But Not Operating"));
            Assert.Null(Vocab.Match(type, "status", "closed"));
            Assert.Equal("ship", Vocab.Match(type, "country", "ship"));
        }
    }

    [Fact]
    public void A_template_missing_from_TemplateData_stops_projection()
    {
        var templates = new Dictionary<string, string[]> { ["coaster"] = ["Template:No such infobox"] };
        Assert.Throws<InvalidOperationException>(() => VocabularySource.Parse(TemplateData, templates));
    }

    [Fact]
    public void A_placeholder_title_is_flagged_on_the_record_and_the_summary()
    {
        var placeholder = Map(Row(id: 90001, page: "Unknown Wild Swing (Europa Park)", name: "Unknown") with { PlaceholderTitle = 1 });
        Assert.True(placeholder.NameIsPlaceholder);
        Assert.Equal("Unknown", placeholder.Name);

        var named = Map(Row());
        Assert.False(named.NameIsPlaceholder);

        // Always written, false included, so a client never reads absence as unknown.
        var upsert = Wire.Upsert(named, 1, DateTimeOffset.UnixEpoch);
        Assert.False(upsert["record"]!["name_is_placeholder"]!.GetValue<bool>());
        Assert.False(upsert["summary"]!["name_is_placeholder"]!.GetValue<bool>());
        Assert.True(Wire.Upsert(placeholder, 1, DateTimeOffset.UnixEpoch)["summary"]!["name_is_placeholder"]!.GetValue<bool>());
    }

    [Fact]
    public void Videos_keep_the_slot_order_and_drop_blanks_repeats_and_anything_but_an_id()
    {
        var issues = new List<DataIssue>();
        var c = Map(Row() with { Video = " kXHp3Ks2Xc4 ", Video2 = "https://youtu.be/kXHp3Ks2Xc4", Video3 = "Zr_9-wQ4bYc" }, issues);
        Assert.Equal(["kXHp3Ks2Xc4", "Zr_9-wQ4bYc"], c.Videos);
        Assert.Equal([new DataIssue(171, "videos.video2", "https://youtu.be/kXHp3Ks2Xc4", "not a YouTube video ID")], issues);

        Assert.Equal(["kXHp3Ks2Xc4"], Map(Row() with { Video = "kXHp3Ks2Xc4", Video3 = "kXHp3Ks2Xc4" }).Videos);
        // None recorded: absent, not an empty list.
        Assert.Null(Map(Row() with { Video = "", Video2 = null }).Videos);
        Assert.False(Wire.Upsert(Map(Row()), 1, DateTimeOffset.UnixEpoch)["record"]!.AsObject().ContainsKey("videos"));
    }

    [Fact]
    public void A_sweep_merges_each_redirect_to_a_record_once_and_again_if_it_is_retargeted()
    {
        RedirectRow R(int id, int target) => new() { PageId = id, Target = target };
        var records = new HashSet<int> { 10384, 10657, 14162 };
        var redirects = new[]
        {
            R(90956, 10384), // new
            R(88715, 10657), // sent already
            R(76735, 14162), // sent pointing elsewhere: retargeted
            R(70001, 55555), // to a page that is no record of this kind
        };
        var pushed = new Dictionary<int, int> { [88715] = 10657, [76735] = 99 };

        Assert.Equal([90956, 76735], ProjectionService.DueMerges(redirects, records, pushed).Select(m => m.PageId));
    }

    [Fact]
    public void A_batch_carries_merge_only_when_it_has_some()
    {
        Assert.False(Wire.Batch(DateTimeOffset.UnixEpoch, TimeSpan.FromDays(7)).ContainsKey("merge"));
        var batch = Wire.Batch(DateTimeOffset.UnixEpoch, TimeSpan.FromDays(7), merges: [Wire.Merge(90956, 10384)]);
        Assert.Equal("""[{"kind":"attraction","id":90956,"merged_into":10384}]""", batch["merge"]!.ToJsonString());
    }

    [Fact]
    public void A_multitrack_coaster_lists_each_tracks_own_figures_in_the_pages_numbering()
    {
        // Battlestar Galactica as the infobox stores it: the record takes each figure's largest.
        var issues = new List<DataIssue>();
        var row = Row() with
        {
            Stats = new StatsRow { Units = "metric", Height = 42.7, HeightMetric = 42.7, Length = 982, LengthMetric = 982, TrackInversions = 5, Tracks = 2 },
            TrackRows =
            [
                new TrackRow { PageId = 171, Ordering = 2, Name = "Human", Stats = new StatsRow { Length = 982, LengthMetric = 982, TrackInversions = 0 } },
                new TrackRow { PageId = 171, Ordering = 1, Name = "''Cylon''", Stats = new StatsRow { Units = "metric", Height = 42.7, HeightMetric = 42.7, Length = 971, LengthMetric = 971, TrackInversions = 5, Duration = "1:30" } },
                new TrackRow { PageId = 171, Ordering = 3, Stats = new StatsRow { Height = -4 } },
            ],
        };
        var tracks = Map(row, issues).Coaster!.Tracks!;

        Assert.Equal([1, 2, 3], tracks.Select(t => t.Index));
        Assert.Equal(["Cylon", "Human", null], tracks.Select(t => t.Name));
        Assert.Equal(971, tracks[0].Stats!.Length!.Value);
        Assert.Equal(new Inversions(0, null), tracks[1].Stats!.Inversions);
        Assert.Null(tracks[1].Stats!.Height);
        // A figure the rules refuse is reported against its track; the track stays, empty.
        Assert.Null(tracks[2].Stats);
        Assert.All(issues, i => Assert.StartsWith("coaster.tracks[3].", i.Field));
        Assert.NotEmpty(issues);

        // A single-track coaster has no rows, so no tracks: its stats are the track's.
        Assert.Null(Map(Row()).Coaster?.Tracks);
        // Name is always written, null included.
        var track = Wire.Upsert(Map(row), 1, DateTimeOffset.UnixEpoch)["record"]!["coaster"]!["tracks"]![2]!.AsObject();
        Assert.True(track.ContainsKey("name"));
    }

    [Fact]
    public void A_coaster_layout_is_a_slug_of_the_infobox_list_and_anything_else_is_reported()
    {
        var issues = new List<DataIssue>();
        Assert.Equal("figure_eight", Map(Row() with { Layout = "Figure Eight" }, issues).Coaster!.Layout);
        // The list is matched case-insensitively: 5 coasters store "looping zyklon".
        Assert.Equal("looping_zyklon", Map(Row() with { Layout = "looping zyklon" }, issues).Coaster!.Layout);
        Assert.Equal("l_shaped_out_and_back", Map(Row() with { Layout = "L-Shaped Out and Back" }, issues).Coaster!.Layout);
        Assert.Empty(issues);

        // "Terrain" is a type tag, stored in Layout on 4 coasters (2026-11-29).
        Assert.Null(Map(Row() with { Layout = "Terrain" }, issues).Coaster?.Layout);
        var issue = Assert.Single(issues);
        Assert.Equal(("coaster.layout", "Terrain"), (issue.Field, issue.Value));

        var json = Wire.Upsert(Map(Row() with { Layout = "Wacky Worm" }), 1, DateTimeOffset.UnixEpoch)["record"]!["coaster"]!;
        Assert.Equal("wacky_worm", json["layout"]!.GetValue<string>());
        Assert.Null(Map(Row()).Coaster?.Layout);
    }

    [Fact]
    public void Each_trains_layout_is_listed_in_page_order_with_zero_kept()
    {
        // Son of Beast's two layouts, stored out of order, plus a seatless locomotive and single cars.
        var issues = new List<DataIssue>();
        var row = Row() with
        {
            TrainRows =
            [
                new TrainRow { PageId = 171, Ordering = 2, Vehicle = "train", VehicleCount = 2, CarsPerTrain = 6, RidersPerRow = 2, RowsPerCar = 2 },
                new TrainRow { PageId = 171, Ordering = 1, Vehicle = "train", VehicleCount = 2, CarsPerTrain = 6, RidersPerRow = 2, RowsPerCar = 3, FrontCarRows = 0 },
                new TrainRow { PageId = 171, Ordering = 3, Vehicle = "car", VehicleCount = 7, RidersPerRow = 2, RowsPerCar = 2 },
                new TrainRow { PageId = 171, Vehicle = "car" },
            ],
        };
        var trains = Map(row, issues).Coaster!.Trains!;

        Assert.Equal([1, 2, 3], trains.Select(t => t.Index));
        Assert.Equal(3, trains[0].RowsPerCar);
        Assert.Equal(0, trains[0].FrontCarRows);
        Assert.Null(trains[2].CarsPerTrain);
        Assert.Equal(7, trains[2].Count);
        // A row with no Ordering is reported and left out.
        Assert.Equal("coaster.trains", Assert.Single(issues).Field);

        var json = Wire.Upsert(Map(row), 1, DateTimeOffset.UnixEpoch)["record"]!["coaster"]!["trains"]!;
        Assert.Equal("""{"index":1,"vehicle":"train","count":2,"cars_per_train":6,"riders_per_row":2,"rows_per_car":3,"front_car_rows":0}""",
            json[0]!.ToJsonString());
        Assert.False(json[2]!.AsObject().ContainsKey("cars_per_train"));

        // No {{trains}}, no list; and a ride never carries one.
        Assert.Null(Map(Row()).Coaster?.Trains);
        Assert.Null(Map(Row("ride") with { TrainRows = row.TrainRows }).Coaster);
    }

    [Fact]
    public void A_park_link_keeps_its_id_only_when_the_page_is_a_park()
    {
        // Oktoberfest (13428) is an event page, not a park record.
        var issues = new List<DataIssue>();
        var row = Row(park: "[[Oktoberfest]]") with
        {
            PastLocations = [new PastLocationRow { PageId = 171, Ordering = 1, LocationKind = "park", Park = "[[Carnival Horizon]]" }],
        };
        var c = AttractionMapper.Map(row, Vocab, new Dictionary<string, int>(Resolved) { ["Oktoberfest"] = 13428 }, ProductIds, ParkIds,
            "https://coasterpedia.net", issues);

        Assert.Equal(new Ref(null, "Oktoberfest"), c.Location.Park);
        Assert.Equal([new DataIssue(171, "location.park", "Oktoberfest", "links a page that is not a park")], issues);
        // A real park keeps its id, now and in the past.
        Assert.Equal(new Ref(67009, "Carnival Horizon"), c.History!.Locations![0].Park);
        // No id, so the edge files it under no park.
        Assert.Null(Wire.Upsert(c, 1, DateTimeOffset.UnixEpoch)["filters"]!["park"]);
    }

    [Fact]
    public void Cost_is_published_as_written_with_markup_stripped()
    {
        Assert.Equal(new AttractionCost("$10,000,000 USD"), Map(Row() with { Cost = "$10,000,000 USD" }).Cost);
        Assert.Equal(new AttractionCost("€15 million (2005)"), Map(Row() with { Cost = "''€15 million'' ([[2005]])" }).Cost);
        Assert.Null(Map(Row() with { Cost = "Unknown" }).Cost);
        Assert.Null(Map(Row() with { Cost = " " }).Cost);
    }

    private static HistoryRow NameRow(string name, int position, int location, string? start = null, string? end = null) =>
        new()
        {
            PageId = 1, Type = "name", Name = name, Position = position, LocationOrdering = location,
            Start = start, StartPrecision = start == null ? null : 3, End = end, EndPrecision = end == null ? null : 3,
        };

    private static AttractionRow SandSerpent(params HistoryRow[] names) =>
        Row(page: "Sand Serpent", name: "Sand Serpent") with
        {
            PastLocations = [new PastLocationRow { PageId = 171, Ordering = 1, LocationKind = "park", Park = "[[Six Flags Magic Mountain]]" }],
            Names = names,
        };

    [Fact]
    public void Past_names_come_oldest_first_across_locations()
    {
        // Sand Serpent's History rows, as stored on 2026-10-13.
        var issues = new List<DataIssue>();
        var names = Map(SandSerpent(
            NameRow("Sand Serpent", 1, 0, "2011-01-01", "2023-01-01"),
            NameRow("Cheetah Chase", 2, 0, "2004-01-01", "2010-01-01"),
            NameRow("Wild Maus", 1, 1, "1997-01-01", "2003-01-01"),
            NameRow("Wild Izzy", 2, 1, "1996-01-01", "1996-01-01")), issues).History!.Names!;

        Assert.Empty(issues);
        Assert.Equal(["Wild Izzy", "Wild Maus", "Cheetah Chase", "Sand Serpent"], names.Select(n => n.Name));
        Assert.Equal([1, 1, null, null], names.Select(n => n.LocationIndex));
        Assert.Equal(new DateValue("2004", "2004-01-01", "2004-12-31"), names[2].Start);
    }

    [Fact]
    public void An_attraction_never_renamed_has_no_names_moved_or_not()
    {
        Assert.Null(Map(Row(name: "Batman The Ride", page: "Batman The Ride (Six Flags Magic Mountain)") with
        {
            Names = [NameRow("Batman The Ride", 1, 0)],
        }).History);
        var moved = Map(SandSerpent(NameRow("Sand Serpent", 1, 1), NameRow("Sand Serpent", 1, 0))).History!;
        Assert.Null(moved.Names);
        Assert.Single(moved.Locations!);
    }

    [Fact]
    public void A_placeholder_name_is_left_out_and_a_markup_name_is_stripped()
    {
        var names = Map(SandSerpent(
            NameRow("''Sand Serpent''", 1, 0),
            NameRow("''unknown''", 2, 0),
            NameRow("[[Wild Maus]]", 1, 1))).History!.Names!;
        Assert.Equal(["Wild Maus", "Sand Serpent"], names.Select(n => n.Name));
    }

    [Fact]
    public void A_name_at_a_stint_the_page_does_not_record_is_reported()
    {
        var issues = new List<DataIssue>();
        var names = Map(SandSerpent(NameRow("Sand Serpent", 1, 0), NameRow("Wild Maus", 1, 3)), issues).History!.Names!;
        Assert.Equal(3, names[0].LocationIndex);
        Assert.Contains(issues, i => i.Field == "history.names" && i.Value == "Wild Maus");
    }

    [Fact]
    public void Names_are_always_written_with_their_nulls()
    {
        var item = Wire.Upsert(Map(SandSerpent(NameRow("Sand Serpent", 1, 0), NameRow("Cheetah Chase", 2, 0))), 1, DateTimeOffset.UnixEpoch);
        var first = item["record"]!["history"]!["names"]![0]!.AsObject();
        Assert.Equal(["name", "start", "end", "location_index"], first.Select(p => p.Key));
        Assert.Null(first["location_index"]);
    }

    [Fact]
    public void Every_country_the_wiki_allows_has_an_ISO_code_except_ship()
    {
        var allowed = Vocab.All["ride"]["country"];
        var missing = allowed.Where(c => c != "ship" && Countries.IsoCode(c) == null).ToList();
        Assert.Empty(missing);
        Assert.Equal(allowed.Count - 1, Countries.Count);
    }

    [Fact]
    public void The_published_vocabulary_keeps_the_infobox_order_with_slugs_and_labels()
    {
        var doc = VocabularyDocument.Build(Vocab, new ProjectorConfig().AttractionTemplates);

        // A field only products offer (slide_material) is left out when no product is listed.
        Assert.Equal(["type", "status", "restraints", "propulsion", "track_material", "support_material", "layout", "classes",
            "environment", "containment", "exit"], doc.Select(f => f.Key));
        Assert.Equal(["coaster", "ride", "water_slide"], doc["type"]!.AsArray().Select(t => t!["value"]!.GetValue<string>()));
        Assert.Equal("Roller coaster", doc["type"]![0]!["label"]!.GetValue<string>());

        var status = doc["status"]!.AsArray();
        Assert.Equal(
            ["operating", "defunct", "under_construction", "under_refurbishment", "standing_but_not_operating", "in_storage", "planned",
                "cancelled", "unknown"],
            status.Select(s => s!["value"]!.GetValue<string>()));
        Assert.Equal("Standing but not operating", status[4]!["label"]!.GetValue<string>());
        Assert.Equal(["coaster", "ride", "water_slide"], status[0]!["applies_to"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public void A_value_offered_by_one_infobox_applies_to_that_type_only()
    {
        var ordered = new Dictionary<string, Dictionary<string, List<string>>>
        {
            ["coaster"] = new() { ["status"] = ["operating"] },
            ["ride"] = new() { ["status"] = ["Operating", "in production"] },
        };
        var types = new Dictionary<string, string[]> { ["coaster"] = [], ["ride"] = [] };
        var status = VocabularyDocument.Build(new Vocabularies(ordered), types)["status"]!.AsArray();

        Assert.Equal(["operating", "in_production"], status.Select(s => s!["value"]!.GetValue<string>()));
        Assert.Equal(["coaster", "ride"], status[0]!["applies_to"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal(["ride"], status[1]!["applies_to"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public void The_vocabulary_hash_moves_only_when_the_lists_do()
    {
        var types = new ProjectorConfig().AttractionTemplates;
        var again = VocabularySource.Parse(TemplateData, types);
        Assert.Equal(VocabularyDocument.Hash(VocabularyDocument.Build(Vocab, types)),
            VocabularyDocument.Hash(VocabularyDocument.Build(again, types)));

        var grown = TemplateData.DeepClone();
        foreach (var (_, page) in grown["pages"]!.AsObject())
        {
            page!["params"]!["status"]!["suggestedvalues"]!.AsArray().Add("relocated");
        }

        Assert.NotEqual(VocabularyDocument.Hash(VocabularyDocument.Build(Vocab, types)),
            VocabularyDocument.Hash(VocabularyDocument.Build(VocabularySource.Parse(grown, types), types)));
    }

    [Fact]
    public void A_piped_link_is_named_by_its_display_text_and_resolved_by_its_target()
    {
        var c = Map(Row());
        var m = Assert.Single(c.Manufacturers);
        Assert.Equal(new Ref(1829, "Arrow Development"), m);
    }

    [Fact]
    public void Every_link_becomes_a_ref_and_the_annotations_go()
    {
        var c = Map(Row(manufacturer: "[[Zierer]] <br> [[BHS]] ([[Zierer|again]])"));
        Assert.Equal([new Ref(77, "Zierer"), new Ref(null, "BHS")], c.Manufacturers);
    }

    [Fact]
    public void Unlinked_text_is_a_ref_with_no_id_and_a_placeholder_is_nothing()
    {
        Assert.Equal([new Ref(null, "Self-built")], Map(Row(manufacturer: "Self-built")).Manufacturers);
        Assert.Empty(Map(Row(manufacturer: "Unknown")).Manufacturers);
        Assert.Empty(Map(Row(manufacturer: "")).Manufacturers);
        Assert.Empty(Map(Row(manufacturer: null)).Manufacturers);
    }

    [Fact]
    public void One_product_takes_the_variant_and_every_member_is_a_product()
    {
        var issues = new List<DataIssue>();
        var one = Map(Row(product: "[[Boomerang (Vekoma product)|Boomerang]]", variant: "Standard"), issues);
        Assert.Equal([new AttractionProduct(new Ref(3213, "Boomerang"), "Standard")], one.Products);

        // A complex: one member per link, as the infobox stores it.
        var two = Map(Row(product: "[[SkyBOX (ProSlide product)|SkyBOX]]#[[TWISTER (ProSlide product)|TWISTER]]"), issues);
        Assert.Equal([new AttractionProduct(new Ref(58664, "SkyBOX"), null), new AttractionProduct(new Ref(58307, "TWISTER"), null)],
            two.Products);
        Assert.Empty(issues);
    }

    private static ComponentRow Slot(int ordering, string product, string? variant = null) =>
        new() { PageId = 1, Ordering = ordering, Product = product, Variant = variant };

    [Fact]
    public void A_water_slide_pairs_each_product_with_its_own_variant()
    {
        // Singha (Siam Park), 2026-10-16: two products, the second's variant only. The list rule would drop it.
        var issues = new List<DataIssue>();
        var c = Map(Row(type: "water_slide",
            product: "[[SkyBOX (ProSlide product)|SkyBOX]]#[[TWISTER (ProSlide product)|TWISTER]]", variant: "TWISTER 45") with
        {
            Components = [Slot(2, "[[TWISTER (ProSlide product)|TWISTER]]", "TWISTER 45"), Slot(1, "[[SkyBOX (ProSlide product)|SkyBOX]]")],
        }, issues);

        Assert.Equal([new AttractionProduct(new Ref(58664, "SkyBOX"), null), new AttractionProduct(new Ref(58307, "TWISTER"), "TWISTER 45")],
            c.Products);
        Assert.Empty(issues);
    }

    [Fact]
    public void A_water_slide_reads_only_its_components_and_a_repeated_product_is_published_once()
    {
        var issues = new List<DataIssue>();
        Assert.Empty(Map(Row(type: "water_slide", product: "[[TWISTER (ProSlide product)|TWISTER]]"), issues).Products);

        var c = Map(Row(type: "water_slide") with
        {
            Components = [Slot(1, "[[TWISTER (ProSlide product)|TWISTER]]", "TWISTER 45"), Slot(2, "[[TWISTER (ProSlide product)|TWISTER]]", "TWISTER 60")],
        }, issues);
        Assert.Equal([new AttractionProduct(new Ref(58307, "TWISTER"), "TWISTER 45")], c.Products);
        Assert.Equal("named in two slots; only the first is published", Assert.Single(issues).Problem);
    }

    [Fact]
    public void A_variant_beside_two_products_pairs_with_neither_and_is_reported()
    {
        // Fighter Jet (Glorious Orient Jining), 2026-10-12.
        var issues = new List<DataIssue>();
        var c = Map(Row(product: "[[Boomerang (Vekoma product)|Boomerang]]#[[TWISTER (ProSlide product)|TWISTER]]",
            variant: "Top Gun Launch Coaster"), issues);
        Assert.All(c.Products, p => Assert.Null(p.Variant));
        Assert.Equal("products.variant", Assert.Single(issues).Field);

        issues.Clear();
        Assert.Empty(Map(Row(variant: "Standard"), issues).Products);
        Assert.Equal("a variant with no product", Assert.Single(issues).Problem);
    }

    [Fact]
    public void A_product_link_to_another_kind_of_page_loses_its_id_and_is_reported_and_a_red_link_is_not()
    {
        var issues = new List<DataIssue>();
        var c = Map(Row(product: "[[Wild mouse]]#[[No Such Product]]#Play Structure Type A02"), issues);
        // Wild mouse (4100) is the type article, not a product: named, with no id.
        Assert.Equal([new Ref(null, "Wild mouse"), new Ref(null, "No Such Product"), new Ref(null, "Play Structure Type A02")],
            c.Products.Select(p => p.Product));
        // The red link is no issue: an article not written yet.
        Assert.Equal(new DataIssue(171, "products", "Wild mouse", "links a page that is not a product"), Assert.Single(issues));
        // No id, so the edge counts it as no product's installation.
        Assert.All(Wire.Upsert(c, 1, DateTimeOffset.UnixEpoch)["summary"]!["products"]!.AsArray(),
            p => Assert.Null(p!["product"]!["id"]));

        // A water slide's components follow the same rule, reported once.
        issues.Clear();
        var slide = Map(Row(type: "water_slide") with
        {
            Components = [new ComponentRow { PageId = 171, Ordering = 1, Product = "[[Wild mouse]]" }],
        }, issues);
        Assert.Equal(new Ref(null, "Wild mouse"), Assert.Single(slide.WaterSlide!.Components!).Product);
        Assert.Single(issues);
    }

    [Fact]
    public void A_product_named_twice_is_one_product()
    {
        var c = Map(Row(product: "[[Boomerang (Vekoma product)|Boomerang]]#[[Boomerang (Vekoma product)|again]]"));
        Assert.Equal(new Ref(3213, "Boomerang"), Assert.Single(c.Products).Product);
    }

    // DR-006 §3's rows, by the kind the infobox stored: which column names the park, the owner and the place.
    [Theory]
    [InlineData("park", false, "[[Six Flags Magic Mountain]]", "Arrow Dynamics", "Valencia", "Six Flags Magic Mountain", null, "Valencia")]
    [InlineData("park", true, "[[Six Flags Magic Mountain]]", "[[Zierer]]", "Valencia", "Six Flags Magic Mountain", "Zierer", "Valencia")]
    [InlineData("travelling", false, "Travelling", "Billy Irvin", "", null, "Billy Irvin", null)]
    // A linked company beside a travel marker is the showman, not a park.
    [InlineData("travelling", false, "[[Zierer]]", "", "Travelling UK", null, "Zierer", null)]
    [InlineData("travelling", false, "Malcolm Dixon", "", "", null, "Malcolm Dixon", null)]
    [InlineData("storage", false, "[[Six Flags Magic Mountain]]", "", "In storage", "Six Flags Magic Mountain", null, null)]
    [InlineData("storage", false, "Billy Irvin", "", "In storage, Middle East", null, "Billy Irvin", "Middle East")]
    [InlineData("standalone", false, "Standalone", "Blackpool Council", "Blackpool", null, "Blackpool Council", "Blackpool")]
    // Placeholders name nobody: "Owner unknown", a bare country.
    [InlineData("travelling", false, "Owner unknown", "USA", "", null, null, null)]
    [InlineData("unknown", false, "", "", "", null, null, null)]
    public void Each_kind_names_its_park_owner_and_place_from_the_columns_classify_read(string kind, bool onLoan, string park,
        string owner, string location, string? expectPark, string? expectOwner, string? expectPlace)
    {
        var where = LocationMapper.Project(kind, onLoan, park, owner, location, "coaster", Vocab, Resolved);
        Assert.Equal(expectPark, where.Park?.Name);
        Assert.Equal(expectOwner, where.Owner?.Name);
        Assert.Equal(expectPlace, where.Place);
    }

    [Fact]
    public void A_park_link_resolves_to_its_page()
    {
        var c = Map(Row(park: "[[Carnival Horizon|the ship]]"));
        Assert.Equal(new Ref(67009, "the ship"), c.Location.Park);
        Assert.Equal("park", c.Location.Kind);
    }

    [Fact]
    public void Past_stints_list_oldest_first_keeping_the_pages_numbers()
    {
        var row = Row() with
        {
            PastLocations =
            [
                new PastLocationRow { PageId = 171, Ordering = 1, LocationKind = "travelling", Park = "Billy Irvin" },
                new PastLocationRow { PageId = 171, Ordering = 2, LocationKind = "park", Park = "[[Carnival Horizon]]" },
            ],
        };
        var history = Map(row).History!;
        Assert.Equal([2, 1], history.Locations.Select(l => l.Index));
        Assert.Equal(67009, history.Locations[0].Park!.Id);
        Assert.Equal("Billy Irvin", history.Locations[1].Owner!.Name);
    }

    [Fact]
    public void A_blank_kind_is_reported_and_names_nothing()
    {
        var issues = new List<DataIssue>();
        var c = Map(Row(kind: null), issues);
        Assert.Null(c.Location.Kind);
        Assert.Null(c.Location.Park);
        Assert.Equal(new DataIssue(171, "location.kind", "", "missing"), Assert.Single(issues));
    }

    [Fact]
    public void Elements_list_every_bullet_in_order_with_repeats_and_their_words()
    {
        // The Smiler's box, as Module:ElementBox stores it (2026-11-29), shortened.
        var row = Row() with
        {
            Elements = ["Chain lift", "Dive loop"],
            ElementRows = ElementBullet.Parse("0\tChain lift\tChain lift hill\n0\tDive loop\tDive loop\n0\tDive loop\tDive loop\n" +
                                              "0\tchain lift\tVertical chain lift hill\n0\t\tBridge over highway"),
        };
        var elements = Map(row).Coaster!.Elements!;

        Assert.Equal(["Chain lift hill", "Dive loop", "Dive loop", "Vertical chain lift hill", "Bridge over highway"], elements.Select(e => e.Text));
        Assert.Equal(["Chain lift", "Dive loop", "Dive loop", "Chain lift", null], elements.Select(e => e.Name));
        Assert.All(elements, e => Assert.Null(e.Track));

        var json = Wire.Upsert(Map(row), 1, DateTimeOffset.UnixEpoch)["record"]!["coaster"]!["elements"]!;
        Assert.Equal("""{"text":"Vertical chain lift hill","name":"Chain lift"}""", json[3]!.ToJsonString());
        // No link: words only.
        Assert.Equal("""{"text":"Bridge over highway"}""", json[4]!.ToJsonString());
    }

    [Fact]
    public void A_twin_box_numbers_each_bullets_track()
    {
        var row = Row() with { ElementRows = ElementBullet.Parse("1\tLIM\tLIM launch\n2\tCobra roll\t113 foot tall cobra roll\r\n") };
        var elements = Map(row).Coaster!.Elements!;
        Assert.Equal([1, 2], elements.Select(e => e.Track));
        Assert.Equal("113 foot tall cobra roll", elements[1].Text);
    }

    [Fact]
    public void A_page_not_yet_restored_with_its_rows_lists_its_distinct_elements()
    {
        var elements = Map(Row() with { Elements = ["Vertical loop", "corkscrew"] }).Coaster!.Elements!;
        Assert.Equal(["Vertical loop", "Corkscrew"], elements.Select(e => e.Name));
        Assert.Equal(["Vertical loop", "Corkscrew"], elements.Select(e => e.Text));
    }

    [Fact]
    public void A_stored_row_needs_three_fields_and_some_words()
    {
        var parsed = ElementBullet.Parse("0\tHill\tHill\nbroken line\n0\tHill\t \n\n0\tHill\tA\ttab inside");
        Assert.Equal([new ElementBullet(0, "Hill", "Hill"), new ElementBullet(0, "Hill", "A\ttab inside")], parsed);
        Assert.Empty(ElementBullet.Parse(null));
    }

    [Fact]
    public void Rider_heights_convert_by_the_pages_units_and_text_counts_stay_text()
    {
        var imperial = Map(Row(type: "ride") with { Stats = new StatsRow { Units = "imperial" }, MinHeight = 48, Cabins = "36 horses, 2 chariots" });
        Assert.Equal(new Measurement(121.9, "cm", new Entered(48, "in")), imperial.Restrictions!.MinHeight);
        // A4 kept Cabins text: a note is not a count, and not an issue.
        Assert.Null(imperial.Ride);
        Assert.Equal(new Measurement(137, "cm", new Entered(137, "cm")), Map(Row(type: "ride") with { MinHeight = 137 }).Restrictions!.MinHeight);
    }

    [Fact]
    public void Link_targets_normalise_like_MediaWiki_titles()
    {
        Assert.Equal("Arrow Dynamics", Wikitext.NormaliseTitle(" arrow_Dynamics#History "));
        Assert.Equal("Éclair", Wikitext.NormaliseTitle("éclair"));
        Assert.Null(Wikitext.NormaliseTitle("#Section"));
    }

    [Fact]
    public void Names_lose_their_markup()
    {
        // 11 attractions on 2026-10-11, e.g. 51387 "Unknown (Taukbashçe)".
        Assert.Equal("unknown", Map(Row(name: "''unknown''")).Name);
        Assert.Equal("Gold Rusher (Six Flags Magic Mountain)", Map(Row(name: " ")).Name);
    }

    [Fact]
    public void Status_is_a_slug_of_the_wikis_wording()
    {
        Assert.Equal("standing_but_not_operating", Map(Row(status: "standing but not operating")).Status);
        Assert.Equal("operating", Map(Row(status: "Operating")).Status);
    }

    [Fact]
    public void A_status_outside_the_allowed_list_is_null_and_reported()
    {
        var issues = new List<DataIssue>();
        Assert.Null(Map(Row(status: "closed"), issues).Status);
        Assert.Equal(new DataIssue(171, "status", "closed", "not in the infobox's allowed list"), Assert.Single(issues));

        issues.Clear();
        Assert.Null(Map(Row(type: "ride", status: ""), issues).Status);
        Assert.Equal("missing", Assert.Single(issues).Problem);
    }

    [Fact]
    public void Country_maps_to_ISO_with_the_sites_name()
    {
        Assert.Equal(new Country("GB", "UK"), Map(Row(country: "UK")).Location.Country);
        Assert.Equal(new Country("XK", "Kosovo"), Map(Row(country: "Kosovo")).Location.Country);
        Assert.Equal(new Country("US", "USA"), Map(Row(country: "usa")).Location.Country);
    }

    [Fact]
    public void A_ship_has_no_country_and_is_not_an_issue()
    {
        var issues = new List<DataIssue>();
        var c = Map(Row(type: "ride", country: "ship", lat: null, lon: null), issues);
        Assert.Null(c.Location.Country);
        Assert.Null(c.Location.Coordinates);
        Assert.Empty(issues);
    }

    [Fact]
    public void Null_island_is_not_a_place()
    {
        var issues = new List<DataIssue>();
        Assert.Null(Map(Row(lat: 0, lon: 0), issues).Location.Coordinates);
        Assert.Single(issues);
    }

    [Fact]
    public void Urls_are_encoded_as_MediaWiki_encodes_them()
    {
        Assert.Equal("https://coasterpedia.net/wiki/Water_Chute_(Great_Yarmouth_Pleasure_Beach;_opened_1972)",
            Wikitext.ArticleUrl("https://coasterpedia.net", "Water Chute (Great Yarmouth Pleasure Beach; opened 1972)"));
        Assert.Equal("https://coasterpedia.net/wiki/Bolliger_%26_Mabillard",
            Wikitext.ArticleUrl("https://coasterpedia.net/", "Bolliger & Mabillard"));
        Assert.Equal("https://coasterpedia.net/wiki/Dr._Doom%27s_Fear_Fall",
            Wikitext.ArticleUrl("https://coasterpedia.net", "Dr. Doom's Fear Fall"));
    }

    [Fact]
    public void The_hash_follows_content_not_revision()
    {
        var a = Map(Row());
        Assert.Equal(Wire.Hash(a), Wire.Hash(Map(Row() with { Revision = 999999 })));
        Assert.NotEqual(Wire.Hash(a), Wire.Hash(Map(Row(status: "defunct"))));
        Assert.NotEqual(Wire.Hash(a), Wire.Hash(Map(Row(page: "Gold Rusher (moved)"))));
    }

    [Fact]
    public void Sort_keys_are_case_and_accent_blind()
    {
        Assert.Equal("el condor", Wikitext.SortKey("Él Cóndor"));
    }

    [Fact]
    public void The_upsert_carries_record_summary_and_the_edges_columns()
    {
        var at = DateTimeOffset.Parse("2026-10-11T12:00:00Z");
        var item = Wire.Upsert(Map(Row(type: "ride", id: 66486, page: "SkyRide (Carnival Horizon)", name: "SkyRide",
            country: "ship", manufacturer: "[[SkyRide Technology]]", lat: null, lon: null, park: "[[Carnival Horizon]]")), 42, at);

        var json = JsonSerializer.Serialize(item);
        Assert.Equal(
            """{"kind":"attraction","id":66486,"revision":42,"updated_at":"2026-10-11T12:00:00Z","settled":true,"settles_at":null,"sort_name":"skyride","sort_values":{"height":null,"speed":null,"length":null},"filters":{"type":"ride","status":"operating","country":null,"park":67009,"location_kind":"park","state":null,"opened_earliest":null,"opened_latest":null},"summary":{"id":66486,"type":"ride","name":"SkyRide","name_is_placeholder":false,"status":"operating","park":{"id":67009,"name":"Carnival Horizon"},"location_kind":"park","manufacturers":[{"id":9001,"name":"SkyRide Technology"}],"products":[],"updated_at":"2026-10-11T12:00:00Z"},"record":{"id":66486,"type":"ride","name":"SkyRide","name_is_placeholder":false,"title":"SkyRide (Carnival Horizon)","url":"https://coasterpedia.net/wiki/SkyRide_(Carnival_Horizon)","status":"operating","location":{"kind":"park","on_loan":false,"park":{"id":67009,"name":"Carnival Horizon"}},"manufacturers":[{"id":9001,"name":"SkyRide Technology"}],"products":[],"revision":42,"updated_at":"2026-10-11T12:00:00Z"}}""",
            json);
    }
}
