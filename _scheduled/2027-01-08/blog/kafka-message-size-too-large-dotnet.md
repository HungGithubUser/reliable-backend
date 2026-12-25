# Kafka 'Broker: Message size too large' in .NET: two limits, one error, and the broker may never have seen it

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2027-01-02
- Tested: Measured with KafkaMessageTooLarge.Tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html
- Summary: MsgSizeTooLarge in Confluent.Kafka: by default the client rejects at 999,958 bytes, the broker at 1,048,510. Which limits to raise, and the relay fix.

Duong Quang Hung · 2 January 2027 · Measured with [KafkaMessageTooLarge.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaMessageTooLarge.Tests)

Your .NET service produces one large order event to Kafka, and `ProduceAsync` throws a `ProduceException`: `Broker: Message size too large` (`ErrorCode.MsgSizeTooLarge`). The usual advice is "raise `message.max.bytes`" or "turn on compression". Which one helps?

**Two limits produce this one error, one in your producer and one on the topic, and [you have to raise both](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html#fix).** For a 1.2 MB message, raising only one was not enough. What I measured:

- **The producer's own limit comes first.** With the defaults, the Confluent.Kafka client rejected a value of 999,958 bytes before it contacted any broker, and the error still said "Broker:".
- **Then the topic's limit.** With the client limit raised, the broker rejected a value of 1,048,510 bytes with the same error. If you call `Produce` without a delivery handler, [that rejection is silent](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html#silent).
- **Compression is not a safe way out.** gzip got a 3 MB message through only when the payload compressed well, and only with the client limit raised.
- **[An outbox relay can get stuck on it.](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html#relay)** An ordered relay with one oversized row delivered 3 of 10 rows and then stopped for good.

Tested with Confluent.Kafka 2.16.0, .NET 10 and Kafka from `confluentinc/cp-kafka:7.7.1` (Apache Kafka 3.7).

## The two limits have almost the same name

- **The client limit** is the producer setting `message.max.bytes` (`ProducerConfig.MessageMaxBytes`). librdkafka's [CONFIGURATION.md](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) gives its default as 1000000.
- **The topic limit** is the topic setting [`max.message.bytes`](https://kafka.apache.org/37/configuration/topic-level-configs/#topicconfigs_max.message.bytes). The Kafka documentation gives its default as 1048588, and that is what `DescribeConfigs` returned for a new topic on this broker.
- **`max.request.size` is not a .NET setting.** Many answers name it, but it belongs to the [Java producer](https://kafka.apache.org/37/configuration/producer-configs/#producerconfigs_max.request.size). librdkafka does not know it and answers `No such configuration property: "max.request.size"` (from [its source](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_conf.c), not run). In .NET, use `MessageMaxBytes`.

## The setup

The broker runs in Docker, started by Testcontainers: one broker, and a new topic with 1 partition for each scenario. The producer is an `IProducer<string, byte[]>` with `acks=all`. The key is `order-1` (7 bytes) and there are no headers, unless a row says otherwise.

Two kinds of payload: "random" is `new Random(42).NextBytes`, which does not compress, and "repetitive JSON" is one 68-byte order line repeated, which compresses very well.

Where a row says "largest value accepted", the test found it by bisection: produce, halve the interval, and repeat until the largest acknowledged value size is known to the byte.

I ran [the test project](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaMessageTooLarge.Tests) three times. All 13 tests passed each time and the result lines were identical in all three runs.

## The results

| # | Scenario | Result |
|---|---|---|
| 1 | Client default, topic limit raised to 20 MB | largest value accepted: **999,957** bytes. 999,958 fails |
| 2 | Client limit raised to 10 MB, topic default | largest value accepted: **1,048,509** bytes. 1,048,510 fails |
| 3 | All defaults, 1.2 MB, bootstrap server `127.0.0.1:1` (nothing listens there) | `MsgSizeTooLarge`, "Broker: Message size too large", in under 1 second |
| 4 | Client limit raised only, 1.2 MB random | the same error, now from the real broker. The next 1 KB message on the same producer is delivered |
| 5 | As 4, but `Produce` without a delivery handler, then `Flush` | **no exception**, `Flush` returns 0, the topic holds 0 messages |
| 6 | Client limit raised, `linger.ms=1000`: 5 small, one 1.2 MB, 5 small, with idempotence off and on | the big one fails, 0 of 10 small ones fail, the topic holds order-0 to 4 and order-6 to 10 in order |
| 7 | gzip, client limit raised, topic default, 3 MB repetitive JSON | delivered; a consumer reads a 3,000,000-byte value |
| 8 | gzip, client limit raised, topic default, 3 MB random | `MsgSizeTooLarge` |
| 9 | gzip, client **default**, 3 MB repetitive JSON | `MsgSizeTooLarge` |
| 10 | Topic limit set to 5,000,000 on the live topic, client limit 5,000,000, 3 MB random | rejected before the change, delivered after it by the same producer instance. A consumer with default settings reads it. A 5,000,000-byte value is still rejected by the client |
| 11 | Ordered relay, 10 rows, row 3 is 1.2 MB, stop the pass on a failure, 5 passes | delivered **3 of 10**, 5 failed sends, 7 rows still pending |
| 12 | The same relay, but it parks the row on `MsgSizeTooLarge` | delivered **9 of 10**, 1 failed send, row 3 parked, 0 pending |
| 13 | All defaults, 1.2 MB, `Produce` without a delivery handler, bootstrap server `127.0.0.1:1` | `Produce` itself throws a `ProduceException` with `MsgSizeTooLarge` |
| 14 | Client limit 5,000,000 and topic limit 5,000,000, each measured on its own, then a 4,999,957-byte value with both | the client passes values up to **4,999,957** bytes, the broker accepts up to **4,999,919**. `Produce` without a handler: no exception, `Flush` returns 0, the topic holds 0 messages |

## The error says "Broker:" when no broker was asked

In scenario 3 the producer points at a port where nothing listens. A 1.2 MB message still failed in under a second with `MsgSizeTooLarge` and the reason `Broker: Message size too large`. No broker can have said that.

The check is in librdkafka, in `rd_kafka_msg_new0` in [`rdkafka_msg.c`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_msg.c). When the message is handed to the producer, its size is compared with `message.max.bytes`, and a message over the limit gets `RD_KAFKA_RESP_ERR_MSG_SIZE_TOO_LARGE`. That is the same error code the broker returns, and its fixed description in [`rdkafka.c`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka.c) is "Broker: Message size too large".

The `Error` object does not help either. In scenario 3 and in scenario 4 (a real rejection by the broker) the flags were the same: `IsLocalError=False`, `IsBrokerError=True`, `IsFatal=False`. In Confluent.Kafka's [`Error.cs`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Error.cs) the first two are computed from the numeric error code alone (`IsBrokerError` is `(int)Code > 0`), and `MsgSizeTooLarge` is code 10 wherever it came from.

**How to tell them apart:** compare the message size with the client limit. If the message is over the producer's `message.max.bytes`, the client refused it and the broker never saw it.

**If it comes from `Consume`,** as a `ConsumeException`, this post is not about your case. librdkafka also uses this code when a fetch brings back no complete message, even after it has raised its fetch size. In 2.16.0 the text is then `Message at offset ... might be too large to fetch, try increasing receive.message.max.bytes` ([source](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_msgset_reader.c)). There is [an open report](https://github.com/confluentinc/librdkafka/issues/3752) of it with small messages on version 1.8.2, without a confirmed cause. I did not test it.

## The two defaults do not match

A value between 999,958 and 1,048,509 bytes is refused by the default client although the default broker would take it. And both limits count more than the value, so a limit of 5,000,000 does not mean a 5,000,000-byte payload fits: in scenario 10 it did not.

- **The client counts 43 bytes extra** (scenario 1: 999,957 is 43 under 1,000,000). librdkafka counts the key, the value, the headers and a fixed worst-case record overhead (`RD_KAFKAP_MESSAGE_V2_MAX_OVERHEAD` in [`rdkafka_proto.h`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_proto.h)), which works out to 36 bytes. 36 plus the 7-byte key plus 999,957 is exactly 1,000,000.
- **The broker counted 79 bytes extra** (scenario 2: 1,048,509 is 79 under the topic's 1,048,588). The topic limit applies to a whole record batch, not to one message: the Kafka documentation describes `max.message.bytes` as "the largest record batch size allowed by Kafka (after compression if compression is enabled)". The 79 bytes are for one message with a 7-byte key and no headers in a batch of its own; a longer key or headers will move it.

## Raising only the client limit: the same exception, or none at all

Scenario 4 raises `MessageMaxBytes` to 10 MB and leaves the topic alone. The 1.2 MB message failed with the same code and the same text. The only difference is where: it now travels to the broker and is rejected there. The producer was fine afterwards and delivered the next small message.

Scenario 5 is the dangerous version. `Produce` (the non-async method) was called without a delivery handler, followed by `Flush`. Nothing threw, `Flush` returned 0 and the topic was empty.

- **Rejected by the client:** the check fails inside the `Produce` call, so the caller gets an exception (scenario 13: `Produce` itself threw a `ProduceException`).
- **Rejected by the broker:** the error arrives later as a delivery report, and with no handler nobody reads it.

Raising the client limit alone turned a loud error into a silent loss. If you use `Produce`, always pass a handler:

```
producer.Produce(topic, message, report =>
{
    if (report.Error.IsError)
        Console.Error.WriteLine($"{report.Message.Key} not delivered: {report.Error.Code} {report.Error.Reason}");
});
```

## Compression helps only while the payload compresses

The client checks the message as it is handed over, before any batch is built or compressed. The broker checks the batch after compression. That explains scenarios 7 to 9:

- gzip with the client **default** limit (9): the 3 MB JSON was refused by the client. Compression alone fixed nothing.
- gzip with the client limit raised (7): the 3 MB repetitive JSON was delivered to a topic with the default limit, and the consumer read all 3,000,000 bytes.
- The same producer with 3 MB of random bytes (8): `MsgSizeTooLarge`.

So how much compression helps depends on the data. My repetitive JSON compresses far better than a real payload would. If you rely on compression to stay under the topic limit, the first event with a large embedded image or already-compressed content can fail. I tested gzip only.

## The messages around it are delivered, and there is a gap

Scenario 6 queues 5 small messages, one 1.2 MB message and 5 more small ones with `linger.ms=1000`, so they are waiting together. The big one failed. None of the 10 small ones did, and the topic held order-0 to order-4 followed by order-6 to order-10, in that order. A later message was delivered too. The result was the same with `EnableIdempotence = true`, and the producer kept working in both cases.

That is good for the neighbours and bad for ordering: the events after the big one are on the topic, the big one is not. If it is sent later (smaller, or after the limits are raised), it arrives behind events that were produced after it. For what that means per key, see [Ordering with Kafka in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html).

One limit on this result: the small messages were 1 KB each and the producer's `batch.size` was at its default. I did not test a configuration in which several small messages together form one batch that is over the topic limit.

## The fix: decide a maximum, then raise both limits

Scenario 10 is the fix that worked. Pick the real maximum for the topic, then set it in both places. Raise the topic first: with only the client raised, you are in scenarios 4 and 5.

```
using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrap }).Build();

// 1. the topic: the broker checks each record batch against this
//    (a little above the producer limit; the test had 5000000 in both)
await admin.IncrementalAlterConfigsAsync(new Dictionary<ConfigResource, List<ConfigEntry>>
{
    [new ConfigResource { Type = ResourceType.Topic, Name = "orders" }] =
        [new ConfigEntry { Name = "max.message.bytes", Value = "5100000", IncrementalOperation = AlterConfigOpType.Set }]
});

// 2. the producer: librdkafka checks each message against this before it sends anything
using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig
{
    BootstrapServers = bootstrap,
    Acks = Acks.All,
    MessageMaxBytes = 5_000_000
}).Build();
```

The topic limit is a little higher than the producer limit on purpose. The test used 5,000,000 for both, and then [a message can pass the client and still be rejected by the broker](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html#gap). The extra 100,000 bytes are my choice of margin. It was enough in [a separate test](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html#gap), but I did not look for the smallest margin that works.

What the test showed about this:

- **The topic change works on a live topic.** The 3 MB message was rejected before the change and delivered after it by the same producer instance, without a restart. The change did not have to be instant for the test to pass: the test retries every 500 ms for up to 15 seconds, and I did not record how many retries it took.
- **The consumer needed no change.** A consumer with every size setting at its default read the 3,000,000-byte message. That matches librdkafka's description of `fetch.message.max.bytes` (default 1048576): "If the client encounters a message larger than this value it will gradually try to increase it until the entire message can be fetched." I tested this with one 3 MB message, not with much larger ones.
- **Leave room for the overhead.** A 5,000,000-byte value still failed against a client limit of 5,000,000.

You can set `max.message.bytes` with any tool that changes topic configs; the admin client is just what the test uses. The setting is per topic, so a retry or dead-letter topic that gets the same messages needs it too, and so does the producer that writes to it. If you add headers to the dead letter, give both some extra room, because headers count. The broker also has a cluster-wide [`message.max.bytes`](https://kafka.apache.org/37/configuration/broker-configs/#brokerconfigs_message.max.bytes), which the Kafka documentation lists as the server default for the topic setting. I changed the topic only.

### The same number in both places leaves a gap of 38 bytes

The broker counts more overhead than the client does. Scenario 14 measures it with both limits at 5,000,000 and the same 7-byte key: the client let through values up to 4,999,957 bytes, and the broker accepted values up to 4,999,919, a gap of 38 bytes.

A 4,999,957-byte value passed the client and was rejected by the broker. With `Produce` and a handler the delivery report said `MsgSizeTooLarge`. Without a handler it was silent again: no exception, `Flush` returned 0 and the topic was empty.

Setting the topic limit somewhat above the producer limit closes that gap, because the client check then fires first. In a separate test (not in the linked file), the topic was at 5,100,000 and the producer at 5,000,000. The broker took the largest value that the producer let through, and one byte more threw in `Produce`. With headers the largest value was smaller, and the broker took that too: 4,998,949 bytes with one 1,000-byte header, and 4,987,957 with 1,000 headers of 5 bytes.

## In an outbox relay: park the row, don't retry it

A relay that publishes outbox rows in order usually stops at the first failed send and tries the same row again on the next pass. That is right for a broker that is down. For an oversized row it never ends. In scenario 11, with 10 pending rows and a 1.2 MB payload in row 3 (counting from 0), five passes delivered 3 rows and made 5 failed sends, and 7 rows were still pending. More passes would not change that: the same bytes get the same answer.

`MsgSizeTooLarge` is a permanent error for that message, so handle it as one. In scenario 12 the relay takes the row out of the queue when it sees this code: 9 of 10 delivered, 1 failed send, row 3 parked, nothing pending. The shape of it:

```
// one pass of the relay; rows come back in outbox order
foreach (var row in await LoadPendingInOrderAsync(stoppingToken))
{
    try
    {
        await producer.ProduceAsync(topic,
            new Message<string, byte[]> { Key = row.Key, Value = row.Payload }, stoppingToken);
        await MarkSentAsync(row.Id, CancellationToken.None);   // it is on the topic: mark it, also during a stop
    }
    catch (ProduceException<string, byte[]> ex) when (ex.Error.Code == ErrorCode.MsgSizeTooLarge)
    {
        // permanent: the same bytes will be rejected again. Take the row out of the queue and tell someone.
        await ParkAsync(row.Id, $"{ex.Error.Code}: {row.Payload.Length} bytes", stoppingToken);
    }
    catch (ProduceException<string, byte[]>)
    {
        break;   // anything else: keep the order, stop this pass, try the same row again on the next pass
    }
}
```

`LoadPendingInOrderAsync`, `MarkSentAsync` and `ParkAsync` stand for your own outbox code. The test does the same thing with an in-memory list, not a database table. The sample is not a complete relay: it parks only this one code and retries the same row forever on any other permanent error, so a real relay should park those too.

Four notes on this:

- **It is still at-least-once.** The next pass sends a row again if `MarkSentAsync` fails, if the process is killed before the row is marked, or if the publish is cancelled or [times out although the broker stored the message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html). Consumers need to cope with the duplicate, as with any outbox relay. The test did not exercise this.
- **Parking breaks the order for that key.** The later rows go out and the parked one does not, the same gap as in scenario 6. That is the price of not blocking everything else. Whether later events for the same order should wait is a business decision.
- **A parked row needs an alert and an owner.** Otherwise it is a lost message in a table. The general choice between marking, stopping and parking is measured in [When an outbox publish fails](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), and which errors are worth retrying at all is in [Retries, backoff and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- **The better place for the check is the write.** When the row is inserted, the caller is still there and can be told the order is too big. The relay runs later and can only park. A size check in the code that writes the outbox row (key plus payload plus headers against your own maximum, set below both limits) was not part of this test.

A message that cannot be deserialized is the same problem on the consumer side: it can block a partition. [That post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html) has the same answer, move it aside and alert.

## What this test does not cover

- **Replication.** One broker, replication factor 1. With replicas, the broker setting `replica.fetch.max.bytes` (default 1048576) comes into play. The Kafka 3.7 documentation says it "is not an absolute maximum" and that a larger first batch "will still be returned to ensure that progress can be made". I did not test it.
- **Managed services.** Confluent Cloud, Amazon MSK, Azure Event Hubs and others have their own caps and may not let you change these settings. Not tested.
- **Much larger messages and consumer limits.** The consumer side was tested with one 3 MB message and default settings. `fetch.max.bytes`, `max.partition.fetch.bytes` and `receive.message.max.bytes` with far larger messages were not tested, and neither were the memory and latency costs of large messages. What larger fetch sizes do to a consumer's memory when it is behind is measured in [the post on Kafka consumer memory](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-memory-queued-max-messages-dotnet.html). The broker also caps a whole request with `socket.request.max.bytes` (default 104857600 in the Kafka 3.7 documentation), which no test here came near.
- **Batches.** Scenario 6 depends on the oversized message not sharing a rejected batch with the small ones. A raised `batch.size` with many small messages was not tested. The Java client batches differently and was not tested.
- **Other overheads.** The 999,957 and 1,048,509 figures are for a 7-byte key and no headers. Headers and longer keys lower them.
- **Other codecs.** Only gzip. zstd, lz4 and snappy were not tested.
- **Transactions.** A rejected message inside a transaction (`TransactionalId`) is not part of this test. In [another test](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html#help) the whole transaction then had to be aborted. Idempotence was tested in scenario 6 only.
- **Not sending the payload at all.** Keeping the large payload in blob storage or a database and sending a reference (the claim-check pattern) is the usual alternative to raising limits. I did not build or measure it here.
- **Other versions.** These results are for Confluent.Kafka 2.16.0 and one Kafka 3.7 broker.

More: [Kafka producer retries without idempotence](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html), [When an outbox publish fails](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) and [Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
