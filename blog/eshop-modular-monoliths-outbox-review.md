# EshopModularMonoliths' outbox, reviewed: one failed publish resends the batch, overlapping replicas send it twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html
- Summary: A reliability review of the Basket outbox in mehmetozkaya/EshopModularMonoliths, tested on PostgreSQL 17: one failed publish left all 5 rows unprocessed and the next pass sent 3 duplicates; two processors whose passes overlapped delivered 20 checkouts 40 times; the consumer creates a new order per delivery. With a tested fix.

Duong Quang Hung · 17 December 2026 · A reliability review of a public sample (commit a6994d9) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs)

[EshopModularMonoliths](https://github.com/mehmetozkaya/EshopModularMonoliths) is the companion repository of a popular course on modular monoliths in .NET. It is MIT-licensed, has around 70 forks, and is a clear, readable sample.

Its Basket module has a hand-written transactional outbox. The checkout handler writes a `BasketCheckoutIntegrationEvent` to an outbox table in the same transaction that deletes the basket, and a background service publishes it to RabbitMQ through MassTransit. That is the right shape, and the write side is correct.

The publishing side has two problems, and the consumer has a third. They are worth knowing before the pattern is copied into a real service.

I reviewed commit [a6994d9](https://github.com/mehmetozkaya/EshopModularMonoliths/blob/a6994d96cb2e06aaef600184a93a0faaad88b29b). The [tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs) run the processing pass of the repository's [`OutboxProcessor`](https://github.com/mehmetozkaya/EshopModularMonoliths/blob/a6994d96cb2e06aaef600184a93a0faaad88b29b/src/Modules/Basket/Basket/Data/Processors/OutboxProcessor.cs), copied verbatim under its MIT license. The only changes: the 10-second loop is replaced by a method that runs one pass at a time, and the `DbContext` is passed in instead of resolved from a DI scope. The event is a cut-down stand-in with a test-only `CheckoutId` for counting deliveries; the real event has no such id (see finding 3).

- The outbox table is real PostgreSQL 17.
- The bus is MassTransit's in-memory transport, with a consumer that counts deliveries.
- The publish failure is simulated with a MassTransit publish filter.

Each test ran three times with the same counts.

## The processor, in short

```csharp
var outboxMessages = await dbContext.OutboxMessages
    .Where(m => m.ProcessedOn == null)
    .ToListAsync(stoppingToken);

foreach (var message in outboxMessages)
{
    // resolve the type, deserialize
    await bus.Publish(eventMessage, stoppingToken);
    message.ProcessedOn = DateTime.UtcNow;
}

await dbContext.SaveChangesAsync(stoppingToken);   // once, after the loop
```

Everything sits inside a `try`/`catch` that logs the error, and the pass repeats every 10 seconds.

## Finding 1: one failed publish sends the earlier messages again

`ProcessedOn` is set in memory after each publish but saved only once, after the loop. If a publish fails partway through, the exception skips `SaveChangesAsync`. The messages that were already published stay unprocessed in the database, and the next pass publishes them again.

The test writes five checkouts to the outbox and makes the fourth publish of the first pass fail:

```
after the first pass:  3 delivered, 5 of 5 outbox rows still unprocessed
after the second pass: 8 deliveries for 5 checkouts (3 of them delivered twice)
```

Any publish that throws is enough, and so is a crash or a kill in the middle of a pass. A broker outage alone may not be: in [my test with MassTransit 8.5](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html) a publish without a timeout waited for the broker and did not throw, and then the pass stalls instead (the project uses 8.2.3, which I did not test). The more messages are waiting, the bigger the burst of duplicates: a failure at message 500 of a backlog resends the 499 before it.

From reading the code, a normal shutdown does the same: cancelling `stoppingToken` mid-pass makes `Publish` throw, the catch skips `SaveChangesAsync`, and a deploy can resend what was published in that pass.

The same happens if `SaveChangesAsync` itself fails after every publish succeeded, and that case is inherent to any outbox. Finding 1 adds a second, avoidable path.

A side note from the same run: the order in which checkouts got duplicated changed between runs. The query has no `ORDER BY`, so the publish order is whatever PostgreSQL returns.

## Finding 2: two replicas can publish the same rows twice

The query takes every unprocessed row, with no lock and no limit. `AddBasketModule` registers the processor as a hosted service, so a modular monolith scaled to two instances runs two processors (the repository's docker-compose runs one). Whenever their passes overlap, both read the same rows. In the test, a barrier made two processors start a pass at the same moment over 20 checkouts:

```
two processors, 20 checkouts: 40 deliveries; every checkout delivered twice
```

That is the worst case, forced. In normal running, each pass takes milliseconds every 10 seconds on unaligned timers, so usually one instance marks a row before the other polls. Passes do overlap when instances start together (the first pass runs before any delay) and during a long pass over a backlog, which is exactly when duplicates hurt most.

The unbounded query also means that after a long broker outage, one pass loads the entire backlog into one `DbContext` and publishes it in one go.

## Finding 3: the consumer turns a duplicate into a second order

At-least-once delivery means duplicates happen anyway: findings 1 and 2, a redelivery after a consumer crash, a broker failover. The consumer has to make them harmless. In the Ordering module, [`BasketCheckoutIntegrationEventHandler`](https://github.com/mehmetozkaya/EshopModularMonoliths/blob/a6994d96cb2e06aaef600184a93a0faaad88b29b/src/Modules/Ordering/Ordering/Orders/EventHandlers/BasketCheckoutIntegrationEventHandler.cs) builds a `CreateOrderCommand` with `var orderId = Guid.NewGuid();` for every delivery. `CreateOrderHandler` then adds a new order. Nothing ties the order to the checkout it came from, so each duplicate delivery becomes another order.

I did not run the Ordering module. This finding is from reading the code.

The fix takes three changes, because there is no stable id anywhere on the path today:

- The base `IntegrationEvent` declares `public Guid EventId => Guid.NewGuid();`, an expression-bodied getter that returns a new value every time it is read. The event needs a stored id, for example the outbox row's `Id`, set when the checkout handler writes it.
- The consumer must use that id instead of `Guid.NewGuid()`.
- `CreateOrderHandler` must honour it: today it ignores the DTO's id and calls `Order.Create(id: Guid.NewGuid(), ...)` itself, so fixing the consumer alone changes nothing.

Then a second insert hits the primary key. Alternatively, record processed event ids in the same transaction as the order. See [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## The fix for the processor, tested

```csharp
await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
var outboxMessages = await dbContext.OutboxMessages
    .FromSql($"""
        SELECT * FROM basket."OutboxMessages"
        WHERE "ProcessedOn" IS NULL
        ORDER BY "OccuredOn" LIMIT 100
        FOR UPDATE SKIP LOCKED
        """)
    .ToListAsync(ct);

foreach (var message in outboxMessages)
{
    // resolve and deserialize as before
    try { await bus.Publish(eventMessage, ct); }
    catch (Exception ex) { logger.LogError(ex, "..."); break; }   // later messages wait
    message.ProcessedOn = DateTime.UtcNow;
}

await dbContext.SaveChangesAsync(ct);   // marks for what was published
await transaction.CommitAsync(ct);
```

```
one failed publish:  2 of 5 left unprocessed after the first pass; 5 deliveries in total, each once, in outbox order
two processors:      20 deliveries for 20 checkouts, none twice
```

Three changes do the work:

- `FOR UPDATE SKIP LOCKED` lets each instance claim different rows. See [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html) for what it does to throughput.
- `LIMIT` bounds each pass.
- Stopping at the first failure and committing the marks for what was already published means nothing is sent twice by the relay. Within one instance it also keeps outbox order: a later checkout is not published before an earlier one that failed.

Duplicates are still possible if the process dies after a publish and before the commit, or if `SaveChanges` or the commit fails: the rollback releases the rows and they go out again. That is why finding 3 matters regardless.

Two more things before using this snippet in a real service:

- Keep the original outer `try`/`catch` and loop around it. An exception escaping `ExecuteAsync` stops the whole host by default ([measured here](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html)).
- The transaction and its row locks stay open while up to 100 messages are published. If the broker is unreachable, a publish can wait until reconnect or cancellation, holding a pooled connection idle in a transaction. Give publishing a timeout, or claim rows with a short lease column instead of holding locks across network calls.

What this fix does not handle: a message whose type cannot be resolved is still skipped and retried on every pass, as in the original, and it never stops being retried. A real service should mark it with an error or move it aside, and alert. With several instances, `SKIP LOCKED` also lets them publish in parallel (if one instance stops at row 5, another goes on with later rows), and a row whose transaction commits late is invisible to a pass, so ordering becomes approximate. If the order of events for the same basket matters, see [one relay at a time](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) or [commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Not a reliability issue, but worth fixing

The checkout event carries the payment card number, CVV and expiry. The consumer maps them into the order's payment data. So card data is stored as plain JSON in the outbox table and published to RabbitMQ. In a sample, that is understandable. In a real shop, card data should not travel in integration events at all: send a payment token instead.

## Summary

- **Outbox write:** transactionally correct: the event and the basket deletion are in one transaction. But the event carries no stable id.
- **Processor:** saves its progress only at the end of a pass, so one failure republishes everything before it. No locking, so replicas whose passes overlap publish the same rows twice. No `ORDER BY` and no batch limit.
- **Consumer:** not idempotent. Each delivery creates a new order, and nothing on the path carries an id it could use.

The tests and the fixed processor are in [reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs). The same review method found similar issues in [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html), [modular-monolith-with-ddd](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html) and [evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). The full list of checks is in [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Related: [when an outbox publish fails: mark it done, stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), tested against a transient failure, a poison message and a broker outage.

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: finding 1 said "a broker restart, a network blip or a publish timeout is enough". The processor publishes without a timeout, and in my own MassTransit test such a publish waits for the broker and does not throw, so the sentence now names what does trigger the duplicates: a publish that throws, or a crash in the middle of a pass.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
