# Per-key parallel Kafka consumers in .NET: over 20x throughput without breaking order or losing offsets

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16 against Confluent Platform 7.7.1
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html
- Summary: Running different keys in parallel was over 20 times faster on one partition with a 5 ms handler. Each key stays in order. When to commit which offset.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 · Code: [KeyedParallelConsumer.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/KeyedParallelConsumer.cs)

Your Kafka handler spends 5 ms on a database write, so one partition tops out around 200 messages a second, no matter how many different orders, customers or devices share it. Can you go faster without adding partitions, and without losing order or messages?

**Yes: run different keys at the same time, and keep each key in order.** On one partition that was 21 to 22 times faster in six runs:

| Messages in flight | Time | Every key in order? | Same key twice at once? |
|---|---|---|---|
| 1 (a normal consumer) | 5.3–5.5 s | yes | never |
| 64 | 0.25 s | yes | never |

The hard part is not the concurrency. Two rules keep it safe:

- **[Commit the lowest offset still in flight](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#offsets)**, never the offset of the message that just finished. Otherwise a crash loses messages without an error.
- **[On a rebalance, wait for the running messages](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#rebalance)** and commit before you give the partitions away.

The numbers in this table are from GitHub's machines (4 virtual processors), for 1,000 messages over 100 keys, all in **one** partition, with a handler that takes 5 ms (`Task.Delay(5)` standing in for a database call). The consumer is about 200 lines of C# without comments. [KeyedParallelConsumerTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KeyedParallelConsumerTests.cs) tests both rules on a real broker, in the repo's normal test suite with Kafka in Testcontainers.

Do you need this?

| Your situation | Use |
|---|---|
| You can add partitions, and consumers to match | The normal loop. Add partitions with care: [keys move to other partitions](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html) |
| The handler mostly waits (database, HTTP), and each key must stay in order | Per-key parallelism: [a library](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#libraries), or the class in this post |
| Most messages have the same key | Not this: one key still runs one message at a time. Make the handler faster |
| Order does not matter at all | Kafka's share groups are made for this, but [Confluent's documentation](https://docs.confluent.io/platform/current/clients/share-consumers.html) (December 2026) says that only the Java clients have them. In .NET, the offset rule below still applies |

## Same key in order: chain the tasks

The ordering rule fits in a dictionary from key to the last task scheduled for that key. A new message waits for that task before it runs, and becomes the new tail:

```csharp
// Dispatch, inside lock (_gate). state belongs to the partition. No state: the partition is gone, so free the slot and return.
state.InFlight.Add(offset);           // before the task starts: the offset rule below depends on it
state.Next = offset + 1;

var previous = _tails.GetValueOrDefault(key, Task.CompletedTask);
var task = Task.Run(() => RunAfterAsync(previous, result, state, offset, ct));
_tails[key] = task;
state.Tasks.Add(task);                // a rebalance waits for these

async Task RunAfterAsync(Task previous, ConsumeResult<string, string> result, ...)
{
    await previous;                       // the same key's earlier message finishes first
    if (_failure is not null || state.Released || ct.IsCancellationRequested) return; // failed, no longer ours, or stopping
    await handle(result, ct);             // in the class: a catch sets _failure, a finally frees the slot
    lock (_gate) state.InFlight.Remove(offset);
}
```

`Task.Run` makes sure the handler never starts on the thread that holds the lock. A continuation (not shown) removes the key from the dictionary once its tail completes, so the dictionary holds only keys with work in progress.

Different keys have different tails, so they run in parallel. A `SemaphoreSlim` caps the number of messages in flight. That is also the backpressure: when no slot is free, the loop takes no new message. A message that waits for an earlier one of its key holds a slot too, so one hot key can fill all slots and stall the other keys.

### All slots busy: pause, but keep calling Consume

When all slots have been busy for about 5 seconds, the loop pauses its partitions and calls `Consume` again:

```csharp
if (!_slots.Wait(TimeSpan.FromMilliseconds(100), ct))
{
    slotsFull.Start();                               // a Stopwatch: how long has no slot been free?
    if (slotsFull.Elapsed >= _pauseAfter)            // 5 s, or half of max.poll.interval.ms if that is less
    {
        consumer.Pause(consumer.Assignment);         // each time: a rebalance may have added a partition
        paused = true;
        if (Poll(consumer, TimeSpan.Zero) is { IsPartitionEOF: false } early)   // Consume, but it logs errors that pass, such as a missing topic
        {
            _slots.Wait(ct);                         // very rare: from a partition added in this very call
            Dispatch(early, ct);
        }
    }
    StoreIfDue(consumer, ref lastStore);             // every second, see the next section
    continue;
}
slotsFull.Reset();
if (paused) { consumer.Resume(consumer.Assignment); paused = false; }
// a slot is taken now: Consume and dispatch, or release the slot if nothing came
```

This is only part of the loop. `Dispatch` is the task code above, and `StoreIfDue` runs the offset code below for every partition. Not shown: the loop stops when `_failure` is set, and the [shutdown](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#rolling-deploy) is further down. To use it, start from [the whole class](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/KeyedParallelConsumer.cs), not from the snippets.

With the pause, the consumer still notices a rebalance or lost partitions, within about 5 seconds, and a handler may take longer than `max.poll.interval.ms` (5 minutes by default). The price: a handler that hangs forever keeps its partition, so give handlers a timeout.

Two things to know about a pause:

- **Do not pause too soon.** A pause drops what the client has fetched ahead. Pausing after 100 ms made a backlog with a 200 ms handler five times slower. If your handlers often take longer than 5 seconds, lower `QueuedMaxMessagesKbytes`, so that less is fetched twice.
- **A pause survives a rebalance.** A partition that is paused when it is taken away stays paused when it comes back. So call `Resume` in the revoked and lost handlers, as [below](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#rebalance). In the assigned handler it throws for a partition the client has never had.

## Offsets: commit the lowest message still running

This is where most hand-rolled parallel consumers lose messages. Messages finish out of order, so "commit the offset of the message that just finished" is wrong. If message 10 is slow and 11 finishes first, committing 12 tells Kafka that 10 is done. If the process dies now, 10 is never processed. Nobody gets an error.

The rule that is always safe: per partition, commit **the lowest offset still in flight**, or the offset after the last dispatched message if nothing is in flight.

![Message 10 is still running while 11 to 99 are done. Committing 10 is safe. Committing 100 would lose message 10 after a crash.](https://hunggithubuser.github.io/reliable-backend/blog/img/kafka-parallel-lowest-offset.svg)

The situation in [the test below](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#the-test).

```csharp
var position = s.InFlight.Count > 0 ? s.InFlight.Min : s.Next;   // SortedSet<long>
if (position > s.Stored)
{
    try
    {
        consumer.StoreOffset(new TopicPartitionOffset(tp, position));   // local; the client commits it in the background
        s.Stored = position;
    }
    catch (KafkaException ex) when (!ex.Error.IsFatal) { }   // no longer ours: the revoked or lost handler runs in a moment
}
```

Set `EnableAutoOffsetStore = false` with this and leave `EnableAutoCommit` on, as the class does. The default for the first is true, and then the client also commits every message `Consume` returned, finished or not. An earlier version called `Commit` here. While the broker was frozen, that call blocked the only thread that can notice lost partitions, and queued messages kept starting.

### The test: message 10 hangs, and the committed offset stays at 10

The test makes message 10 hang while 11 to 99 complete, waits for a periodic commit, and stops the consumer. The committed offset is **10**. A new instance in the same group then receives 10 to 99: 10 is finally processed, and 11 to 99 arrive a second time.

That is the trade: never loss, sometimes duplicates. A normal consumer makes the same trade after a crash, just with a smaller window. So the handler must be idempotent: the [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) pattern makes the duplicates harmless.

### One slow message holds back its whole partition

Watch the gap between the newest offset and the committed one (consumer lag) and the age of the oldest in-flight message. A message stuck for minutes means a large replay after the next restart.

## Rebalances: finish the work before handing over

When a second instance joins the group, Kafka takes partitions away from the first one and gives them to the second. The first instance may still be running messages from those partitions. If the second instance starts at the last committed offset straight away, the same key can run on both instances at once, or a key's later message can finish before its earlier one.

Confluent.Kafka lets you run code at that moment. The revoke handler is called before the partitions move, so the consumer waits for their in-flight messages (with a timeout), stores the offsets of what finished, and only then returns. The client commits them before the partitions move:

```csharp
.SetPartitionsRevokedHandler((c, parts) => DrainAndRelease(c, parts.Select(p => p.TopicPartition).ToList(), store: true))
.SetPartitionsLostHandler((c, parts) => DrainAndRelease(c, parts.Select(p => p.TopicPartition).ToList(), store: false))

void DrainAndRelease(IConsumer<string, string> c, List<TopicPartition> parts, bool store)
{
    var tasks = TasksOf(parts);
    if (store)
    {
        Task.WaitAll(tasks, TimeLeft()); // _drainTimeout, or what is left of it during a stop
        Store(c, parts);                 // our lowest offsets in flight, not the positions Kafka passes in
    }
    Forget(parts);                       // also marks them released: queued messages do not start
    c.Resume(parts);                     // the client remembers a pause, also after the partition is gone
}
```

"Lost" is different from "revoked": this instance is already out of the group, because it missed its session timeout or did not call `Consume` within `max.poll.interval.ms`. Another instance may own the partitions by now. Committing then would be wrong, so lost partitions are dropped without a commit and their messages are redelivered.

### The test: a second instance joins in the middle of the work

In six runs, no key ever ran on both instances at once, every key's messages were seen in order, and nothing was lost. Because A drained before handing over, nothing even had to be redelivered. B handled between 212 and 716 of the messages.

The test uses three partitions and 1,500 messages over 150 keys, with a slower handler (20 ms, at most 4 in flight) so the work lasts several seconds. Instance A starts on the first 900 messages. After it has handled 300, instance B joins the group. The last 600 messages are produced only once B owns partitions, so the test cannot pass without a real handover. Every handler checks a shared dictionary to see whether the same key is already running anywhere.

### In a rolling deploy, keep calling Consume while you stop

In a rolling deploy, a new instance often joins while the old one finishes its last messages. My first version waited for its tasks at shutdown without calling `Consume`. The rebalance then had to wait too, `Close()` left the group before the last offsets were committed, and the broker refused them. In my test, 32 to 56 of 180 messages ran a second time. Nothing was lost, and every key stayed in order.

Now the class pauses its partitions and keeps calling `Consume` until the running messages are done (`pending` holds the tasks of all its partitions):

```csharp
_stopping.Start();                                       // a Stopwatch
while (_stopping.Elapsed < _drainTimeout && pending.Any(t => !t.IsCompleted))
{
    try
    {
        consumer.Pause(consumer.Assignment);
        consumer.Consume(TimeSpan.FromMilliseconds(100)); // a message returned here is not started and not stored: the next owner gets it
        StoreIfDue(consumer, ref lastStore);
    }
    catch (Exception) { WaitQuietly(pending, TimeSpan.FromMilliseconds(100)); }   // Close must still run
}
consumer.Close();
```

The revoked handler now runs inside `Consume`, while this instance is still in the group, so its offsets are committed. In 6 stops where the new instance joined half a second after the stop signal, 6 to 12 of 180 messages ran twice, about as many as when nobody joined (10 and 11). In 4 stops where it joined 1 to 3 seconds before the signal, it was 0 to 11. Those are finished messages behind a queued one that did not start.

A small gap stays: a rebalance that starts between the last `Consume` and `Close()`. I did not hit it.

**Do not replace this loop with a `Commit()` before `Close()`.** That also brings the duplicates down, but with a revoked handler `Close()` can then hang. The class itself never hung in my tests, but a variant did: with a `SetLogHandler` and without its `SetOffsetsCommittedHandler`. When an instance joined during the stop, `Close()` did not return within about 50 seconds in 6 of 6 stops with `Commit()` first, in 4 of 6 without it, and in 0 of 6 with the loop above.

For a simple loop without a revoked handler, `Commit()` before `Close()` is the right fix: see [Kafka consumer shutdown in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do).

## What it does not do

- **Retries are the handler's job.** An exception that escapes the handler stops the consumer, leaves that message uncommitted, and runs no later message of the same key. At shutdown, no queued message starts, so finished messages behind it in the partition run again after the restart. Put retries, backoff and dead-lettering inside the handler, as in [Retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), including parking later messages of a key whose earlier message was dead-lettered.
- **The drain timeout is a promise you choose.** If the running work takes longer, the partition moves anyway. Queued messages no longer start then, but a handler that is already running goes on, so for that long the same key can run on two instances. Lost partitions have the same problem, without any wait. Keep the timeout below `max.poll.interval.ms`, a few seconds below the host's `ShutdownTimeout` and the Kubernetes grace period (all three are 30 s by default, so change one), and long enough for the longest queue of one key, not only for your slowest normal handler.
- **Hot keys stay serial.** One key with most of the traffic still runs one message at a time; parallelism comes from many keys. The class treats all messages without a key as one key.
- **It is a building block.** In reliable-orders the read-model projector is fast enough serially, so the API does not use it.

### For production, look at a library first

Checked on 24 December 2026. I tested only KafkaFlow.

- **.NET:** [KafkaFlow's documentation](https://farfetch.github.io/kafkaflow/docs/guides/consumers) says that by default all messages with the same key go to the same worker, and in [its source](https://github.com/Farfetch/kafkaflow/blob/4.2.0/src/KafkaFlow/Consumers/PartitionOffsets.cs) (4.2.0, March 2026) an offset waits until all earlier ones are done. Unlike the class here, by default it also counts [a message whose handler throws](https://github.com/Farfetch/kafkaflow/blob/4.2.0/src/KafkaFlow/Consumers/ConsumerWorker.cs) as done, so handle failures inside the handler.

  In my test, killing the process 12 times lost nothing, in 5 of 5 runs. A rebalance did lose messages, with `CooperativeSticky`, 10 workers, a buffer of 100 and handlers of 500 ms: when a second consumer joined, 185 to 220 of 2,000 messages were never handled, in 10 of 10 runs. The [tests on GitHub](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaFlowConsumer.Tests) send 100 more afterwards and lost 200 to 220 of 2,100.

  The full buffers needed more than the 30 seconds that KafkaFlow waits by default. With a buffer of 10, or a timeout of 120 seconds, nothing was lost. So keep the buffer size times your slowest handler time well below `WithWorkerStopTimeout`.

- **Java:** Confluent's [parallel-consumer](https://github.com/confluentinc/parallel-consumer) takes the same key-ordered approach, but its README says that it is no longer maintained and points to [an active fork](https://github.com/astubbs/parallel-consumer) by one of its original creators.

## Checklist

- [ ]  Messages of the same key never run concurrently, and run in partition order.
- [ ]  The committed offset is the lowest offset still in flight, never the latest one finished.
- [ ]  On revoke, in-flight messages are drained and their offsets stored before returning; on lost, nothing is committed.
- [ ]  Handlers are idempotent, because a crash replays everything after the oldest unfinished message, and a normal stop can repeat messages too.
- [ ]  At shutdown, the consumer keeps calling `Consume`, with its partitions paused, until the running messages are done.
- [ ]  There is an alert on the age of the oldest in-flight message, not only on consumer lag.

## Related cases

- For a consumer that handles one message at a time, the same rules come down to two settings and a `Seek`: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), with tests for what each setting commits.
- What the revoked handler is given, and why switching to CooperativeSticky needs a stop-and-start in .NET: [Kafka cooperative-sticky rebalancing in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html).
- All Kafka articles on this site, grouped by where the problem happens: [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Correction, 24 December 2026: the first version did not call `Consume` while all slots were busy, so slow handlers could cost it its partitions. It also called `Commit`, which can block while the broker does not answer. In both cases, queued messages of lost partitions could still start. And it did not call `Consume` during a stop, so a rolling deploy repeated more messages than needed. The class and the snippets are fixed.

Correction, 25 December 2026: the title said 25x, measured on my own machine. Six runs on GitHub's machines gave 21 to 22 times.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
