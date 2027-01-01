using Checkme.BL.Domain;

namespace Checkme.BL.Tests;

public sealed class StoreOpValidatorTests
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public void Well_formed_batch_has_no_errors()
    {
        StoreOp[] ops =
        [
            StoreOp.RenameStore(Id(), new string('x', 100)),
            StoreOp.AddSection(Id(), Id(), " " + new string('x', 60) + " "),
            StoreOp.AddSection(Id(), Id(), "Dairy", Id()),
            StoreOp.RenameSection(Id(), Id(), "D"),
            StoreOp.MoveSection(Id(), Id()),
            StoreOp.MoveSection(Id(), Id(), Id()),
            StoreOp.RemoveSection(Id(), Id()),
            StoreOp.Place(Id(), new string('x', 200), Id()),
            StoreOp.Place(Id(), "Milk", Id(), "00000000"),
            StoreOp.Place(Id(), "Milk", Id(), "12345678901234"),
            StoreOp.Unplace(Id(), "Milk"),
            StoreOp.SetMap(Id()),
            StoreOp.SetMap(Id(), new StoreMap(4, 40)),
            StoreOp.SetMap(Id(), new StoreMap(40, 4, new Cell(-1, 99))), // rejected by rule 7, not malformed
            StoreOp.SetBox(Id(), Id()),
            StoreOp.SetBox(Id(), Id(), new Box(-1, 99, 1, 1000)),
            StoreOp.SetAisle(Id(), Id()),
            StoreOp.SetAisle(Id(), Id(), 1),
            StoreOp.SetAisle(Id(), Id(), 99),
        ];

        Assert.Empty(StoreOpValidator.Validate(ops));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Batch_size_outside_1_to_100_is_malformed(int count)
    {
        var ops = Enumerable.Range(0, count).Select(_ => StoreOp.RemoveSection(Id(), Id())).ToArray();

        Assert.Contains(StoreOpValidator.Validate(ops), e => e.StartsWith("ops:"));
    }

    [Fact]
    public void Each_malformed_op_is_reported_once_with_its_index()
    {
        StoreOp[] ops =
        [
            StoreOp.RenameStore(Guid.Empty, "Shop"),
            StoreOp.RenameStore(Id(), "  "),
            StoreOp.RenameStore(Id(), new string('x', 101)),
            StoreOp.AddSection(Id(), Guid.Empty, "Dairy"),
            StoreOp.AddSection(Id(), Id(), new string('x', 61)),
            StoreOp.AddSection(Id(), Id(), "Dairy", Guid.Empty),
            StoreOp.RenameSection(Id(), Id(), ""),
            new(Id(), StoreOpType.MoveSection),
            StoreOp.MoveSection(Id(), Id(), Guid.Empty),
            StoreOp.RemoveSection(Id(), Guid.Empty),
            StoreOp.Place(Id(), new string('x', 201), Id()),
            new(Id(), StoreOpType.Place, Name: "Milk"),
            StoreOp.Place(Id(), "Milk", Id(), "1234567"),
            StoreOp.Place(Id(), "Milk", Id(), "123456789012345"),
            StoreOp.Place(Id(), "Milk", Id(), "١٢٣٤٥٦٧٨"),
            new(Id(), StoreOpType.Unplace),
            StoreOp.SetMap(Id(), new StoreMap(3, 10)),
            StoreOp.SetMap(Id(), new StoreMap(41, 10)),
            StoreOp.SetMap(Id(), new StoreMap(10, 3)),
            StoreOp.SetMap(Id(), new StoreMap(10, 41)),
            new(Id(), StoreOpType.SetBox),
            StoreOp.SetBox(Id(), Id(), new Box(0, 0, 0, 1)),
            StoreOp.SetBox(Id(), Id(), new Box(0, 0, 1, -1)),
            new(Id(), StoreOpType.SetAisle, Aisle: 1),
            StoreOp.SetAisle(Id(), Id(), 0),
            StoreOp.SetAisle(Id(), Id(), -1),
            StoreOp.SetAisle(Id(), Id(), 100),
            new(Id(), (StoreOpType)99),
            null!,
        ];

        var errors = StoreOpValidator.Validate(ops);

        Assert.Equal(Enumerable.Range(0, ops.Length).Select(i => $"ops[{i}]"), errors.Select(e => e[..e.IndexOf(':')]));
    }
}
