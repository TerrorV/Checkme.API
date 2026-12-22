using Checkme.BL.Domain;

namespace Checkme.BL.Tests;

/// <summary>stores-v2.md rules 1-5 and 8, one or more tests each.</summary>
public sealed class StoreOpsTests
{
    private const string BarcodeA = "3800000000017";
    private const string BarcodeB = "3800000000024";

    private readonly Store _store = new(Guid.NewGuid(), "Corner shop");

    private static Guid Id() => Guid.NewGuid();

    private StoreApplyResult Apply(params StoreOp[] ops) => StoreOps.Apply(_store, ops);

    private StoreOpResult ApplyOne(StoreOp op) => Assert.Single(Apply(op).Results);

    private Guid AddSection(string name, Guid? before = null)
    {
        var id = Id();
        AssertApplied(StoreOp.AddSection(Id(), id, name, before));
        return id;
    }

    /// <summary>The op is applied and raises the version by exactly one (rule 1).</summary>
    private void AssertApplied(StoreOp op)
    {
        var version = _store.Version;
        Assert.Equal(new StoreOpResult(op.OpId, StoreOpStatus.Applied), ApplyOne(op));
        Assert.Equal(version + 1, _store.Version);
    }

    /// <summary>The op gets this status and leaves version, name, sections and placements alone.</summary>
    private void AssertUnchanged(StoreOp op, StoreOpStatus status, string? reason = null)
    {
        var before = Snapshot();
        Assert.Equal(new StoreOpResult(op.OpId, status, reason), ApplyOne(op));
        Assert.Equal(before, Snapshot());
    }

    private string Snapshot() =>
        $"{_store.Version}|{_store.Name}|{string.Join(",", _store.Sections)}|{string.Join(",", _store.Placements)}";

    private string[] SectionNames() => [.. _store.Sections.Select(s => s.Name)];

    // ---- Rule 1: order, versions, opIds, no-ops ----

    [Fact]
    public void Rule1_ops_apply_in_order_and_each_change_raises_the_version_by_one()
    {
        var dairy = Id();

        var result = Apply(
            StoreOp.RenameStore(Id(), " Big shop "),
            StoreOp.AddSection(Id(), dairy, "Dairy"),
            StoreOp.RenameSection(Id(), dairy, "Dairy"),
            StoreOp.Place(Id(), "Milk", dairy),
            StoreOp.Place(Id(), "Bread", Id()),
            StoreOp.Unplace(Id(), "Milk"));

        Assert.Equal(
            [StoreOpStatus.Applied, StoreOpStatus.Applied, StoreOpStatus.Noop, StoreOpStatus.Applied, StoreOpStatus.Rejected, StoreOpStatus.Applied],
            result.Results.Select(r => r.Status));
        Assert.Equal(4, result.Version);
        Assert.Equal(4, _store.Version);
        Assert.Equal("Big shop", _store.Name);
        Assert.Empty(_store.Placements);
    }

    [Fact]
    public void Rule1_malformed_batch_changes_nothing()
    {
        var before = Snapshot();

        var ex = Assert.Throws<ArgumentException>(() => Apply(
            StoreOp.AddSection(Id(), Id(), "Dairy"),
            StoreOp.AddSection(Id(), Id(), "  ")));

        Assert.Contains("ops[1]", ex.Message);
        Assert.Equal(before, Snapshot());
        Assert.Empty(_store.AppliedOps);
    }

    [Fact]
    public void Rule1_repeated_opId_is_a_duplicate_in_the_same_batch_and_later()
    {
        var op = StoreOp.AddSection(Id(), Id(), "Dairy");

        var first = Apply(op, op);
        var later = Apply(op);

        Assert.Equal([StoreOpStatus.Applied, StoreOpStatus.Duplicate], first.Results.Select(r => r.Status));
        Assert.Single(first.RecordedOps);
        Assert.Equal(StoreOpStatus.Duplicate, Assert.Single(later.Results).Status);
        Assert.Empty(later.RecordedOps);
        Assert.Equal(1, later.Version);
    }

    [Fact]
    public void Rule1_repeat_of_a_rejected_op_keeps_the_reason_and_is_not_tried_again()
    {
        var section = Id();
        var place = StoreOp.Place(Id(), "Milk", section);
        Apply(place, StoreOp.AddSection(Id(), section, "Dairy"));

        AssertUnchanged(place, StoreOpStatus.Duplicate, StoreOpReasons.NotFound);
    }

    [Fact]
    public void Rule1_an_op_that_changes_nothing_is_a_noop()
    {
        var dairy = AddSection("Dairy");
        var bakery = AddSection("Bakery");
        Apply(StoreOp.Place(Id(), "Milk", dairy, BarcodeA));

        AssertUnchanged(StoreOp.RenameStore(Id(), " Corner shop "), StoreOpStatus.Noop);
        AssertUnchanged(StoreOp.RenameSection(Id(), dairy, "Dairy"), StoreOpStatus.Noop);
        AssertUnchanged(StoreOp.MoveSection(Id(), dairy, bakery), StoreOpStatus.Noop); // already right before it
        AssertUnchanged(StoreOp.MoveSection(Id(), dairy, dairy), StoreOpStatus.Noop); // before itself
        AssertUnchanged(StoreOp.MoveSection(Id(), bakery), StoreOpStatus.Noop); // already last
        AssertUnchanged(StoreOp.Place(Id(), "Milk", dairy, BarcodeA), StoreOpStatus.Noop);
        AssertUnchanged(StoreOp.Place(Id(), "Milk", dairy), StoreOpStatus.Noop); // absent barcode is kept
    }

    // ---- Rule 2: names ----

    [Theory]
    [InlineData("Мляко и сирена", " МЛЯКО и СИРЕНА ")]
    [InlineData("Panadería", "PANADERÍA")]
    [InlineData("Dairy", "dairy")]
    public void Rule2_section_names_are_unique_ignoring_case(string name, string sameName)
    {
        AddSection(name);
        var other = AddSection("Other");

        AssertUnchanged(StoreOp.AddSection(Id(), Id(), sameName), StoreOpStatus.Rejected, StoreOpReasons.NameTaken);
        AssertUnchanged(StoreOp.RenameSection(Id(), other, sameName), StoreOpStatus.Rejected, StoreOpReasons.NameTaken);
    }

    [Fact]
    public void Rule2_a_section_may_change_the_case_of_its_own_name_and_a_removed_one_frees_its_name()
    {
        var dairy = AddSection("мляко");

        AssertApplied(StoreOp.RenameSection(Id(), dairy, " Мляко "));
        Assert.Equal(["Мляко"], SectionNames());

        Apply(StoreOp.RemoveSection(Id(), dairy));
        AssertApplied(StoreOp.AddSection(Id(), Id(), "Мляко"));
    }

    [Theory]
    [InlineData("Мляко", " мляко ")]
    [InlineData("Milk", "MILK")]
    public void Rule2_placement_names_are_unique_ignoring_case_and_take_the_latest_spelling(string name, string sameName)
    {
        var dairy = AddSection("Dairy");
        AssertApplied(StoreOp.Place(Id(), name, dairy, BarcodeA));

        AssertApplied(StoreOp.Place(Id(), sameName, dairy));

        Assert.Equal(new Placement(sameName.Trim(), BarcodeA, dairy), Assert.Single(_store.Placements));
        AssertApplied(StoreOp.Unplace(Id(), name.ToUpperInvariant()));
        Assert.Empty(_store.Placements);
    }

    // ---- Rule 3: sections ----

    [Fact]
    public void Rule3_sections_are_added_and_moved_before_another_or_to_the_end()
    {
        var a = AddSection("A");
        var c = AddSection("C");
        AddSection("B", before: c);
        Assert.Equal(["A", "B", "C"], SectionNames());

        AssertApplied(StoreOp.MoveSection(Id(), a, c)); // forward
        Assert.Equal(["B", "A", "C"], SectionNames());

        AssertApplied(StoreOp.MoveSection(Id(), c, a)); // backward
        Assert.Equal(["B", "C", "A"], SectionNames());

        AssertApplied(StoreOp.MoveSection(Id(), c));
        Assert.Equal(["B", "A", "C"], SectionNames());
    }

    [Fact]
    public void Rule3_adding_a_sectionId_that_exists_or_existed_is_a_duplicate()
    {
        var kept = AddSection("Dairy");
        var removed = AddSection("Bakery");
        Apply(StoreOp.RemoveSection(Id(), removed));

        AssertUnchanged(StoreOp.AddSection(Id(), kept, "Other"), StoreOpStatus.Duplicate);
        AssertUnchanged(StoreOp.AddSection(Id(), removed, "Bakery"), StoreOpStatus.Duplicate);
    }

    [Fact]
    public void Rule3_unknown_and_removed_sections_are_not_found()
    {
        var kept = AddSection("Dairy");
        var removed = AddSection("Bakery");
        Apply(StoreOp.RemoveSection(Id(), removed));

        foreach (var gone in new[] { Id(), removed })
        {
            StoreOp[] ops =
            [
                StoreOp.AddSection(Id(), Id(), "New", gone),
                StoreOp.RenameSection(Id(), gone, "New"),
                StoreOp.MoveSection(Id(), gone),
                StoreOp.MoveSection(Id(), kept, gone),
                StoreOp.RemoveSection(Id(), gone),
                StoreOp.Place(Id(), "Milk", gone),
            ];
            Assert.All(ops, op => AssertUnchanged(op, StoreOpStatus.Rejected, StoreOpReasons.NotFound));
        }
    }

    [Fact]
    public void Rule3_removing_a_section_takes_its_placements_along_as_one_change()
    {
        var dairy = AddSection("Dairy");
        var bakery = AddSection("Bakery");
        Apply(
            StoreOp.Place(Id(), "Milk", dairy, BarcodeA),
            StoreOp.Place(Id(), "Butter", dairy),
            StoreOp.Place(Id(), "Bread", bakery));

        AssertApplied(StoreOp.RemoveSection(Id(), dairy));

        Assert.Equal(["Bakery"], SectionNames());
        Assert.Equal("Bread", Assert.Single(_store.Placements).Name);
    }

    // ---- Rule 4: place ----

    [Fact]
    public void Rule4_place_creates_moves_and_sets_a_barcode()
    {
        var dairy = AddSection("Dairy");
        var fridge = AddSection("Fridge");

        AssertApplied(StoreOp.Place(Id(), " Milk ", dairy));
        Assert.Equal(new Placement("Milk", null, dairy), Assert.Single(_store.Placements));

        AssertApplied(StoreOp.Place(Id(), "Milk", dairy, BarcodeA));
        AssertApplied(StoreOp.Place(Id(), "Milk", fridge));
        Assert.Equal(new Placement("Milk", BarcodeA, fridge), Assert.Single(_store.Placements));

        AssertApplied(StoreOp.Place(Id(), "Milk", fridge, BarcodeB));
        Assert.Equal(BarcodeB, _store.FindPlacement("milk")!.Barcode);
    }

    [Fact]
    public void Rule4_a_barcode_given_to_another_name_leaves_the_first_as_one_change()
    {
        var dairy = AddSection("Dairy");
        Apply(StoreOp.Place(Id(), "Milk", dairy, BarcodeA), StoreOp.Place(Id(), "Oat milk", dairy, BarcodeB));

        AssertApplied(StoreOp.Place(Id(), "Oat milk", dairy, BarcodeA));

        Assert.Equal(new Placement("Milk", null, dairy), _store.FindPlacement("Milk"));
        Assert.Equal(new Placement("Oat milk", BarcodeA, dairy), _store.FindPlacement("Oat milk"));

        // A new placement takes it just the same, and the freed barcode can be used again.
        AssertApplied(StoreOp.Place(Id(), "Soy milk", dairy, BarcodeA));
        AssertApplied(StoreOp.Place(Id(), "Milk", dairy, BarcodeB));
        Assert.Equal(
            [("Milk", BarcodeB), ("Oat milk", null), ("Soy milk", BarcodeA)],
            _store.Placements.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Barcode)));
    }

    // ---- Rule 5: unplace ----

    [Fact]
    public void Rule5_unplace_removes_the_placement_and_is_a_noop_for_an_unknown_name()
    {
        var dairy = AddSection("Dairy");
        Apply(StoreOp.Place(Id(), "Milk", dairy));

        AssertUnchanged(StoreOp.Unplace(Id(), "Bread"), StoreOpStatus.Noop);
        AssertApplied(StoreOp.Unplace(Id(), "Milk"));
        Assert.Empty(_store.Placements);
    }

    // ---- Rule 8: limits ----

    [Fact]
    public void Rule8_the_101st_section_is_rejected_until_one_is_removed()
    {
        Apply([.. Enumerable.Range(1, 100).Select(i => StoreOp.AddSection(Id(), Id(), $"Aisle {i}"))]);

        AssertUnchanged(StoreOp.AddSection(Id(), Id(), "Aisle 101"), StoreOpStatus.Rejected, StoreOpReasons.StoreFull);
        AssertUnchanged(StoreOp.AddSection(Id(), Id(), "aisle 1"), StoreOpStatus.Rejected, StoreOpReasons.NameTaken);

        Apply(StoreOp.RemoveSection(Id(), _store.Sections[0].Id));
        AssertApplied(StoreOp.AddSection(Id(), Id(), "Aisle 101"));
    }

    [Fact]
    public void Rule8_the_2001st_placement_is_rejected_but_existing_ones_can_still_change()
    {
        var section = new Section(Id(), "Dairy");
        var other = new Section(Id(), "Bakery");
        var store = new Store(
            Id(), 7, "Full", [section, other], [],
            Enumerable.Range(1, 2000).Select(i => new Placement($"Item {i}", null, section.Id)), []);

        var result = StoreOps.Apply(store, [
            StoreOp.Place(Id(), "Item 2001", section.Id),
            StoreOp.Place(Id(), "item 1", other.Id),
            StoreOp.Unplace(Id(), "Item 2"),
            StoreOp.Place(Id(), "Item 2001", section.Id),
        ]);

        Assert.Equal(StoreOpReasons.StoreFull, result.Results[0].Reason);
        Assert.Equal(
            [StoreOpStatus.Rejected, StoreOpStatus.Applied, StoreOpStatus.Applied, StoreOpStatus.Applied],
            result.Results.Select(r => r.Status));
        Assert.Equal(10, result.Version);
        Assert.Equal(2000, store.Placements.Count);
    }
}
