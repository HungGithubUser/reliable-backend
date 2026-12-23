# Adding Kafka partitions breaks per-key ordering, and librdkafka's default partitioner is not Java's

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html
- Summary: Measured on a real broker with Confluent.Kafka 2.16 and 1,000 keys: going from 3 to 6 partitions moves 508 keys, a producer that was already running keeps the old mapping until its next metadata refresh, and the default CRC32 partitioner and the Java-compatible murmur2 option disagree on 839 keys. How to change partitions without losing order or messages.

Duong Quang Hung · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PartitionKeyTests.cs)

Kafka keeps messages in order per partition, and a producer sends every message with the same key to the same partition. That is the whole basis of "all events for order 42 are processed in order". It holds only while the key-to-partition mapping never changes, and two ordinary things change it: adding partitions to a topic, and producing from more than one client library. I measured both on a real broker with Confluent.Kafka 2.16, using 1,000 keys (`order-1` to `order-1000`), in [three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PartitionKeyTests.cs). The numbers were identical over two runs.

## Adding partitions moves half the keys

The topic starts with 3 partitions. The test produces every key once and records its partition, raises the topic to 6 partitions with `CreatePartitionsAsync`, and produces the same keys again from a new producer: **508 of the 1,000 keys land on a different partition.**

That is the expected result of hashing: the partition is the key's hash modulo the partition count, so changing the count changes the answer for many keys: about half here, because the count doubled and a key on partition p either stays or moves to p+3. What it means for ordering: say order 42's earlier events sit in partition 1, its new events go to partition 4. Different consumers, or the same consumer at different positions, read those partitions independently, so the new `OrderShipped` can be processed before the old `OrderPaid` that is still waiting in partition 1's backlog.

## Until the next metadata refresh, two copies of one service disagree

The second test keeps a producer running across the change. Right after the topic goes to 6 partitions, that producer still sends every key to its old partition (0 of 1,000 moved), while a newly started producer uses the new mapping. **The two disagree on 508 keys.** A running producer only learns about new partitions when it refreshes topic metadata, which librdkafka does every [5 minutes by default](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) (`topic.metadata.refresh.interval.ms = 300000`).

The test samples once, about a second after the change, so it shows the old mapping is still in use, not how long it lasts; the interval says until the next refresh, which can also come earlier, for example after a leader change. In a deployment with several replicas, that is a window in which two live instances of the same service write one key to two partitions, interleaved, and even a single producer switches partitions mid-stream when it refreshes.

## librdkafka and the Java producer put the same key in different places

The third test produces the same keys to a 6-partition topic twice: once with Confluent.Kafka's default partitioner, once with `Partitioner.Murmur2Random`. They disagree on **839 of the 1,000 keys**. Both producers in the test are Confluent.Kafka; that `Murmur2Random` matches the Java producer is what librdkafka documents, not something I measured against a Java client.

librdkafka, which Confluent.Kafka wraps (as do the Python, Go and Node clients built on it), defaults to `consistent_random`, a CRC32 hash of the key. The Java producer hashes with murmur2; librdkafka's [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) describes `murmur2_random` as "functionally equivalent to the default partitioner in the Java Producer". So if a Java service, Kafka Streams, ksqlDB or a Kafka Connect source writes to the same topic as a .NET service, or two topics are expected to be co-partitioned by key across languages, the same key ends up on different partitions and per-key order between them is gone. A .NET producer that has to agree with Java producers should set:

```csharp
var config = new ProducerConfig
{
    BootstrapServers = "...",
    Partitioner = Partitioner.Murmur2Random, // same placement as the Java producer's default
};
```

The partitioner hashes the serialized key bytes, so this only lines up if both sides also serialize the key identically: a Java producer using an Avro or JSON Schema Registry serializer (which adds a magic byte and schema id) will still place keys differently. Changing the partitioner of an existing producer is itself a remapping, 839 keys in this test, so it needs the same care as adding partitions.

## Changing the mapping safely

- **Avoid it:** create topics with enough partitions for the expected consumer parallelism from the start. Some headroom is cheap; each partition still costs broker resources and rebalance time, so stay within reason.
- **If you must add partitions:** stop the producers gracefully (flush, so no retries are pending), let the consumers drain until the lag is zero on every partition, add the partitions, and **wait until the consumer group owns the new partitions** before starting the producers again, all of them, so no old instance keeps the old mapping. The wait matters: consumers also find new partitions only on their metadata refresh, the new partitions have no committed offset, and librdkafka's `auto.offset.reset` defaults to `largest`, so messages written there before the group picks them up are skipped without an error. Setting `auto.offset.reset = earliest` on the consumers closes that gap too.
- **If you cannot stop producing:** create a new topic with the new partition count, switch every producer to it, and have consumers start on the new topic only once every producer has switched and the old topic is drained. That needs an explicit cut-over signal, and new messages wait during the switch, so it trades a producer stop for consumer latency rather than avoiding the cost.
- **Consumers that must tolerate it anyway** can check a per-key version or sequence number and park an event that arrives ahead of its predecessor, the same defence as against [relay reordering](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  Every producer of a topic uses the same partitioner and the same key serialization; librdkafka-based producers that share topics with Java use `Murmur2Random`.
- [ ]  Producers that rely on per-key order set `enable.idempotence = true`: librdkafka defaults to false with up to 1,000,000 requests in flight, and its reference says idempotence keeps the original produce order.
- [ ]  Partition counts are chosen up front, and adding partitions is a planned stop-drain-start, not a quick admin command.
- [ ]  Consumers that rely on per-key order can detect an event that arrives before its predecessor.

Keeping that per-key order while still processing in parallel is in [the parallel consumer post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html), and what a consumer group does when members come and go in [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

More on what `auto.offset.reset` does to a new group: [a new Kafka consumer group skips messages by default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
