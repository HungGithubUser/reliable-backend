# Kafka poison message in .NET, tested: catch-and-continue drops it, a crash skips it or blocks the partition, a dead-letter topic keeps it

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-31
- Tested: Measured with KafkaPoisonMessage.Tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html
- Summary: One undeserializable Kafka message in a .NET consumer, tested: dropped with lag 0, skipped by a crash, or 60 messages stuck. Plus the dead-letter fix.

Duong Quang Hung · 31 December 2026 · Measured with [KafkaPoisonMessage.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaPoisonMessage.Tests)

One message on a Kafka topic cannot be deserialized: truncated JSON, a wrong schema, a producer bug. A typed `IConsumer<string, Order>` from Confluent.Kafka does not return it. `Consume` throws a `ConsumeException` with `ErrorCode.Local_ValueDeserialization`. What happens to that message, to the messages behind it and to the committed offset depends on the loop around `Consume`, so I ran the loops people usually write against a real broker and counted.

With 100 messages and the bad one at offset 40: catch-and-continue handled 99 and committed offset 100, so the message was gone and the lag was 0. Letting the consumer crash with the default auto-commit also skipped it: the crash committed offset 41 and the restart began at message 41. Letting it crash with commit-after-handling blocked the partition: 5 starts, 5 crashes, 60 messages waiting. Producing the raw bytes to a dead-letter topic and then committing handled the rest and kept the bad message byte for byte. Confluent.Kafka 2.16.0, .NET 10, Kafka from `confluentinc/cp-kafka:7.7.1`.

## The setup

The broker runs in Docker, started by Testcontainers. Each scenario gets a new topic with 1 partition and 100 messages (keys `order-0` to `order-99`, JSON values), and a new consumer group with `auto.offset.reset=earliest`. The poison message is 26 bytes of truncated JSON, at offset 40, at offset 99 (the last one), or at both:

```
{"orderId": 40, "amount": 
```

The consumer is typed, with a System.Text.Json value deserializer:

```
sealed class OrderDeserializer : IDeserializer<Order>
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public Order Deserialize(ReadOnlySpan<byte> data, bool isNull, SerializationContext context) =>
        JsonSerializer.Deserialize<Order>(data, Options) ?? throw new JsonException("null order");
}

using var consumer = new ConsumerBuilder<string, Order>(config)
    .SetValueDeserializer(new OrderDeserializer())
    .Build();
```

A "start" builds the consumer, subscribes, loops until the end of the partition or until the exception escapes, and then calls `Close()`, the way a `finally` block or a graceful host shutdown would. A "restart" is another start with the same group. After each start a second consumer of the same group reads the committed offset with `Committed()`. Lag is 100 minus the committed offset.

I ran [the test project](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaPoisonMessage.Tests) three times. All 7 tests passed each time and the counts were identical in all three runs.

## The results

| # | On the exception | Commits | Handled | Committed offset | Lag | The poison message |
|---|---|---|---|---|---|---|
| 1 | catch, continue | auto-commit (the defaults) | 99 | 100 | **0** | dropped, 1 exception caught |
| 2 | catch, continue | `Commit(result)` after handling | 99 | 100 | **0** | dropped |
| 3 | catch, continue; poison is the last message (offset 99) | `Commit(result)` after handling | 99, then 0 and 0 on two restarts | 99 | **1** | read and thrown again on each of the 3 starts |
| 4 | no catch: crash, `Close()` on the way out | auto-commit (the defaults) | start 1: 40, crash. Start 2: 59, no crash | **41** after the crash, 100 at the end | 0 at the end | skipped by the restart |
| 5 | no catch: crash | `Commit(result)` after handling | 40, then 0, 0, 0, 0 | 40 | **60** | blocks the partition: 5 starts, 5 crashes |
| 6 | no catch: crash | auto-commit, `EnableAutoOffsetStore = false`, `StoreOffset(result)` after handling | 40, then 0, 0, 0, 0 | 40 | **60** | the same as 5 |
| 7 | catch, produce the raw record to `<topic>.dlt`, commit offset + 1; poison at 40 and 99 | `Commit` | 98 | 100 | **0** | both in the dead-letter topic, byte for byte |

## Catch and continue: the message is gone and nothing shows it

Scenarios 1 and 2 are the loop from most samples: catch `ConsumeException`, log it, carry on. The consumer handled 99 of 100 messages and the committed offset reached 100. With auto-commit that follows from the defaults (more on that below). With `Commit(result)` it follows from how Kafka offsets work: a committed offset is a position, not a list of handled messages. Committing message 41 commits offset 42, and that covers message 40 whether it was handled or not.

So the lag is 0 and the only trace of the dropped message is one log line. If that line is at warning level in a busy service, nobody will see it.

## The poison message is the newest one: lag 1 and the same error on every start

Scenario 3 is the same loop with `Commit(result)`, and the bad message is the last one on the partition. No later message is handled, so nothing commits past it. The committed offset stayed at 99 and the lag at 1. Each of the 3 starts read the message again and threw the same exception again, and handled 0 messages on the two restarts. That goes on until another message arrives on the partition and its commit covers the bad one.

On a quiet topic this looks like a consumer that is 1 behind and logs a deserialization error after every deploy.

## Let it crash, with auto-commit: the crash commits past the message

The argument for not catching the exception is "the pod restarts, and at least the message is not lost". With the default settings, scenario 4 lost it. The first start handled 40 messages and crashed on message 40. The committed offset after that crash was 41. The second start began at message 41, handled the remaining 59 and did not crash.

The reason is in two defaults. librdkafka's [CONFIGURATION.md](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) describes `enable.auto.offset.store` (default `true`) as "Automatically store offset of last message provided to application", and the offset store as "an in-memory store of the next offset to (auto-)commit for each partition". In Confluent.Kafka's [`Consumer.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs) the deserializers run inside `Consume` after the native poll has returned the raw message. So by the time the deserializer throws, librdkafka has already been asked for the message and has stored offset 41. Then `Close()` runs, which the [`IConsumer`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/IConsumer.cs) documentation describes as "Commits offsets (if auto commit is enabled)", and offset 41 is committed.

This is the same default that loses a message when a handler crashes, described in [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). Here it needs no handler at all.

## Let it crash, with commit after handling: the partition is blocked

Scenarios 5 and 6 are the careful versions: `Commit(result)` after handling, or `EnableAutoOffsetStore = false` with `StoreOffset(result)` after handling. Now the offset only moves for messages that were handled, and message 40 never is. The first start handled 40 messages and crashed. The next 4 starts handled 0 messages and crashed on the same message. The committed offset stayed at 40 and 60 messages waited behind it.

Nothing is lost here, which is better than scenario 4. But the partition does not move until someone changes the code or moves the offset by hand, and a restart loop does not fix it.

## The fix: dead-letter the raw bytes, then commit

A message that cannot be deserialized will not deserialize on the next attempt either, so retrying is pointless. It has to leave the partition without being thrown away. That does not need a second, `byte[]` consumer: `ConsumeException.ConsumerRecord` is a `ConsumeResult<byte[], byte[]>`, documented in [`ConsumeException.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/ConsumeException.cs) as "An object that provides information known about the consumer record for which the error occurred". It has the raw key, value, headers, topic, partition and offset.

```
// consumer is built with EnableAutoCommit = false (see the first detail below)
// dlt is an IProducer<byte[], byte[]> with Acks = Acks.All
while (!stoppingToken.IsCancellationRequested)
{
    ConsumeResult<string, Order> result;
    try
    {
        result = consumer.Consume(stoppingToken);
    }
    catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.Local_ValueDeserialization)
    {
        var raw = ex.ConsumerRecord;   // ConsumeResult<byte[], byte[]>
        var headers = new Headers();
        foreach (var h in raw.Message.Headers ?? []) headers.Add(h.Key, h.GetValueBytes());
        headers.Add("dlt-original-topic", Encoding.UTF8.GetBytes(raw.Topic));
        headers.Add("dlt-original-partition", Encoding.UTF8.GetBytes(raw.Partition.Value.ToString()));
        headers.Add("dlt-original-offset", Encoding.UTF8.GetBytes(raw.Offset.Value.ToString()));
        headers.Add("dlt-error", Encoding.UTF8.GetBytes(ex.InnerException?.GetType().Name ?? ex.Error.Code.ToString()));

        // 1. the broker acknowledges the dead letter...
        await dlt.ProduceAsync(raw.Topic + ".dlt",
            new Message<byte[], byte[]> { Key = raw.Message.Key, Value = raw.Message.Value, Headers = headers });
        // 2. ...and only then the offset moves past the poison message
        consumer.Commit([new TopicPartitionOffset(raw.TopicPartition, raw.Offset + 1)]);
        continue;
    }

    await HandleAsync(result.Message.Value);
    consumer.Commit(result);
}
```

Four details matter:

- **Turn auto-commit off.** The test ran this step with `EnableAutoCommit = false`. With the defaults, librdkafka has already stored the offset after the poison message (scenario 4), so the background commit or `Close()` can commit past it while the produce is still waiting or after it has failed.
- **Produce first, commit second.** If the produce fails, the exception escapes and the offset has not been committed, so I would expect the message to be read again on the next start. The test never made the produce fail, so that path is not measured. The other order can lose it.
- **Commit the offset yourself.** There is no typed `ConsumeResult` to pass to `Commit(result)`, so commit `raw.Offset + 1`. That is the same offset `Commit(result)` would commit; its documentation says "this method commits an offset of result.Offset + 1". This is what fixes scenario 3: the poison message at offset 99 was committed past, and the lag ended at 0.
- **Filter on the error code.** `Consume` throws `ConsumeException` for other errors as well. Only a deserialization failure should go to the dead-letter topic.

In scenario 7, with poison messages at offsets 40 and 99, the consumer handled 98 messages and the committed offset was 100. The dead-letter topic held 2 records. Both values were identical to the 26 bytes that were produced, the keys were kept, and the headers carried the original topic, partition and offset (40 and 99) and the error type, `JsonException`.

The test waits for the produce synchronously and commits with `Commit`, as above. `Commit` per message is slow; [the offset post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) measures that and shows the `StoreOffset` alternative. I did not run the dead-letter step with `StoreOffset`, so test it if you combine them.

A dead-letter topic is only half of the fix. Someone has to be alerted when a record lands on it, and someone has to decide what to do with it: fix the producer and replay, or discard. Without that it is scenario 1 with an extra topic.

## What this test does not cover

- **A hard kill.** Scenario 4 depends on `Close()` running. If the process is killed (SIGKILL, out of memory) before the next automatic commit, which runs every 5 seconds by default (`auto.commit.interval.ms`), I would expect the poison message to be delivered again. Not tested. What a kill does under auto-commit with a healthy message is in [the shutdown post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html).
- **Key deserialization.** A failing key deserializer throws `Local_KeyDeserialization` from the same place in `Consumer.cs`, and the sample above does not catch it. Not tested.
- **Schema Registry.** The Avro, Protobuf and JSON Schema deserializers were not tested, and neither was a registry that cannot be reached, which is not a poison message and should not be dead-lettered.
- **Rebalances and more partitions.** One partition, one consumer, no rebalance during a run.
- **Duplicates on the dead-letter topic.** The step is produce-then-commit. A crash between the two would dead-letter the same record twice on the next start. That is at-least-once, and it was not tested.
- **Handler failures.** A message that deserializes and then fails in business logic is a different case, where retrying can help. See [Retries, backoff and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- **Other clients and versions.** These results are for Confluent.Kafka 2.16.0. I did not test the Java client or a framework on top of Confluent.Kafka.

More: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), [Kafka consumer shutdown in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html) and [Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
