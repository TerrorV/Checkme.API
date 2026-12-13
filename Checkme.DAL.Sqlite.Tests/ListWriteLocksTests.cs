namespace Checkme.DAL.Sqlite.Tests;

public sealed class ListWriteLocksTests
{
    [Fact]
    public async Task Second_writer_to_a_list_waits_until_the_first_releases()
    {
        var locks = new ListWriteLocks();
        var listId = Guid.NewGuid();

        var first = await locks.AcquireAsync(listId, CancellationToken.None);
        var second = locks.AcquireAsync(listId, CancellationToken.None);
        var otherList = await locks.AcquireAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.False(second.IsCompleted);
        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        otherList.Dispose();
        Assert.Equal(0, locks.ActiveCount);
    }

    [Fact]
    public async Task Cancelled_wait_leaves_no_entry_behind()
    {
        var locks = new ListWriteLocks();
        var listId = Guid.NewGuid();
        var held = await locks.AcquireAsync(listId, CancellationToken.None);
        using var cts = new CancellationTokenSource();

        var waiting = locks.AcquireAsync(listId, cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        held.Dispose();
        Assert.Equal(0, locks.ActiveCount);
    }
}
