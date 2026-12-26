# Kafka message processed twice in .NET? Make the consumer idempotent

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-26
- Tested: Tested with crashes
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html
- Summary: Find out why your Kafka consumer handled an order twice, and stop it: the message id in the same transaction, with EF Core or Npgsql. Tested with crashes.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 (rewritten 25 December 2026: [what changed](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#corrections)) · 14 minutes to read, plus the code

**Save the message id in the same database transaction as your change, under a unique key. If the id is already there, skip the message.** Kafka will still deliver some messages twice: after a crash, a deploy or a rebalance. With the id, the second delivery changes nothing in your database.

**Does the handler also call a refund or email API?** The table cannot undo that call. [Send a key made from the message id](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys) as well.

**This page is for you if** your .NET consumer handled the same order twice, and you want to know why and stop it. The code is for PostgreSQL, with EF Core or Npgsql. SQL Server needs [one change](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#ef-core).

[![Kafka delivers message 7, take 30 dollars, twice, because the process stopped before it committed the offset. Without the message id, 60 dollars are taken and there is no error. With the id, the second insert affects 0 rows, the message is skipped, and 30 dollars are taken.](https://hunggithubuser.github.io/reliable-backend/blog/img/idempotent-twice.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/idempotent-twice.svg)

## Find out which duplicate you have

Look at the two times the order was handled. Compare the message id, `result.TopicPartitionOffset` and the consumer group. If you do not log these three, add them first.

| You see | What happened | Does the id table stop it? |
|---|---|---|
| **Same partition and offset**, same group | Kafka delivered the message again, because its offset was not committed: a crash, a deploy, a rebalance or [a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) | Yes |
| **Different offsets, same message id** | It was sent twice: by an [outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), or by [a producer that retried](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html) | Yes, if the id is made once and not again for each send |
| **Different message ids, same order** | The request itself came twice: a double click, or [an HTTP retry](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html) | No. Put a unique key on the request or order number where the order is created |
| **Same offset, different groups** | Two groups each get every message. Often the `GroupId` was renamed, and [the new group started from the beginning](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html) | Yes, if the consumer name in the table stays the same and the old ids are still there |

The producer setting `EnableIdempotence` does not help in the first case. It works between the producer and the broker, not in your consumer.

## The fix: save the message id with the change

Every message needs a unique id, set by the producer. The consumer saves it in this table:

```sql
create table processed_messages (
    consumer     text not null,
    message_id   uuid not null,
    processed_at timestamptz not null default now(),
    primary key (consumer, message_id)
);
```

**With EF Core**, insert the id first, in an explicit transaction around `SaveChangesAsync`:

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

- **Use a new `DbContext` for every attempt**, also in your own retry loop. After a failed attempt the old one still holds the changed entities: the next attempt can subtract the 30 dollars twice, or save the id without the change. In a test with PostgreSQL 17, a deadlock at `SaveChangesAsync` took 60 dollars instead of 30 in 5 of 5 runs. When the connection was lost just before the commit, a handler that sets a status saved the id but not the status, also in 5 of 5. With a new `DbContext` for every attempt, all of these runs were right.
- **If you use `EnableRetryOnFailure`**, EF Core refuses this transaction unless you wrap it in the retry strategy, and [every attempt needs an empty change tracker](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#fix).
- **SQL Server** has no `on conflict`. Do a plain insert, and treat [error 2627 or 2601](https://learn.microsoft.com/en-us/sql/relational-databases/errors-events/database-engine-events-and-errors-2000-to-2999) (duplicate key) from that insert as "already processed". It arrives as a `SqlException`, not a `DbUpdateException`. In a test on SQL Server 2022 with two copies at once, one was applied and the other got error 2627, in 10 of 10 runs.

**With Npgsql** it is the same, simplified from [the projector in reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/ReadModel/OrderSummaryProjector.cs):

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

Three details that are easy to get wrong:

- **The insert is the check.** Do not `select` first and insert afterwards. Two copies can both see "not processed" and both go on. With the insert, the second copy waits for the first one, and then gets 0 rows. That is at PostgreSQL's default isolation level, Read Committed. At Repeatable Read or Serializable it gets error `40001` instead: handle the message again from the start, and it is skipped ([the test](https://hunggithubuser.github.io/reliable-backend/blog/code/idempotent-consumer-isolation-test.cs)).
- **The primary key includes the consumer name.** A read model and an email sender each need to process the same message once.
- **An update that must change a row, but changes none, has to throw before the commit.** Otherwise an `OrderPaid` that arrives before its `OrderPlaced` is recorded as processed, and its effect is lost. (The projector in reliable-orders throws in that case, so the message is retried and then parked.) With a [version condition](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#version), zero rows is normal; do not throw there.

Wherever the process stops, the message is applied once:

| It stops | In the database | When the message comes again |
|---|---|---|
| Before the database commit | no id, no change | applied |
| After it, before the offset commit | id and change | skipped |
| After the offset commit | id and change | it does not come again |

## What the tests did, with and without it

| Broken on purpose | Without | With the id inserted first |
|---|---|---|
| The process was killed at random points while it handled 300 messages from Kafka (10 to 12 kills in the runs without the id; 11, 12 and 1 with it) | 305, 304 and 303 changes | 300, 300 and 300 |
| 6 messages, and a handler slower than `max.poll.interval.ms`, so that a second consumer got the same message | 9, 7 and 7 changes | 6, 6 and 6 |
| Two copies at the same moment, and the handler calls a refund API without a key | With a `select` first: 2 refunds in 10 of 10 runs, **although the table had the unique key** | 1 refund in 10 of 10 |
| The process was killed between the refund call and the commit | With a new key for each attempt: 2 refunds in 10 of 10 | With [a key made from the message id](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys): 1 refund in 10 of 10 |

With PostgreSQL stopped for 25 seconds, all 300 messages were also applied once (3 of 3 runs). The first two rows used a real Kafka broker and PostgreSQL. The last two used .NET 10, PostgreSQL 17 and a refund API made of two tables, without Kafka: [the test is one file](https://hunggithubuser.github.io/reliable-backend/blog/code/idempotent-consumer-test.cs).

The third row is the trap. The unique key protects your own table: the second copy fails when it saves the id. But by then it has already called the API. A stricter isolation level does not help: with a `select` first, the refund was made twice at Read Committed, Repeatable Read and Serializable alike.

**One limit:** if a copy freezes inside its transaction, the other one waits for it. In a test it waited for the whole 10 seconds of the freeze. With `idle_in_transaction_session_timeout` at 3 seconds on the server, it went on after 3 seconds, and the frozen copy could not commit any more (3 of 3 runs each). Set it longer than the longest pause in your transaction, such as an API call. A value for the whole server also ends an outbox relay that needs longer than that to publish a batch: nothing is marked as sent, and the same messages go out again, every time. So set it only for the database role of this consumer, or let the relay set its own limit, as [this one](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#relay) does.

## Refunds, emails and other calls

Your transaction cannot undo a refund or an email. If the process stops after the call and before the commit, the message comes again and the call is made again. So send a key that the other system remembers:

```csharp
await payments.RefundAsync(new RefundRequest
{
    OrderId = evt.OrderId,
    Amount = evt.Amount,
    IdempotencyKey = $"refund:{messageId}",
});
```

- **Make the key from the message id**, never from a fresh `Guid.NewGuid()` per attempt, or every retry becomes a new request. If the message carries a refund id, use that: it also stops two different messages for the same refund.
- **Check how long the other system remembers keys.** [Stripe can remove them after 24 hours](https://docs.stripe.com/api/idempotent_requests). A dead letter replayed next week is then a new refund.
- **Insert the id, call, then commit.** If you commit first and the process stops before the call, the message is skipped and the refund never happens (10 of 10 runs in the same test).
- **If the call is slow, do not make it inside the transaction.** It holds a database connection for all that time. Save the refund request to an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) in the transaction instead, and let a sender make the call with the same key.

If the other system has no keys, record "about to call" before and "called" after the call. After a crash between the two, you do not know whether the call happened: look it up there, or let a person decide.

## Commit the offset after, not before

The id table handles duplicates. It does not help if messages are lost, and Confluent.Kafka's defaults can lose them: `EnableAutoCommit` and `EnableAutoOffsetStore` are both `true`, so the client commits on a timer, whether or not your handler finished ([tested here](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html)). The simplest safe loop:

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

A commit after every message is a round trip to the broker each time. For higher volumes, set `EnableAutoCommit = true` and `EnableAutoOffsetStore = false`, and call `consumer.StoreOffset(result)` only after the handler returned. The client then commits only handled messages, in the background. A crash repeats a few more of them, and the id table skips those. The consumer in reliable-orders works this way.

On RabbitMQ the same rule holds for [the ack](https://www.rabbitmq.com/docs/confirms): after the transaction, never before.

## Before you deploy the fix

This is advice from how the parts work, not a test:

- **The new table starts empty.** It does not know what the old version handled. Let the old consumers stop cleanly and commit their offsets before the new version starts. During a rolling deploy, a message can go from an old pod to a new one and be applied twice once more.
- **Check the group's offsets before you add `Earliest`.** [A partition without a committed offset](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first) is then read from the start, and the empty table skips nothing.
- **Do not reset the consumer group** to repair the past. Every message without a saved id is then applied again.
- **The table does not repair old duplicates.** Find them in your own data, such as two payments with one order id, and correct those by hand.

## Do you need the table?

| Your handler | Use |
|---|---|
| Adds, subtracts, inserts, or changes several rows | The table above |
| Calls an API or sends an email | The table and [a key](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys) |
| Sets one row to a new state, and events have a version | [A version condition](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#version), no table |
| Clears a cache, or refreshes a view | Nothing: it can run twice |
| Reads from Kafka and writes only to Kafka | [Kafka transactions](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#why-exactly-once-is-the-wrong-goal) |
| Runs in MassTransit, Wolverine or NServiceBus | [Its inbox](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#when-you-do-not-need-this), after three checks |

### A version condition

Setting a value can be repeated, adding to a value cannot. But "set to Paid" is only safe while messages arrive in order: an old `OrderPaid` after a newer `OrderCancelled` overwrites the cancellation. If each event carries the version of its order, refuse everything that is not newer:

```sql
update order_summaries
set status = $2, version = $3
where order_id = $1 and version < $3;
```

- **It covers only this row.** An email in the same handler can still go out twice.
- **Put the full state in every event.** If a late event carries data that the newer one does not have, such as a new address, that data is lost without an error (5 of 5 runs in a small test). Or [wait for the missing version](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version).
- **Make the column `not null`.** On a row without a version the comparison is never true, and every event is ignored without an error ([tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version)).
- **If the row may not exist yet**, use an upsert with the same condition. The [ordering article](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) shows why a plain update is not enough.

### What about Kafka's "exactly once"?

Kafka transactions make one step atomic: read from Kafka, write to Kafka. Your database, a payment API and an email are outside that transaction. There you can only choose: commit the offset first and lose messages, or commit it last and get some twice.

If you do write only to Kafka, use `TransactionalId` and `SendOffsetsToTransaction`, and handle rebalances: commit the open transaction in the revoked handler, abort it in the lost handler. When a second consumer joined without these handlers, [11 to 125 messages were written twice](https://hunggithubuser.github.io/reliable-backend/blog/kafka-transactions-read-committed-dotnet.html#help) in a test.

### Your framework has an inbox?

Use it, and check three things:

- **Is the id saved in the same transaction as your change?** That is what makes it safe.
- **How long does it remember an id?** MassTransit's EF Core inbox [forgets after 30 minutes by default](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html). Wolverine keeps a handled message for [5 minutes by default](https://wolverinefx.net/guide/durability/idempotency.html). A message replayed tomorrow is new to both.
- **What happens to two copies at the same moment?** MassTransit's inbox [needs a retry on the endpoint](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html), or the second copy ends in `_error`.

## Why not Redis?

A common first try keeps the ids in Redis:

```csharp
if (await redis.KeyExistsAsync($"seen:{messageId}")) return;
await ApplyToDatabase(message);
await redis.StringSetAsync($"seen:{messageId}", "1", TimeSpan.FromDays(7));
```

The id and the change are now in two systems, and a crash can come between them. After `ApplyToDatabase`, the message is applied and not recorded, so it is applied again. If you turn the order around, it is recorded and never applied: it is lost, which is worse. Two copies at once can also both pass the first line.

Redis is fine as a cache in front of the real check. It cannot *be* the check, unless your change also lives in Redis and both happen in one atomic operation.

## Messages that fail every time

Kafka reads a partition in order. If one message always fails and you retry it forever, everything behind it waits. So treat two kinds of failure differently:

- **The message fails:** retry a few times with a growing delay, then put it in a dead-letter table and go on.
- **The database, the network or an API is down:** that is not the message's fault. Wait until it is back, and never dead-letter. Without this difference, an API that was down for 20 seconds made a test park 224, 279 and 300 of 300 healthy messages. With the database itself down nothing was parked, because the dead letters are in that same database: the insert failed as well, and the consume loop ended.

**Show the retry loop (50 lines) and its limits**

```csharp
var attempts = 0;
var outageRetries = 0;
while (true)
{
    try
    {
        // Somebody skipped this message: it stays skipped, also after you empty the id table to rebuild the read model.
        // Text() is the payload as the dead-letter table stores it. Another payload means another message.
        var (keyHasOpen, skippedPayload) = message.Key is null ? (false, null) : await FindDeadLettersAsync(message.Key, messageId, ct);
        if (skippedPayload == Text(message.Value)) return;

        // An earlier message of this entity is parked: park this one behind it, or it is applied out of order.
        if (message.Key is { } key && keyHasOpen)
        {
            // Inserts only while an earlier message is still open, and locks that row, so a replay cannot finish in between.
            if (await ParkBehindOpenAsync(messageId, key, type, message.Value, ct)) return;
            if ((await FindDeadLettersAsync(key, messageId, ct)).KeyHasOpen) return;   // an earlier delivery parked it already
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

This is `HandleWithRetryAsync` from the loop above. It ran against a real Kafka broker and PostgreSQL, 3 runs per case. (The lines for parked and skipped messages are newer. In reliable-orders, tests cover [parking](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DeadLetterReplayTests.cs) and [skipping](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DeadLetterSkippedTests.cs).) Its limits:

- **One message can look like an outage.** A query that is always too slow for it ends in a timeout, and this loop would repeat it forever. Before you wait without a limit, [check that the database is really down](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).
- **It does not poll Kafka while it waits.** An outage longer than `max.poll.interval.ms` (5 minutes by default) costs the consumer its partitions. The next commit then throws, which ends the consume loop, so something has to start the consumer again. The message comes again, and the id table skips it if it was applied. See [what happens when a handler is too slow](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).
- **`messageId` and `type` come from the Kafka headers.** Dead-letter a message whose headers are missing or invalid: if reading them throws outside this loop, the consumer stops at that message after every restart.
- **PostgreSQL refuses a NUL character in text, and a missing payload in a `text not null` column.** The dead-letter insert then fails every time, which blocks the partition. Replace NUL characters in every text you send (payload, key, type, error, and the key in a lookup), and store an empty text for a missing payload. That damages a binary payload, so read it as `byte[]` and keep it in a `bytea` column. Payloads written by Confluent's Schema Registry serializers are such a case: they start with a NUL byte.

**Later messages of the same order must wait behind a dead letter**, or they are applied out of order. The loop above parks them too, so you can replay them in order. If the parked message was itself waiting for a later one, replay that one first. The replay in reliable-orders does this for an `OrderPaid` or `OrderCancelled` that arrived before its `OrderPlaced` ([tested](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DeadLetterReplayTests.cs)).

Check and insert in one statement, with a row lock ([the SQL of `ParkBehindOpenAsync`](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs), and [the table it needs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Infrastructure/Schema.cs); the example in the next article has its own table with other column names). If a replay finishes between a check and a plain insert, the message stays parked and nobody replays it. Store the message key with each dead letter. A crash before the offset commit repeats the insert, so it must accept a row that is there already. Do not use a plain `on conflict do nothing` for that if you keep replayed rows: when you rebuild the read model and the message fails again, its closed row stays closed, and nobody sees the failure. Use `on conflict (message_id) do update` to open a replayed row again, and give it a new number at the end of the queue. With its old number, the replay could apply it before an older message. Leave a row that somebody skipped closed. And before you rebuild, replay or skip every open dead letter: otherwise older messages are parked behind it.

A dead-letter table needs an owner, an alert when it is not empty, and a way to replay. The next article goes deeper: [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## How long do you keep processed ids?

Longer than the oldest message that can still come back. That is the longest of these three:

- **How long the topic keeps messages.** Kafka's default is 7 days, and up to 14 on a quiet topic, because only closed segments are deleted.
- **How long an outbox relay may hold messages** during an outage.
- **How long a dead letter waits** before someone replays it.

Add a margin, and delete old rows in small batches on a schedule. If you reset a consumer group further back than your oldest id, you apply that history again on purpose. Only a [version condition](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#version) makes that safe.

## Test it in your own code

Duplicates come from failures, so you rarely see them by hand. This reliable-orders test delivers the same message twice, against real PostgreSQL in a container:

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

Then deliver the two copies at the same time, with `Task.WhenAll`. That is the test that finds the `select` first. An in-memory fake for the database cannot find these bugs: it has no locks and never crashes in between.

To see it without code, the [consumer simulator](https://hunggithubuser.github.io/reliable-backend/blog/consumer-simulator.html) shows what four consumer designs do after a crash, two swapped events and an old replay.

## Checklist

- [ ]  Every message has a stable, unique id, set by the producer, not the consumer.
- [ ]  The consumer inserts the id **first, in the same transaction** as its change, with its consumer name. On 0 rows it stops.
- [ ]  Offsets are committed, or stored for auto-commit, after the transaction, never before.
- [ ]  Calls to other systems pass a key made from the message id, and the other system checks it.
- [ ]  Messages that fail by themselves are retried, then go to a dead-letter store that someone is alerted about. During an outage the consumer waits and dead-letters nothing.
- [ ]  Processed ids are kept longer than [the oldest message that can still come back](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#how-long-do-you-keep-processed-ids).
- [ ]  A test delivers the same message twice, also at the same time, and checks that it was applied once.

The full service, with the outbox that sends these messages, is **[reliable-orders on GitHub](https://github.com/HungGithubUser/reliable-orders)**.

**The same problem elsewhere, measured:**

- MassTransit on RabbitMQ: [a broker restart or a heartbeat timeout mid-message ran a handler twice](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html). More in the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).
- Azure Service Bus: [a slow handler ran the same message 10 times when its lock expired](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html).
- Hangfire: [a job ran twice after a killed worker, a shutdown and a job longer than the invisibility timeout](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html).

## Corrections and changes

25 December 2026: rewritten. New: how to find the cause, the tests with a refund API, SQL Server and a frozen copy, and what to do before you deploy. Also corrected: if you emptied the id table and read the topic again, the dead-letter loop could apply a message that somebody had skipped.

24 December 2026: the parking code first checked for an open dead letter and then inserted. If a replay finished between the two, the message stayed parked and nobody replayed it. The check and the insert are now one statement with a row lock.

23 December 2026: the dead-letter loop counted every exception, so an outage of an API that the handler calls would have dead-lettered healthy messages; it now has the separate `catch` for transient errors that reliable-orders has. The article also said the reliable-orders consumer turns auto-commit off. It keeps auto-commit on and stores each offset only after the handler returned.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
