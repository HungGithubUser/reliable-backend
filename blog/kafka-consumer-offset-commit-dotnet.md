# Kafka consumer offsets in .NET: the default can lose messages, Commit per message is slow, here is the fix

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html
- Summary: By default the offset is stored before your handler runs, so a crash can skip a message. Set EnableAutoOffsetStore=false and call StoreOffset after it.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers) · Code: [OffsetCommitTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetCommitTests.cs)

**In short:** a Confluent.Kafka consumer with the default offset settings can skip a message when the process dies while the handler is running. There is no exception and no log line. The fix is one setting and two calls: set `EnableAutoOffsetStore = false`, call `StoreOffset(result)` after the handler has finished, and `Seek` back when it fails. Four tests against a real broker and a benchmark show it.

| Your consumer | If it is killed during a handler |
|---|---|
| No offset settings, or only `EnableAutoCommit = true` | **Can skip the message**, without an error |
| Only `Commit(result)` after each message | **Can skip the message**: lost in 5 of 5 runs, because auto-commit is still on |
| `EnableAutoCommit = false` and `Commit(result)` | Reads it again (lost in 0 of 5 runs). But each message costs a broker round trip: 1,600–3,500 msg/s on a local broker |
| **The fix:** `EnableAutoOffsetStore = false` and `StoreOffset(result)` | Reads it again, with up to one commit interval of finished messages (5 seconds by default) |

An *offset* is the position of a message in a partition. To *commit* an offset is to tell the broker how far your consumer group has read, so the committed offset is the next message the group will get.

## The short answer

```csharp
var config = new ConsumerConfig
{
    // ...
    AutoOffsetReset = AutoOffsetReset.Earliest,   // group already in use? Read the text below first
    EnableAutoCommit = true,        // commit in the background, every AutoCommitIntervalMs (default 5000)
    EnableAutoOffsetStore = false,  // ...but only offsets you stored yourself
};

try
{
    while (!ct.IsCancellationRequested)
    {
        ConsumeResult<string, string>? result = null;
        try
        {
            result = consumer.Consume(ct);     // inside the try: it throws after a long outage, then rejoins the group
            await HandleAsync(result, ct);     // your processing, e.g. a database transaction
            consumer.StoreOffset(result);      // done: will be committed with the next background commit
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not KafkaException { Error.IsFatal: true })
        {
            log.LogError(ex, "Failed at {Position}", result?.TopicPartitionOffset);
            // result is null if Consume threw. With a typed deserializer (JSON, Avro), a message
            // it cannot read is then skipped: see "Why Consume is inside the try".
            try { if (result is not null) consumer.Seek(result.TopicPartitionOffset); }  // read it again, never step over it
            catch (KafkaException) { }         // the partition was taken away: its next owner reads the message again
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }
}
catch (OperationCanceledException) when (ct.IsCancellationRequested)
{
    // shutdown: Consume(ct) throws when the token is cancelled
}
finally
{
    consumer.Close();                       // commits what was stored, then leaves the group
}
```

That is what [OrderEventsConsumer.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs) in reliable-orders does. In a `BackgroundService` on .NET 8 or 9, make `await Task.Yield();` the first line of `ExecuteAsync`. Without it, `Consume` [holds up the start of the host](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#blocking-before-the-first-await-no-longer-blocks) while the topic is empty: in my test the web server did not start. .NET 10 does not have this problem. [Confluent's .NET documentation](https://docs.confluent.io/kafka-clients/dotnet/current/overview.html) shows the same two settings for at-least-once delivery, but its example loop has no error handling. If you add a `catch` that only logs, [a failed message is skipped](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html#the-trap-a-success-after-a-failure-commits-past). Do not leave out `AutoOffsetReset.Earliest`: by default, a partition without a committed offset [starts at its end](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html). A new group then skips old messages, and a crash before the first commit skips the message being handled, also with `StoreOffset` (3 of 3 runs of a separate check, with `Dispose` in place of the crash). For a group that already runs, [check its offsets first](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first): a partition without a committed offset is then read from the start. The rest of this article shows why each line is there.

## The default commits a message before your handler has finished

With no offset settings, the client runs with `EnableAutoCommit = true` and `EnableAutoOffsetStore = true`. "Store" is the important word. librdkafka, the C library inside Confluent.Kafka, keeps one stored offset per partition. A background task commits whatever is stored every `AutoCommitIntervalMs`. With automatic offset store, the offset is stored the moment `Consume` hands you the message, before your handler has run.

The first test consumes offsets 0 to 4. Then it consumes offset 5 and does not finish it, as if the handler were still waiting on the database. The test sets the commit interval to 100 ms. After one second, the committed offset is **6**.

If the process dies at that point, the next consumer starts at 6 and offset 5 is never processed.

The window is small: with a loop that handles one message at a time, it is one message per consumer at the moment of the crash. If your handlers run in the background, it is every message that has not finished. The window is there on every deploy that kills a pod mid-message, and a test suite that does not look for it will not find it.

## Commit after every message is correct, but slow

The usual fix is `EnableAutoCommit = false` and a `consumer.Commit(result)` after each message. That is correct: nothing is committed until you say so. In a separate test I killed a consumer 12 seconds into a slow handler. With these two changes the next consumer read the message again, in 5 of 5 runs. With only the `Commit(result)`, it was lost in 5 of 5. But `Commit` is synchronous. It waits for the broker to acknowledge the commit, once per message.

| 5,000 messages, no-op handler, broker on the same machine | Time | Throughput |
|---|---|---|
| `Commit(result)` after every message | 1.4–3.0 s | 1,600–3,500 msg/s |
| `StoreOffset(result)` + background commit | 0.01–0.03 s | limited only by `Consume` |

That is 0.3 to 0.6 ms per commit on one broker less than a millisecond away: six runs on GitHub's machines with 4 virtual processors, each setting twice per run (`ORDERS_BENCH=1` runs the benchmark). In a cluster, each commit also waits for the replicas.

With a real handler doing a database transaction, the commit is a smaller share of the time. But across availability zones a commit often takes a few milliseconds, and you pay that for every message.

## The fix: store the offset after processing, commit in the background

Keep `EnableAutoCommit = true`, set `EnableAutoOffsetStore = false`, and call `StoreOffset(result)` when the message is done. `StoreOffset` is a local operation with no network call. The client commits the stored offsets in three situations: every 5 seconds by default, when partitions are revoked in a rebalance (the group moving partitions between consumers), and on `Close()`. There is one exception: when a new instance joined while the last handler was running, as in a rolling deploy, `Close()` did not commit the last offset. [Call `Commit()` just before it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do), in its own `try`/`catch`, because it throws when there is nothing to commit. If the broker is frozen, the stop waits until it answers again, with or without that `Commit()`; the host stops waiting after its `ShutdownTimeout` (30 seconds by default). The loop above leaves this out: in that one case, the last message runs again.

The second test runs the same scenario as the first: offsets 0 to 4 handled and stored, offset 5 consumed and unfinished. This time the committed offset stays at **5**, and a restart reads offset 5 again.

### The cost: a crash replays up to one commit interval

After a crash, everything handled since the last background commit is delivered again. That is at-least-once delivery: no message is skipped, some arrive twice. Your handler must be idempotent anyway (running it twice has the same effect as running it once), because redelivery also happens after rebalances and timeouts. How to do that: [Idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Lower `AutoCommitIntervalMs` if a smaller replay window matters to you. It still commits per interval, not per message.

## The trap: a success after a failure commits past the failed message

Manual offset store has one sharp edge, and `Commit(result)` after each message has the same one. Suppose offset 5 fails: the handler throws, you log it and carry on. The next `Consume` returns offset 6, it succeeds, and you store it. The stored offset is now 7, and the next background commit moves the group past offset 5 for good.

Some people expect Kafka to send offset 5 again, because it was never stored ([Stack Overflow](https://stackoverflow.com/questions/60588283/consume-the-same-message-again-if-processing-of-the-message-fails), [GitHub](https://github.com/confluentinc/confluent-kafka-dotnet/issues/1635)). It does not. A running consumer keeps its own position and moves on. The committed offset is only used when a consumer starts on the partition.

The third test skips offset 5 this way and finds the committed offset at **7**. Offset 5 was never processed and will never be delivered again. Storing an offset means "everything before this is done", not "this one message is done".

The fix is a `Seek` back to the failed message before the next `Consume`. The fourth test checks it: after the seek, `Consume` returns offset 5 again and the committed offset stays at 5.

Combine the seek with a delay or a retry limit. A message that fails for its own reasons should go to a dead-letter store (a place for messages you gave up on), so it cannot block the partition forever. That part is in [Retries and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## Why `Consume` is inside the `try`

`Consume` reports the consumer's own errors as a `ConsumeException`. Outside the inner `try`, that would end the loop, and in a `BackgroundService` [the whole host then stops](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html) by default.

A long outage is enough. If the handler keeps retrying while the database is down and nothing calls `Consume` for `max.poll.interval.ms` (5 minutes by default), the consumer is removed from the group, and the next `Consume` throws. I checked this separately on reliable-orders, with the limit lowered to 10 seconds and PostgreSQL paused for 40 seconds. With `Consume` outside the `try` the host stopped. With the loop above the service stayed up: the call threw once, the consumer joined the group again, and the message was applied.

Two exceptions to that `catch`. A fatal client error, such as a fenced `group.instance.id`, never goes away by itself, so the filter lets it end the loop and the host can restart. And with a typed deserializer, a message that cannot be read also arrives as a `ConsumeException`: this loop logs it and goes on, so that message is dropped. Send its raw bytes to a dead-letter topic first, as in [the poison message post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html). If the deserializer needs Schema Registry, an outage there can drop good messages the same way (from the source, not tested).

The `Seek` has its own `catch` because it throws a `KafkaException` when the client is no longer fetching that partition (`rd_kafka_toppar_seek` in librdkafka 2.16.0). I did not see that happen in the check. If the partition is gone, its next owner starts from the committed offset and reads the message again.

## Limit: this assumes one message at a time per partition

If you process messages of one partition in parallel, offset 9 can finish before offset 8, and storing 9 commits past 8 while it is still running. You have to commit the lowest offset that is still in flight, not the one that just finished. That needs its own bookkeeping: [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html), with a test that hangs offset 10 and checks the committed offset never passes it.

## Checklist

- [ ]  `EnableAutoOffsetStore` is `false` in every consumer that does real work, or `EnableAutoCommit` is `false` and offsets are committed explicitly after processing.
- [ ]  No `Commit` per message on a hot path, unless you measured that you can afford it.
- [ ]  A failed message is never followed by a stored offset past it: `Seek` back, retry, or dead-letter.
- [ ]  The consumer calls `Close()` on shutdown, so stored offsets are committed and the group rebalances at once.
- [ ]  Handlers are idempotent: a crash replays up to one commit interval.
- [ ]  A temporary exception from `Consume` or `Seek` does not end the loop or stop the host. A fatal client error does end the loop.
- [ ]  With parallel processing, the committed offset is the lowest one still in flight.

## Related cases, each tested

- Interactive: enter the steps of your own handler in the [crash map](https://hunggithubuser.github.io/reliable-backend/blog/crash-map.html) and see what a crash after each one does, with the default offset settings or with `StoreOffset`. The map is calculated from tested rules; not every combination was run.
- The consumer in context, with the outbox that feeds it and the idempotent projector behind it: [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).
- A handler that takes longer than `max.poll.interval.ms` makes its commit fail and gets the message processed twice: [a slow Kafka handler in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).
- If any producer of your topics is transactional, one unfinished transaction can stop your consumers: [Kafka transactions and read_committed in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html).
- Measured: [what Commit does when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-commit-frozen-broker-unknown-member-dotnet.html) (it blocked for the whole outage, and UnknownMemberId did not say whether the offset was saved).
- What happens to the in-flight offset when the pod is stopped: [SIGTERM, SIGKILL and Close(), measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).
- A message that cannot be deserialized never reaches your handler: [a Kafka poison message in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html) (dropped with lag 0, skipped by a crash that still closes the consumer, or 60 messages stuck behind it).

Correction, 23 December 2026: the loop in the short answer had `consumer.Close()` after the `while`, without a `try`/`finally`. On shutdown `Consume(ct)` throws, so `Close()` was skipped and the last stored offsets were not committed. The loop also had `Consume` outside the inner `try`, so an exception from `Consume` ended it. The code now matches the one in reliable-orders. The second paragraph said that `Commit(result)` after every message loses nothing; that is true only with `EnableAutoCommit = false`.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
