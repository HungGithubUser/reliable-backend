# EF Core EnableRetryOnFailure with an outbox transaction: the retry that writes an orphan message

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Npgsql.EntityFrameworkCore.PostgreSQL 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html
- Summary: Wrapping the transaction in the strategy is not enough: with a reused DbContext, one dropped connection left 1 order and 2 outbox messages. Tested fix.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Npgsql.EntityFrameworkCore.PostgreSQL 10 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryingStrategyTests.cs)

You save an order and its [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) message in one explicit transaction, and you turn on `EnableRetryOnFailure` for connection problems. Both are common advice for EF Core on PostgreSQL. Together they fail in two ways:

- **[Loud](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#refused):** EF Core refuses the transaction with an `InvalidOperationException`.
- **[Quiet](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#orphan):** you wrap the transaction in the retry strategy, as the message says, but reuse the injected `DbContext`. After one dropped connection I had 1 order and 2 outbox messages, one of them for an order that never committed.

**The fix: [start every attempt with an empty change tracker](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#fix)**, best with a new `DbContext` inside the retried block. That gave 1 order and 1 message.

**Often simpler:** if one `SaveChanges` can write the order and the message, [drop the explicit transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#refused). EF Core then retries that call as a unit, and you need no strategy code. Keep the transaction, inside the strategy, if it also holds a second `SaveChanges`, raw SQL, or [`ExecuteUpdate` or `ExecuteDelete`](https://learn.microsoft.com/en-us/ef/core/saving/execute-insert-update-delete#transactions): those are not part of that one call.

I ran the two failures and the fix in [one test class](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryingStrategyTests.cs), several times with identical results. The failure is real, not mocked: an EF Core interceptor terminates the context's own PostgreSQL backend just before the first outbox insert. So the connection dies in the middle of the transaction, as in a database failover.

## The loud one: an explicit transaction is refused

```csharp
await using var tx = await db.Database.BeginTransactionAsync();
db.Orders.Add(order);
await db.SaveChangesAsync();   // throws here
```

```
InvalidOperationException: The configured execution strategy 'NpgsqlRetryingExecutionStrategy' does not
support user-initiated transactions. Use the execution strategy returned by
'DbContext.Database.CreateExecutionStrategy()' to execute all the operations in the transaction as a
retriable unit.
```

Did you never turn on retries? With Aspire, `AddNpgsqlDbContext` [does it for you](https://github.com/dotnet/aspire/blob/v13.1.0/src/Components/Aspire.Npgsql.EntityFrameworkCore.PostgreSQL/AspireEFPostgreSqlExtensions.cs#L83-L86), unless you set `DisableRetry` (from the 13.1.0 source, not tested).

A retrying strategy cannot replay the statements that ran earlier in your transaction, so it refuses to run inside one. The fix, from the message and from Microsoft's [connection resiliency docs](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency): hand the whole transaction to the strategy as a delegate. On a transient failure, the strategy runs the delegate again from the top.

If one `SaveChanges` can write both rows, you need no explicit transaction: it is [atomic by default](https://learn.microsoft.com/en-us/ef/core/saving/transactions), and the strategy retries it as a unit. In a separate test I killed the connection before the inserts, between them and before the `COMMIT`: 1 order and 1 message each time, 3 of 3 runs. A `COMMIT` that succeeded without an answer is [a different problem](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

## The quiet one: the retried block reuses the change tracker

This is the obvious way to apply that fix in a handler that already has a `DbContext` injected. It is wrong:

```csharp
var strategy = db.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var order = new Order { Id = Guid.NewGuid(), Customer = customer };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.Outbox.Add(new OutboxMessage { OrderId = order.Id, Type = "OrderPlaced" });
    await db.SaveChangesAsync();          // the connection dies here on the first attempt
    await tx.CommitAsync();
});
```

The strategy caught the failure, ran the block a second time, and that attempt committed. `ExecuteAsync` returned normally. Then I counted the rows:

```
attempts: 2, connection kills: 1, outbox INSERT commands: 3
change tracker at the start of attempt 2: [OutboxMessage:Added, Order:Unchanged]
in the database: 1 order, 2 outbox messages, 1 pointing at an order that does not exist
```

A relay would publish the leftover message like any other. Downstream services would get an event for an order that never committed, next to the real one.

### Where the extra message comes from

1. The first attempt's first `SaveChanges` succeeded inside the transaction, so EF marked that order `Unchanged`.
2. The connection then died during the outbox insert, and the transaction was gone with it, order included.
3. The failed `SaveChanges` left its outbox message `Added`.
4. The retry created a new order with a new id. Its first `SaveChanges` saved everything that was `Added`: the new order, plus the leftover message pointing at the first order's id. That is why there were three outbox insert commands across the two attempts.

EF Core also still tracks the first order as saved (`Unchanged`), but it is not in the database. Any later change to it would produce an update that matches no row.

### The logs do not show it

EF logs a transient failure and a retry: `CommandError` and `SaveChangesFailed` at Error level, and `ExecutionStrategyRetrying` at Information. Nothing says that the retry also committed leftovers from the failed attempt.

## The fix: every attempt starts from an empty change tracker

```
new DbContext per attempt:          attempts 2, 1 order, 1 outbox message, 0 orphans
ChangeTracker.Clear() first:        attempts 2, 1 order, 1 outbox message, 0 orphans
```

In both, the change tracker was empty at the start of each attempt.

- **A new context per attempt** is the safer default. Microsoft's example does this: it creates the `DbContext` inside the delegate, but the page doesn't say that this is what makes the retry safe. With dependency injection, use `IDbContextFactory`, and use a second context only to create the strategy. **Not with MassTransit's EF Core bus outbox:** `IPublishEndpoint` writes to the `DbContext` of its own scope, so with a factory context the data is saved but [the message is never sent](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#other-ways). There, create a new service scope per attempt, take both the `DbContext` and `IPublishEndpoint` from it, and publish before the last `SaveChanges` (not tested with a retry).
- **`ChangeTracker.Clear()`** at the top of the delegate fits a scoped, injected context, but it throws away everything else tracked in that scope: entities loaded earlier, changes not yet saved, and anything a framework added before your handler ran. MassTransit's EF Core bus outbox, for example, puts its own outbox rows into your `DbContext` (see [the MassTransit outbox review](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html)). Use it only when you know the context holds nothing but what the block itself adds.

Either way, load what the block needs inside the block.

The first option in full, for a handler whose order id comes from the message ([why that matters](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#stable-key)). The linked test does not include the check for an existing order. In a separate test I ran this code, without the token on its last line (tested on its own), and cut the connection between the two `SaveChanges` calls, and before, during and after the commit, 3 runs each. The order and its message were saved exactly once every time.

```
await using var outer = await factory.CreateDbContextAsync(ct);
var strategy = outer.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async ct =>
{
    await using var db = await factory.CreateDbContextAsync(ct);   // a new, empty change tracker on every attempt
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await db.Orders.AnyAsync(o => o.Id == message.OrderId, ct))
        return;                                                    // an earlier attempt or delivery already committed
    db.Orders.Add(new Order { Id = message.OrderId, Customer = message.Customer });
    await db.SaveChangesAsync(ct);
    db.Outbox.Add(new OutboxMessage { OrderId = message.OrderId, Type = "OrderPlaced" });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
}, ct);   // without this token, a wait between retries (up to 30 s) ignores a shutdown
```

**This handler can still fail for an order that was saved.** It did in 3 of 3 runs when I cut the connection during a commit that I had slowed down to 1 second. Two deliveries at the same moment, or a retry that starts while the first commit is still running, can both pass the check. One then fails on the primary key (23505), and the strategy does not retry that. Let the message be delivered again: it is then skipped. Or avoid the error with [an insert with `on conflict do nothing`](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#commit).

## A stable key turns the quiet failure into a loud one

The orphan appears partly because the order id is generated inside the delegate, so each attempt has a new key. In a message handler, the id often comes from the incoming message instead. With that stable id and a reused context, the second attempt failed at once:

```
InvalidOperationException: The instance of entity type 'Order' cannot be tracked because another instance
with the same key value for {'Id'} is already being tracked.
in the database: 0 orders, 0 outbox messages
```

Nothing was written, and the exception is not transient, so the strategy stops there. The message handler fails, and its own retry, with a fresh scope and context, would start clean.

## What retrying cannot fix

### A failure during commit

If the connection drops while the commit is in flight, nobody knows whether it committed. By default the strategy assumes it did not, and runs the block again. The docs list the options:

- keys that make a duplicate insert fail;
- `ExecuteInTransactionAsync` with a `verifySucceeded` check. The docs' example for this reuses one context. That works because it has a single `SaveChanges`, called with `acceptAllChangesOnSuccess: false`, so the entities stay ready for a retry. Call `ChangeTracker.AcceptAllChanges()` after it succeeds, and keep a unique key: without one, [I still got two rows](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#verify);
- a transactions table.

Take the keys from outside the delegate, for example from the incoming message id. A `Guid.NewGuid()` inside it gives every attempt a new key, and the duplicate goes in without an error. I tested that with a new `DbContext` per attempt and the connection cut during or after the commit: 2 orders and 2 messages in 3 of 3 runs each, and the call reported success.

With a stable key, also check first whether the order is already there, as [the full code](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html#fix) does. Otherwise every redelivery fails on the duplicate key, until the message is dead-lettered although its order was saved.

The linked test killed the connection before the commit, not during it; the separate test above did both. The [Npgsql transient errors post](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) also cuts the connection during the commit, with plain Npgsql and with EF Core.

### Side effects and state outside the block

- **Side effects inside the delegate.** An HTTP call or a direct publish to the broker inside it happens again on every attempt. That is one more reason to go through the outbox.
- **State captured from outside the delegate.** Counters, lists and flags keep their values from the failed attempt, just like the change tracker.

## Checklist

- [ ]  Every explicit transaction under `EnableRetryOnFailure` runs inside `CreateExecutionStrategy().ExecuteAsync`.
- [ ]  Each attempt uses a new `DbContext` (or a cleared one that holds nothing else) and loads its own data.
- [ ]  Keys come from the incoming message, not from inside the delegate.
- [ ]  Nothing in the delegate has side effects outside the database transaction.
- [ ]  Commit failures are handled with stable, unique keys plus a check for the existing row. `verifySucceeded` can be that check, but [it is not enough without the key](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#verify).
- [ ]  A test kills the connection mid-transaction and counts the rows, not just the exceptions.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Measured: [EnableRetryOnFailure against a frozen PostgreSQL doubled an insert and reported success](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

Measured: [at SERIALIZABLE, retrying only the write still lost 19 of 20 updates; retrying the whole unit gave the right total](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
