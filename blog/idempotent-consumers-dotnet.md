# Idempotent consumers in .NET: making at-least-once delivery safe

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html
- Summary: Insert the message id under a unique key in the same transaction as the change; if it exists, skip. Why a separate Redis "seen" store is not enough.

Duong Quang Hung · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture a payment service that consumes `OrderPaid` events and sends the customer a receipt. One Friday, a deploy rolls through the consumer pods. On Monday, support has forty tickets from customers who got two receipts, and three who were refunded twice by a downstream job that also listens to those events. Nothing crashed. No error was logged.

What happened is ordinary. A pod processed a batch of messages, then received the shutdown signal before it committed its Kafka offsets. Another pod took over the partitions, started from the last committed offset, and processed the same messages a second time.

This is not a bug in Kafka or in the consumer. If messages must never be lost, some will arrive more than once, so the consumer has to make the second delivery harmless. In short:

- **[For database writes](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#processed-messages):** insert the message id into a table with a unique key, in the same transaction as the change. If the insert affects no row, skip the message.
- **[For calls to another system](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys)**, such as a refund or an email: send an idempotency key derived from the message id.
- **[Not a separate "seen" store](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#seen-store)** such as Redis: a crash between the two writes repeats or loses a message.
- **[Commit the Kafka offset after the transaction](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#offsets)**, never before. On RabbitMQ the same goes for [the ack](https://www.rabbitmq.com/docs/confirms).

The examples use Kafka and PostgreSQL, from the example service [reliable-orders](https://github.com/HungGithubUser/reliable-orders). To see it first, the [interactive consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html) redelivers a message after a crash, swaps two events and replays an old one, and shows what four consumer designs do with each.

## Why "exactly once" is the wrong goal

A consumer can choose between two delivery guarantees:

- **At most once.** Commit the offset first, then process. A crash after the commit loses the message.
- **At least once.** Process first, then commit the offset. A crash after processing but before the commit delivers the message again.

There is no third option, because the acknowledgement and the processing happen in two different places, and the two cannot commit together. (Confluent.Kafka's default gives neither guarantee: it can commit an offset before you processed the message, [tested here](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html).) The [transactional outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) meets the same limit on the publishing side and also chooses at-least-once.

"But Kafka has exactly-once semantics." It does, for one case. Kafka transactions make a *read from Kafka, write to Kafka* step atomic: the consumed offsets and the produced messages commit together. When your consumer writes to PostgreSQL, calls a payment API or sends an email, that side effect is outside the Kafka transaction, and you are back to at-least-once.

So the useful goal is **effectively once**: messages may be delivered more than once, but they take effect once.

```
          delivered            applied
msg A ──► consumer ──► DB      ✔ once
msg A ──► consumer ──► (skip)  ✔ duplicate is harmless
```

A consumer that makes the second delivery a no-op is idempotent.

## Four ways to be idempotent

Not every handler needs the same machinery. In rough order of preference:

### 1. Operations that are idempotent by nature

Some writes can be repeated without changing the result:

```sql
update order_summaries set status = 'Paid' where order_id = $1;
```

Run that twice and the order is still paid. Setting a value is idempotent; adding to a value is not:

```sql
update accounts set balance = balance - $2 where id = $1;   -- run twice, charged twice
```

When you can model a handler as "set state to X" instead of "change state by Y", do. It needs no extra table or key. But it has two traps:

- **It only holds while messages arrive in order.** Replay an old `OrderPaid` after a newer `OrderCancelled`, and "set to Paid" overwrites the cancellation.
- **It covers only the update.** If the handler also sends an email, the email can still go out twice.

### 2. Conditional writes with a version

If each event carries the version of the entity it describes, the consumer can refuse anything that is not newer than what it has:

```sql
update order_summaries
set status = $2, version = $3
where order_id = $1 and version < $3;
```

Duplicates and stale events both update zero rows, so for a status this also fixes the ordering trap above, and it needs no extra table. It is not enough if a late event carries data that the newer one does not have, such as a new address: the event is skipped, and that data is lost without an error (5 of 5 runs in a small test). Then put the full state in every event, or [wait for the missing version](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version). Make the `version` column `not null`: on a row without a version the comparison is never true, and every event is ignored without an error ([tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version)). If the row may not exist yet when an event arrives, use an upsert with the same version condition; the [ordering article](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) shows why a plain update is not enough.

It works well for read models fed by an event-sourced system, where every event already has a stream version. It does not work when messages are not versioned per entity, or when the handler's effect is not a single row.

### 3. A processed-messages table in the same transaction

This is the general solution. Every message carries a unique id. Before applying a message, the consumer records the id in a table, **in the same database transaction as the side effect**:

```sql
create table processed_messages (
    consumer     text not null,
    message_id   uuid not null,
    processed_at timestamptz not null default now(),
    primary key (consumer, message_id)
);
```

```csharp
await using var conn = await db.OpenConnectionAsync(ct);
await using var tx = await conn.BeginTransactionAsync(ct);

await using (var claim = new NpgsqlCommand(
    "insert into processed_messages (consumer, message_id) values ($1, $2) on conflict do nothing", conn, tx))
{
    claim.Parameters.Add(new NpgsqlParameter { Value = ConsumerName });
    claim.Parameters.Add(new NpgsqlParameter { Value = messageId });
    if (await claim.ExecuteNonQueryAsync(ct) == 0)
    {
        return false; // already processed; the transaction rolls back on dispose
    }
}

await ApplyToReadModel(conn, tx, message);
await tx.CommitAsync(ct);
return true;
```

This code is simplified from [the projector in reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/ReadModel/OrderSummaryProjector.cs).

**With EF Core** it is the same insert, in an explicit transaction around `SaveChangesAsync`:

```csharp
await using var tx = await db.Database.BeginTransactionAsync(ct);

var claimed = await db.Database.ExecuteSqlAsync(
    $"insert into processed_messages (consumer, message_id) values ({ConsumerName}, {messageId}) on conflict do nothing", ct);
if (claimed == 0) return false;   // already processed

// change your entities here; ExecuteUpdateAsync is also covered by this transaction
await db.SaveChangesAsync(ct);
await tx.CommitAsync(ct);
return true;
```

If you use `EnableRetryOnFailure`, EF Core refuses this transaction unless you wrap it in the retry strategy, and [every attempt needs an empty change tracker](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#fix). SQL Server has no `on conflict`: do a plain insert there, and treat [error 2627 or 2601](https://learn.microsoft.com/en-us/sql/relational-databases/errors-events/database-engine-events-and-errors-2000-to-2999) (duplicate key) from that insert as "already processed". It arrives as a `SqlException`, not a `DbUpdateException` (from the docs, not tested).

Walk through every place the process can die:

| Crash point | State after restart | On redelivery |
|---|---|---|
| Before the claim insert | nothing written | claim succeeds, message applied |
| After claim, before commit | transaction rolled back, nothing written | claim succeeds, message applied |
| After commit, before offset commit | claim row and effect both written | claim finds the row, message skipped |
| After offset commit | done | not redelivered |

In no row is the message applied twice or not at all. That only holds because the claim and the effect commit or roll back together.

Three details that are easy to get wrong:

- **The primary key includes the consumer name.** Two different consumers of the same message (a read model and an email sender) each need to process it once. A shared "seen" set would let the first one stop the second.
- **The insert is the check.** Do not `select` first and insert afterwards. Two instances can both see "not processed" and both proceed. `on conflict do nothing` plus the affected-row count is atomic.
- **An update that must change a row, but changes none, has to throw before the commit.** Otherwise an `OrderPaid` that arrives before its `OrderPlaced` is recorded as processed, and its effect is lost. (The projector in reliable-orders throws in that case, so the message is retried and then parked.) With the version condition from approach 2, zero rows is normal; do not throw there.

### 4. Idempotency keys passed downstream

When the side effect is a call to another system, such as a payment provider or an email API, your database transaction cannot cover it. Make the *other* system deduplicate, by sending a key it remembers:

```csharp
await payments.RefundAsync(new RefundRequest
{
    OrderId = evt.OrderId,
    Amount = evt.Amount,
    IdempotencyKey = $"refund:{messageId}",
});
```

Most serious payment APIs accept an idempotency key header and return the original result for a repeated key instead of acting again.

- **Derive the key from the message id**, never from a fresh `Guid.NewGuid()` per attempt, or every retry becomes a new request.
- **Check how long the other system remembers keys.** [Stripe can remove them after 24 hours](https://docs.stripe.com/api/idempotent_requests). A dead letter replayed next week is then a new refund.
- **Call before you commit the processed id.** If you commit first and crash before the call, the redelivery is skipped and the refund never happens.

If the downstream system does not support keys, you are left with recording "about to call" and "called" states around the call. After a crash between the two, you do not know whether the call happened. Discuss that with whoever owns that system.

## The common first mistake: a separate "seen" store

A very common first implementation keeps processed ids in Redis:

```csharp
if (await redis.KeyExistsAsync($"seen:{messageId}")) return;
await ApplyToDatabase(message);
await redis.StringSetAsync($"seen:{messageId}", "1", TimeSpan.FromDays(7));
```

It removes most duplicates in testing, but the id and the change now live in two systems:

- Crash after `ApplyToDatabase`, before the Redis write: the message is applied, not recorded, and applied again on redelivery.
- Swap the order (mark first, then apply) and a crash in between records a message that was never applied. It is now silently lost, which is worse than a duplicate.

Redis is fine as a cache in front of the real check, to avoid a database round trip for obvious duplicates. It cannot *be* the check, unless the side effect also lives in Redis and both happen in one atomic operation.

## Commit the offset after, not before

Idempotency handles duplicates. It does not help if the consumer loses messages, and the usual way to lose them is auto-commit. With the defaults, `EnableAutoCommit = true` and `EnableAutoOffsetStore = true`, the Kafka client commits offsets in the background on a timer, whether or not your handler finished. A crash after an auto-commit and before your transaction committed loses the message.

[![Sequence diagram: the consumer applies a message, crashes before committing the offset, receives it again, and skips it because the processed-messages insert affects zero rows](https://hunggithubuser.github.io/reliable-backend/blog/img/idempotent-redelivery.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/idempotent-redelivery.svg)

Committing the offset after the transaction can produce a duplicate. The processed-messages insert turns that duplicate into a no-op.

The simplest safe loop turns auto-commit off and commits each offset only after the handler's transaction committed:

```csharp
using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
{
    BootstrapServers = options.BootstrapServers,
    GroupId = options.ConsumerGroup,
    AutoOffsetReset = AutoOffsetReset.Earliest,
    EnableAutoCommit = false,
}).Build();

consumer.Subscribe(options.Topic);
try
{
    while (!ct.IsCancellationRequested)
    {
        var result = consumer.Consume(ct);
        await HandleWithRetryAsync(result.Message, ct);   // if this throws, the loop ends uncommitted and the message comes again
        consumer.Commit(result);
    }
}
finally
{
    consumer.Close();   // leave the group now; without it the partitions wait for the session timeout
}
```

In a `BackgroundService` on .NET 8 or 9, make `await Task.Yield();` the first line of `ExecuteAsync`. Without it, `Consume` [holds up the start of the host](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#blocking-before-the-first-await-no-longer-blocks) while the topic is empty.

Committing after every message costs throughput, because a synchronous commit is a round trip to the broker. For higher volumes, commit every N messages or every few hundred milliseconds. Because the handler is idempotent, committing *less* often is always safe: it only means more redelivery after a crash.

The consumer in reliable-orders leaves the commits to the client: it keeps `EnableAutoCommit = true`, sets `EnableAutoOffsetStore = false`, and calls `consumer.StoreOffset(result)` only after the handler returned, so only handled messages are committed.

## Poison messages: when retrying forever is the bug

A Kafka partition is processed in order. If one message fails every time (a payload the code cannot parse, a reference to an entity that will never exist), a naive retry loop blocks every message behind it on that partition, indefinitely.

So the consumer treats two kinds of failure differently:

- **The message fails:** retry a few times with exponential backoff, then park it in a dead-letter table and move on.
- **The database or the network fails:** that is not the message's fault and must not count. Wait and retry until the dependency is back, and never dead-letter. Without the first `catch` below, a simulated API outage of 20 seconds made my test park more than 200 of 300 healthy messages. With the database itself down nothing was parked, because the dead letters are in that same database: the insert failed as well, and the consume loop ended.

```csharp
var attempts = 0;
var outageRetries = 0;
while (true)
{
    try
    {
        // An earlier message of this entity is parked: park this one behind it, or it is applied out of order.
        if (message.Key is { } key && await HasOpenDeadLettersAsync(key, ct))
        {
            // Inserts only while an earlier message is still open, and locks that row, so a replay cannot finish in between.
            if (await ParkBehindOpenAsync(messageId, key, type, message.Value, ct)) return;
            if (await HasOpenDeadLettersAsync(key, ct)) return;   // an earlier delivery parked it already
            // Otherwise a replay has just resolved the last open message: handle this one.
        }

        var applied = await projector.HandleAsync(messageId, type, message.Value, ct);
        if (!applied) log.LogInformation("Skipped duplicate message {MessageId}", messageId);
        return;
    }
    catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
    {
        // The database or network is down: wait for as long as the outage lasts. Consumer lag is the alert.
        outageRetries++;
        var delay = TimeSpan.FromMilliseconds(Math.Min(200 * Math.Pow(2, Math.Min(outageRetries, 8)), 30_000));
        log.LogWarning(ex, "Dependency unavailable while handling {MessageId}, retrying in {Delay}", messageId, delay);
        await Task.Delay(delay, ct);
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        if (++attempts < MaxAttempts)
        {
            log.LogWarning(ex, "Attempt {Attempt} failed for {MessageId}", attempts, messageId);
            await Task.Delay(TimeSpan.FromMilliseconds(100 * Math.Pow(2, attempts)), ct);
            continue;
        }

        log.LogError(ex, "Dead-lettering {MessageId} after {Attempts} attempts", messageId, attempts);
        await InsertDeadLetter(messageId, message.Key, type, message.Value, ex.Message, ct);
        return;
    }
}

// Failures of the infrastructure, not of the message: connection refused or reset, timeouts, failover.
static bool IsTransient(Exception ex) => ex switch
{
    NpgsqlException { IsTransient: true } => true,
    PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => true,   // statement_timeout on the server: Npgsql does not call it transient
    TimeoutException => true,
    // An API you call is down or limits you. An SDK may throw its own exception type: add that too.
    HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout } => true,
    _ => ex.InnerException is { } inner && IsTransient(inner),
};
```

I ran this code and the commit loop above against a real Kafka broker and PostgreSQL, 3 runs per case. (The parking lines are newer. [A test in reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DeadLetterReplayTests.cs) covers them.) Every message took effect once: after a SIGKILL between the database commit and the offset commit, with two copies handling the same message at once, and with the database stopped for 25 seconds. Without the processed-messages insert, some messages were applied twice in every run.

If one copy freezes inside its transaction, the other waits until it wakes up: the claim row is locked. `idle_in_transaction_session_timeout` on the server should limit that wait (not tested here). Set it longer than your slowest handler.

One message can also look like an outage: a query that is always too slow for it ends in a timeout, and this loop would repeat it forever. Before you wait without a limit, [check that the database is really down](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).

This loop does not poll Kafka while it waits. An outage longer than `max.poll.interval.ms` (5 minutes by default) costs the consumer its partitions. The next commit then throws, which ends the consume loop above, so something has to start the consumer again. The message comes again, and the processed-messages table skips it if it was applied. See [what happens when a handler is too slow](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

`messageId` and `type` come from the Kafka headers. Dead-letter a message whose headers are missing or invalid: if reading them throws outside this loop, the consumer stops at that message after every restart.

If the dead-letter table is in PostgreSQL, two things make a statement fail every time, which blocks the partition: a NUL character in any text you send (payload, key, type, error, and the key in a lookup), and a missing payload in a `text not null` column. Replace the NUL characters in all those texts, and store an empty text for a missing payload. Replacing characters damages a binary payload, so read that as `byte[]` and keep it in a `bytea` column. Payloads written by Confluent's Schema Registry serializers are such a case: they start with a NUL byte.

### Park later messages behind a dead letter

Dead-lettering keeps the partition moving, but later events for the same order may depend on the parked one. If they do not fail too, they are applied out of order. So while an order has an open dead letter, the parking lines at the top of the loop park its later messages as well, and you can replay them in order. If the parked message was itself waiting for a later one, replay that one first. The replay in reliable-orders does this for an `OrderPaid` or `OrderCancelled` that arrived before its `OrderPlaced` ([tested](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DeadLetterReplayTests.cs)).

A check followed by a plain insert is not enough: if a replay finishes between the two, the message stays parked and nobody replays it. `ParkBehindOpenAsync` does both in one statement, with a row lock ([its SQL](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs), and [the table it needs](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters)). Store the message key with each dead letter, and insert it with `on conflict do nothing`, because a crash before the offset commit repeats the insert.

A dead-letter table needs an owner, an alert when it is not empty, and a way to replay its rows once the cause is fixed. Because the handler is idempotent, replaying a message that was already applied does no harm. The next article in this series goes deeper into [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## How long do you keep processed ids?

The `processed_messages` table grows by one row per message per consumer. You can delete old rows, but only rows older than the longest time a duplicate could still arrive. That is bounded by:

- the topic's retention (a consumer group reset to "earliest" can redeliver anything still in the topic),
- how long the outbox relay may hold unpublished messages during an outage,
- how long a dead letter may wait before someone replays it.

In practice, keep ids at least as long as the topic's retention, plus margin, and delete in small batches on a schedule. If you reset a consumer group further back than your id retention, you are deliberately reprocessing history, and you need natural or version-based idempotency (approaches 1 and 2) to make that safe.

## Proving it with tests

Duplicate delivery only happens under failure, so it rarely shows up in manual testing. This reliable-orders test makes it happen on purpose, against real PostgreSQL in a container:

```csharp
[Fact]
public async Task Projector_applies_a_redelivered_message_only_once()
{
    var projector = new OrderSummaryProjector(infra.Db);
    var id = Guid.NewGuid();
    var messageId = Guid.NewGuid();
    var paid = new OrderPaid(id, "pay-1", DateTimeOffset.UtcNow);

    Assert.True(await projector.HandleAsync(Guid.NewGuid(), nameof(OrderPlaced), EventSerializer.Serialize(Placed(id)), default));
    Assert.True(await projector.HandleAsync(messageId, nameof(OrderPaid), EventSerializer.Serialize(paid), default));
    Assert.False(await projector.HandleAsync(messageId, nameof(OrderPaid), EventSerializer.Serialize(paid), default));

    Assert.Equal("Paid", (await projector.GetAsync(id, default))!.Status);
    Assert.Equal(1, await infra.CountAsync("select count(*) from processed_messages where message_id = $1", messageId));
}
```

The end-to-end test goes further, with Kafka in a container too: it sends the same HTTP command twice, as a client retry would, lets the events flow through the outbox and Kafka, and asserts on the read model. Tests that use an in-memory fake for the database cannot catch the class of bugs in the Redis section, because the fake commits everything instantly and never crashes in between.

## When you do not need this

- **Pure Kafka pipelines.** If a consumer reads from Kafka and writes only to Kafka, Kafka transactions (`TransactionalId` plus `SendOffsetsToTransaction`) can give you real exactly-once processing. Use them, and handle rebalances: commit the open transaction in the revoked handler, abort it in the lost handler. When a second consumer joined without these handlers, [11 to 125 messages were written twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html#help) in my test.
- **Your framework does it.** Wolverine, MassTransit and NServiceBus offer inbox or deduplication features. Turn them on, and check whether they store the processed id in the same transaction as your handler's writes, which is the property this article is about. Also check how long they remember an id, and what happens to two copies at the same moment. MassTransit's EF Core inbox [forgets ids after 30 minutes by default](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html), and [needs a retry on the endpoint](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html), or the second copy ends in `_error`.
- **The effect is harmless to repeat.** Cache invalidations, metrics and "refresh this view" signals can usually run twice without anyone caring.

## Checklist

- [ ]  Every message has a stable, unique id, set by the producer, not the consumer.
- [ ]  The consumer records the id **in the same transaction** as its side effect, keyed by consumer name.
- [ ]  The "check" is an insert with a unique constraint, not a select; on 0 rows the handler stops.
- [ ]  Offsets are committed, or stored for auto-commit, after the transaction, never before; auto-commit with the automatic offset store is off.
- [ ]  Calls to external systems pass an idempotency key derived from the message id, and the receiver checks it.
- [ ]  Messages that fail by themselves retry with backoff, then go to a dead-letter store that someone is alerted about. During an outage the consumer waits and dead-letters nothing.
- [ ]  Processed ids are kept longer than the topic keeps its messages (Kafka default: 7 days, and up to 14 on a quiet topic, because only closed segments are deleted).
- [ ]  A test delivers the same message twice, also at the same time, and asserts it was applied once.

The full code, including the outbox that publishes these messages, is at **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Measured: [a broker restart or a heartbeat timeout mid-message ran a MassTransit handler twice](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html).

Measured on Azure Service Bus: [a slow handler ran the same message 10 times when its lock expired](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html).

The same lesson over HTTP, measured: [AddStandardResilienceHandler retried a POST and created an order per attempt](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

Background jobs need this too: [Hangfire ran a job twice after a killed worker, a shutdown and a job longer than the invisibility timeout](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the dead-letter loop shown here counted every exception, so an outage of an API that the handler calls would have dead-lettered healthy messages; it now has the separate `catch` for transient errors that reliable-orders has. The article also said the reliable-orders consumer turns auto-commit off. It keeps auto-commit on and stores each offset only after the handler returned.

Correction, 24 December 2026: the parking code first checked for an open dead letter and then inserted. If a replay finished between the two, the message stayed parked and nobody replayed it. The check and the insert are now one statement with a row lock.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
