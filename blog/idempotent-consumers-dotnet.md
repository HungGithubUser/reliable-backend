# Idempotent consumers in .NET: making at-least-once delivery safe

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html
- Summary: Every reliable message pipeline delivers some messages twice. Here is how to make duplicates harmless in a .NET Kafka consumer, why a Redis "seen" cache is not enough, and where idempotency quietly breaks.

Duong Quang Hung · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture a failure that looks impossible until you have seen it.

A payment service consumes `OrderPaid` events and sends the customer a receipt. One Friday, a deploy rolls through the consumer pods. On Monday, support has forty tickets from customers who got two receipts, and three who were refunded twice by a downstream job that also listens to those events. Nothing crashed. No error was logged. Every component did exactly what it was told.

What happened is ordinary. A pod processed a batch of messages, then received the shutdown signal before it committed its Kafka offsets. The partitions were reassigned to another pod, which started reading from the last committed offset. It received the same messages again and processed them again, correctly, a second time.

This is not a bug in Kafka, or in the consumer. It is the contract. If you want messages never to be lost, you must accept that some will arrive more than once. The only question is whether your consumer notices.

## Why "exactly once" is the wrong goal

Every messaging system offers you a choice between two delivery guarantees:

- **At most once.** Commit the offset first, then process. A crash after the commit loses the message.
- **At least once.** Process first, then commit the offset. A crash after processing but before the commit delivers the message again. Note that Confluent.Kafka's default is neither: it can commit an offset before you processed the message ([tested here](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html)).

There is no third option between "a crash can lose this" and "a crash can repeat this", because the acknowledgement and the processing happen in two different places, and no network call can make two places change at the same instant. The previous article in this series, on the [transactional outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), runs into the same wall on the publishing side. The outbox also chooses at-least-once.

"But Kafka has exactly-once semantics." It does, and it is real, but read the small print. Kafka transactions make a *read from Kafka, write to Kafka* step atomic: the consumed offsets and the produced messages commit together. The moment your consumer writes to PostgreSQL, calls a payment API or sends an email, that side effect is outside the Kafka transaction, and you are back to at-least-once.

So the useful goal has a less exciting name: **effectively once**. Messages may be delivered more than once. They take effect once.

```
          delivered            applied
msg A ──► consumer ──► DB      ✔ once
msg A ──► consumer ──► (skip)  ✔ duplicate is harmless
```

The consumer's job is to make the second delivery a no-op. That property is idempotency.

> **Try it yourself:** the [interactive consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html) redelivers a message after a crash, swaps two events and replays an old one, and shows what four consumer designs do with each.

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

When you can model a handler as "set state to X" instead of "change state by Y", do. It is the cheapest idempotency there is. But it has two traps. It only holds while messages arrive in order: replay an old `OrderPaid` after a newer `OrderCancelled` and "set to Paid" overwrites the cancellation. And the moment the handler also does something else, such as send an email, the natural idempotency of the update says nothing about the email.

### 2. Conditional writes with a version

If each event carries the version of the entity it describes, the consumer can refuse anything that is not newer than what it has:

```sql
update order_summaries
set status = $2, version = $3
where order_id = $1 and version < $3;
```

Duplicates and stale events both update zero rows. (If the row may not exist yet when an event arrives, use an upsert with the same version condition; the [ordering article](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) shows why a plain update is not enough.) This also fixes the ordering trap above, and it needs no extra table. It works well for read models fed by an event-sourced system, where every event already has a stream version. It does not work when messages are not versioned per entity, or when the handler's effect is not a single row.

### 3. A processed-messages table in the same transaction

The general solution. Every message carries a unique id. Before applying a message, the consumer records the id in a table, **in the same database transaction as the side effect**:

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

This code is from [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the small open-source service behind this series. The key is the word *same*. Walk through every place the process can die:

| Crash point | State after restart | On redelivery |
|---|---|---|
| Before the claim insert | nothing written | claim succeeds, message applied |
| After claim, before commit | transaction rolled back, nothing written | claim succeeds, message applied |
| After commit, before offset commit | claim row and effect both written | claim finds the row, message skipped |
| After offset commit | done | not redelivered |

There is no row in that table where the message is applied twice or not at all. That is the whole argument, and it only holds because the claim and the effect commit or roll back together.

Two details that are easy to get wrong:

- **The primary key includes the consumer name.** Two different consumers of the same message (a read model and an email sender) each need to process it once. A shared "seen" set would let the first one stop the second.
- **The insert is the check.** Do not `select` first and insert afterwards. Two instances can both see "not processed" and both proceed. `on conflict do nothing` plus the affected-row count is atomic.

### 4. Idempotency keys passed downstream

When the side effect is a call to another system, such as a payment provider or an email API, your database transaction cannot cover it. The remedy is to make the *other* system deduplicate, by sending a key it remembers:

```csharp
await payments.RefundAsync(new RefundRequest
{
    OrderId = evt.OrderId,
    Amount = evt.Amount,
    IdempotencyKey = $"refund:{messageId}",
});
```

Most serious payment APIs accept an idempotency key header and return the original result for a repeated key instead of acting again. Derive the key from the message id, never from a fresh `Guid.NewGuid()` per attempt, or every retry becomes a new request. If the downstream system does not support keys, you are left with recording "about to call" and "called" states around the call and accepting a small window of uncertainty, which is worth a conversation with whoever owns that system.

## The mistake almost everybody makes first: a separate "seen" store

A very common first implementation keeps processed ids in Redis:

```csharp
if (await redis.KeyExistsAsync($"seen:{messageId}")) return;
await ApplyToDatabase(message);
await redis.StringSetAsync($"seen:{messageId}", "1", TimeSpan.FromDays(7));
```

It looks like idempotency, and it removes most duplicates in testing. It is the original two-systems problem again:

- Crash after `ApplyToDatabase`, before the Redis write: the message is applied, not recorded, and applied again on redelivery.
- Swap the order (mark first, then apply) and a crash in between records a message that was never applied. It is now silently lost, which is worse than a duplicate.

Redis is fine as a cache in front of the real check, to avoid a database round trip for obvious duplicates. It cannot *be* the check, unless the side effect also lives in Redis and both happen in one atomic operation.

## Commit the offset after, not before

Idempotency handles the duplicates that at-least-once delivery produces. It does not help if the consumer loses messages, and the usual way to lose messages is auto-commit. With the defaults, `EnableAutoCommit = true` and `EnableAutoOffsetStore = true`, the Kafka client commits offsets in the background on a timer, whether or not your handler finished. A crash after an auto-commit and before your transaction committed loses the message.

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
while (!ct.IsCancellationRequested)
{
    var result = consumer.Consume(ct);
    await HandleWithRetryAsync(result.Message, ct);
    consumer.Commit(result);
}
```

The consumer in reliable-orders gets the same safety with fewer round trips: it keeps `EnableAutoCommit = true`, sets `EnableAutoOffsetStore = false`, and calls `consumer.StoreOffset(result)` only after the handler returned. The background commit then only ever covers handled messages.

Committing after every message costs throughput. A synchronous commit is a round trip to the broker. For higher volumes, commit every N messages or every few hundred milliseconds instead. Because the handler is idempotent, committing *less* often is always safe: it only means more redelivery after a crash. Committing *before* processing is the one thing that is never safe.

## Poison messages: when retrying forever is the bug

A Kafka partition is processed in order. If one message fails every time (a payload the code cannot parse, a reference to an entity that will never exist), a naive retry loop blocks every message behind it on that partition, indefinitely. Your consumer lag graph climbs, and the healthy messages wait behind the broken one.

The consumer therefore distinguishes between "failed this time" and "will never succeed". It retries a failing message a few times with exponential backoff, then parks it in a dead-letter table and moves on. A failure of the database or the network is not the message's fault and must not count: for those it waits and retries until the dependency is back, and never dead-letters. Without that first `catch`, a database restart longer than the few seconds of retries would park healthy messages:

```csharp
var attempts = 0;
var outageRetries = 0;
while (true)
{
    try
    {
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
        await InsertDeadLetter(messageId, type, message.Value, ex.Message, ct);
        return;
    }
}

// Failures of the infrastructure, not of the message: connection refused or reset, timeouts, failover.
static bool IsTransient(Exception ex) => ex switch
{
    NpgsqlException { IsTransient: true } => true,
    TimeoutException => true,
    _ => ex.InnerException is { } inner && IsTransient(inner),
};
```

Dead-lettering is a trade: you give up strict ordering for that one entity in exchange for the partition staying alive. That is usually right, but not always. If later events for the same order depend on the parked one, they will now fail too, and land next to it. A dead-letter table needs an owner, an alert when it is not empty, and a way to replay its rows once the cause is fixed. Replay is safe for exactly the reason this article exists: the handler is idempotent, so replaying a message that partly succeeded before does no harm. The next article in this series goes deeper into retries, backoff and dead letters.

## How long do you keep processed ids?

The `processed_messages` table grows by one row per message per consumer. You can delete old rows, but only rows older than the longest time a duplicate could still arrive. That is bounded by:

- the topic's retention (a consumer group reset to "earliest" can redeliver anything still in the topic),
- how long the outbox relay may hold unpublished messages during an outage,
- how long a dead letter may wait before someone replays it.

In practice, keep ids at least as long as the topic's retention, plus margin, and delete in small batches on a schedule. If you reset a consumer group further back than your id retention, you are deliberately reprocessing history, and you need natural or version-based idempotency (approaches 1 and 2) to make that safe.

## Proving it with tests

Duplicate delivery only happens under failure, so it rarely shows up in manual testing. The reliable-orders tests make it happen on purpose, against real PostgreSQL and Kafka in containers:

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

The end-to-end test goes further: it sends the same HTTP command twice, as a client retry would, lets the events flow through the outbox and Kafka, and asserts on the read model. Tests that use an in-memory fake for the database cannot catch the class of bugs in the Redis section, because the fake commits everything instantly and never crashes in between.

## When you do not need this

- **Pure Kafka pipelines.** If a consumer reads from Kafka and writes only to Kafka, Kafka transactions (`TransactionalId` plus `SendOffsetsToTransaction`) give you real exactly-once processing. Use them.
- **Your framework does it.** Wolverine, MassTransit and NServiceBus offer inbox or deduplication features. Turn them on, and check whether they store the processed id in the same transaction as your handler's writes, which is the property this article is about.
- **The effect is harmless to repeat.** Cache invalidations, metrics and "refresh this view" signals can usually run twice without anyone caring.

## Checklist

If you only remember one section, make it this one:

- [ ]  Every message has a stable, unique id, set by the producer, not the consumer.
- [ ]  The consumer records the id **in the same transaction** as its side effect, keyed by consumer name.
- [ ]  The "check" is an insert with a uniqueness constraint, not a select.
- [ ]  Offsets are committed, or stored for auto-commit, after the transaction, never before; auto-commit with the automatic offset store is off.
- [ ]  Calls to external systems pass an idempotency key derived from the message id.
- [ ]  Failing messages retry with backoff, then go to a dead-letter store that someone is alerted about.
- [ ]  Processed ids are kept at least as long as messages can be redelivered.
- [ ]  A test delivers the same message twice and asserts it was applied once.

The full code, including the outbox that publishes these messages, is at **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Measured: [a broker restart or a heartbeat timeout mid-message ran a MassTransit handler twice](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html).

Measured on Azure Service Bus: [a slow handler ran the same message 10 times when its lock expired](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html).

The same lesson over HTTP, measured: [AddStandardResilienceHandler retried a POST and created an order per attempt](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

Background jobs need this too: [Hangfire ran a job twice after a killed worker, a shutdown and a job longer than the invisibility timeout](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

MassTransit's EF Core inbox does this for you, within limits: [a duplicate that arrives after the duplicate detection window (30 minutes by default) runs the consumer again](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html), and [a copy that arrives while another copy is being processed fails to `_error`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html) unless the endpoint has a retry.

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the dead-letter loop shown here counted every exception, so a database outage of a few seconds would have dead-lettered healthy messages; it now has the separate `catch` for transient errors that reliable-orders has. The article also said the reliable-orders consumer turns auto-commit off. It keeps auto-commit on and stores each offset only after the handler returned.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
