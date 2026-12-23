# Ordering with Kafka in .NET: partitions, keys and what "in order" really means

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html
- Summary: Kafka promises order, with conditions. Where messages get reordered between your database and your consumer, the .NET partitioner default that surprises Java teams, and how to design so that order matters less.

Duong Quang Hung · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture an order that is placed and then cancelled a few seconds later. Two events, in that order. Downstream, the read model shows the order as **Placed**, so the warehouse picks and ships an order the customer already cancelled.

Every component was "ordered". The database wrote the events in sequence. Kafka guarantees order. The consumer processes messages one at a time. And yet the read model received `OrderCancelled` first. Its update found no row to cancel and changed nothing. Then `OrderPlaced` arrived and inserted the order as Placed, where it stays.

Kafka's ordering guarantee is real, but it is narrower than most people assume, and there are at least five places between your database and your consumer where order can quietly break. This article walks through all of them, in the order a message meets them. It is the fourth part of a series on reliable message processing in .NET, after the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) and [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## What Kafka actually promises

Kafka guarantees one thing about order: **messages in a single partition are stored, and delivered to a consumer, in the order they were appended.**

That is it. There is no order across partitions, none across topics, and nothing about the order in which your code *finishes* handling messages. A topic with twelve partitions is twelve independent ordered logs, not one.

So the practical question is never "is Kafka ordered?". It is: **which messages need to be ordered relative to each other, and do they always land in the same partition, in the right sequence, and get processed one after another?**

For almost every business system, the answer to the first part is "messages about the same entity". Events for order 42 must be processed in order. Whether order 42's events interleave with order 43's does not matter. That observation is what makes Kafka scale: you only need order *per key*, and a key maps to one partition.

## The journey of an ordered message

[![Five stages from database to handler, each with the way it can reorder messages and its fix](https://hunggithubuser.github.io/reliable-backend/blog/img/ordering-journey.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/ordering-journey.svg)

Order can break at each numbered step. The sections below take them one at a time.

### 1. Before Kafka: the order you write in

If two events are written by two different requests, their "order" is whatever the database decided. With the transactional outbox, the order that matters is the version order of each entity's events, not the timestamp on the outbox row (`created_at default now()` is the transaction's start time, so rows from concurrent transactions can become visible out of timestamp order). In [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the example service behind this series, events are appended with an optimistic version check per order: the database enforces a unique `(stream_id, version)`, so two concurrent writers cannot both append version 3 of the same order. One of them fails and retries on top of the other's result. There is exactly one sequence per order, and the outbox rows follow it.

Without such a check, two concurrent requests can both read version 2, both decide something, and both write. That is not an ordering problem Kafka can fix, because the conflict happened before Kafka saw anything. The next article in this series covers optimistic concurrency in detail.

### 2. The relay: one at a time, stop at the first failure

The outbox relay reads unpublished rows in a stable order and publishes them:

```sql
select id, stream_id, type, payload::text
from outbox
where published_at is null
order by seq
limit $1
for update skip locked
```

Two properties protect order here. Rows are published in `seq` order, an identity column, so in the order they were inserted. And the relay **stops at the first failure**: if message 3 of 10 fails, messages 4 to 10 are not sent and nothing is marked, so a later message for the same order cannot overtake an earlier one during a broker outage.

The trap is scaling the relay out. `SKIP LOCKED` lets two relay instances pick different rows, which is good for throughput and bad for order: instance A takes `OrderPlaced` for order 42, instance B takes `OrderCancelled` for order 42, and B is faster. If you need more than one relay, partition the work by key, for example with `where (hashtext(stream_id::text) & 1) = 0` on one instance and `= 1` on the other (not `% 2`: `hashtext` can be negative, and in PostgreSQL `-7 % 2` is `-1`, so half the rows would match neither relay), or run one active relay with a standby.

### 3. The producer: retries and in-flight requests

A Kafka producer sends batches and may have several requests in flight to the same partition at once. If request 1 fails with a transient error and request 2 succeeds, a naive retry of request 1 appends it *after* request 2. Your messages are now reordered inside a single partition, which is the one place you thought order was guaranteed.

The fix is one setting:

```csharp
new ProducerConfig
{
    BootstrapServers = options.BootstrapServers,
    Acks = Acks.All,
    EnableIdempotence = true,   // broker drops producer retries, and keeps per-partition order
}
```

With idempotence enabled, the producer numbers each message per partition and the broker rejects anything out of sequence, so retries cannot reorder or duplicate within a partition. librdkafka (the library underneath `Confluent.Kafka`) also caps in-flight requests at a safe value automatically. Without idempotence, the old advice was `MaxInFlight = 1`, which preserves order at a large throughput cost. With it, you get order and throughput. There is little reason to run a producer without it.

### 4. The partition: keys, and the default that surprises everyone

The key decides the partition. Messages with the same key go to the same partition, so the key must be the thing you need ordered by. In reliable-orders it is the order id:

```csharp
await _producer.ProduceAsync(_topic, new Message<string, string>
{
    Key = m.StreamId.ToString(), // same order -> same partition -> ordered
    Value = m.Payload,
    Headers = ...
}, ct);
```

Three ways this goes wrong:

**No key.** A message without a key is spread across partitions for load balancing. Fine for logs and metrics, wrong for anything that has a "before" and "after".

**The wrong key.** Keying by customer id when you need per-order order works (all of a customer's orders are in one partition, so each order's events are too), but it creates hot partitions for big customers. Keying by order id when two orders interact, say a split shipment, loses the order between them. Choose the key from the consistency boundary of your domain: the entity whose events must not be reordered.

**Two producers, two partitioners.** This one catches mixed .NET and Java shops. The Java client's default partitioner hashes keys with murmur2. librdkafka, and therefore `Confluent.Kafka` in .NET, defaults to `consistent_random`, which hashes keys with CRC32 (see `partitioner` in the [librdkafka configuration reference](https://github.com/confluentinc/librdkafka/blob/master/CONFIGURATION.md)). **The same key can land on different partitions depending on which language produced it.** If a Java service and a .NET service both publish events for order 42 to the same topic, those events can end up in different partitions, and their relative order is gone.

If any non-librdkafka client produces to the same topic, align the partitioner explicitly:

```csharp
new ProducerConfig
{
    // Match the Java client's default, so the same key lands on the same partition
    Partitioner = Partitioner.Murmur2Random,
    ...
}
```

**Changing the partition count.** The partition for a key is a hash modulo the number of partitions. Add partitions, and many keys map somewhere new: about half when the count doubles, more otherwise. Order 42's next event goes to partition 7 while its earlier events, possibly still unconsumed, sit in partition 3. Kafka lets you add partitions but never remove them, so pick a count with headroom up front, and if you must increase it, do it when the topic is drained or when per-key order temporarily does not matter.

### 5. The consumer: where most ordering bugs actually live

Within a consumer group, each partition is assigned to exactly one consumer at a time, and `Consume()` returns its messages in order. The reliable-orders consumer handles each message fully, then stores its offset (the client commits stored offsets in the background), then takes the next:

```csharp
while (!ct.IsCancellationRequested)
{
    var result = consumer.Consume(ct);
    await HandleWithRetryAsync(result, ct);
    consumer.StoreOffset(result);
}
```

That loop is ordered. Here is what breaks it.

**Parallel handling.** The consumer is slow, so someone wraps the handler in `Task.Run` or a `Parallel.ForEachAsync` over a batch. Throughput goes up and per-key order disappears, because message 2 for order 42 can finish before message 1. Parallelism is fine, but only *across* keys. A common .NET design is to fan messages out to a fixed set of workers by key hash, using one `Channel<T>` per worker, so each key is always handled by the same worker in sequence:

```csharp
var workers = Enumerable.Range(0, 8)
    .Select(_ => Channel.CreateBounded<ConsumeResult<string, string>>(100))
    .ToArray();

// in the consume loop
var worker = workers[(int)((uint)result.Message.Key.GetHashCode() % workers.Length)];
await worker.Writer.WriteAsync(result, ct);
```

The hard part is offsets. Workers finish out of order across keys, so you can only commit up to the lowest offset that *every* earlier message has finished. That bookkeeping is easy to get subtly wrong, and Java teams have Confluent's Parallel Consumer library for it while .NET does not have an equivalent with the same maturity. Before building it, check whether more partitions and more consumer instances would give you the same throughput with the simple loop. Usually they would. If they would not, [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) builds and tests that bookkeeping.

**Retries that skip ahead.** The previous article showed non-blocking retries via retry topics: a failed message goes to `orders.retry.1m` and the consumer moves on. That is a deliberate trade of order for availability. If the failed message was `OrderPlaced` and the next is `OrderCancelled`, the cancellation is now processed first, against an order the consumer has never seen. Use retry topics only where each message stands alone, and park the whole entity, not just the message, where order matters.

I measured that trade in [a test of retry in place, pausing the partition and a retry topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html): with the retry topic, 25 or 26 newer events for the same key were handled before the one that failed.

**Rebalances.** When a consumer instance joins or leaves the group, partitions move. If instance A is still handling a slow message from partition 3 when the partition is reassigned to instance B, B starts from the last committed offset and may process the same message, and the ones after it, while A is still finishing. For a short window, two consumers handle the same key concurrently. Idempotency makes the duplicate harmless; the version check below makes the overlap harmless. Cooperative rebalancing (`PartitionAssignmentStrategy = CooperativeSticky`) reduces how often partitions move at all.

> **Try it yourself:** in the [interactive consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html), deliver Paid before Placed and watch a plain version check lose the payment, then switch to the versioned upsert.

## Designing so that order matters less

Every safeguard above can fail under some combination of deploys, outages and human error. The most robust systems therefore do two things: keep order where it is cheap, and make the consumer *tolerate* disorder where it is not.

### Carry a version and refuse to go backwards

If each event carries the version of the entity it describes, which an event-sourced system gives you for free, the consumer can apply only events that move forward:

```sql
insert into order_summaries (order_id, status, version)
values ($1, $2, $3)
on conflict (order_id) do update
set status = excluded.status, version = excluded.version
where order_summaries.version < excluded.version;
```

Note that this is an upsert, not a plain `update`. Go back to the opening story: `OrderCancelled` (version 2) arrives first. A plain `update ... where version < 2` finds no row and does nothing, and the late `OrderPlaced` then inserts a Placed order. The upsert instead creates the row as Cancelled at version 2, and when `OrderPlaced` (version 1) arrives, the `where` clause rejects it. An old event arriving late changes nothing. This turns "messages must arrive in order" into "late messages are ignored", which is a much weaker and much easier requirement. In the story, the row created by the early cancellation has no customer or amount yet, because those arrive with `OrderPlaced`. That is the general limitation: version checks do not handle a *gap*. If version 3 arrives before version 2, applying 3 and later ignoring 2 is fine for a status field but wrong if version 2 carried data that version 3 does not. For those cases, either make each event self-contained (carry the full state, not a delta) or buffer and wait for the gap to fill, with a timeout that alerts.

### Prefer state over deltas for read models

An event that says "status changed to Cancelled at 10:04:13" can be applied in any order if you keep the latest timestamp or version. An event that says "decrement stock by 1" cannot. Where you control the event design, prefer events that describe the resulting state, or at least carry enough to rebuild it, for consumers that only need the current picture.

### Do you need global order? Almost never

Occasionally someone asks for every event in the system to be processed in exact global order, and the usual answer is a topic with a single partition. That works, and it caps the whole pipeline at the throughput of one consumer, forever. Before accepting that, ask which pairs of events actually conflict. It is nearly always events about the same entity, and per-key order gives you that without the cap.

## Testing order

Ordering bugs appear under concurrency and failure, so tests have to create both:

- Publish a sequence of events for one key while the relay is made to fail partway, then recover, and assert the consumer saw them in sequence.
- Deliver an old event after a newer one and assert the read model did not go backwards.
- Run two consumer instances, force a rebalance mid-stream, and assert the final state is correct.

Running these against a real broker in a container matters here more than anywhere: in-memory fakes deliver everything instantly and in order, which is precisely the condition under which ordering bugs do not appear. The testing article later in this series covers the setup.

## Checklist

- [ ]  You can name the key whose events must stay in order, and every producer sets it.
- [ ]  Producers run with `EnableIdempotence = true` and `Acks = Acks.All`.
- [ ]  All producers to a topic use the same partitioner (set `Partitioner.Murmur2Random` in .NET if any Java client produces too).
- [ ]  The partition count has headroom; adding partitions is treated as an event that breaks per-key order.
- [ ]  The outbox relay publishes in order, stops at the first failure, and is not scaled out without partitioning by key.
- [ ]  Consumers process each key sequentially; any parallelism is across keys, with correct offset tracking.
- [ ]  Retry topics are used only for messages where order does not matter.
- [ ]  Consumers carry and check a version, so a late or replayed event cannot move state backwards.
- [ ]  Tests reorder and redeliver messages against a real broker.

The producer, relay and consumer discussed here are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

All Kafka articles on this site, grouped by where the problem happens: [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Measured: [what producer retries without idempotence did to 50 messages after a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html).

Correction, 23 December 2026: the relay query was `order by created_at, id`, which can swap events written in one transaction (rows of one transaction share `created_at`, and the id is random within a millisecond). It is now `order by seq`, an identity column. The consumer loop in section 5 showed a `Commit` per message; reliable-orders stores the offset and lets the client commit in the background.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
