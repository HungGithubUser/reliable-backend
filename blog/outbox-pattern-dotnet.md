# The outbox pattern in .NET without a framework (and the 3 bugs it prevents)

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-16
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html
- Summary: Your service saved the order but the event never reached Kafka. Here is a transactional outbox in plain ASP.NET Core, Npgsql and Confluent.Kafka, with tests.

Duong Quang Hung · 15 December 2026 (updated 16 December 2026: measured relay throughput) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Most event-driven .NET services I have worked on had this code somewhere:

```csharp
await db.SaveChangesAsync(ct);
await producer.ProduceAsync("orders", message, ct);
```

It works in every demo and on every developer laptop. In production it eventually does one of three wrong things:

1. **The save succeeds, the publish fails.** The broker is down for a minute, the pod restarts during a deploy, or the network blips. The order exists, but billing, email and the warehouse never hear about it. Nobody notices until a customer calls.
2. **You flip the order: publish first, then save.** Now the save fails (a constraint, a deadlock, a timeout) and the rest of the system acts on an order that does not exist.
3. **You wrap both in a retry.** The publish succeeded but the acknowledgement was lost, so the retry sends it again. Downstream, the customer is charged twice.

> **Try it yourself:** the [interactive outbox simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html) lets you crash the service and take Kafka down at each step, and shows which of these three bugs you get.

There is no ordering of "save" and "publish" that fixes this, because they are two different systems with no shared transaction. The transactional outbox removes the second system from the request path.

## The idea in one sentence

Write the outgoing message into a table **in the same database transaction** as the state change, and let a separate background process move rows from that table to the broker.

Either both the state change and the message are committed, or neither is. The "publish" becomes a plain `INSERT`.

[![Sequence diagram: the order service writes the order and the outbox row in one transaction; a background relay publishes to Kafka and marks the row](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-sequence.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-sequence.svg)

The request only writes to PostgreSQL. Everything that talks to Kafka happens later, in the relay.

All the code below comes from a small open-source service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders), which runs the whole flow with tests against real PostgreSQL and Kafka.

## Step 1: the table

```sql
create table outbox (
    id           uuid primary key,          -- the message id consumers deduplicate on
    stream_id    uuid        not null,      -- the Kafka key, so one order's events stay in order
    type         text        not null,
    payload      jsonb       not null,
    created_at   timestamptz not null default now(),
    published_at timestamptz null,
    seq          bigint generated always as identity   -- the relay's order: the order of the inserts
);
create index outbox_unpublished_seq on outbox (seq) where published_at is null;
```

The partial index keeps the relay's query fast, however many published rows pile up.

The relay orders by `seq`, not by `created_at, id`. `created_at` is the transaction's start time, so rows written in one transaction share it, and a version 7 UUID is random within one millisecond. With that order, a test that appends 5 events in one transaction, 200 times, had 18, 70 and 103 of the 200 relayed out of order in three runs ([OutboxOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OutboxOrderTests.cs)).

## Step 2: write state and message in one transaction

The service is event-sourced, so the "state change" is an insert into an `events` table. The same idea works for an EF Core `SaveChanges`, as long as both writes share one connection and one transaction.

```csharp
await using var conn = await db.OpenConnectionAsync(ct);
await using var tx = await conn.BeginTransactionAsync(ct);

foreach (var e in events)
{
    version++;
    await InsertEvent(conn, tx, streamId, version, e, ct);   // unique (stream_id, version)
    await InsertOutbox(conn, tx, Guid.CreateVersion7(), streamId, e, ct);
}

await tx.CommitAsync(ct);
```

If anything throws before `CommitAsync`, PostgreSQL rolls back both inserts. The repo has a test for exactly that: a concurrent write fails on the version constraint, and afterwards there is still exactly one event and one outbox row.

## Step 3: the relay

A `BackgroundService` reads the unpublished rows, publishes them, and marks them:

```csharp
var batch = await Query(conn, tx, """
    select id, stream_id, type, payload::text
    from outbox
    where published_at is null
    order by seq
    limit $1
    for update skip locked
    """);

foreach (var message in batch)
    await publisher.PublishAsync(message, ct);   // stops at the first failure

await MarkPublished(conn, tx, batch.Select(m => m.Id));
await tx.CommitAsync(ct);
```

Five details matter here:

- **`FOR UPDATE SKIP LOCKED`** lets a second relay instance skip the rows the first one is busy with, instead of publishing them twice or waiting. It is a safety net for an accidental second instance, not a scaling strategy: two relays can publish events of the same order in parallel, which breaks per-order ordering (see the trade-offs below).
- **Stop at the first failure.** If message 3 of 10 fails, messages 4 to 10 are not sent either, and nothing is marked. With a single relay, per-order ordering survives a broker outage.
- **Mark after publishing, never before.** If the process dies between publish and mark, the rows are published again on restart. That is deliberate: it is the safe direction.
- **A sequence number is insert order, not commit order.** For one order that is still the right order here: its transactions insert the event first, and the unique `(stream_id, version)` makes a second writer wait there until the first has committed. Without such a constraint, two writers to one order can take their numbers in either order.
- **Ask for unpublished rows, never for rows newer than the last one.** Ids are handed out at insert but rows appear at commit, so a relay that remembers the highest id it published skips rows that commit late, silently. Details and tests: [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

When the broker is down, the relay backs off exponentially (up to 10 s) and the outbox simply grows. Requests keep succeeding, because they never talk to Kafka.

On the producer side, a few settings do a lot of work:

```csharp
new ProducerConfig
{
    Acks = Acks.All,            // wait for all in-sync replicas
    EnableIdempotence = true,   // broker drops the producer's own retries
    MessageTimeoutMs = 30_000,  // default is 5 minutes; the relay's transaction stays open while a publish hangs
    LingerMs = 0,               // this relay awaits every message: don't wait 5 ms to fill a batch
}
```

and the message key is the order id, so all events of one order land on the same partition, in order. `LingerMs = 0` looks like a detail; the next section shows it is the biggest number in this article.

## How fast is this relay? Measured

I drained a backlog of 10,000 outbox rows (2,000 orders, 5 events each) into a real Kafka broker with `acks=all` and the idempotent producer, two runs per setting. Kafka and PostgreSQL ran in local Docker containers on a 16-core machine, so the network round trip was well under a millisecond. The benchmark is in the repo ([RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs)), so you can run it on your own hardware.

| Relay | linger.ms | Throughput |
|---|---|---|
| Await every message | 5 (librdkafka default) | 169–176 msg/s |
| Await every message | 0 | 3,700–4,500 msg/s |
| Pipelined, batch of 100 | 5 | 12,200–13,100 msg/s |
| Pipelined, batch of 500 | 5 | 41,200–46,100 msg/s |

Two things surprised me:

- **The default costs 5 ms per message.** librdkafka waits up to `linger.ms` (5 ms by default since 1.5) to fill a batch. A relay that awaits each `ProduceAsync` never has a second message to add, so it waits the full 5 ms every time: 10,000 messages took almost a minute. Setting `LingerMs = 0` made it about 20 times faster and changed nothing about ordering or delivery. If your outbox relay awaits each message, this is a one-line fix (the details: [One line took my .NET outbox relay from 170 to 4,000 Kafka messages a second](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)).
- **Pipelining is faster again, but it is not free.** Queuing the whole batch with `ProduceAsync` and then awaiting all delivery reports lets librdkafka pack many messages into one request: 3 to 10 times faster than the tuned sequential relay. The idempotent producer keeps per-partition order with several requests in flight, and a test checks that on a real broker. The catch is the broker outage: if Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1, queued a moment later, still gets through once the broker is back. The relay then publishes N again, after N+1. librdkafka's `enable.gapless.guarantee` setting sounds like the cure, but its own documentation says timeouts are not covered.

So the relay in the repo awaits every message with `linger.ms=0` by default, and pipelining is a switch (`Kafka:PipelinedPublish`) for systems whose consumers can handle that rare reordering, for example because they check a per-order version. On a real network the sequential numbers fall with the round trip (at 1 ms, expect well under 1,000 msg/s), while pipelining barely notices it. That is the point where the switch starts to pay off.

Throughput is one half; latency is the other. A relay that polls every 200 ms lets the median row wait about 100 ms before it is picked up. Waking it with PostgreSQL LISTEN/NOTIFY, as the repo's relay does by default, brings that wait under a millisecond, at a cost for concurrent writers: [Outbox relay latency: polling vs LISTEN/NOTIFY, measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html).

## Step 4: accept that it is at-least-once

The outbox guarantees that a message is sent **at least** once. The relay crashing after publishing, or a consumer rebalancing before committing its offset, both cause redelivery. So the consumer must make duplicates harmless.

The simplest robust way: record the message id **in the same transaction** as the consumer's own side effect.

```csharp
var claimed = await Execute(conn, tx, """
    insert into processed_messages (consumer, message_id) values ($1, $2)
    on conflict do nothing
    """);

if (claimed == 0) return false;      // seen before: do nothing

await ApplyToReadModel(conn, tx, message);
await tx.CommitAsync(ct);
```

and commit the Kafka offset only **after** that transaction committed. A crash at any point means "process again", which the claim row turns into a no-op. It never means "lost".

## Testing it for real

Mocks hide exactly the failures this pattern exists for, so the tests run against real PostgreSQL and Kafka with [Testcontainers](https://dotnet.testcontainers.org/):

- the relay fails while the broker is down, the rows stay unpublished, and a later run publishes and marks them
- a redelivered message is applied once
- an end-to-end test sends HTTP commands, including a client retry, and waits until the Kafka-fed read model shows the paid order

The Orders.Tests project runs in about 8 minutes on a GitHub Actions runner.

## When you do not need this

- If nothing outside the database cares about the change, skip it.
- If you already use Wolverine, MassTransit or NServiceBus, they ship a battle-tested outbox. Turn it on rather than writing your own. Knowing what it does underneath still helps you debug it.
- If you can tolerate occasionally lost notifications (an analytics ping, say), a plain publish may be fine.

## Trade-offs

- **Latency.** A relay that only polls adds about half its interval (100 ms at 200 ms). The repo's relay is woken by PostgreSQL `LISTEN/NOTIFY` by default and polls every 5 s as a fallback; logical replication (Debezium) is the other option.
- **Cleanup.** Published rows need archiving or deleting on a schedule. The repo's [OutboxCleanup](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxCleanup.cs) deletes rows published more than 7 days ago in batches of 1,000, and never touches unpublished rows: an old unpublished row is something to alert on, not garbage.
- **Locks held during network calls.** This relay keeps its transaction, and the row locks, open while it talks to Kafka, one round trip per message. With `linger.ms=0` that is a few thousand messages a second on a fast network, which covers most services. Pipelining the batch is much faster and keeps locks shorter, but it can reorder one order's events after a long broker outage (see the measurements above).
- **Several relays and strict ordering.** `SKIP LOCKED` spreads the work, but two relays can then publish events of the same order in parallel. Run one relay, or partition the outbox by key.

## Checklist

- [ ]  State change and outgoing message are written in **one database transaction**; nothing calls the broker inside a request.
- [ ]  The relay publishes in order, stops at the first failure, and marks rows only after publishing.
- [ ]  A relay that awaits each message sets `linger.ms=0`; a pipelined relay has consumers that tolerate reordering after a broker timeout.
- [ ]  The relay backs off while the broker is down, and an alert fires if the oldest unpublished row is older than a few minutes.
- [ ]  Producers use `Acks = Acks.All` and `EnableIdempotence = true`; the message key is the entity id.
- [ ]  Only one relay publishes a given key at a time.
- [ ]  Published rows are cleaned up on a schedule.
- [ ]  Consumers are idempotent, because the relay delivers at least once.

The full code, with a diagram and the consumer side, is at **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reviews and part-time backend work. More at [hunggithubuser.github.io](https://hunggithubuser.github.io/).*

Related: [when an outbox publish fails: mark it done, stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), tested against a transient failure, a poison message and a broker outage.

Measured with Wolverine: [its durable outbox delivered 200 of 200 through a RabbitMQ outage](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html), and what its Inline and Buffered modes lost.

Correction, 23 December 2026: the relay query was `order by created_at, id`, which can swap events written in one transaction; the table now has a `seq` identity column and the relay orders by it. The producer settings now include `MessageTimeoutMs`: without it, a publish to an unreachable broker hangs for 5 minutes with the relay's transaction open.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
