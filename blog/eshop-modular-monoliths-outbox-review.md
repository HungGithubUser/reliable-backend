# EshopModularMonoliths' outbox, reviewed: one failed publish resends the messages before it, overlapping replicas send every message twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html
- Summary: One failed publish sent 3 messages again, and two overlapping processors delivered 20 checkouts 40 times. A review of the outbox, with a tested fix.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · A reliability review of a public sample (commit a6994d9) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs)

Did you copy the outbox from [EshopModularMonoliths](https://github.com/mehmetozkaya/EshopModularMonoliths) into a real service? Its write side is correct. Three things after that turn one checkout into two:

- **[One failed publish resends the earlier messages.](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html#finding-1)** The fourth of five publishes failed, and the next pass delivered the first three again: 8 deliveries for 5 checkouts.
- **[Two replicas can publish the same rows.](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html#finding-2)** There is no row lock. In a test that forced two processors to overlap, each of the 20 checkouts was delivered twice. The project's own docker-compose runs one instance, so this starts when you scale out.
- **[The consumer creates a new order for every delivery.](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html#finding-3)** The event carries no id that stays the same when the outbox publishes it again. This one is from reading the code.

A [tested fix for the processor](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html#fix) is below: row locks, a batch limit, and a stop at the first failure. The consumer needs [its own fix](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html#finding-3), which I did not test: send a fixed id with the event and use it as the order id. Do that one too, because no outbox can rule out duplicates completely.

## What was reviewed, and how

EshopModularMonoliths is the companion repository of a popular course on modular monoliths in .NET. It is MIT-licensed, has around 70 forks, and is a clear, readable sample. Nobody ordered this review.

Its Basket module has a hand-written transactional outbox. The checkout handler writes a `BasketCheckoutIntegrationEvent` to an outbox table in the same transaction that deletes the basket. A background service publishes it to RabbitMQ through MassTransit. That is the right shape. This review, made with AI tools, covers commit [a6994d9](https://github.com/mehmetozkaya/EshopModularMonoliths/tree/a6994d96cb2e06aaef600184a93a0faaad88b29b), still the newest on the main branch on 24 December 2026. I shared findings 1 and 2 with the project in [issue #7](https://github.com/mehmetozkaya/EshopModularMonoliths/issues/7). The [tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs) run the processing pass of the repository's [`OutboxProcessor`](https://github.com/mehmetozkaya/EshopModularMonoliths/blob/a6994d96cb2e06aaef600184a93a0faaad88b29b/src/Modules/Basket/Basket/Data/Processors/OutboxProcessor.cs), copied verbatim under its MIT license, with only these changes:

- The 10-second loop is replaced by a method that runs one pass at a time.
- The `DbContext` is passed in instead of resolved from a DI scope.
- The event is a cut-down stand-in with a test-only `CheckoutId` for counting deliveries. The real event has no such id (see finding 3).

The outbox table is real PostgreSQL 17. The bus is MassTransit's in-memory transport, with a consumer that counts deliveries, and a MassTransit publish filter simulates the publish failure. Each test ran three times with the same counts.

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

The more messages are waiting, the bigger the burst of duplicates: a failure at message 500 of a backlog resends the 499 before it.

The order in which checkouts got duplicated changed between runs. The query has no `ORDER BY`, so the publish order is whatever PostgreSQL returns.

### What triggers it, and what may not

- **A failed publish or a crash.** Any publish that throws is enough, and so is a crash or a kill in the middle of a pass.
- **A normal shutdown**, from reading the code: cancelling `stoppingToken` mid-pass makes `Publish` throw, the catch skips `SaveChangesAsync`, and a deploy can resend what was published in that pass.
- **A broker outage alone may not.** In [my test with MassTransit 8.5](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html) a publish without a timeout waited for the broker and did not throw, and then the pass stalls instead. The project uses 8.2.3, which I did not test.
- **A failing `SaveChangesAsync`** after every publish succeeded does the same, but that case is inherent to any outbox. Finding 1 adds a second, avoidable path.

## Finding 2: two replicas can publish the same rows twice

The query takes every unprocessed row, with no lock and no limit. `AddBasketModule` registers the processor as a hosted service, so a modular monolith scaled to two instances runs two processors (the repository's docker-compose runs one). Whenever their passes overlap, both read the same rows. In the test, a barrier made two processors start a pass at the same moment over 20 checkouts:

```
two processors, 20 checkouts: 40 deliveries; every checkout delivered twice
```

That is the worst case, forced. In normal running, each pass takes milliseconds every 10 seconds on unaligned timers, so usually one instance marks a row before the other polls. Passes do overlap in two situations:

- when instances start together, because the first pass runs before any delay;
- during a long pass over a backlog, which is exactly when duplicates hurt most.

The unbounded query also means that after a long broker outage, one pass loads the entire backlog into one `DbContext` and publishes it in one go.

## Finding 3: the consumer turns a duplicate into a second order

At-least-once delivery means duplicates happen anyway: findings 1 and 2, a redelivery after a consumer crash, a broker failover. The consumer has to make them harmless.

In the Ordering module, [`BasketCheckoutIntegrationEventHandler`](https://github.com/mehmetozkaya/EshopModularMonoliths/blob/a6994d96cb2e06aaef600184a93a0faaad88b29b/src/Modules/Ordering/Ordering/Orders/EventHandlers/BasketCheckoutIntegrationEventHandler.cs) builds a `CreateOrderCommand` with `var orderId = Guid.NewGuid();` for every delivery. `CreateOrderHandler` then adds a new order. Nothing ties the order to the checkout it came from, so each duplicate delivery becomes another order. The unique index on `OrderName` does not stop it, because the handler adds a random number to the name. I did not run the Ordering module. This finding is from reading the code.

### The consumer fix takes three changes

The outbox row has a stable id, but it is not sent with the event. MassTransit's own `MessageId` stays the same when the broker redelivers a message, but not when the outbox publishes it again. So all three are needed:

- The base `IntegrationEvent` declares `public Guid EventId => Guid.NewGuid();`, an expression-bodied getter that returns a new value every time it is read. The event needs a stored id, for example the outbox row's `Id`, set when the checkout handler writes it.
- The consumer must use that id instead of `Guid.NewGuid()`.
- `CreateOrderHandler` must honour it: today it ignores the DTO's id and calls `Order.Create(id: Guid.NewGuid(), ...)` itself, so fixing the consumer alone changes nothing.

Then a second insert hits the primary key. Catch that one error and treat the message as done, or MassTransit moves each duplicate to the error queue. Check the constraint name: the unique index on `OrderName` gives the same error code for a different order. And refuse an empty id: events written before this change may have none, and would all count as one order. Alternatively, record processed event ids in the same transaction as the order. See [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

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

The same two tests against the fixed processor:

```
one failed publish:  2 of 5 left unprocessed after the first pass; 5 deliveries in total, each once, in outbox order
two processors:      20 deliveries for 20 checkouts, none twice
```

Three changes do the work:

- `FOR UPDATE SKIP LOCKED` lets each instance claim different rows. See [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html) for what it does to throughput.
- `LIMIT` bounds each pass.
- Stopping at the first failure and committing the marks for what was already published means a failed publish no longer resends the messages before it. Within one instance it also keeps outbox order: a later checkout is not published before an earlier one that failed.

### Duplicates are still possible

If the process dies after a publish and before the commit, or if `SaveChanges` or the commit fails, the rollback releases the rows and they go out again. A normal shutdown in the middle of a pass does this too (from reading the code, not tested): the cancelled `ct` stops the loop, and then `SaveChangesAsync(ct)` throws on the same token. Passing `CancellationToken.None` to the save and the commit closes that case.

A crash can still send a message twice, and so can a publish that times out: [it may still arrive](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). That is why finding 3 matters regardless.

### Before using this snippet in a real service

- **Keep the original outer `try`/`catch` and loop around it.** An exception escaping `ExecuteAsync` stops the whole host by default ([measured here](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html)).
- **Give publishing a timeout**, or claim rows with a short lease column instead of holding locks across network calls. The transaction and its row locks stay open while up to 100 messages are published. If the broker is unreachable, a publish can wait until reconnect or cancellation, holding a pooled connection idle in a transaction.

### What this fix does not handle

- **A message whose type cannot be resolved** is still skipped and retried on every pass, as in the original, and it never stops being retried. A real service should mark it with an error or move it aside, and alert. With `LIMIT 100` this matters more than before: 100 such messages at the front fill every pass, and nothing newer is published.
- **A message that fails on every publish** stops the pass at the same place each time, so everything behind it waits. Count attempts and move it aside after a few.
- **A large backlog drains slowly.** With the original 10-second delay, `LIMIT 100` means at most about 10 messages a second per instance. Start the next pass at once when a pass was full and every message in it was published.
- **Order across instances is only approximate.** With several instances, `SKIP LOCKED` also lets them publish in parallel (if one instance stops at row 5, another goes on with later rows), and a row whose transaction commits late is invisible to a pass. If the order of events for the same basket matters, see [one relay at a time](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) or [commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Not a reliability issue, but worth fixing: card data in the event

The checkout event carries the payment card number, CVV and expiry. The consumer maps them into the order's payment data. So card data is stored as plain JSON in the outbox table and published to RabbitMQ. In a sample, that is understandable. In a real shop, card data should not travel in integration events at all: send a payment token instead.

## Code, method and related reviews

- The tests and the fixed processor are in [reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/EshopModularMonolithsOutboxTests.cs).
- The same review method found similar issues in [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html), [modular-monolith-with-ddd](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html) and [evolutionary-architecture-by-example](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html).
- The full list of checks is in [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).
- Related: [when an outbox publish fails: mark it done, stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html), tested against a transient failure, a poison message and a broker outage.
- Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: finding 1 said "a broker restart, a network blip or a publish timeout is enough". The processor publishes without a timeout, and in my own MassTransit test such a publish waits for the broker and does not throw, so the sentence now names what does trigger the duplicates: a publish that throws, or a crash in the middle of a pass.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
