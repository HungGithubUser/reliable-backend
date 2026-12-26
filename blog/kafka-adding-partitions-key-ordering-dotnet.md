# Adding Kafka partitions breaks per-key ordering, and librdkafka's default partitioner is not Java's

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html
- Summary: Going from 3 to 6 partitions moved 508 of 1,000 keys. By default Confluent.Kafka and Java also place keys differently. How to add partitions safely.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PartitionKeyTests.cs)

You want to add partitions to a Kafka topic that is in use. Are "all events for order 42" still processed in order afterwards?

**Not by themselves.** Kafka keeps order inside one partition, and the key decides the partition. That holds only while the mapping from key to partition stays the same. I measured two ordinary things that change it, with 1,000 keys:

- **Going from 3 to 6 partitions** moved 508 of the 1,000 keys to another partition. A producer that was already running kept using the old mapping.
- **A second client library:** the default partitioner of Confluent.Kafka and the Java-compatible one disagreed on 839 of the 1,000 keys.

To add partitions safely, [set `earliest` on the consumers, stop the producers, drain, add, and wait for the consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html#safe). To share a topic with Java producers, [set `Partitioner.Murmur2Random`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html#java).

If no consumer needs order per key or keeps state per key, you do not have to stop the producers. Still set `earliest` on the consumers first (step 1 of [the procedure](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html#safe)), or they can skip messages in the new partitions.

[Three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/PartitionKeyTests.cs) measure where the keys `order-1` to `order-1000` land, with identical numbers over two runs. A separate test ran the safe procedure below, with producers and consumers running: 0 of 100 keys were handled out of order, in 3 of 3 runs. Just adding the partitions while the consumers were a little behind put 51 of 100 keys out of order.

## Adding partitions moves half the keys

The topic starts with 3 partitions. The test produces every key once and records its partition, raises the topic to 6 partitions with `CreatePartitionsAsync`, and produces the same keys again from a new producer: **508 of the 1,000 keys land on a different partition.**

The partition is the key's hash modulo the partition count, so a new count moves many keys. Here it is about half because the count doubled: a key on partition p either stays or moves to p+3.

What it means for ordering: say order 42's earlier events sit in partition 1, and its new events go to partition 4. Different consumers, or the same consumer at different positions, read those partitions independently. So the new `OrderShipped` can be processed before the old `OrderPaid` that is still waiting in partition 1's backlog.

## Until the next metadata refresh, two copies of one service disagree

The second test keeps a producer running across the change. Right after the topic goes to 6 partitions, that producer still sends every key to its old partition (0 of 1,000 moved), while a newly started producer uses the new mapping. **The two disagree on 508 keys.**

A running producer only learns about new partitions when it refreshes topic metadata, which librdkafka does every [5 minutes by default](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) (`topic.metadata.refresh.interval.ms = 300000`). The refresh can also come earlier, for example after a leader change. The test samples once, about a second after the change, so it shows that the old mapping is still in use, not how long it lasts.

With several replicas, that is a window in which two live instances of the same service write one key to two partitions, interleaved. And even a single producer switches partitions mid-stream when it refreshes.

## librdkafka and the Java producer put the same key in different places

The third test produces the same keys to a 6-partition topic twice: once with Confluent.Kafka's default partitioner, once with `Partitioner.Murmur2Random`. They disagree on **839 of the 1,000 keys**. Both producers in the test are Confluent.Kafka. I did not measure against a Java client.

The reason is the hash. librdkafka, which Confluent.Kafka wraps (as do the Python, Go and Node clients built on it), defaults to `consistent_random`, a CRC32 hash of the key. The Java producer hashes with murmur2. librdkafka's [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) describes `murmur2_random` as "functionally equivalent to the default partitioner in the Java Producer".

This matters in two cases:

- A Java service, Kafka Streams, ksqlDB or a Kafka Connect source writes to the same topic as a .NET service.
- Two topics are expected to be co-partitioned by key across languages, for example for a join.

In both, the same key ends up on different partitions, and per-key order between the producers is gone. A .NET producer that has to agree with Java producers should set:

```csharp
var config = new ProducerConfig
{
    BootstrapServers = "...",
    Partitioner = Partitioner.Murmur2Random, // same placement as the Java producer's default
};
```

The partitioner hashes the serialized key bytes, so this only lines up if both sides also serialize the key identically. A Java producer that uses an Avro or JSON Schema Registry serializer for the key (which adds a magic byte and schema id) will still place keys differently.

Changing the partitioner of an existing producer is itself a remapping, 839 keys in this test, so it needs the same care as adding partitions.

## Changing the mapping safely

### Avoid it: start with enough partitions

Create topics with enough partitions for the expected consumer parallelism from the start. Some headroom is cheap; each partition still costs broker resources and rebalance time, so stay within reason.

### If you must add partitions: stop, drain, add, wait, start

You cannot go back: Kafka [does not support reducing the number of partitions](https://kafka.apache.org/37/operations/basic-kafka-operations/) of a topic.

These steps keep the order per key. They do not move state. A Kafka Streams app with state [can stop with an error](https://github.com/apache/kafka/blob/4.1.0/streams/src/main/java/org/apache/kafka/streams/processor/internals/InternalTopicManager.java#L666-L673), because its internal topics keep the old partition count. A consumer that keeps state per key in memory or on its own disk can get a key without its state. And topics that are joined by key need the same number of partitions. Solve this for those readers first (from the source and the design, not tested).

1. **Set `auto.offset.reset = earliest` on the consumers first.** The new partitions have no committed offset, and librdkafka's default is `largest`. Messages written there before the group has a position are then skipped without an error. In my test that happened even when the producers waited for step 5: up to 51 messages were lost, in 2 of 3 runs. Check first that the group has a committed offset on every old partition: one without it is read from the start.
2. **Stop the producers gracefully**, all of them, with a flush, so no retries are pending.
3. **Drain:** let every consumer group finish: zero lag on every partition, empty retry topics, no work still running. Adding the partitions before the group was drained put 38 of 100 keys out of order.
4. **Add the partitions**, with `CreatePartitionsAsync` on the admin client. `IncreaseTo` is [the new total](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Admin/PartitionsSpecification.cs), not the number to add.
5. **Wait until the consumer group owns the new partitions.** Consumers also find them only on their metadata refresh, up to 5 minutes later by default: 230 seconds in my test. To shorten that, restart one consumer: the group then had the new partitions in 2 to 3 seconds. **Not with static membership** (`group.instance.id`): a member that is back within the session timeout gets its old partitions without a rebalance. With the default assignor, restarting the group leader left the new partitions without an owner for the whole 7 minutes I waited, with no error, on [Kafka 3.7](https://github.com/HungGithubUser/reliable-orders/actions/runs/51748219362) and [4.4](https://github.com/HungGithubUser/reliable-orders/actions/runs/51753395078). Start one extra consumer with its own `group.instance.id` instead: about 3 seconds, also with cooperative-sticky. When you stop it later, its partitions wait until its session times out, 45 seconds by default. Do this for every consumer group, and check that each one owns all partitions before you start the producers. If you skip this step with `earliest` set, order is still kept, and the messages in the new partitions only wait. Without `earliest` they are lost: more than 14,800 of 41,000 messages in each of 3 runs.
6. **Start the producers again**, all of them restarted, so no old instance keeps the old mapping. With one old instance left, 42 to 51 of 100 keys were out of order.

Draining protects only groups that are caught up. Kafka [does not move the existing messages](https://kafka.apache.org/37/operations/basic-kafka-operations/), so a group that later reads the topic from the start, or a compacted topic, still finds one key in two partitions, in no fixed order. Such a reader needs the version check below, or a new topic filled from the old one.

### If you can stop producing only briefly: switch to a new topic

Create a new topic with the new partition count. Stop all producers of the old topic before the first write to the new one: in a rolling switch, a later event can still go to the old topic and be read first. Have consumers start on the new topic only once every producer has switched and the old topic is drained: tested, 0 of 100 keys out of order, against 66 when a consumer started there at once. They need `earliest` here too: with the default, they skip everything written to the new topic before they start.

That needs an explicit cut-over signal, and new messages wait during the switch: the producers do not have to wait for the drain, but the consumers get new messages later.

### Consumers that must tolerate it anyway

They can check a per-key version or sequence number and park an event that arrives ahead of its predecessor, the same defence as against [relay reordering](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  Every producer of a topic uses the same partitioner and the same key serialization; librdkafka-based producers that share topics with Java use `Murmur2Random`.
- [ ]  Producers that rely on per-key order set `enable.idempotence = true`: librdkafka defaults to false with up to 1,000,000 requests in flight, and its reference says idempotence keeps the original produce order.
- [ ]  Partition counts are chosen up front, and adding partitions is a planned procedure (set `earliest`, stop, drain, add, wait, start), not a quick admin command.
- [ ]  Consumers that rely on per-key order can detect an event that arrives before its predecessor.

Keeping that per-key order while still processing in parallel is in [the parallel consumer post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html), and what a consumer group does when members come and go in [cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

More on what `auto.offset.reset` does to a new group: [a new Kafka consumer group skips messages by default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
