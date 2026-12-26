# MassTransit EF Core inbox, measured: it drops duplicates inside the window, not after it or with a new MessageId

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-19
- Updated: 2026-12-25
- Tested: Measured with a RabbitMQ and PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html
- Summary: The EF Core inbox drops copies with the same MessageId for 30 minutes by default. After that, or with a new MessageId, the consumer runs again.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 19 December 2026 · Measured with [a RabbitMQ and PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxDuplicateWindowTests.cs)

You put `UseEntityFrameworkOutbox` on a MassTransit receive endpoint, and it comes with an inbox. Every message the consumer handles gets a row in an `InboxState` table, and if the same message arrives again, the consumer is not called. The docs call this "exactly-once consumer behavior". Which duplicates does it really stop?

**Only copies with the same `MessageId` that arrive while the row still exists: 30 minutes after the message was finished, by default.**

- **Dropped:** [the same `MessageId` published three times, and a broker redelivery after a lost ack](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#inside). The consumer ran once.
- **Not dropped:** [the same `MessageId` after the window](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#after). The row was gone and the consumer ran a second time.
- **Not dropped:** [the same order with a new `MessageId`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#newid), for example from a client that retries a request. The consumer ran twice.

So set `DuplicateDetectionWindow` to the longest time a copy can still come back, and keep a unique constraint on the business key for the rest. The details are in [what to do](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#todo).

**Check your own code first.** MassTransit's [outbox sample](https://github.com/MassTransit/Sample-Outbox/blob/1ab8e66ebf96e5733e68c2f4d2201276f38ed9c5/src/Sample.Worker/Program.cs#L69) sets the window to 30 seconds. If you copied that line, you have 30 seconds, not 30 minutes.

I measured the dropped and not dropped cases with MassTransit 8.5.13, RabbitMQ 4.1, PostgreSQL 17 and Npgsql's EF Core provider 10.0. In [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxDuplicateWindowTests.cs), each duplicate came after the first copy was finished, and the window was shortened to 3 seconds. Copies that arrive at the same time are in [a separate test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html).

## The results

| Case | Deliveries | Consumer calls (emails) | `Shipment` rows | `OrderShipped` events | `InboxState` rows |
|---|---|---|---|---|---|
| Same MessageId, three times | 3 | **1** | 1 | 1 | 1, `ReceiveCount` 6 |
| Broker redelivery after the commit | 2 (1 flagged redelivered) | **1** | 1 | 1 | 1, `ReceiveCount` 5 |
| Same MessageId after a 3 s window (default 30 min) | 2 | **2** | 2 (same MessageId) | 2 | 1 (the new one), `ReceiveCount` 4 |
| New MessageId, same order | 2 | **2** | 2 | 2 | 2, `ReceiveCount` 4 each |

The consumer adds one `Shipment` row, publishes one `OrderShipped` event and increments a counter outside the transaction, the "email". [The setup](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#setup) has the details.

In every case, `OutboxMessage` and `OutboxState` had 0 rows at the end, and the queue was empty. The final version of the test passed twice in a row, and every count was the same in both runs.

The redelivery case, as the test prints it (shortened):

```
BrokerRedeliveryAfterCommit:
  deliveries to ship-order: 2 (1 flagged redelivered)
  consumer calls (emails):  1
  Shipment rows:            1 (distinct MessageIds 1)
  OrderShipped received:    1
  receives ok / faulted:    1 / 1
  InboxState rows:          1 [msg 5bfea2e3 ReceiveCount=5 Consumed=set Delivered=set]
  OutboxMessage rows:       0, OutboxState rows: 0
  timeline: publish copy 1@0.00s; delivery@0.00s; consumer called@0.01s;
    committed, holding before ack@0.02s; connections closed@1.09s; released@1.59s;
    receive fault OperationInterruptedException@1.59s;
    delivery (redelivered)@2.60s; receive+ack ok@2.60s
  warnings/errors:          1 first: Error Consumer Channel Shutdown: ...
```

## 1. Inside the window, the consumer ran once

**Same `MessageId`, three times.** The consumer ran for the first copy only. One `Shipment` row, one `OrderShipped`, one "email". The two later copies were acked without calling the consumer, about 10–20 ms after they arrived.

**Broker redelivery.** The connection closed while the message was unacked, so the broker requeued it. The redelivered copy arrived 1.0 second after the receive faulted, in both runs, flagged as redelivered. The inbox found the row, marked consumed and delivered, and acked the copy. In the [broker restart test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html), without the inbox, the same lost ack ran the handler twice. Here it ran once, and so did the email.

In the log, the lost ack shows as a receive fault with `OperationInterruptedException` and "Consumer Channel Shutdown" at error level. That this fault is the failed ack is my inference: the test only sees that the receive faulted after the consumer had finished.

In the [publish outage test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html), one publish that completed once was delivered twice. A later check showed that the two copies had different `MessageId`s, so the inbox would not drop the second one. It would if the publisher set `ctx.MessageId` itself, from the first attempt.

## 2. After the window, the same MessageId ran again

With a 3-second window and a 1-second `QueryDelay`, the cleanup service deleted the row 3.7 and 3.6 seconds after its `Delivered` time, in the two runs. That fits the source: the row becomes old enough after 3 seconds, and the next sweep comes within a second. The test polled every 100 ms.

Then the same `MessageId` was published again, and the consumer ran a second time. Two `Shipment` rows with the same `MessageId`, two `OrderShipped` events, two emails. The inbox had one fresh row, with `ReceiveCount` 4, as if it had never seen the message. The [evolutionary-architecture review](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html) said this from reading the code; now it is measured.

### How a copy can come back after 30 minutes

Two ways. I tested both with a 3-second window, and in 3 of 3 runs each the consumer ran a second time. With the default window, and so with the row still there, it ran once:

- **A replay from `_error`.** If the consumer failed, the message was never consumed, so replaying it is meant to run it. But one endpoint can have several consumers, each with its own inbox row. If consumer A succeeds and consumer B faults, the message goes to `_error`. Replay it the next day, after A's row is gone, and A runs again. The same goes for an operator who replays a copy that was in fact processed.
- **A late redelivery.** An ack is lost just before a broker outage of more than 30 minutes, while the service (or another instance of it) keeps running and its cleanup deletes the row. If the only consumer process was down as well, the row is still there when it starts again. With the 3-second window, a new process started 12 seconds later still dropped the copy (3 of 3 runs). Do not rely on it: with 11 slow messages in front of the copy, the new process deleted the row first, and the consumer ran a second time (3 of 3 runs).

## 3. A new MessageId is a new message

The same order, sent again with a new `MessageId`, was processed twice. There were two `InboxState` rows, one per `MessageId`. The inbox never looks at the body, so it cannot know that both are about the same order.

This duplicate is a common one: a client that retries a request after a timeout, an HTTP handler that publishes once per call, a job that runs twice. Each makes a new `Publish`, and MassTransit gives each a new `MessageId`.

For those you need a business key: a unique constraint on the order id in the `Shipment` table, or the `processed_messages` claim from the [outbox pattern post](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), with the order id instead of the message id. Keep the consumer name in the key, and use a different name for each kind of message: with the order id alone, a second consumer, or a later message about the same order, would be skipped.

## What to do

- **Use the inbox for what it catches.** A broker redelivery, or the same message sent twice with the same `MessageId`, called the consumer once in this test. Writes through the same `DbContext` and messages published through the outbox happened once.
- **Set `DuplicateDetectionWindow` to the longest time a copy can still arrive.** Thirty minutes is short next to an `_error` queue that someone replays tomorrow, or an outage that holds messages for hours. The rule from the [idempotent consumers post](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): keep processed ids at least as long as a duplicate can still arrive. A longer window means a bigger `InboxState` table: messages per day, times the consumers that handle each one, times the days. At 100,000 messages a day and one consumer, 7 days is about 700,000 rows. The cleanup searches on `Delivered`, which [has an index](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/EntityFrameworkOutboxConfigurationExtensions.cs#L261) (from the source; I did not test a table that size). Keep the cleanup service running, or nothing is ever deleted.
- **Set the same window in every service that calls `AddEntityFrameworkOutbox` on the same tables**, also in an API that only publishes. Each service deletes rows by its own window, and the default is 30 minutes. A service that only uses the bus outbox can [turn its own cleanup off](https://masstransit.massient.com/configuration/middleware/outbox) with `o.DisableInboxCleanupService()`, as long as the consumer service still runs it. I tested this with a window of 1 hour in the consumer service and 5 seconds in a service that only publishes. The publisher deleted the row after 6 seconds, and the same message then ran the consumer a second time, in 5 of 5 runs. With the same window in both, or with the publisher's cleanup turned off, the consumer ran once (5 of 5 each).
- **Keep a business key for the rest.** Put a unique constraint on the thing that must happen once, such as the shipment for an order, and insert with `ON CONFLICT DO NOTHING`. Do not just catch the violation of a normal `Add`: the failed row stays in the `DbContext`, and the inbox tries to save it again. In my test the message then went to `_error` and the event from the consumer was not sent, in 3 of 3 runs. `ON CONFLICT DO NOTHING` worked, but the consumer went on and still sent its event. To prevent that, return when the insert gives 0 rows. No event is lost if only this consumer writes that row, through the same `DbContext`: the row and the event are then saved in one transaction. I tested it with 300 orders, three messages for each, and a consumer that threw at random after the insert and the publish. In five runs every order got one row and one event. When I also closed database connections during the work, no event was lost, but 7 to 13 of the 300 were sent twice, with the same `MessageId`. So their consumer needs an inbox too. If you do catch it, detach the failed row before the consumer returns: `db.Entry(row).State = EntityState.Detached`. That worked too, with one row; if you saved more rows in that call, handle each of them.
- **Configure a message retry before the inbox.** Without one, a copy that arrives while the first is still running [fails and goes to `_error`](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html).
- **Do not call `context.Redeliver()` in a consumer behind this inbox on 8.5.13: the message is lost.** The first attempt counts as consumed, so the inbox drops the later copy. I saw this in a small check outside the test (in-memory transport, PostgreSQL 17); the [release notes](https://masstransit.massient.com/reference/change-log) list the fix in 9.3.1.
- **Send a stable id to external systems.** The email went once only because the consumer was called once. If the consumer is called twice, for any of the reasons above, the email goes twice. Pass the order id or the message id as the idempotency key, if the API takes one.
- **Make publishers reuse the `MessageId` when they retry the same message.** Set `ctx.MessageId` yourself on the first publish and reuse it on every resend; MassTransit's own retry also makes a new id. Then the inbox can drop the copy. Better: publish through the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), which resends the stored message with its id.
- **Do not read `ReceiveCount` as "times delivered", or alert on `ReceiveCount > 1`.** It was 4 for a message that published one event and was delivered once. [Why](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#receivecount).
- **Watch for `InboxState` rows without a `Delivered` time.** From the source, the cleanup never deletes them. The main example is a consumer that keeps faulting until the message goes to `_error`. Its row was inserted and committed before the consumer ran, and never marked consumed or delivered. Do not delete a row that has a `Consumed` time but no `Delivered` time: the consumer's work is saved, but its events may still wait in `OutboxMessage`. If the message is in `_error`, replay it with the same `MessageId`: the inbox skips the consumer and sends what is left (from the source, not tested).
- **Wait for the bus before you publish in tests.** In two early runs, before the final version, three of the four cases never received their first message (the test timed out with 0 deliveries and 0 consumer calls), most likely because the test published right after `StartAsync`, before the queue was bound. `MassTransitHostOptions.WaitUntilStarted` is `false` by default. With `true`, the source says, the hosted service "will not return from StartAsync until the bus has started", and with that setting the problem did not come back. The final test also sets `StartTimeout` to 60 seconds, so a slow start fails instead of hanging.

## The setup

One receive endpoint, `ship-order`, with the EF Core outbox and inbox on PostgreSQL. The package is `MassTransit.EntityFrameworkCore`.

First map MassTransit's three tables in `OnModelCreating` of your `DbContext` ([docs](https://masstransit.massient.com/configuration/middleware/outbox)), and add a migration:

```csharp
modelBuilder.AddInboxStateEntity();
modelBuilder.AddOutboxMessageEntity();
modelBuilder.AddOutboxStateEntity();
```

Do not skip this. In a separate check without it, the bus started normally, but the consumer was never called. Both messages went to `_error`, in 2 of 2 runs, with `Entity type not found: MassTransit.EntityFrameworkCoreIntegration.InboxState`.

Then add the registration and the endpoint. The window and the retry line are not in the test; add them in production:

```csharp
x.AddEntityFrameworkOutbox<InboxDb>(o =>
{
    o.UsePostgres();
    o.DuplicateDetectionWindow = TimeSpan.FromDays(7);   // not in the test, default 30 minutes; choose your own
});

cfg.ReceiveEndpoint("ship-order", e =>
{
    e.UseMessageRetry(r => r.Interval(5, TimeSpan.FromMilliseconds(500)));   // not in the test; before the outbox, so each attempt is a new inbox pass
    e.UseEntityFrameworkOutbox<InboxDb>(context);
    e.ConfigureConsumer<ShipOrderConsumer>(context);
});
```

The consumer does three things for each `ShipOrder` message:

- it adds a `Shipment` row through the same `DbContext`, so in the inbox transaction. The table has no unique constraint, so it shows every time the consumer ran;
- it publishes `OrderShipped`, which goes through the outbox; a second endpoint without the outbox counts those events;
- it increments a counter outside the transaction. That counter stands in for an email or a card charge: anything that is not in your database.

Four cases, each with its own RabbitMQ and PostgreSQL containers:

1. **Same MessageId, three times:** the test publishes `ShipOrder` with a fixed `MessageId`, waits until it is handled, then publishes it twice more with the same `MessageId` (`ctx.MessageId = id` in the publish pipe).
2. **Broker redelivery after the commit:** a filter on the endpoint, outside the outbox, holds the message after the inbox and outbox work has committed and the event was sent. The test runs `rabbitmqctl close_all_connections`, waits until the old connection is gone, and lets the filter return. The message was still unacked when the connection closed, so the broker requeues it and redelivers it.
3. **Same MessageId after the window:** `DuplicateDetectionWindow = 3 s` (default 30 min) and `QueryDelay = 1 s`. The test waits until the cleanup service has deleted the `InboxState` row, then publishes the same `MessageId` again.
4. **New MessageId, same order:** the same `ShipOrder`, same order id, published again with a new `MessageId`.

After each case, the test waits 2 seconds and until the queue shows 0 ready and 0 unacked, then reads the tables. It asserts the consumer calls and rows in the results table and a few invariants: one `Shipment` row and one `OrderShipped` per consumer call, an empty queue, and no rows left in `OutboxMessage`.

## How the inbox works, from the source

I read the MassTransit source at the `v8.5.13` tag:

- **The key** is the message id plus the consumer id. [`EntityFrameworkOutboxContextFactory`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkOutboxContextFactory.cs) takes the message id from `GetOriginalMessageId()`. That is the `MT-OriginalMessageId` header if the message has one, otherwise its `MessageId` ([`SendContextExtensions`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit.Abstractions/Contexts/SendContextExtensions.cs)). The consumer id is a hash of the consumer type, the message type and the queue name ([`OutboxConsumePipeSpecificationObserver`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Configuration/Configuration/InMemoryOutbox/OutboxConsumePipeSpecificationObserver.cs), [`JobMetadataCache`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/JobService/JobService/JobMetadataCache.cs)).
- **The lock.** The factory locks the `InboxState` row for that key, with `SELECT ... FOR UPDATE` on PostgreSQL ([`PostgresLockStatementFormatter`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/PostgresLockStatementFormatter.cs)). If there is no row, it inserts one.
- **The skip.** [`OutboxMessagePipe`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/OutboxMessagePipe.cs) calls the consumer only if the row is not marked consumed. If the row is consumed and its outbox messages were delivered, it removes leftover outbox messages and stops.
- **The window.** `DuplicateDetectionWindow` defaults to 30 minutes, and `QueryDelay` to 10 seconds ([`EntityFrameworkOutboxConfigurator`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/Configuration/EntityFrameworkOutboxConfigurator.cs)). The receive path never looks at the window. Only the cleanup does.
- **The cleanup.** `AddEntityFrameworkOutbox` registers a hosted service, [`InboxCleanupService`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/InboxCleanupService.cs), unless you call `DisableInboxCleanupService()`. Every `QueryDelay` (at once again, while it keeps finding rows) it deletes up to 100 rows (`QueryMessageLimit`) whose `Delivered` time is older than the window. So the window counts from when the message was finished, not from when it was received.

The [current docs](https://masstransit.massient.com/concepts/outbox), which describe v9, say the inbox locks the message "by its inbox identity (normally the original `MessageId` for that attempt)".

### What stays in the tables

`InboxState` keeps one row per message and consumer, with `Received`, `Consumed` and `Delivered` times, until the cleanup removes it. With the default window, that is everything your consumers handled in the last 30 minutes or so, plus rows without a `Delivered` time.

`OutboxMessage` was empty at the end of every case. The consumer outbox stores the `OrderShipped` it publishes there, sends it after the consumer completes, and then deletes it (`RemoveOutboxMessages` in [`DbContextOutboxConsumeContext`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/DbContextOutboxConsumeContext.cs)). `OutboxState` was empty too: the docs say it is used by the bus outbox's delivery service, which this test did not use.

### Why `ReceiveCount` was 4 after one delivery

From the source: the factory runs its loop several times for one message, each time in its own transaction. Insert the row, call the consumer, send the outbox messages, mark them delivered, and finish. Each pass after the first adds 1. With the default `MessageDeliveryLimit` of 1, each pass sends one outbox message, so a consumer that publishes N messages ends at N + 3. This consumer published one event, so 4. Each duplicate added 1 more: 6 after three copies, 5 after the redelivery. v9 counts differently, according to its release notes.

## What this test does not cover

- One consumer, one message at a time, a single-node broker and database, two runs of the final test.
- MassTransit v9. It [needs a license, and the end date of v8 support is 31 December 2026](https://massient.com/).
- A consumer that fails after its email but before the commit. Then the transaction rolls back, the message is retried, and the email runs again. The inbox cannot help with that. I measured it in a separate test: with `UseMessageRetry` and a consumer that failed twice and then succeeded, the call was made 3 times and one row was saved, in 5 of 5 runs.
- A duplicate that arrives after the window but before the cleanup sweep. From the source, it would still be dropped, because only the cleanup looks at the window. I did not test that timing.
- Rows that never get a `Delivered` time because an outbox delivery keeps failing. From the source, the cleanup never deletes those either.
- The bus outbox (`UseBusOutbox`), sagas, SQL Server, retry or redelivery settings, and waiting out the real 30 minutes. Two consumers on one endpoint and a replay from `_error` ran only in the separate test in [section 2](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html#after).

More: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [the outbox pattern without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [a MassTransit consumer when RabbitMQ restarts mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html) and [MassTransit Publish during a broker outage](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
