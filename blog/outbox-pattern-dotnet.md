# The outbox pattern in .NET without a framework (and the 3 bugs it prevents)

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html
- Summary: Save the order and its message in one transaction, let a relay publish it. C# code, the bugs it prevents, and four mistakes that still lose or swap messages.

Duong Quang Hung · 15 December 2026 (corrected 23 December 2026: [what changed](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#corrections)) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

This code works in every demo, and in production it loses messages:

```csharp
await db.SaveChangesAsync(ct);
await producer.ProduceAsync("orders", message, ct);
```

**If the process stops between those two lines, the order exists and nobody else ever hears about it.** The fix is a transactional outbox: write the message into a table in the same database transaction as the order, and let a background relay move it to the broker. Nothing is lost, but a message can arrive twice, so consumers must handle duplicates.

**Which one to choose:** if you already use Wolverine, MassTransit or NServiceBus, turn on the outbox they ship. With Wolverine on RabbitMQ, [turn on publisher confirms too](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#publisher-confirms): they are off by default, and without them a broker failure can lose messages. The price: a save can hang while the broker is frozen. If your team already runs Kafka Connect, [Debezium is usually the better relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html). Otherwise build a small one. You need four things:

1. [a table](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#table) for outgoing messages, with a sequence number;
2. [one transaction](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#write) for the state change and the message, also with EF Core;
3. [a relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#relay) that publishes in order and marks rows afterwards;
4. [consumers](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#consumer) that apply each message once.

The code comes from a small open-source service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders), which runs the whole flow with tests against real PostgreSQL and Kafka. The samples here are shortened.

**Already have an outbox?** Check it for these four mistakes:

| What the relay does | What goes wrong | Tested in |
|---|---|---|
| Marks a row as processed when the publish failed | A failure that happened once loses the message | [publish failures](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) |
| Asks for rows newer than the last id it published | A row that commits late is never published | [commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) |
| Orders by `created_at` | Events of one transaction can be swapped | [OutboxOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OutboxOrderTests.cs) |
| Runs on several instances with only `SKIP LOCKED` | Events of one order can be published out of order | [RelayConcurrencyTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayConcurrencyTests.cs) (order kept with the fix); [why, in step 3](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#relay) |

## The three bugs it prevents

1. **The save succeeds, the publish fails.** The broker is down for a minute, the pod restarts during a deploy, or the network blips. Nobody notices until a customer calls.
2. **You flip the order: publish first, then save.** Now the save fails (a constraint, a deadlock, a timeout) and the rest of the system acts on an order that does not exist.
3. **You wrap both in a retry.** The publish succeeded but the acknowledgement was lost, so the retry sends it again. Downstream, the customer is charged twice.

No order of "save" and "publish" fixes this, because they are two different systems with no shared transaction. The outbox takes the second system out of the request: the "publish" becomes a plain `INSERT`, and either both the state change and the message are committed, or neither is. It removes the first two bugs. The third becomes harmless once [consumers skip duplicates](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#consumer).

> **Try it yourself:** the [interactive outbox simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html) lets you crash the service and take Kafka down at each step, and shows which of these three bugs you get.

[![Sequence diagram: the order service writes the order and the outbox row in one transaction; a background relay publishes to Kafka and marks the row](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-sequence.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-sequence.svg)

The request only writes to PostgreSQL. Everything that talks to Kafka happens later, in the relay.

## Step 1: the table

```sql
create table outbox (
    seq          bigint generated always as identity primary key,  -- the relay's order: the order of the inserts
    id           uuid        not null unique,   -- the message id consumers deduplicate on
    stream_id    uuid        not null,          -- the Kafka key, so one order's events stay in order
    type         text        not null,
    payload      jsonb       not null,
    created_at   timestamptz not null default now(),
    published_at timestamptz null
);
create index outbox_unpublished_seq on outbox (seq) where published_at is null;
```

The partial index keeps the relay's query fast, however many published rows pile up.

### Order by a sequence, not by time

The relay orders by `seq`, not by `created_at, id`. `created_at` is the transaction's start time, so rows written in one transaction share it, and a version 7 UUID is random within one millisecond. That order swaps events of one transaction ([OutboxOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OutboxOrderTests.cs)).

`seq` is also the primary key, because [EF Core inserts rows in key order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#ef-core). reliable-orders itself has `id` as the key. That is safe there: it does not use EF Core, and sends one `INSERT` per event, in order.

## Step 2: write state and message in one transaction

The service is event-sourced, so the "state change" is an insert into an `events` table.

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

If anything throws before `CommitAsync`, PostgreSQL rolls back both inserts. The repo has a test for exactly that: a second write with the same version fails on the version constraint, and afterwards there is still exactly one event and one outbox row.

### With EF Core

Add the outbox row to the same `DbContext` as the change and call `SaveChanges` once: [one call is one transaction](https://learn.microsoft.com/en-us/ef/core/saving/transactions). Two traps:

- **Keep `seq` as the primary key.** EF Core inserts the rows of one `SaveChanges` in key order, not in the order you added them. With a version 7 UUID as the key, 196 to 199 of 200 saves with 5 rows each were numbered in the wrong order; with `seq`, none ([the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/OutboxRowOrderTests.cs), EF Core 10 on PostgreSQL 17).
- **`EnableRetryOnFailure` with your own transaction** can write a message for an order that does not exist: [how to retry it safely](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html).

## Step 3: the relay

A `BackgroundService` reads the unpublished rows, publishes them, and marks them:

```csharp
async Task<int> PublishBatchAsync(int batchSize, CancellationToken ct)
{
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var tx = await conn.BeginTransactionAsync(ct);

    // Every replica runs a relay. Only the one that gets this lock publishes; it is released when the transaction ends.
    // 42 is an example: use a number that nothing else in this database locks.
    if (!await TryLock(conn, tx, "select pg_try_advisory_xact_lock(42)")) return 0;

    var batch = await Query(conn, tx, """
        select id, stream_id, type, payload::text
        from outbox
        where published_at is null
        order by seq
        limit $1
        for update skip locked
        """, batchSize);
    if (batch.Count == 0) return 0;

    foreach (var message in batch)
        await publisher.PublishAsync(message, ct);   // throws at the first failure: nothing is marked

    await MarkPublished(conn, tx, batch.Select(m => m.Id));
    await tx.CommitAsync(ct);
    return batch.Count;
}

protected override async Task ExecuteAsync(CancellationToken ct)
{
    var delay = TimeSpan.FromMilliseconds(200);
    while (!ct.IsCancellationRequested)
    {
        try
        {
            var published = await PublishBatchAsync(100, ct);
            delay = TimeSpan.FromMilliseconds(200);
            if (published > 0) continue;             // drain the backlog first
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Outbox relay failed, retrying in {Delay}", delay);
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 10_000));
            continue;
        }
        await Task.Delay(200, ct);                   // nothing to do: poll again
    }
}
```

The small helpers are left out here. The complete relay is [OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs). To run its tests, clone the repo and run `dotnet test tests/Orders.Tests`. It needs Docker and the .NET 10 SDK, starts PostgreSQL and Kafka itself, and takes 11 to 17 minutes in CI.

These details matter:

- **One relay at a time.** Several replicas, or one rolling deploy, already give you two. `FOR UPDATE SKIP LOCKED` keeps them from publishing the same rows, but it does not keep the order: two relays can publish events of the same order in parallel. So the relay first calls `pg_try_advisory_xact_lock` in the same transaction, and a replica that does not get the lock skips the batch. If the machine that holds the lock vanishes without closing its connection, PostgreSQL keeps the lock for about two hours with Linux defaults, and nothing is published. The repo's relay therefore sets `tcp_keepalives_*` and `tcp_user_timeout` in the same transaction, and another replica takes over after about 31 seconds ([test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/VanishedRelayTests.cs)). All advisory locks in a database share the same numbers. If something else holds yours, such as a [leader election](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html), this relay publishes nothing and logs nothing.
- **Stop at the first failure.** If message 3 of 10 fails, messages 4 to 10 are not sent either, and nothing is marked. With a single relay, per-order ordering survives a broker outage. The next pass sends messages 1 and 2 again. Consumers that skip duplicates do not notice, but if message 3 can never be sent, it happens on every pass. This is the simple version; to avoid the repeats, [commit the rows that did go out](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#stop).
- **Decide what happens to a message that can never be published.** The relay above retries it forever, and every row behind it waits. The repo's relay parks a row that Kafka refuses as too large, holds back that order's later rows, and goes on with the other orders. [Stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) compares the choices.
- **Mark after publishing, never before.** If the process dies between publish and mark, the rows are published again on restart. That is deliberate: it is the safe direction.
- **A sequence number is insert order, not commit order.** For one order that is still the right order here: its transactions insert the event first, and the unique `(stream_id, version)` makes a second writer wait there until the first has committed. Without such a constraint, two writers to one order can take their numbers in either order.
- **Ask for unpublished rows, never for rows newer than the last one.** Ids are handed out at insert, but rows appear at commit, so a relay that asks for newer rows skips the ones that commit late: [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

### When the broker is down

The relay backs off exponentially (up to 10 s) and the outbox simply grows. Requests keep succeeding, because they never talk to Kafka. Catch the exception inside the relay's loop: since .NET 6, one that escapes a `BackgroundService` [stops the whole host](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling) by default.

### Producer settings

```csharp
new ProducerConfig
{
    Acks = Acks.All,            // wait for all in-sync replicas
    EnableIdempotence = true,   // broker drops the producer's own retries
    MessageTimeoutMs = 30_000,  // default is 5 minutes; the relay's transaction stays open while a publish hangs
    LingerMs = 0,               // this relay awaits every message: don't wait 5 ms to fill a batch
}
```

The message key is the order id, so all events of one order land on the same partition, in order. Do not leave out `LingerMs = 0`: [it made this relay more than 10 times faster](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#throughput).

`Acks.All` waits only for the replicas that are in sync at that moment. Set `min.insync.replicas` to 2 on a topic with 3 replicas: [the default is 1](https://kafka.apache.org/39/generated/topic_config.html), so one broker's copy can be enough to mark the row as published.

With idempotence on, a rare error can be fatal (`Error.IsFatal`), and that producer [cannot send any more](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#fatal-producer-errors) (from the docs, not tested). Create a new producer then, or the relay fails on every pass until a restart.

## How fast is this relay? Measured

I drained a backlog of 10,000 outbox rows into a real Kafka broker with `acks=all`, in six runs on GitHub's machines (4 virtual processors), each setting twice per run. Kafka and PostgreSQL ran in containers on the same machine, so the network round trip was well under a millisecond ([RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs)):

| Relay | linger.ms | Throughput |
|---|---|---|
| Await every message | 5 (librdkafka default) | 176–189 msg/s |
| Await every message | 0 | 2,400–5,400 msg/s |
| Pipelined, batch of 100 | 5 | 10,200–12,800 msg/s |
| Pipelined, batch of 500 | 5 | 28,500–42,000 msg/s |

- **Set `LingerMs = 0` if your relay awaits each message.** Otherwise librdkafka waits 5 ms for a second message that never comes. That one line was more than 10 times faster and changes nothing about ordering ([the details](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)).
- **Pipelining is faster again, but it can reorder after an outage.** It queues the whole batch and then awaits all delivery reports. If Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1 still gets through. So it is off by default in the repo (`Kafka:PipelinedPublish`). Turn it on when one relay is too slow and your consumers check a per-order version.

### Latency: poll, or let PostgreSQL wake the relay

A relay that only polls adds about half its interval: at 200 ms, the median row waits about 100 ms before it is picked up. PostgreSQL `LISTEN/NOTIFY`, the default in the repo with a poll every 5 s as a fallback, brings that down to about 1 ms. But it makes your commits wait for each other, which put a ceiling of about 1,000 commits a second on my machine: [polling vs LISTEN/NOTIFY, measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html). Start with polling if you are not sure. Logical replication is the other option: [polling vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html).

## Step 4: accept that it is at-least-once

The outbox guarantees that a message is sent **at least** once. The relay crashing after publishing, or a consumer rebalancing before committing its offset, both cause redelivery. So the consumer must make duplicates harmless.

The simplest robust way: record the message id **in the same transaction** as the consumer's own side effect.

```csharp
var claimed = await Execute(conn, tx, """
    insert into processed_messages (consumer, message_id) values ($1, $2)
    on conflict do nothing
    """, consumerName, message.Id);

if (claimed == 0) return false;      // seen before: do nothing

await ApplyToReadModel(conn, tx, message);
await tx.CommitAsync(ct);
return true;
```

Turn off auto-commit, and commit the Kafka offset only **after** that transaction committed. A crash at any point then means "process again", never "lost", and the claim row turns the repeat into a no-op. What to do with a side effect outside your database, or a message that keeps failing: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## Testing it for real

Mocks hide exactly the failures this pattern exists for. The tests use real PostgreSQL and Kafka with [Testcontainers](https://dotnet.testcontainers.org/): one freezes the broker and checks that an order placed meanwhile is delivered later, another sends the same message twice and checks that it is applied once.

## When you do not need this

- If nothing outside the database cares about the change, skip it.
- If you can tolerate occasionally lost notifications (an analytics ping, say), a plain publish may be fine.

## Clean up published rows

Published rows need archiving or deleting on a schedule. The repo's [OutboxCleanup](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxCleanup.cs) deletes rows published more than 7 days ago in batches of 1,000, and never touches unpublished rows: an old unpublished row is something to alert on, not garbage.

## Checklist

- [ ]  State change and outgoing message are written in **one database transaction**; nothing calls the broker inside a request.
- [ ]  The relay publishes in order, stops at the first failure, and marks rows only after publishing.
- [ ]  A relay that awaits each message sets `linger.ms=0`; a pipelined relay has consumers that tolerate reordering after a broker timeout.
- [ ]  The relay backs off while the broker is down, and an alert fires if the oldest unpublished row is older than a few minutes.
- [ ]  Producers use `Acks = Acks.All` and `EnableIdempotence = true`, the topic has 3 replicas and `min.insync.replicas` of 2 (with only 2 replicas, losing one broker stops publishing to its partitions), and the message key is the entity id.
- [ ]  Only one relay publishes a given key at a time.
- [ ]  Published rows are cleaned up on a schedule.
- [ ]  Consumers are idempotent, because the relay delivers at least once.

The full code, with a diagram and the consumer side, is at **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reviews and part-time backend work. More at [hunggithubuser.github.io](https://hunggithubuser.github.io/).*

Related: [when an outbox publish fails: mark it done, stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), tested against a transient failure, a poison message and a broker outage.

Measured with Wolverine: [its durable outbox delivered 200 of 200 through a RabbitMQ outage](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html), and what its Inline and Buffered modes lost.

Correction, 23 December 2026: the relay query was `order by created_at, id`, which can swap events written in one transaction; the table now has a `seq` identity column and the relay orders by it. The producer settings now include `MessageTimeoutMs`: without it, a publish to an unreachable broker hangs for 5 minutes with the relay's transaction open.

Second correction, 23 December 2026: the throughput table was first measured on a PostgreSQL started by Testcontainers for .NET, which turns off `fsync`, `full_page_writes` and `synchronous_commit` by default. The table now has a new measurement with all three on. The settings changed little: in the same session, only the pipelined relay with batches of 100 was clearly slower with them on. All numbers are lower than in the first version because the machine was busier.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
