# MassTransit EF Core inbox, measured: it drops duplicates inside the window, not after it or with a new MessageId

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-19
- Updated: 2026-12-23
- Tested: Measured with a RabbitMQ and PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html
- Summary: I tested MassTransit's EF Core inbox on RabbitMQ and PostgreSQL. A redelivery, or the same MessageId sent 3 times, called the consumer once. After the duplicate detection window (30 min by default, 3 s in the test), or with a new MessageId, it ran twice.

Duong Quang Hung · 19 December 2026 · Measured with [a RabbitMQ and PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxDuplicateWindowTests.cs)

MassTransit's Entity Framework Core outbox has an inbox built in. Put `UseEntityFrameworkOutbox` on a receive endpoint, and every message the consumer handles gets a row in an `InboxState` table, keyed by its `MessageId` and the consumer. If the same message arrives again, the consumer is not called. The docs call this "exactly-once consumer behavior".

That sounds like the end of duplicates. It is not quite. The row is deleted after a while, and the key is the `MessageId`, not your order. So I measured three questions. Does a duplicate inside the window really skip the consumer? What happens when the same `MessageId` comes back after the window? And what about a producer that sends the same thing again with a new `MessageId`?

This builds on two earlier tests. In the [broker restart test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html), a lost ack made the handler run twice, and I wrote that the inbox "handles this case for some side effects". In the [publish outage test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html), one publish that completed once was delivered twice. This post simulates both kinds of duplicate, with the inbox on. MassTransit 8.5.13, RabbitMQ 4.1, PostgreSQL 17, Npgsql's EF Core provider 10.0.

## What the source says

I read the MassTransit source at the `v8.5.13` tag:

- **The key.** [`EntityFrameworkOutboxContextFactory`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/EntityFrameworkOutboxContextFactory.cs) takes the message id from `GetOriginalMessageId()`. That is the `MT-OriginalMessageId` header if the message has one, otherwise its `MessageId` ([`SendContextExtensions`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit.Abstractions/Contexts/SendContextExtensions.cs)). It locks the `InboxState` row for that id and the consumer id, with `SELECT ... FOR UPDATE` on PostgreSQL ([`PostgresLockStatementFormatter`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/PostgresLockStatementFormatter.cs)). If there is no row, it inserts one. The consumer id is a hash of the consumer type, the message type and the queue name ([`OutboxConsumePipeSpecificationObserver`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Configuration/Configuration/InMemoryOutbox/OutboxConsumePipeSpecificationObserver.cs), [`JobMetadataCache`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/JobService/JobService/JobMetadataCache.cs)).
- **The skip.** [`OutboxMessagePipe`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/OutboxMessagePipe.cs) calls the consumer only if the row is not marked consumed. If the row is consumed and its outbox messages were delivered, it removes leftover outbox messages and stops.
- **The window.** `DuplicateDetectionWindow` defaults to 30 minutes, and `QueryDelay` to 10 seconds ([`EntityFrameworkOutboxConfigurator`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/Configuration/Configuration/EntityFrameworkOutboxConfigurator.cs)). The receive path never looks at the window. Only the cleanup does.
- **The cleanup.** `AddEntityFrameworkOutbox` registers a hosted service, [`InboxCleanupService`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/InboxCleanupService.cs), unless you call `DisableInboxCleanupService()`. Every `QueryDelay` (at once again, while it keeps finding rows) it deletes up to 100 rows (`QueryMessageLimit`) whose `Delivered` time is older than the window. So the window counts from when the message was finished, not from when it was received. A row that never got a `Delivered` time is never deleted.

The [current docs](https://masstransit.massient.com/concepts/outbox) say the inbox locks the message "by its inbox identity (normally the original `MessageId` for that attempt)".

## The setup

One receive endpoint, `ship-order`, with the EF Core outbox and inbox on PostgreSQL:

```
x.AddEntityFrameworkOutbox<InboxDb>(o => o.UsePostgres());

cfg.ReceiveEndpoint("ship-order", e =>
{
    e.UseEntityFrameworkOutbox<InboxDb>(context);
    e.ConfigureConsumer<ShipOrderConsumer>(context);
});
```

The consumer does three things for each `ShipOrder` message:

- it adds a `Shipment` row through the same `DbContext`, so in the inbox transaction;
- it publishes `OrderShipped`, which goes through the outbox; a second endpoint without the outbox counts those events;
- it increments a counter outside the transaction. That counter stands in for an email or a card charge: anything that is not in your database.

The `Shipment` table has no unique constraint, so it shows every time the consumer ran. Four cases, each with its own RabbitMQ and PostgreSQL containers:

1. **Same MessageId, three times:** the test publishes `ShipOrder` with a fixed `MessageId`, waits until it is handled, then publishes it twice more with the same `MessageId` (`ctx.MessageId = id` in the publish pipe).
2. **Broker redelivery after the commit:** a filter on the endpoint, outside the outbox, holds the message after the inbox and outbox work has committed and the event was sent. The test runs `rabbitmqctl close_all_connections`, waits until the old connection is gone, and lets the filter return. The message was still unacked when the connection closed, so the broker requeues it and redelivers it. This is the case from the [broker restart test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html), with the inbox on.
3. **Same MessageId after the window:** `DuplicateDetectionWindow = 3 s` (default 30 min) and `QueryDelay = 1 s`. The test waits until the cleanup service has deleted the `InboxState` row, then publishes the same `MessageId` again.
4. **New MessageId, same order:** the same `ShipOrder`, same order id, published again with a new `MessageId`. This is what an application-level retry does, or a request that a client sends twice.

After each case, the test waits 2 seconds and until the queue shows 0 ready and 0 unacked, then reads the tables. It asserts the counts below and a few invariants: one `Shipment` row and one `OrderShipped` per consumer call, an empty queue, and no rows left in `OutboxMessage`. The final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitInboxDuplicateWindowTests.cs) passed twice in a row. Every count was the same in both runs.

## The results

| Case | Deliveries | Consumer calls (emails) | `Shipment` rows | `OrderShipped` events | `InboxState` rows |
|---|---|---|---|---|---|
| Same MessageId, three times | 3 | **1** | 1 | 1 | 1, `ReceiveCount` 6 |
| Broker redelivery after the commit | 2 (1 flagged redelivered) | **1** | 1 | 1 | 1, `ReceiveCount` 5 |
| Same MessageId after a 3 s window (default 30 min) | 2 | **2** | 2 (same MessageId) | 2 | 1 (the new one), `ReceiveCount` 4 |
| New MessageId, same order | 2 | **2** | 2 | 2 | 2, `ReceiveCount` 4 each |

In every case, `OutboxMessage` and `OutboxState` had 0 rows at the end, and the queue was empty. The four cases took 41.7 and 40.7 seconds in the two runs, container starts included. Each whole run, with the build, took 55 and 56 seconds.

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

Three copies with the same `MessageId` reached the endpoint. The consumer ran for the first one only. One `Shipment` row, one `OrderShipped`, one "email". The two later copies were acked without calling the consumer, about 10–20 ms after they arrived.

The broker redelivery went the same way. The connection closed while the message was unacked, so the broker requeued it. When the filter let go, the receive faulted with `OperationInterruptedException` and MassTransit logged "Consumer Channel Shutdown" at error level. That this fault is the failed ack is my inference: the test only sees that the receive faulted after the consumer had finished. The redelivered copy arrived 1.0 second after that fault, in both runs, flagged as redelivered. The inbox found the row, marked consumed and delivered, and acked it. In the [broker restart test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html), without the inbox, the same lost ack ran the handler twice. Here it ran once. The email ran once too, because the consumer was not called at all.

So for a duplicate that keeps its `MessageId`, the inbox does what it says. That covers a broker redelivery, and a publisher that sends the same message twice with the same `MessageId`. I did not check whether the two copies in the [publish outage test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html) shared a `MessageId`. If they did, the inbox would drop the second one.

## 2. After the window, the same MessageId ran again

With a 3-second window and a 1-second `QueryDelay`, the cleanup service deleted the row 3.7 and 3.6 seconds after its `Delivered` time, in the two runs. That fits the source: the row becomes old enough after 3 seconds, and the next sweep comes within a second. The test polled every 100 ms.

Then the same `MessageId` was published again, and the consumer ran a second time. Two `Shipment` rows with the same `MessageId`, two `OrderShipped` events, two emails. Right after the second copy was handled, the inbox had one fresh row for it, with `ReceiveCount` 4, as if it had never seen the message. The [evolutionary-architecture review](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html) said from reading the code that a later duplicate is processed again; this is that case, measured.

With the default of 30 minutes this needs a duplicate that comes back 30 minutes after the first copy was finished. Two ways that can happen, both inferred from the source and not tested:

- **A replay from `_error`.** A message that faulted was never consumed, so replaying it is meant to run it. But one endpoint can have several consumers. Each has its own inbox row. If consumer A succeeds and consumer B faults, the message goes to `_error`. Replay it the next day, after A's row is gone, and A runs again. The same goes for an operator who replays a copy that was in fact processed.
- **A late redelivery.** An ack lost just before a broker outage of more than 30 minutes, while the service (or another instance of it) keeps running and its cleanup deletes the row. If the only consumer process was down as well, the row is still there when the message comes back.

The [idempotent consumers post](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) has the rule for how long to keep processed ids: at least as long as a duplicate can still arrive.

## 3. A new MessageId is a new message

The same order, sent again with a new `MessageId`, was processed twice. Two `InboxState` rows, one per `MessageId`. The inbox has no idea that both are about the same order. It never looked at the body.

This is the duplicate the inbox cannot catch, and it is a common one: a client that retries a request after a timeout, an HTTP handler that publishes once per call, a job that runs twice. Each makes a new `Publish`, and MassTransit gives each a new `MessageId`. For those you need a business key: a unique constraint on the order id in the `Shipment` table, or the `processed_messages` claim from the [outbox pattern post](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), keyed by the order id instead of the message id.

## 4. What the tables look like

At the end of every case, `OutboxMessage` was empty. The consumer outbox stores the `OrderShipped` it publishes there, sends it after the consumer completes, and then deletes it (`RemoveOutboxMessages` in [`DbContextOutboxConsumeContext`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/DbContextOutboxConsumeContext.cs)). `OutboxState` was empty too. The docs say it is used by the bus outbox's delivery service, which this test did not use.

`InboxState` keeps one row per message and consumer, with `Received`, `Consumed` and `Delivered` times, until the cleanup removes it. With the default window, that is everything your consumers handled in the last 30 minutes or so, plus rows that never got a `Delivered` time.

One thing surprised me: `ReceiveCount` was 4 after a single delivery. It is not a delivery count. From the source: the factory runs its loop several times for one message, each time in its own transaction. Insert the row, call the consumer, send the outbox messages, mark them delivered, and finish. Each pass after the first adds 1. With the default `MessageDeliveryLimit` of 1, each pass sends one outbox message, so a consumer that publishes N messages ends at N + 3. This consumer published one event, so 4. Each duplicate added 1 more: 6 after three copies, 5 after the redelivery. Do not alert on `ReceiveCount > 1`.

## What to do

- **Use the inbox for what it catches.** A broker redelivery, or the same message sent twice with the same `MessageId`, called the consumer once in this test. Writes through the same `DbContext` and messages published through the outbox happened once.
- **Set `DuplicateDetectionWindow` from your real redelivery horizon.** Thirty minutes is short next to an `_error` queue that someone replays tomorrow, or an outage that holds messages for hours. A longer window means a bigger `InboxState` table. Keep the cleanup service running, or nothing is ever deleted.
- **Keep a business key for the rest.** A new `MessageId` is a new message to the inbox. Put a unique constraint on the thing that must happen once, such as the shipment for an order, and treat the violation as "already done".
- **Send a stable id to external systems.** The email counter ran once in the cases where the inbox worked, only because the consumer was not called. If the consumer is called twice, for any of the reasons above, the email goes twice. Pass the order id or the message id as the idempotency key, if the API takes one.
- **Make publishers reuse the `MessageId` when they retry the same message.** If a producer has to resend after a timeout, set the same `MessageId` on the new publish. Then the inbox can drop the copy. Better: publish through the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), which resends the stored message with its id.
- **Do not read `ReceiveCount` as "times delivered".** It was 4 for a message that published one event and was delivered once.
- **Watch for `InboxState` rows without a `Delivered` time.** From the source, the cleanup never deletes them. The main example: a consumer that keeps faulting until the message goes to `_error`. Its row was inserted and committed before the consumer ran, and never marked consumed or delivered.
- **Wait for the bus before you publish in tests.** In two early runs, before the final version, three of the four cases never received their first message (the test timed out with 0 deliveries and 0 consumer calls). `MassTransitHostOptions.WaitUntilStarted` is `false` by default, and the source says that if it is `true`, the hosted service "will not return from StartAsync until the bus has started". The test publishes right after `StartAsync`, most likely before the queue was bound. With `WaitUntilStarted = true` it did not happen again. The final test also sets `StartTimeout` to 60 seconds, so a slow start fails instead of hanging.

## What this test does not cover

- One consumer, one message at a time, a single-node broker and database. MassTransit 8.5.13, RabbitMQ 4.1, PostgreSQL 17. Two runs of the final test with the same counts.
- Copies that arrive at the same time. In this test each duplicate came after the first copy was finished. Two copies handled in parallel by two instances race for the same `InboxState` row; I did not test what the loser sees here. The [concurrent duplicates test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html) does: the consumer still ran once, but without a retry the losing copy failed and went to `_error`.
- A consumer that fails after its email but before the commit. Then the transaction rolls back, the message is retried, and the email runs again. The inbox cannot help with that, but I did not measure it here.
- A duplicate that arrives after the window but before the cleanup sweep. From the source, it would still be dropped, because only the cleanup looks at the window. I did not test that timing.
- Rows that never get a `Delivered` time, such as a consumer that faults until `_error`, or an outbox delivery that keeps failing. From the source, the cleanup never deletes them.
- The bus outbox (`UseBusOutbox`), sagas, SQL Server, multiple consumers on one message, an `_error` replay, retry or redelivery settings, and the 30-minute default itself. The window was shortened to 3 seconds to measure what happens after it.

More: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [the outbox pattern without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [a MassTransit consumer when RabbitMQ restarts mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html) and [MassTransit Publish during a broker outage](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
