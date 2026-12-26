using Checkme.BL.Domain;
using DomainList = Checkme.BL.Domain.List;

namespace Checkme.BL.Tests;

/// <summary>api-v2.md rules 1-8, one or more tests each, plus the CM-010 AC cases.</summary>
public sealed class ListOpsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMinutes(1);

    private readonly DomainList _list = new(Guid.NewGuid());

    private static Guid Id() => Guid.NewGuid();

    private ApplyResult Apply(params Op[] ops) => ListOps.Apply(_list, ops, T1);

    private Guid AddItem(string name, decimal? quantity = null, Unit? unit = null)
    {
        var itemId = Id();
        ListOps.Apply(_list, [Op.Add(Id(), itemId, name, quantity, unit)], T0);
        return itemId;
    }

    // Rule 1: in order, one transaction, one version and one change per changing op.
    [Fact]
    public void Rule1_ops_apply_in_order_and_each_change_bumps_version_once_with_one_change()
    {
        var itemId = Id();

        var result = Apply(
            Op.Add(Id(), itemId, "Milk"),
            Op.Rename(Id(), itemId, "Oat milk"),
            Op.SetState(Id(), itemId, ItemState.Done));

        Assert.Equal(3, result.Version);
        Assert.Equal(3, _list.Version);
        Assert.All(result.Results, r => Assert.Equal(OpStatus.Applied, r.Status));
        Assert.Equal([1, 2, 3], result.Changes.Select(c => c.Version));
        Assert.Equal([ChangeKind.Added, ChangeKind.Renamed, ChangeKind.StateChanged], result.Changes.Select(c => c.Kind));
        Assert.Equal(
            result.Changes.Select(c => $"{_list.Id}:{c.Version}"),
            result.Changes.Select(c => c.ChangeId));
        Assert.All(result.Changes, c => Assert.Equal(T1, c.At));

        // Each change carries the item as it was after that op: order matters.
        Assert.Equal("Milk", result.Changes[0].Item.Name);
        Assert.Equal(ItemState.Outstanding, result.Changes[1].Item.State);
        Assert.Equal("Oat milk", result.Changes[2].Item.Name);
        Assert.Equal(ItemState.Done, result.Changes[2].Item.State);
    }

    [Fact]
    public void Rule1_malformed_batch_changes_nothing()
    {
        var itemId = AddItem("Milk");

        var ex = Assert.Throws<ArgumentException>(() => Apply(
            Op.SetState(Id(), itemId, ItemState.Done),
            Op.Add(Id(), Id(), "   ")));

        Assert.Contains("ops[1]", ex.Message);
        Assert.Equal(1, _list.Version);
        Assert.Equal(ItemState.Outstanding, _list.Find(itemId)!.State);
        Assert.Single(_list.AppliedOps);
    }

    // Rule 2 / AC "replayed opId".
    [Fact]
    public void Rule2_replayed_opId_returns_stored_result_as_duplicate_and_changes_nothing()
    {
        var itemId = Id();
        var opId = Id();
        var first = Apply(Op.Add(opId, itemId, "Milk"));

        var replay = ListOps.Apply(_list, [Op.Add(opId, itemId, "Milk")], T1.AddMinutes(5));

        Assert.Equal(new OpResult(opId, OpStatus.Duplicate, itemId), Assert.Single(replay.Results));
        Assert.Empty(replay.Changes);
        Assert.Empty(replay.RecordedOps);
        Assert.Equal(first.Version, replay.Version);
        Assert.Single(_list.LiveItems);
    }

    [Fact]
    public void Rule2_replay_keeps_stored_reason_even_if_the_op_would_now_succeed()
    {
        var missing = Id();
        var opId = Id();
        Apply(Op.SetState(opId, missing, ItemState.Done));

        // A replay of the same opId with a different body still returns the stored outcome.
        var replay = Apply(Op.Add(opId, missing, "Bread"));

        Assert.Equal(new OpResult(opId, OpStatus.Duplicate, missing, OpReasons.NotFound), Assert.Single(replay.Results));
        Assert.Empty(_list.AllItems);
    }

    [Fact]
    public void Rule2_repeat_within_one_batch_is_applied_once()
    {
        var itemId = Id();
        var opId = Id();

        var result = Apply(Op.Add(opId, itemId, "Milk"), Op.Add(opId, itemId, "Milk"));

        Assert.Equal([OpStatus.Applied, OpStatus.Duplicate], result.Results.Select(r => r.Status));
        Assert.Single(result.RecordedOps);
        Assert.Equal(1, result.Version);
    }

    [Fact]
    public void Rule2_stored_results_from_a_rehydrated_list_are_honoured()
    {
        var opId = Id();
        var itemId = Id();
        var stored = new OpResult(opId, OpStatus.Applied, itemId);
        var list = new DomainList(
            Guid.NewGuid(), 4, [new Item(itemId, "Milk", ItemState.Outstanding, null, null, T0)], [stored]);

        var result = ListOps.Apply(list, [Op.Remove(opId, itemId)], T1);

        Assert.Equal(stored with { Status = OpStatus.Duplicate }, Assert.Single(result.Results));
        Assert.Equal(4, list.Version);
        Assert.False(list.Find(itemId)!.Removed);
    }

    // Rule 3.
    [Fact]
    public void Rule3_add_with_existing_itemId_is_duplicate_and_changes_nothing()
    {
        var itemId = AddItem("Milk");
        var opId = Id();

        var result = Apply(Op.Add(opId, itemId, "Bread", 2, Unit.Pcs));

        Assert.Equal(new OpResult(opId, OpStatus.Duplicate, itemId), Assert.Single(result.Results));
        Assert.Empty(result.Changes);
        Assert.Equal(1, _list.Version);
        Assert.Equal("Milk", _list.Find(itemId)!.Name);
        Assert.Single(result.RecordedOps);
    }

    [Fact]
    public void Rule3_add_with_removed_itemId_is_duplicate_and_item_stays_removed()
    {
        var itemId = AddItem("Milk");
        Apply(Op.Remove(Id(), itemId));

        var result = Apply(Op.Add(Id(), itemId, "Milk"));

        Assert.Equal(OpStatus.Duplicate, Assert.Single(result.Results).Status);
        Assert.Empty(result.Changes);
        Assert.True(_list.Find(itemId)!.Removed);
        Assert.Empty(_list.LiveItems);
    }

    // Rule 4 / AC "add-merge reactivating a done item".
    [Fact]
    public void Rule4_add_merge_reactivates_a_done_item_with_one_stateChanged()
    {
        var milk = AddItem("Milk");
        Apply(Op.SetState(Id(), milk, ItemState.Done));
        var opId = Id();

        var result = Apply(Op.Add(opId, Id(), "  mILK "));

        Assert.Equal(new OpResult(opId, OpStatus.Merged, milk), Assert.Single(result.Results));
        var change = Assert.Single(result.Changes);
        Assert.Equal(ChangeKind.StateChanged, change.Kind);
        Assert.Equal(ItemState.Outstanding, change.Item.State);
        Assert.Equal(milk, change.Item.Id);
        Assert.Equal(3, result.Version);
        var item = Assert.Single(_list.LiveItems);
        Assert.Equal("Milk", item.Name);
        Assert.Equal(ItemState.Outstanding, item.State);
    }

    [Fact]
    public void Rule4_add_merge_replaces_quantity_and_unit()
    {
        var milk = AddItem("Milk", 1, Unit.L);

        var result = Apply(Op.Add(Id(), Id(), "milk", 500, Unit.Ml));

        Assert.Equal(OpStatus.Merged, Assert.Single(result.Results).Status);
        var change = Assert.Single(result.Changes);
        Assert.Equal(ChangeKind.QuantityChanged, change.Kind);
        Assert.Equal((500m, Unit.Ml), (change.Item.Quantity!.Value, change.Item.Unit!.Value));
        Assert.Equal((500m, Unit.Ml), (_list.Find(milk)!.Quantity!.Value, _list.Find(milk)!.Unit!.Value));
    }

    [Fact]
    public void Rule4_add_merge_reactivating_and_replacing_quantity_records_one_change()
    {
        var milk = AddItem("Milk", 1, Unit.L);
        Apply(Op.SetState(Id(), milk, ItemState.Done));

        var result = Apply(Op.Add(Id(), Id(), "Milk", 2, Unit.L));

        var change = Assert.Single(result.Changes);
        Assert.Equal(ChangeKind.StateChanged, change.Kind);
        Assert.Equal(ItemState.Outstanding, change.Item.State);
        Assert.Equal(2m, change.Item.Quantity);
        Assert.Equal(3, result.Version);
    }

    [Fact]
    public void Rule4_add_merge_without_quantity_keeps_existing_and_does_not_bump_version()
    {
        var milk = AddItem("Milk", 1, Unit.L);

        var result = Apply(Op.Add(Id(), Id(), "MILK"));

        Assert.Equal(new OpResult(result.Results[0].OpId, OpStatus.Merged, milk), result.Results[0]);
        Assert.Empty(result.Changes);
        Assert.Equal(1, result.Version);
        Assert.Equal(1m, _list.Find(milk)!.Quantity);
    }

    [Fact]
    public void Rule4_removed_item_with_same_name_does_not_merge()
    {
        var old = AddItem("Milk");
        Apply(Op.Remove(Id(), old));
        var fresh = Id();

        var result = Apply(Op.Add(Id(), fresh, "Milk"));

        Assert.Equal(new OpResult(result.Results[0].OpId, OpStatus.Applied, fresh), result.Results[0]);
        Assert.Equal(fresh, Assert.Single(_list.LiveItems).Id);
    }

    // Rule 5 / AC "rename collision".
    [Fact]
    public void Rule5_rename_to_another_live_items_name_is_rejected_name_taken()
    {
        AddItem("Milk");
        var bread = AddItem("Bread");
        var opId = Id();

        var result = Apply(Op.Rename(opId, bread, " milk"));

        Assert.Equal(new OpResult(opId, OpStatus.Rejected, bread, OpReasons.NameTaken), Assert.Single(result.Results));
        Assert.Empty(result.Changes);
        Assert.Equal(2, _list.Version);
        Assert.Equal("Bread", _list.Find(bread)!.Name);
    }

    [Fact]
    public void Rule5_rename_to_a_removed_items_name_or_own_name_in_other_case_is_applied()
    {
        var old = AddItem("Milk");
        Apply(Op.Remove(Id(), old));
        var bread = AddItem("bread");

        var result = Apply(Op.Rename(Id(), bread, "Milk"), Op.Rename(Id(), bread, "MILK"));

        Assert.Equal([OpStatus.Applied, OpStatus.Applied], result.Results.Select(r => r.Status));
        Assert.Equal("MILK", _list.Find(bread)!.Name);
    }

    // Rule 6 / AC "op on removed item".
    [Fact]
    public void Rule6_ops_on_removed_item_are_rejected_not_found()
    {
        var milk = AddItem("Milk");
        Apply(Op.Remove(Id(), milk));
        var version = _list.Version;

        var result = Apply(
            Op.Rename(Id(), milk, "Oat milk"),
            Op.SetState(Id(), milk, ItemState.Done),
            Op.SetQuantity(Id(), milk, 1, Unit.L),
            Op.Remove(Id(), milk));

        Assert.All(result.Results, r =>
        {
            Assert.Equal(OpStatus.Rejected, r.Status);
            Assert.Equal(OpReasons.NotFound, r.Reason);
            Assert.Equal(milk, r.ItemId);
        });
        Assert.Empty(result.Changes);
        Assert.Equal(version, _list.Version);
        Assert.Empty(_list.LiveItems);
    }

    [Fact]
    public void Rule6_ops_on_unknown_item_are_rejected_not_found()
    {
        var result = Apply(Op.SetState(Id(), Id(), ItemState.Done));

        Assert.Equal(OpReasons.NotFound, Assert.Single(result.Results).Reason);
        Assert.Equal(0, _list.Version);
    }

    [Fact]
    public void Rule6_remove_records_removed_change_and_hides_the_item()
    {
        var milk = AddItem("Milk");

        var result = Apply(Op.Remove(Id(), milk));

        var change = Assert.Single(result.Changes);
        Assert.Equal(ChangeKind.Removed, change.Kind);
        Assert.True(change.Item.Removed);
        Assert.Empty(_list.LiveItems);
        Assert.Single(_list.AllItems);
    }

    // Rule 7 / AC "noop without version bump".
    [Fact]
    public void Rule7_ops_that_change_nothing_are_noop_without_version_bump()
    {
        var milk = AddItem("Milk", 1.5m, Unit.L);

        var result = Apply(
            Op.SetState(Id(), milk, ItemState.Outstanding),
            Op.Rename(Id(), milk, " Milk "),
            Op.SetQuantity(Id(), milk, 1.500m, Unit.L));

        Assert.All(result.Results, r => Assert.Equal(OpStatus.Noop, r.Status));
        Assert.Empty(result.Changes);
        Assert.Equal(1, result.Version);
        Assert.Equal(T0, _list.Find(milk)!.UpdatedAt);
        Assert.Equal(3, result.RecordedOps.Count);
    }

    [Fact]
    public void Rule7_clearing_an_already_empty_quantity_is_noop_and_clearing_a_set_one_is_applied()
    {
        var milk = AddItem("Milk");
        var eggs = AddItem("Eggs", 6, Unit.Pcs);

        var result = Apply(Op.SetQuantity(Id(), milk), Op.SetQuantity(Id(), eggs));

        Assert.Equal([OpStatus.Noop, OpStatus.Applied], result.Results.Select(r => r.Status));
        Assert.Equal(ChangeKind.QuantityChanged, Assert.Single(result.Changes).Kind);
        Assert.Null(_list.Find(eggs)!.Quantity);
        Assert.Null(_list.Find(eggs)!.Unit);
    }

    // Rule 8: arrival order decides; the later op wins per field.
    [Fact]
    public void Rule8_later_op_wins_per_field_and_other_fields_are_kept()
    {
        var milk = AddItem("Milk");

        // Writer A arrives first, writer B second.
        ListOps.Apply(_list, [Op.Rename(Id(), milk, "Whole milk"), Op.SetState(Id(), milk, ItemState.Done)], T1);
        ListOps.Apply(_list, [Op.Rename(Id(), milk, "Oat milk"), Op.SetQuantity(Id(), milk, 2, Unit.L)], T1.AddSeconds(1));

        var item = _list.Find(milk)!;
        Assert.Equal("Oat milk", item.Name);              // both renamed: later wins
        Assert.Equal(ItemState.Done, item.State);         // only A set it: kept
        Assert.Equal((2m, Unit.L), (item.Quantity!.Value, item.Unit!.Value)); // only B set it: kept
        Assert.Equal(T1.AddSeconds(1), item.UpdatedAt);
        Assert.Equal(5, _list.Version);
    }

    [Fact]
    public void Add_creates_outstanding_item_with_trimmed_name()
    {
        var itemId = Id();

        var result = Apply(Op.Add(Id(), itemId, "  Flour ", 1.25m, Unit.Kg));

        var item = Assert.Single(_list.LiveItems);
        Assert.Equal(new Item(itemId, "Flour", ItemState.Outstanding, 1.25m, Unit.Kg, T1), item);
        Assert.Equal(item, Assert.Single(result.Changes).Item);
    }

    // Rule 11 and CM-103: optional picture.
    [Fact]
    public void Rule11_SetPicture_sets_replaces_and_clears_and_is_noop_when_equal()
    {
        var (milk, first, second) = (Id(), Id(), Id());
        var list = new DomainList(
            Id(), 1, [new Item(milk, "Milk", ItemState.Outstanding, 2, Unit.L, T0, Barcode: "96385074")], [], [first, second]);

        var result = ListOps.Apply(
            list,
            [
                Op.SetPicture(Id(), milk),
                Op.SetPicture(Id(), milk, first),
                Op.SetPicture(Id(), milk, first),
                Op.SetPicture(Id(), milk, second),
                Op.SetPicture(Id(), milk),
            ],
            T1);

        Assert.Equal(
            [OpStatus.Noop, OpStatus.Applied, OpStatus.Noop, OpStatus.Applied, OpStatus.Applied],
            result.Results.Select(r => r.Status));
        Assert.Equal([first, second, null], result.Changes.Select(c => c.Item.Picture));
        Assert.All(result.Changes, c => Assert.Equal(ChangeKind.QuantityChanged, c.Kind)); // older consumers know no other
        Assert.Equal(new Item(milk, "Milk", ItemState.Outstanding, 2, Unit.L, T1, Barcode: "96385074"), list.Find(milk));
    }

    [Fact]
    public void Rule11_SetPicture_with_a_picture_the_list_does_not_have_is_rejected()
    {
        var milk = AddItem("Milk");
        var opId = Id();

        var result = Apply(Op.SetPicture(opId, milk, Id()));

        Assert.Equal(new OpResult(opId, OpStatus.Rejected, milk, OpReasons.PictureNotFound), Assert.Single(result.Results));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void Rule12_a_removed_item_has_no_picture_and_gets_none()
    {
        var (milk, picture) = (Id(), Id());
        var list = new DomainList(
            Id(), 1, [new Item(milk, "Milk", ItemState.Outstanding, null, null, T0, Picture: picture)], [], [picture]);

        var result = ListOps.Apply(list, [Op.Remove(Id(), milk), Op.SetPicture(Id(), milk, picture)], T1);

        Assert.Null(Assert.Single(result.Changes).Item.Picture);
        Assert.Null(list.Find(milk)!.Picture);
        Assert.Equal(OpReasons.NotFound, result.Results[1].Reason);
    }

    [Fact]
    public void Ops_that_do_not_know_the_picture_keep_it()
    {
        var (milk, picture) = (Id(), Id());
        var list = new DomainList(
            Id(), 1, [new Item(milk, "Milk", ItemState.Done, null, null, T0, Picture: picture)], [], [picture]);

        var result = ListOps.Apply(
            list,
            [
                Op.Add(Id(), Id(), "milk", 2, Unit.L, "96385074"),
                Op.Rename(Id(), milk, "Oat milk"),
                Op.SetState(Id(), milk, ItemState.Done),
                Op.SetQuantity(Id(), milk),
                Op.SetBarcode(Id(), milk),
            ],
            T1);

        Assert.Equal(5, result.Changes.Count);
        Assert.All(result.Changes, c => Assert.Equal(picture, c.Item.Picture));
    }

    // CM-060: optional barcode.
    [Fact]
    public void SetBarcode_sets_replaces_and_clears_and_is_noop_when_equal()
    {
        var milk = AddItem("Milk", 1, Unit.L);

        var result = Apply(
            Op.SetBarcode(Id(), milk),
            Op.SetBarcode(Id(), milk, "5901234123457"),
            Op.SetBarcode(Id(), milk, "5901234123457"),
            Op.SetBarcode(Id(), milk, "96385074"),
            Op.SetBarcode(Id(), milk));

        Assert.Equal(
            [OpStatus.Noop, OpStatus.Applied, OpStatus.Noop, OpStatus.Applied, OpStatus.Applied],
            result.Results.Select(r => r.Status));
        Assert.Equal(["5901234123457", "96385074", null], result.Changes.Select(c => c.Item.Barcode));
        Assert.All(result.Changes, c => Assert.Equal(ChangeKind.QuantityChanged, c.Kind));
        Assert.All(result.Changes, c => Assert.Equal((1m, (Unit?)Unit.L), (c.Item.Quantity, c.Item.Unit)));
        Assert.Equal(4, result.Version);
    }

    [Fact]
    public void SetBarcode_on_an_unknown_or_removed_item_is_rejected_not_found()
    {
        var milk = AddItem("Milk");
        Apply(Op.Remove(Id(), milk));

        var result = Apply(Op.SetBarcode(Id(), milk, "96385074"), Op.SetBarcode(Id(), Id(), "96385074"));

        Assert.All(result.Results, r => Assert.Equal((OpStatus.Rejected, OpReasons.NotFound), (r.Status, r.Reason)));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void Ops_without_a_barcode_field_keep_the_barcode()
    {
        var milk = Id();
        Apply(Op.Add(Id(), milk, "Milk", barcode: "96385074"));

        Apply(
            Op.Rename(Id(), milk, "Oat milk"),
            Op.SetQuantity(Id(), milk, 2, Unit.L),
            Op.SetQuantity(Id(), milk),
            Op.SetState(Id(), milk, ItemState.Done),
            Op.Add(Id(), Id(), "oat milk"));

        Assert.Equal("96385074", _list.Find(milk)!.Barcode);
    }

    [Fact]
    public void Rule4_add_merge_with_a_barcode_replaces_it_with_one_change_or_none_when_equal()
    {
        var milk = AddItem("Milk", 1, Unit.L);

        var first = Apply(Op.Add(Id(), Id(), "milk", barcode: "96385074"));
        var same = Apply(Op.Add(Id(), Id(), "milk", barcode: "96385074"));
        Apply(Op.SetState(Id(), milk, ItemState.Done));
        var reactivated = Apply(Op.Add(Id(), Id(), "milk", barcode: "5901234123457"));

        var change = Assert.Single(first.Changes);
        Assert.Equal((ChangeKind.QuantityChanged, "96385074", 1m), (change.Kind, change.Item.Barcode, change.Item.Quantity!.Value));
        Assert.Equal(OpStatus.Merged, Assert.Single(same.Results).Status);
        Assert.Empty(same.Changes);
        change = Assert.Single(reactivated.Changes);
        Assert.Equal((ChangeKind.StateChanged, "5901234123457"), (change.Kind, change.Item.Barcode));
    }

    // Rule 10: at most 2,000 live items per list.
    private void FillToLimit()
    {
        for (var batch = 0; batch < ListOps.MaxLiveItems / OpValidator.MaxOpsPerBatch; batch++)
        {
            var ops = Enumerable.Range(0, OpValidator.MaxOpsPerBatch)
                .Select(i => Op.Add(Id(), Id(), $"Item {batch * OpValidator.MaxOpsPerBatch + i}"))
                .ToArray();
            ListOps.Apply(_list, ops, T0);
        }

        Assert.Equal(ListOps.MaxLiveItems, _list.LiveCount);
    }

    [Fact]
    public void Rule10_the_2001st_item_is_rejected_list_full_and_changes_nothing()
    {
        FillToLimit();
        var version = _list.Version;
        var itemId = Id();
        var op = Op.Add(Id(), itemId, "One too many");

        var result = Apply(op);

        Assert.Equal(new OpResult(op.OpId, OpStatus.Rejected, itemId, OpReasons.ListFull), Assert.Single(result.Results));
        Assert.Empty(result.Changes);
        Assert.Equal(version, _list.Version);
        Assert.Equal(ListOps.MaxLiveItems, _list.LiveItems.Count());
        Assert.Null(_list.Find(itemId));
    }

    [Fact]
    public void Rule10_a_full_list_still_merges_an_add_with_an_existing_name()
    {
        FillToLimit();

        var result = Apply(Op.Add(Id(), Id(), "item 7", 2m, Unit.Pcs));

        Assert.Equal(OpStatus.Merged, Assert.Single(result.Results).Status);
        Assert.Equal(ListOps.MaxLiveItems, _list.LiveCount);
    }

    [Fact]
    public void Rule10_removing_an_item_frees_a_place()
    {
        FillToLimit();
        var removed = _list.LiveItems.First().Id;

        var result = Apply(Op.Remove(Id(), removed), Op.Add(Id(), Id(), "Fits now"), Op.Add(Id(), Id(), "Does not fit"));

        Assert.Equal(
            [OpStatus.Applied, OpStatus.Applied, OpStatus.Rejected],
            result.Results.Select(r => r.Status));
        Assert.Equal(OpReasons.ListFull, result.Results[2].Reason);
        Assert.Equal(ListOps.MaxLiveItems, _list.LiveCount);
    }

    [Fact]
    public void Rule10_live_count_of_a_rehydrated_list_leaves_removed_items_out()
    {
        var items = new[]
        {
            new Item(Id(), "A", ItemState.Outstanding, null, null, T0),
            new Item(Id(), "B", ItemState.Done, null, null, T0, Removed: true),
            new Item(Id(), "C", ItemState.Done, null, null, T0),
        };

        Assert.Equal(2, new DomainList(Id(), 3, items, []).LiveCount);
    }
}
