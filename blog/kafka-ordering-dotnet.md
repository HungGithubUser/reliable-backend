# Ordering with Kafka in .NET: partitions, keys and what "in order" really means

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html
- Summary: Kafka keeps order only inside one partition. Use the same key and partitioner, publish and handle one at a time, and check a version in the consumer.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

An order is placed and then cancelled a few seconds later. Downstream, the read model shows the order as **Placed**, so the warehouse ships an order the customer already cancelled. How can that happen when every component was "ordered"?

**Kafka keeps order inside one partition, and nowhere else.** The database wrote the two events in sequence, and the consumer handles one message at a time. Still the read model received `OrderCancelled` first. Its update found no row to cancel and changed nothing. Then `OrderPlaced` arrived and inserted the order as Placed, where it stays. To keep the events of one order in sequence:

- give them the same key, from producers that use the same partitioner;
- publish and handle them one after another, also during retries;
- let the consumer [check a version](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version), so that an event arriving late cannot undo a newer one. Written as an upsert, that check keeps the order Cancelled.

This applies to any .NET service that publishes events about one entity to Kafka with `Confluent.Kafka`. Order can quietly break in five places between your database and your consumer. The sections below take them in the order a message meets them.

## Kafka promises order within one partition, and nothing more

**Messages in a single partition are stored, and delivered to a consumer, in the order they were appended.** That is the whole guarantee. There is no order across partitions or topics, and none in which your code *finishes* handling messages. A topic with twelve partitions is twelve independent ordered logs, not one.

So the practical question is: **which messages need to be ordered relative to each other, and do they always land in the same partition, in the right sequence, and get processed one after another?**

For almost every business system, the first answer is "messages about the same entity". Events for order 42 must be processed in order; whether they interleave with order 43's does not matter. You only need order *per key*, and a key maps to one partition. That is what lets Kafka scale.

## The five places where order can break

[![Five stages from database to handler, each with the way it can reorder messages and its fix](https://hunggithubuser.github.io/reliable-backend/blog/img/ordering-journey.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/ordering-journey.svg)

Order can break at each numbered step.

| Place | Without protection, measured | Protection |
|---|---|---|
| [1. Two requests](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#before-kafka-two-requests-write-at-the-same-time) | Not measured here | A unique version per entity in the database |
| [2. The relay](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#the-relay-publish-one-at-a-time-stop-at-the-first) | Two relays: 194 to 198 of 200 orders out of order | One relay at a time, or one per group of keys (0 of 200) |
| [3. The producer](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#the-producer-a-retry-can-land-after-a-later) | 50 sends to a frozen broker: 52 messages, out of order [in 2 of 3 runs](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html) | `EnableIdempotence = true`: 50 messages, in order, in 3 of 3 runs |
| [4. The partition](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#the-partition-the-key-decides-and-net-and-java-can) | From 3 to 6 partitions: [508 of 1,000 keys moved](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html). Two partitioners: 839 of 1,000 keys differ | One partitioner, and drain before you add partitions |
| [5. The consumer](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#the-consumer-most-ordering-bugs-live-here) | Events out of order: 93 to 113 of 200 orders ended with the wrong status | One message per key at a time, and [a version check](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version) (0 of 200 wrong) |

**Tested and not tested.** This page is the overview. The relay, the producer retry, the partitioner, the partition count, the parallel consumer and the parking of a failed order are tested against real PostgreSQL and a real Kafka broker (Confluent.Kafka 2.16.0, Kafka 3.7), in reliable-orders and in the posts linked from each section. The split of the relay by hash has its own test, described below. The version check and the worker sketch in section 5 have their own tests against the same versions, 3 runs each. The read model in reliable-orders has no version check; it relies on steps 1 to 5 to keep order.

## 1. Before Kafka: two requests write at the same time

If two requests write two events, their "order" is whatever the database decided. Without a version check, both can read version 2, both decide something, and both write. Kafka cannot fix a conflict that happened before it saw anything.

In [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the example service behind this series, events are appended with an optimistic version check per order. The database enforces a unique `(stream_id, version)`, so two concurrent writers cannot both append version 3 of the same order. One fails and retries on top of the other's result. There is exactly one sequence per order, and the outbox rows follow it. More on this: [optimistic concurrency](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html).

With the [transactional outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), the order that matters is this version order, not the timestamp on the outbox row. `created_at default now()` is the transaction's start time, so rows from concurrent transactions can become visible out of timestamp order.

## 2. The relay: publish one at a time, stop at the first failure

The outbox relay reads unpublished rows in a stable order and publishes them:

```sql
select id, stream_id, type, payload::text
from outbox
where published_at is null
order by seq
limit $1
for update skip locked
```

Two properties protect order here:

- Rows are published in `seq` order, an identity column, so in the order they were inserted. A row whose transaction commits late is published late. For two events of one order that cannot happen, because of the version check in step 1 ([sequence ids and commit order in PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html)).
- The relay **stops at the first failure**. If message 3 of 10 fails, messages 1 and 2 are marked as published and 4 to 10 are not sent, so a later message for the same order cannot overtake an earlier one during a broker outage. Message 3 is sent again on the next pass, although Kafka may have stored it, and a crash before the marks are committed repeats the whole batch. So the consumer has to tolerate duplicates. One exception: a message that Kafka will never accept, for example because it is too large, would stop every order. [Park that message](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#park), and hold back only the later ones of its order. Never park because of an outage.

### Two relays at once break order, and every replica runs one

`SKIP LOCKED` lets two relay instances pick different rows. That is bad for order: instance A takes `OrderPlaced` for order 42, instance B takes `OrderCancelled` for order 42, and B is faster.

You get two relays without scaling out on purpose. A relay that is a hosted service runs in every replica, and in old and new pods side by side during a rolling deploy. So let one relay publish at a time, with the others as standby. reliable-orders takes a PostgreSQL advisory lock in each batch transaction, and a test with two relays checks the order: [one relay with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html).

If you need more than one, partition the work by key, for example with `where (hashtext(stream_id::text) & 1) = 0` on one instance and `= 1` on the other. In a test with 200 orders of 8 events, two relays without a split broke the order of 194 to 198 orders; with this split, none, and no row was left behind (3 runs each). Each half still needs one relay at a time, so give each half its own advisory lock: with two relays per half, 180 to 186 orders were out of order. Stop all relays before you change the number of parts, because old and new relays would overlap.

Do not use `% 2`: `hashtext` can be negative, and in PostgreSQL `-7 % 2` is `-1`. In the test, 288 to 408 of 1,600 rows matched neither relay and were never published.

## 3. The producer: a retry can land after a later message

A Kafka producer may have several requests in flight to the same partition at once. If request 1 fails with a transient error and request 2 succeeds, a naive retry of request 1 appends it *after* request 2. Your messages are now reordered inside a single partition, the one place you thought order was guaranteed.

The fix is one setting, `EnableIdempotence`, which is off by default in `Confluent.Kafka` 2.x:

```csharp
new ProducerConfig
{
    BootstrapServers = options.BootstrapServers,
    Acks = Acks.All,
    EnableIdempotence = true,   // broker drops duplicate retries, and keeps per-partition order
}
```

With it, the producer numbers each message per partition and the broker rejects anything out of sequence, so retries cannot reorder or duplicate within a partition. librdkafka (the library underneath `Confluent.Kafka`) also caps in-flight requests at 5 per connection.

The old advice was `MaxInFlight = 1`, which preserves order at a large throughput cost. There is little reason to run a producer without idempotence. Measured: [what producer retries without idempotence did to 50 messages after a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html).

Idempotence covers the retries librdkafka makes by itself. A message that your own code sends again after a timeout is a new message to the broker and can land behind newer ones. The version check below covers that for a status, but not for data that only the late message carries.

## 4. The partition: the key decides, and .NET and Java can disagree

Messages with the same key go to the same partition, so the key must be the thing you need ordered by. In reliable-orders it is the order id:

```csharp
await _producer.ProduceAsync(_topic, new Message<string, string>
{
    Key = m.StreamId.ToString(), // same order -> same partition -> ordered
    Value = m.Payload,
    Headers = ...
}, ct);
```

Four things go wrong here: no key, the wrong key, two partitioners, and a new partition count.

### No key, or the wrong key

A message without a key is spread across partitions. Fine for logs and metrics, wrong for anything that has a "before" and "after".

Choose the key from the consistency boundary of your domain: the entity whose events must not be reordered.

- Keying by customer id also keeps each order's events in order, because all of a customer's orders are in one partition. But it creates hot partitions for big customers.
- Keying by order id when two orders interact, say a split shipment, loses the order between them.

### Two producers, two partitioners

**The same key can land on different partitions depending on which language produced it.** This catches mixed .NET and Java shops.

The Java client's default partitioner hashes keys with murmur2. librdkafka, and therefore `Confluent.Kafka` in .NET, defaults to `consistent_random`, which hashes keys with CRC32 (see `partitioner` in the [librdkafka configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md)). If a Java service and a .NET service both publish events for order 42 to the same topic, those events can end up in different partitions, and their relative order is gone.

If any non-librdkafka client produces to the same topic, align the partitioner explicitly:

```csharp
new ProducerConfig
{
    // Match the Java client's default, so the same key lands on the same partition
    Partitioner = Partitioner.Murmur2Random,
    ...
}
```

On a topic that is already in use, this moves most keys to another partition. Change it like a partition count: [stop the producers and drain first](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html#safe).

### Adding partitions moves keys

The partition for a key is a hash modulo the number of partitions. Add partitions, and many keys map somewhere new: about half when the count doubles, more otherwise. Order 42's next event goes to partition 7 while its earlier events, possibly still unconsumed, sit in partition 3.

Kafka lets you add partitions but never remove them, so pick a count with headroom up front. If you must increase it, do it when the topic is drained or when per-key order temporarily does not matter. Drained means the producers are stopped too (with an outbox: the relay). The consumers need `AutoOffsetReset.Earliest`, or they can skip messages in the new partitions, even if the producers wait until the group owns them. Before you change that setting on a running group, [check its offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first): an old partition without a committed offset is then read from the start. Measured with 1,000 keys: [adding partitions and per-key order](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html).

## 5. The consumer: most ordering bugs live here

Within a consumer group, each partition is assigned to exactly one consumer at a time, and `Consume()` returns its messages in order. The reliable-orders consumer handles each message fully, then stores its offset (the client commits stored offsets in the background), then takes the next:

```csharp
// sketch: no error handling and no Close(); the full loop is in the post linked below
while (!ct.IsCancellationRequested)
{
    var result = consumer.Consume(ct);
    await HandleWithRetryAsync(result, ct);
    consumer.StoreOffset(result);
}
```

The consumer is configured with `EnableAutoOffsetStore = false`. Without it the client stores the offset before your handler runs, and [a crash can lose the message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html). That post has the full loop, with what to do when the handler throws.

That loop is ordered. Three things break it.

### Parallel handling

The consumer is slow, so someone wraps the handler in `Task.Run` or a `Parallel.ForEachAsync` over a batch. Throughput goes up and per-key order disappears, because message 2 for order 42 can finish before message 1.

Parallelism is fine, but only *across* keys. A common .NET design fans messages out to a fixed set of workers by key hash, with one `Channel<T>` per worker, so each key is always handled by the same worker in sequence:

```csharp
// sketch, not for production: it keeps the order per key, but loses messages on a crash and on a normal stop
var workers = Enumerable.Range(0, 8)
    .Select(_ => Channel.CreateBounded<ConsumeResult<string, string>>(100))
    .ToArray();

// in the consume loop
var key = result.Message.Key ?? "";   // a null key would throw on the next line
var worker = workers[(int)((uint)key.GetHashCode() % workers.Length)];   // the same within one process only
await worker.Writer.WriteAsync(result, ct);
```

The hard part is offsets. Workers finish out of order across keys, so you may only commit **the lowest offset still being handled**: every message before it is done. The sketch above leaves that out, so **do not use it as it is: it loses messages**. With the default settings the client commits every 5 seconds and again in `Close()`, including messages that still wait in a channel. Measured:

- **Killed, with a handler of 100 ms:** three kills lost 373 to 811 of 6,000 messages per run.
- **Killed, with a handler of 0 to 10 ms:** it depends on the moment. A random kill lost nothing in 8 of 9 cases. A kill right after a commit lost 92 to 230 messages in 8 of 9.
- **A normal stop** that calls `Close()` without waiting for the workers lost messages in all 18 stops.
- **A stop that waits for the workers** before `Close()` still lost one message in 17 of 18 stops: the token cancels `WriteAsync(result, ct)` while that message waits for a place in the channel.
- **The same stop without that token** lost nothing in 18 stops, but has two traps. If a handler throws, its worker ends, its channel fills up, and `WriteAsync` waits for ever: in 3 of 3 runs the program did not stop within 60 seconds, and 102 messages were lost. And full channels take time: with a handler of 200 ms the program was not done after 10 seconds, when `docker stop` kills it, and 53 to 200 messages were lost per stop.
- **The simple loop above** lost nothing in 9 kills.

In a test the sketch kept all 100 keys in order, as long as no partition moved. When a second instance joined while messages waited in the channels, 17 of 100 keys were out of order in 1 of 3 runs. Storing the offset of each finished message does not repair the sketch: killing the process three times then lost 20 to 181 of 6,000 messages.

**First check whether more partitions and more consumer instances would give you the same throughput with the simple loop.** Usually they would. If not, [Per-key parallel Kafka consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html) builds and tests the offset bookkeeping.

[KafkaFlow](https://farfetch.github.io/kafkaflow/docs/guides/consumers), a .NET library, has that bookkeeping built in: in [its source](https://github.com/Farfetch/kafkaflow/blob/4.2.0/src/KafkaFlow/Consumers/PartitionOffsets.cs) (4.2.0, March 2026) an offset waits until all earlier ones are done. By default, [a message whose handler throws also counts as done](https://github.com/Farfetch/kafkaflow/blob/4.2.0/src/KafkaFlow/Consumers/ConsumerWorker.cs), so handle failures inside the handler. In my test such a message was not retried, not even after a restart. Killing the process lost nothing, but a rebalance with `CooperativeSticky` and slow handlers did: see [the test results](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#libraries).

Kafka's newer share groups are not a way around this. They let more consumers than partitions share the work, but [records can be delivered out of order](https://cwiki.apache.org/confluence/display/KAFKA/KIP-932%3A+Queues+for+Kafka), also for one key. And Confluent.Kafka 2.16.0 has no share consumer: librdkafka has only [a preview in its C API](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#share-consumers-queues-for-kafka), not recommended for production.

### Retries that skip ahead

With [non-blocking retries](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), a failed message goes to a retry topic such as `orders.retry.1m` and the consumer moves on. That trades order for availability. If the failed message was `OrderPlaced` and the next is `OrderCancelled`, the cancellation is processed first, against an order the consumer has never seen.

Use retry topics only where each message stands alone. Where order matters, park the whole entity, not just the message. reliable-orders does that: while an order has an open dead letter, its later messages are parked behind it and replayed in order, and a test checks it.

### Rebalances

When a consumer instance joins or leaves the group, partitions move. With the loop above, a planned rebalance waits: instance A gives partition 3 away only at its next `Consume`, after the message it is handling, and until then the whole group waits. In my test, with a 60-second handler, a new instance waited until that handler was done in 3 of 3 runs, and a third consumer with another partition stood still too.

Two instances can still handle the same message, and the same key, at the same time: instance B starts from the last committed offset while A is still finishing. That happens in three cases, and I measured all three:

- the handler runs longer than `max.poll.interval.ms` ([5 minutes by default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html));
- A loses contact with the broker for longer than the session timeout, 45 seconds by default, counted from its last heartbeat. In 3 of 3 runs B started the message about 43 seconds after the cut, while A's handler was still running;
- your handlers run in the background while the loop keeps calling `Consume`.

[Idempotency](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) makes the duplicate harmless; the version check below makes the overlap harmless. Cooperative rebalancing (`PartitionAssignmentStrategy = CooperativeSticky`) moves only the partitions that change owner, but a running group [cannot be switched to it with a rolling deploy](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html). Nor can it move from there to the newer `group.protocol=consumer` that way.

> **Try it yourself:** in the [interactive consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html), deliver Paid before Placed and watch a plain version check lose the payment, then switch to the versioned upsert.

## Design the consumer so that order matters less

Every safeguard above can fail under some combination of deploys, outages and human error. So keep order where it is cheap, and make the consumer *tolerate* disorder where it is not.

### Carry a version and refuse to go backwards

If each event carries the version of the entity it describes, which an event-sourced system gives you for free, the consumer can apply only events that move forward:

```sql
insert into order_summaries (order_id, status, version)
values ($1, $2, $3)
on conflict (order_id) do update
set status = excluded.status, version = excluded.version
where order_summaries.version < excluded.version;
```

This is an upsert, not a plain `update`, and the opening story shows why. `OrderCancelled` (version 2) arrives first:

- A plain `update ... where version < 2` finds no row and does nothing, and the late `OrderPlaced` then inserts a Placed order.
- The upsert creates the row as Cancelled at version 2. When `OrderPlaced` (version 1) arrives, the `where` clause rejects it.

"Messages must arrive in order" becomes "late messages are ignored", a much weaker and easier requirement. In a test with 200 orders whose events arrived out of order, all 200 ended with the right status. Without the `where` clause, 93 to 113 were wrong.

**Is the table already in use? Add the column as `not null default 0`, then replace the consumers. The steps, tested:**

Add the column as `version int not null default 0`. With a nullable column the old rows have no version, the comparison is never true, and PostgreSQL ignores every new event for them without an error. In my test all 200 orders stayed at their old status. With `not null default 0` all 200 ended right.

That step does not need a stop. Add the column first, then replace the consumers one by one: with live events, nothing was lost in 3 of 3 runs. In the other order the new write fails with 42703 until the column is there, and a consumer that skips failed events loses them. Set a short `lock_timeout`, such as 1 second, and try again if it runs out. The `alter table` waits for every open transaction that has used the table, and the consumers wait behind it: 8 seconds in my test, until that transaction ended.

**If you already added a nullable column**, give it `default 0`, run `update order_summaries set version = 0 where version is null`, and then make it `not null`. The consumers can keep running: stopping them first gave the same result. My table had only 200 rows. On a large table, do the `update` in batches, and plan the last step for a quiet moment: PostgreSQL then reads the whole table, and nobody else can use it meanwhile (from its documentation, not measured). Use a `lock_timeout` here too. Without the default, the last step failed while an old consumer still added new orders.

After this repair new events work again, but the events that were ignored before the repair stay lost: all 200 orders kept the old status until their next event. To get them back, read the topic again from the beginning, if it still holds all events. With a new consumer group that repaired all 200 orders. On the way every order first went back to an older status, so let nothing act on the table until the consumer has caught up. A consumer that skips messages it has already handled will skip these too.

A row at version 0 accepts any event, also an old one that is delivered again. When I sent the first event of 200 orders once more, all 200 went back to Placed and stayed there until their next event. With the real versions filled in, none changed.

So fill in the real versions if you can, in this order:

1. Stop writing new events, but keep the outbox relay running until no row is unpublished. A parked row counts too. If the relay runs inside the service that writes, stop the writes and not the service. An event that is still in the outbox at step 3 is ignored later.
2. Let the consumer handle every event, also those in a retry topic or parked as dead letters. Then stop all its instances.
3. Add the column as above, and set each row to the newest version of its order in the event store.
4. Start the consumer with the new write, then the other services.

With events before and after the stop, these steps lost nothing in 3 of 3 runs. The version must be the one that the row has applied, so do not skip a stop. When I filled the column while the writers or the consumers were running, 6 to 78 of 200 orders ended with an old status. And when the old write, without a version, ran on after the fill, an old event that came again put all 200 orders back. If you cannot stop the writers, leave the old rows at 0.

### The limit: a version check does not handle a gap

In the story, the row created by the early cancellation has no customer or amount yet, because those arrive with `OrderPlaced`. They never come: the late event is ignored, also when it is delivered again. In general, if version 3 arrives before version 2, applying 3 and later ignoring 2 is fine for a status field but wrong if version 2 carried data that version 3 does not.

For those cases, either make each event self-contained (carry the full state, not a delta) or buffer and wait for the *gap* to fill, with a timeout that alerts.

### Prefer state over deltas for read models

An event that says "status changed to Cancelled at 10:04:13" can be applied in any order if you keep the latest timestamp or version. An event that says "decrement stock by 1" cannot. Where you control the event design, prefer events that describe the resulting state, or carry enough to rebuild it.

### Do you need global order? Almost never

The usual answer to a request for exact global order is a topic with a single partition. That works, and it caps the whole pipeline at the throughput of one consumer, forever. First ask which pairs of events actually conflict. It is nearly always events about the same entity, and per-key order gives you that without the cap.

## Test order by creating concurrency and failure

- Publish a sequence of events for one key while the relay is made to fail partway, then recover, and assert the consumer saw them in sequence.
- Deliver an old event after a newer one and assert the read model did not go backwards.
- Run two consumer instances, force a rebalance mid-stream, and assert the final state is correct.

Run these against a real broker in a container. In-memory fakes deliver everything instantly and in order, the one condition under which ordering bugs do not appear. The [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) covers the setup.

## Checklist

- [ ]  You can name the key whose events must stay in order, and every producer sets it.
- [ ]  `EnableIdempotence = true` on every producer (.NET default: `false`).
- [ ]  All producers to a topic use the same partitioner (set `Partitioner.Murmur2Random` in .NET if any Java client produces too). On a topic in use, that change is made only after stopping the producers and draining.
- [ ]  The partition count has headroom; adding partitions is treated as an event that breaks per-key order.
- [ ]  Only one outbox relay publishes at a time, also during a rolling deploy, and it stops at the first failure, except for a message that Kafka will never accept; `SKIP LOCKED` alone does not keep order.
- [ ]  Each key is processed in order; parallel consumers commit no further than the oldest unfinished message.
- [ ]  Retry topics are used only for messages where order does not matter.
- [ ]  Consumers carry and check a version, so a late or replayed event cannot move state backwards. The version column is `not null`.
- [ ]  Tests reorder and redeliver messages against a real broker.

The producer, relay and consumer discussed here are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**. The version check is not. All Kafka articles on this site, grouped by where the problem happens: [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Correction, 23 December 2026: the relay query was `order by created_at, id`, which can swap events written in one transaction (rows of one transaction share `created_at`, and the id is random within a millisecond). It is now `order by seq`, an identity column. The consumer loop in section 5 showed a `Commit` per message; reliable-orders stores the offset and lets the client commit in the background. The note on `% 2` said half the rows would match neither relay; it is about a quarter. The section on rebalances said that any rebalance can start a second copy of a message that is still being handled. With the loop shown here, a planned rebalance waits for the handler. 24 December 2026: the section on parallel handling said that .NET has no mature library for this bookkeeping. It now names KafkaFlow.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
