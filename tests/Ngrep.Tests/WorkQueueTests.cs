using System.Collections.Concurrent;
using Ngrep.Search;

namespace Ngrep.Tests;

public class WorkQueueTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(16)]
    public void Every_item_is_taken_once(int workers)
    {
        for (var round = 0; round < 50; round++)
        {
            var seen = new ConcurrentBag<int>();
            WorkQueue<int> queue = null!;
            queue = new WorkQueue<int>(workers, worker =>
            {
                while (queue.Take(worker, out var item))
                {
                    seen.Add(item);
                    for (var child = (item * 3) + 1; child <= (item * 3) + 3 && child < 2000; child++)
                    {
                        queue.Push(worker, child);
                    }

                    queue.Finish();
                }
            });
            queue.Push(0, 0);
            queue.Run();
            Assert.Equal(Enumerable.Range(0, 2000), seen.Order());
        }
    }

    [Fact]
    public void A_failure_stops_every_worker_and_is_thrown()
    {
        var taken = 0;
        WorkQueue<int> queue = null!;
        queue = new WorkQueue<int>(4, worker =>
        {
            while (queue.Take(worker, out var item))
            {
                Interlocked.Increment(ref taken);
                if (item == 50)
                {
                    throw new InvalidDataException("item 50");
                }

                // Never ends unless the failure stops it.
                queue.Push(worker, item + 1);
                queue.Push(worker, item + 1);
                queue.Finish();
            }
        });
        queue.Push(0, 0);
        Assert.Equal("item 50", Assert.Throws<InvalidDataException>(queue.Run).Message);
        Assert.True(taken > 50);
    }
}
