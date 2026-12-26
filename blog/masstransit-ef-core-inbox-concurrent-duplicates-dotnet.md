# MassTransit EF Core inbox, measured: concurrent duplicates run the consumer once, but the losing copy fails to _error

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-21
- Updated: 2026-12-25
- Tested: Measured with a RabbitMQ and PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html
- Summary: Two copies at the same time: the consumer ran once, the other copy failed with 40001 or 23505 and went to _error. UseMessageRetry before the outbox fixes it.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 21 December 2026 · Measured with [a RabbitMQ and PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxConcurrentDuplicateTests.cs)

MassTransit's Entity Framework Core inbox drops a duplicate that arrives after the first copy is finished. What if two copies of one message are handled at the same time? The inbox locks its row with `SELECT ... FOR UPDATE`, so you would expect the second copy to wait and then be skipped.

**It is not skipped. The consumer runs once, but the losing copy fails, and without a retry it ends in `_error`, although the message was processed.**

- **Copies that arrive together:** the loser fails on the insert of the inbox row, with [`23505`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html#together).
- **A copy that arrives while the consumer runs:** it waits for the lock and then fails with [`40001`, "could not serialize access due to concurrent update"](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html#during).

The fix is a message retry on the endpoint, configured before `UseEntityFrameworkOutbox`. With `UseMessageRetry(r => r.Interval(5, TimeSpan.FromMilliseconds(500)))`, [the losing copy was skipped on its third attempt](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html#retry) and nothing went to `_error`. That is enough for up to three copies at once; [more copies need more retries](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html#what-to-do).

If you use `ConfigureEndpoints`, set both for every endpoint in [the endpoint callback](https://masstransit.massient.com/configuration/middleware/outbox). I tested this form with two copies at once: the consumer ran once and nothing went to `_error`, in 5 of 5 runs. **The retry also repeats a consumer that fails by itself.** Its work in the `DbContext` is rolled back, but an email or payment call made before the error is made again. With this retry and a consumer that always failed after the call, one message made the call 6 times and saved nothing, in 5 of 5 runs. So [give such calls a key](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys). The callback below comes on top of the usual `AddEntityFrameworkOutbox` registration and the inbox tables, which you [map in your `DbContext`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#setup):

```
x.AddConfigureEndpointsCallback((context, name, cfg) =>
{
    cfg.UseMessageRetry(r => r.Interval(5, TimeSpan.FromMilliseconds(500)));   // the losing copy tries again
    cfg.UseEntityFrameworkOutbox<AppDbContext>(context);                       // the inbox and outbox
});
```

I measured this with MassTransit 8.5.13, RabbitMQ 4.1, PostgreSQL 17 and Npgsql's EF Core provider 10.0.

## Can this happen to you?

The inbox only sees copies with the same `MessageId`. Two plain `Publish` calls get two ids, so this is about copies of one message: a publisher that resends with a `MessageId` it set itself, an outbox that delivers a message again, or a broker that redelivers while the first copy is still running. Those copies can sit in the queue a few milliseconds apart. With a prefetch above 1, or two instances of your service, both are picked up at once.

## The results

| Case | Consumer calls (emails) | `Shipment` rows / `OrderShipped` | The other copies | Error | `ship-order_error` | Time the losing copy spent in the inbox |
|---|---|---|---|---|---|---|
| Two copies at once, one endpoint | **1** | 1 / 1 | 1 faulted | `23505` unique violation | **1** | 0.01 s |
| Second copy while the consumer runs | **1** | 1 / 1 | 1 faulted | `40001` serialization failure | **1** | 2.01 s (blocked on the row lock) |
| Two copies at once, two instances | **1** | 1 / 1 | 1 faulted | `23505` unique violation | **1** | 0.01 s |
| Three copies at once, one endpoint | **1** | 1 / 1 | 2 faulted | `23505` unique violation, both | **2** | 0.26 to 0.33 s |
| Two copies at once, with retry | **1** | 1 / 1 | 1 skipped on its third attempt | `23505`, then `40001`, then none | 0 | 0.01 s, 1.50 s, 0.01 s |

In every case there was one `InboxState` row at the end, consumed and delivered, and `OutboxMessage` was empty. `ReceiveCount` was 4 in the first four cases and 5 with retry. The "email" is a counter outside the transaction; [the setup](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html#setup) has the details.

I ran the test three times, the last two with the final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxConcurrentDuplicateTests.cs), and every count in those two was the same. The five cases took 56 to 63 seconds per run, container starts included. The tables and printouts are from one run; where the runs differed, the text gives the range.

The second case, as the test prints it (shortened):

```
SecondCopyWhileConsumerRuns:
  attempt copy 1 on A retry 0: entered 0.00s, left 2.04s: consumed
  attempt copy 2 on A retry 0: entered 0.02s, left 2.03s (2.01 s in inbox+consumer):
    fault InvalidOperationException SqlState 40001
  consumer run:             copy 1, 0.01s to 2.02s
  consumer calls (emails):  1
  Shipment rows:            1
  OrderShipped received:    1
  ship-order_error queue:   1 ready
  InboxState rows:          1 [ReceiveCount=4 Consumed=set Delivered=set]
  lock waits seen:          max 1 session(s) at once;
    transactionid: SELECT *, xmin FROM "InboxState" WHERE "MessageI (39 polls)
  exception: InvalidOperationException -> PostgresException
    [40001: could not serialize access due to concurrent update]
    outer message: An exception has been raised that is likely due to a transient failure.
```

## 1. The consumer ran once, every time

In all five cases, in every run, the consumer was called once: one `Shipment` row, one `OrderShipped`, one "email". It did not matter whether the copies came on one endpoint or two instances, or whether there were two or three of them.

The losing copies left nothing behind either. The unique key kept it to one `InboxState` row per case, and because their transactions were rolled back, their `ReceiveCount` bumps were undone too: it was 4, the same as for a single message in the [duplicate detection window test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html). With retry, the skipping attempt added one, so it was 5.

## 2. Copies that arrive together: a unique key violation, then `_error`

When two copies were released together, the loser failed on the insert, not on the lock. One insert won. The other failed with `DbUpdateException`, inner `PostgresException` `23505`, "duplicate key value violates unique constraint "AK_InboxState_MessageId_ConsumerId"". With no retry, MassTransit moved that copy to `ship-order_error`.

That is consistent with the source: both ran the lock query before either had inserted the row, found nothing, and inserted. The test did not capture what the lock query returned.

**Two instances** on one queue behaved exactly like one endpoint with a prefetch of 8. Copy 1 went to instance A, copy 2 to instance B, B's insert failed with `23505`, and B moved its copy to `_error`.

**Timing.** With two copies, the loser failed 0.01 seconds after it came in, at about the moment the winner's consumer started. With three copies, both losers failed at the same moment, 0.26 to 0.33 seconds after they came in, within 0.01 seconds of the winner's consumer starting. In one of the three runs the poll caught both of them waiting on the winner's `INSERT INTO "InboxState"`. That fits how PostgreSQL handles a unique index: the second insert waits for the first transaction to commit, then fails. Why the first insert took that long in this case only, I do not know; it was the first case to run in each test run.

## 3. A copy that arrives during the consumer: it waits, then "could not serialize access" (`40001`)

When copy 2 came in, within 0.01 seconds after the consumer had started on copy 1, the row was already there. So copy 2's lock query found it, and blocked on copy 1's lock. The poll saw one session waiting on `SELECT *, xmin FROM "InboxState" ... FOR UPDATE` for 39, 38 and 38 polls in the three runs, about the length of the consumer.

When copy 1 committed, the waiting query did not get the row. It failed with `40001`, "could not serialize access due to concurrent update". Copy 2 had spent 2.01 seconds in the inbox, holding a database connection and a concurrency slot, only to end in `_error`.

That fits PostgreSQL's rule for `RepeatableRead`, the level the source sets (the test did not read it back): a transaction may not lock a row that another transaction changed after its snapshot was taken. The [40001 post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html) has more on that error.

### What the error looks like in `_error`

The error reached MassTransit as an `InvalidOperationException` with the message "An exception has been raised that is likely due to a transient failure", wrapping the `PostgresException`. So if you search your `_error` queue for `PostgresException`, look at the inner exception.

That message comes from the default execution strategy of Npgsql's EF Core provider, which in version 10 wraps errors it considers transient (`NpgsqlExecutionStrategy`, lines 70–72). `40001` is one of them ([`NpgsqlTransientExceptionDetector`](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlTransientExceptionDetector.cs), lines 17–18; [`PostgresException.IsTransient`](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PostgresException.cs) in Npgsql 10.0.2, lines 205–219). [Version 11 no longer wraps them](https://www.npgsql.org/efcore/release-notes/11.0.html) (tested on 11.0.0 without MassTransit: a 40001 in `SaveChanges` came as a `DbUpdateConcurrencyException`), so look for the SQLSTATE, not for the outer exception type.

## 4. With a retry, the losing copy is skipped

With `UseMessageRetry(r => r.Interval(5, 500 ms))`, the losing copy went through both failures and then the skip:

```
attempt copy 1 retry 0: entered 0.00s, left 0.01s: fault DbUpdateException SqlState 23505
attempt copy 1 retry 1: entered 0.52s, left 2.02s: fault InvalidOperationException SqlState 40001
attempt copy 1 retry 2: entered 2.52s, left 2.53s: skipped
```

1. The first attempt lost the insert race.
2. The second came 500 ms later, found the row, waited 1.50 seconds for the winner's lock and got `40001`.
3. The third found the row consumed and delivered, and the inbox acked the copy without calling the consumer.

Nothing was in `_error`. The sequence was the same in all three runs, with every time within 0.02 seconds. Instead of `R-FAULT`, MassTransit logged an `R-RETRY` warning, and EF Core still logged the failed commands at error level.

So when the first run succeeds, the inbox gives you "the consumer runs once" on its own. It only gives you "the duplicate is dropped quietly" if a retry runs the losing copy again after the winner has finished.

## 5. Without a retry, a processed message sits in `_error`

Every concurrent duplicate became an `_error` message and three error-level log lines: `R-FAULT` from MassTransit, and "Failed executing DbCommand" and the save or query failure from EF Core. To an operator, that looks like a failed message. Usually it is not: another copy was being processed at that moment. Check that it finished before you delete this one.

What happens when someone replays it? From the [window test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html): inside the `DuplicateDetectionWindow` (30 minutes by default), the same `MessageId` was skipped. After the row was cleaned up, the same `MessageId` ran the consumer again. An `_error` queue is often replayed the next day, long after 30 minutes. I did not replay from `_error` in this test, but I did [in a separate one](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#after): with the row gone, the consumer that had already succeeded ran again.

## What to do

- **Put a retry on every endpoint that uses the inbox, before `UseEntityFrameworkOutbox`,** so it runs the whole inbox pass again. In this test, a losing copy needed three attempts to be skipped: one for the insert race, one for the lock, one to see the row consumed.
- **Allow at least one retry per extra copy, plus one for the insert race.** The losing copies retry at the same moment, and in each round only one gets the lock and is skipped. `Interval(5, 500 ms)` was enough in all runs with two and with three copies. With eight copies, two of them went to `_error` in 3 of 3 runs; with `Interval(10, 500 ms)` all eight were fine.
- **If you narrow the retry with `r.Handle<...>`, cover both errors.** They arrive in different outer exceptions, but MassTransit also compares the innermost one, so `r.Handle<PostgresException>()` matches both (from the source, and for `40001` in a small check outside this test).
- **Do not count on the lock to skip the copy.** Under the default `RepeatableRead`, the copy that waits for it fails.
- **Check `_error` messages before you replay them.** A `23505` on `AK_InboxState_MessageId_ConsumerId`, or a `40001` from the inbox's `SELECT ... FOR UPDATE`, usually means a duplicate. Check whether the work was done, especially if you replay after the duplicate detection window: then the inbox no longer stops the copy. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) for keeping your own processed ids.
- **Expect error logs for duplicates.** Without a retry, each losing copy produced three error-level log lines in this test. With the retry, the one losing copy still produced five warnings and errors in all, among them an `R-RETRY` warning, although it ended as a skip. If you alert on EF Core command errors, these will show up.
- **Keep the work inside the inbox transaction short.** The copy that blocked on the lock held a database session for the whole 2 seconds of the consumer. A slow consumer and a burst of duplicates can tie up connections and concurrency slots that do nothing. If the consumer runs longer than Npgsql's [`Command Timeout`](https://www.npgsql.org/doc/connection-string-parameters.html) (30 seconds by default), the waiting copy times out instead. That uses up a retry too, and a filtered retry only catches it with `r.Handle<TimeoutException>()` added.
- **Keep a business key anyway.** The inbox only knows the `MessageId`. As the window test showed, the same order sent with a new `MessageId` runs twice. A unique constraint on the thing that must happen once covers both.

## The setup

For each `ShipOrder`, the consumer adds a `Shipment` row through the same `DbContext`, publishes `OrderShipped` through the outbox, and increments a counter outside the transaction that stands in for an email. It also takes 2 seconds, so the copies really overlap:

```
public async Task Consume(ConsumeContext<ShipOrder> context)
{
    Interlocked.Increment(ref _consumerCalls);           // the "email"
    await AllEntered.Task.WaitAsync(Timeout);            // every copy has reached the endpoint
    await Task.Delay(TimeSpan.FromSeconds(2));
    db.Shipments.Add(new Shipment { OrderId = context.Message.OrderId, ... });
    await context.Publish(new OrderShipped(context.Message.OrderId));
    await db.SaveChangesAsync(context.CancellationToken);
}
```

The endpoint, here without the retry:

```
x.AddEntityFrameworkOutbox<InboxDb>(o => o.UsePostgres());

cfg.ReceiveEndpoint("ship-order", e =>
{
    e.PrefetchCount = 8;
    e.ConcurrentMessageLimit = 8;
    e.UseFilter(new CopyTracker(instance));   // records each attempt; holds copies at a barrier
    // in production: e.UseMessageRetry(...) here, before the outbox
    e.UseEntityFrameworkOutbox<InboxDb>(context);
    e.ConfigureConsumer<ShipOrderConsumer>(context);
});
```

The test publishes the copies with the same `MessageId` (`ctx.MessageId = messageId`) and a `copy` header, so it can tell them apart. A filter in front of the inbox records when each attempt of each copy came in, when it left and how it ended. In every case the consumer waits until every copy has reached the endpoint before it starts its 2 seconds, so the copies overlap by construction. Meanwhile a separate connection polls `pg_stat_activity` every 50 ms for sessions that wait on a lock.

In the "at once" cases the filter is also a barrier: it holds each copy until all copies have arrived, then lets them into the inbox together. Five cases, each with its own RabbitMQ and PostgreSQL containers:

1. **Two copies at once, one endpoint:** prefetch 8 and concurrency 8, both copies released together.
2. **Second copy while the consumer runs:** copy 2 is published after the consumer has started on copy 1. No barrier.
3. **Two copies at once, two instances:** two hosts, each with its own bus, on the same `ship-order` queue, each with prefetch 1 and concurrency 1, so RabbitMQ gives one copy to each.
4. **Three copies at once, one endpoint.**
5. **Two copies at once, with retry:** as case 1, plus `e.UseMessageRetry(r => r.Interval(5, TimeSpan.FromMilliseconds(500)))`.

Then it waits until the queue is empty and no attempt is in flight, waits 2 more seconds, and reads the tables and the `ship-order_error` queue. It asserts invariants, not timings: one consumer call, one `Shipment` row, one `OrderShipped`, one `InboxState` row, every other copy either skipped or faulted, one `_error` message per faulted copy, an empty queue, and every copy at the endpoint before the consumer finished.

## Why it fails, from the source

I read the MassTransit source at the `v8.5.13` tag. The inbox work happens in [`EntityFrameworkOutboxContextFactory`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkOutboxContextFactory.cs):

- **The lock.** Each pass opens a transaction (line 47) and runs the row lock statement for the message id and the consumer id (lines 52–56). On PostgreSQL that is `SELECT *, xmin FROM "InboxState" WHERE "MessageId" = @p0 AND "ConsumerId" = @p1 FOR UPDATE` ([`PostgresLockStatementFormatter`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/PostgresLockStatementFormatter.cs), lines 9–25). The transaction is `RepeatableRead` unless you change it ([`EntityFrameworkOutboxConfigurator`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/Configuration/EntityFrameworkOutboxConfigurator.cs), line 27). [The docs](https://masstransit.massient.com/configuration/middleware/outbox) say `Serializable` is the default; the 8.5.13 source does not.
- **The first pass only inserts.** If there is no row, the factory inserts one, saves, commits and starts the next pass (lines 60–74). `FOR UPDATE` on a row that does not exist yet locks nothing. What stops a second insert is the unique key on `MessageId` and `ConsumerId` (`HasAlternateKey` in [`EntityFrameworkOutboxConfigurationExtensions`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/EntityFrameworkOutboxConfigurationExtensions.cs), lines 245–249). In the test, the constraint was named `AK_InboxState_MessageId_ConsumerId`.
- **The consumer runs with the lock held.** On the next pass the row exists. The factory locks it, bumps `ReceiveCount` and calls the consumer inside the same transaction (lines 76–86). [`OutboxMessagePipe`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/OutboxMessagePipe.cs) calls the consumer only if the row is not marked consumed, then marks it (lines 35–53). The commit comes after that (line 104). So the row is locked for as long as your consumer runs.
- **A failure is rethrown.** Any exception rolls the transaction back and is rethrown (lines 115–127). The factory only runs a pass through EF Core's execution strategy if that strategy derives from `ExecutionStrategy` (lines 133–137). Npgsql's default `NpgsqlExecutionStrategy` does not ([efcore.pg v10.0.1](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlExecutionStrategy.cs), line 9), so the pass is not retried there.
- **No retry is added.** `UseEntityFrameworkOutbox` only connects the outbox observer to the endpoint (`EntityFrameworkOutboxConfigurationExtensions`, lines 37–52). A fault goes wherever it would go without the inbox: with no retry configured, the error transport filter moves the message to the `_error` queue ([`ErrorTransportFilter`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/ErrorTransportFilter.cs), lines 19–26).
- **Two instances share the row.** The consumer id is made from the consumer type, the message type and the endpoint name ([`OutboxConsumePipeSpecificationObserver`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Configuration/Configuration/InMemoryOutbox/OutboxConsumePipeSpecificationObserver.cs), line 106). Two instances on the same queue have the same consumer id, so they fight over the same row.

## What this test does not cover

- One consumer on one endpoint, a single-node broker and database.

- MassTransit v9. It [needs a license, and the end date of v8 support is 31 December 2026](https://massient.com/).

- Other isolation levels. The default is `RepeatableRead`. Under `ReadCommitted`, PostgreSQL lets a blocked `SELECT ... FOR UPDATE` see the committed row, so the waiting copy would probably be skipped instead of failing. The insert race would still fail with `23505`. The test covers neither. Do not switch to it to avoid the retry: MassTransit's author is ["fairly sure"](https://github.com/MassTransit/MassTransit/issues/4470) that the outbox needs `Serializable` or `RepeatableRead`.

- `EnableRetryOnFailure`. From the source, `NpgsqlRetryingExecutionStrategy` derives from `ExecutionStrategy` ([efcore.pg v10.0.1](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/NpgsqlRetryingExecutionStrategy.cs), line 19), so the factory retries inside the inbox. **It does not replace `UseMessageRetry`.** I tested it separately, five runs, without a message retry:

  - A copy that arrived during the consumer got `40001`, was retried inside the inbox and then skipped. Nothing went to `_error`.
  - In the insert race, the loser still failed with `23505` and went to `_error`.
  - When I closed the database connection at the first insert of the inbox row, the retry ran on the same `DbContext` and failed with "The instance of entity type 'InboxState' cannot be tracked". The message went to `_error`, and the consumer never ran. This is a [known problem](https://github.com/MassTransit/MassTransit/issues/4474).

  With `UseMessageRetry` and without `EnableRetryOnFailure`, all three ended well: one consumer run, one event, nothing in `_error`. So leave `EnableRetryOnFailure` off for the `DbContext` of the inbox, and let MassTransit retry with a new scope, as the advice in that issue says.

- SQL Server, MySQL and the other lock statements. They lock differently, so the errors will be different.

- A winner that fails. If the copy that ran the consumer had faulted after the other copy went to `_error`, neither would be processed. I did not test that.

- A copy that arrives while the winner is delivering its outbox messages, after the consumer. From the source, it would also wait for the lock. Not tested.

- Delayed redelivery, the bus outbox, sagas, several consumers on one endpoint, `UsePartitioner` keyed on the `MessageId` (which should keep the copies from running in parallel on one instance), and a replay from `_error`.

More: [what the MassTransit EF Core inbox catches, and its duplicate detection window](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html), [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [MassTransit retry and redelivery with a poison message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html) and [EF Core, RepeatableRead and 40001 on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
