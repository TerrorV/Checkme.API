using Checkme.BL.Domain;

namespace Checkme.BL.Tests;

public sealed class OpValidatorTests
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public void Well_formed_batch_has_no_errors()
    {
        Op[] ops =
        [
            Op.Add(Id(), Id(), "Milk", 1.125m, Unit.L),
            Op.Rename(Id(), Id(), new string('x', 200)),
            Op.SetState(Id(), Id(), ItemState.Done),
            Op.SetQuantity(Id(), Id()),
            Op.Remove(Id(), Id()),
            Op.Add(Id(), Id(), "Eggs", barcode: "00000000"),
            Op.SetBarcode(Id(), Id(), "12345678901234"),
            Op.SetBarcode(Id(), Id()),
            Op.SetPicture(Id(), Id(), Id()),
            Op.SetPicture(Id(), Id()),
        ];

        Assert.Empty(OpValidator.Validate(ops));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Batch_size_outside_1_to_100_is_malformed(int count)
    {
        var ops = Enumerable.Range(0, count).Select(_ => Op.Remove(Id(), Id())).ToArray();

        Assert.Contains(OpValidator.Validate(ops), e => e.StartsWith("ops:"));
    }

    public static TheoryData<Op> MalformedOps() => new()
    {
        Op.Add(Guid.Empty, Id(), "Milk"),
        Op.Add(Id(), Guid.Empty, "Milk"),
        new Op(Id(), OpType.Add, Id()),
        Op.Add(Id(), Id(), "  "),
        Op.Rename(Id(), Id(), new string('x', 201)),
        new Op(Id(), OpType.SetState, Id()),
        Op.Add(Id(), Id(), "Milk", 0m),
        Op.Add(Id(), Id(), "Milk", -1m),
        Op.SetQuantity(Id(), Id(), 0.0001m),
        Op.SetQuantity(Id(), Id(), unit: Unit.Kg),
        Op.Add(Id(), Id(), "Milk", 1, (Unit)99),
        new Op(Id(), (OpType)99, Id()),
        Op.Add(Id(), Id(), "Milk", barcode: "1234567"),
        Op.SetBarcode(Id(), Id(), "123456789012345"),
        Op.SetBarcode(Id(), Id(), ""),
        Op.SetBarcode(Id(), Id(), " 12345678"),
        Op.SetBarcode(Id(), Id(), "12345678\n"),
        Op.SetBarcode(Id(), Id(), "1234567a"),
        Op.SetPicture(Id(), Id(), Guid.Empty),
        Op.SetBarcode(Id(), Id(), "\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668"), // digits, but not ASCII
    };

    [Theory]
    [MemberData(nameof(MalformedOps))]
    public void Malformed_op_is_reported_with_its_index(Op op)
    {
        var errors = OpValidator.Validate([Op.Remove(Id(), Id()), op]);

        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.StartsWith("ops[1]:", e));
    }
}
