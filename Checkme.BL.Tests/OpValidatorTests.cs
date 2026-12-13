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
