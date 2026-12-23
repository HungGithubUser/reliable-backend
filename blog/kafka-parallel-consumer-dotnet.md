# Per-key parallel Kafka consumers in .NET: 25x throughput without breaking order or losing offsets

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-23
- Tested: Tested with Confluent.Kafka 2.16 against Confluent Platform 7.7.1
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html
- Summary: A Kafka consumer handles one message per partition at a time. How to run different keys in parallel in .NET with Confluent.Kafka while each key stays in order, commit only offsets that are safe, and drain in-flight work on rebalance, with tests on a real broker.

Duong Quang Hung · 16 December 2026 · Tested with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 · Code: [KeyedParallelConsumer.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/KeyedParallelConsumer.cs)

Your Kafka handler spends 5 ms on a database write, so one partition tops out around 200 messages a second, no matter how many different orders, customers or devices share it. Can you go faster without adding partitions, and without losing order or messages?

**Yes: run different keys at the same time, and keep each key in order.** On one partition that was about 25 times faster in my test:

| Messages in flight | Time | Every key in order? | Same key twice at once? |
|---|---|---|---|
| 1 (a normal consumer) | 7.8 s | yes | never |
| 64 | 0.31 s | yes | never |

The hard part is not the concurrency. Two rules keep it safe:

- **[Commit the lowest offset still in flight](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#offsets)**, never the offset of the message that just finished. Otherwise a crash loses messages without an error.
- **[On a rebalance, wait for the running messages](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#rebalance)** and commit before you give the partitions away.

The numbers are for 1,000 messages over 100 keys, all in **one** partition, with a handler that takes 5 ms (`Task.Delay(5)` standing in for a database call). The consumer is about 200 lines of C#. [KeyedParallelConsumerTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KeyedParallelConsumerTests.cs) tests both rules on a real broker, in the repo's normal test suite with Kafka in Testcontainers.

The usual advice, "add partitions", works too. But it is a broker-side change with its own costs, and it only helps once you have consumers to match. Ordering in Kafka is per key in practice anyway, because the key decides the partition.

## Same key in order: chain the tasks

The ordering rule fits in a dictionary from key to the last task scheduled for that key. A new message waits for that task before it runs, and becomes the new tail:

```csharp
var previous = _tails.GetValueOrDefault(key, Task.CompletedTask);
var task = Task.Run(() => RunAfterAsync(previous, result, state, offset, ct));
_tails[key] = task;

async Task RunAfterAsync(Task previous, ConsumeResult<string, string> result, ...)
{
    await previous;                       // the same key's earlier message finishes first
    if (_failure is not null || state.Released || ct.IsCancellationRequested) return; // failed, no longer ours, or stopping
    await handle(result, ct);             // in the class: a catch sets _failure, a finally frees the slot
    lock (_gate) state.InFlight.Remove(offset);
}
```

Different keys have different tails, so they run in parallel. A `SemaphoreSlim` caps the number of messages in flight. That is also the backpressure: when all slots are busy, the loop stops fetching. A message that waits for an earlier one of its key holds a slot too, so one hot key can fill all slots and stall the other keys. While all slots are full the loop does not call `Consume`, and `max.poll.interval.ms` (5 minutes by default) keeps counting.

Two small details matter:

- `Task.Run` makes sure the handler never starts on the thread that holds the lock.
- A continuation removes the key from the dictionary once its tail completes, so the dictionary holds only keys with work in progress.

## Offsets: commit the lowest message still running

This is where most hand-rolled parallel consumers lose messages. Messages finish out of order, so "commit the offset of the message that just finished" is wrong. If message 10 is slow and 11 finishes first, committing 12 tells Kafka that 10 is done. If the process dies now, 10 is never processed. Nobody gets an error.

The rule that is always safe: per partition, commit **the lowest offset still in flight**, or the offset after the last dispatched message if nothing is in flight.

```csharp
var position = s.InFlight.Count > 0 ? s.InFlight.Min : s.Next;   // SortedSet<long>
if (position > s.Committed) offsets.Add(new TopicPartitionOffset(tp, position));
...
try { consumer.Commit(offsets); }        // every second, on the polling thread
catch (KafkaException) { }               // not fatal: try again at the next tick
```

Set `EnableAutoCommit = false` with this, as the class does. Its default is true, and then the client also commits every message `Consume` returned, finished or not.

### The test: message 10 hangs, and the committed offset stays at 10

The test makes message 10 hang while 11 to 99 complete, waits for a periodic commit, and stops the consumer. The committed offset is **10**. A new instance in the same group then receives 10 to 99: 10 is finally processed, and 11 to 99 arrive a second time.

That is the trade: never loss, sometimes duplicates. A normal consumer makes the same trade after a crash, just with a smaller window. So the handler must be idempotent: the [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) pattern makes the duplicates harmless.

### One slow message holds back its whole partition

Watch the gap between the newest offset and the committed one (consumer lag) and the age of the oldest in-flight message. A message stuck for minutes means a large replay after the next restart.

## Rebalances: finish the work before handing over

When a second instance joins the group, Kafka takes partitions away from the first one and gives them to the second. The first instance may still be running messages from those partitions. If the second instance starts at the last committed offset straight away, the same key can run on both instances at once, or a key's later message can finish before its earlier one.

Confluent.Kafka lets you run code at that moment. The revoke handler is called before the partitions move, so the consumer waits for their in-flight messages (with a timeout), commits what finished, and only then returns:

```csharp
.SetPartitionsRevokedHandler((c, parts) => DrainAndRelease(c, parts.Select(p => p.TopicPartition).ToList(), commit: true))
.SetPartitionsLostHandler((c, parts) => DrainAndRelease(c, parts.Select(p => p.TopicPartition).ToList(), commit: false))

void DrainAndRelease(IConsumer<string, string> c, List<TopicPartition> parts, bool commit)
{
    var tasks = TasksOf(parts);
    if (commit)
    {
        Task.WaitAll(tasks, _drainTimeout);
        try { Commit(c, parts); }        // our lowest offsets in flight, not the positions Kafka passes in
        catch (KafkaException) { }       // the group moved on; the next owner reads them again
    }
    Forget(parts);                       // also marks them released: queued messages do not start
}
```

"Lost" is different from "revoked": this instance is already out of the group, because it missed its session timeout or did not call `Consume` within `max.poll.interval.ms`. Another instance may own the partitions by now. Committing then would be wrong, so lost partitions are dropped without a commit and their messages are redelivered.

### The test: a second instance joins in the middle of the work

Over three runs, no key ever ran on both instances at once, every key's messages were seen in order, and nothing was lost. Because A drained before handing over, nothing even had to be redelivered. B handled between 212 and 764 of the messages.

The test uses three partitions and 1,500 messages over 150 keys, with a slower handler (20 ms, at most 4 in flight) so the work lasts several seconds. Instance A starts on the first 900 messages. After it has handled 300, instance B joins the group. The last 600 messages are produced only once B owns partitions, so the test cannot pass without a real handover. (My first version did not wait for that, and on the slower GitHub runner A finished everything before B had joined.) Every handler checks a shared dictionary to see whether the same key is already running anywhere.

## What it does not do

- **Retries are the handler's job.** An exception that escapes the handler stops the consumer, leaves that message uncommitted, and runs no later message of the same key. At shutdown, no queued message starts. Put retries, backoff and dead-lettering inside the handler, as in [Retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), including parking later messages of a key whose earlier message was dead-lettered.
- **The drain timeout is a promise you choose.** If the running work takes longer, the partition moves anyway. Queued messages no longer start then, but a handler that is already running goes on, so for that long the same key can run on two instances. Lost partitions have the same problem, without any wait. Keep the timeout below `max.poll.interval.ms`, and long enough for the longest queue of one key, not only for your slowest normal handler.
- **Hot keys stay serial.** One key with most of the traffic still runs one message at a time; parallelism comes from many keys.
- **It is a building block.** In reliable-orders the read-model projector is fast enough serially, so the API does not use it. For a production system, look at what your framework offers first, and at Confluent's [parallel-consumer](https://github.com/confluentinc/parallel-consumer) for Java, which takes the same key-ordered approach much further.

## Checklist

- [ ]  Messages of the same key never run concurrently, and run in partition order.
- [ ]  The committed offset is the lowest offset still in flight, never the latest one finished.
- [ ]  On revoke, in-flight messages are drained and committed before returning; on lost, nothing is committed.
- [ ]  Handlers are idempotent, because a crash replays everything after the oldest unfinished message.
- [ ]  There is an alert on the age of the oldest in-flight message, not only on consumer lag.

## Related cases

- For a consumer that handles one message at a time, the same rules come down to two settings and a `Seek`: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), with tests for what each setting commits.
- What the revoked handler is given, and why switching to CooperativeSticky needs a stop-and-start in .NET: [Kafka cooperative-sticky rebalancing in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html).
- All Kafka articles on this site, grouped by where the problem happens: [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
