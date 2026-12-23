# EF Core EnableRetryOnFailure with an outbox transaction: the retry that writes an orphan message

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Npgsql.EntityFrameworkCore.PostgreSQL 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html
- Summary: Tested on PostgreSQL 17 with a real dropped connection: EF Core's retrying strategy refuses explicit transactions, and wrapping the transaction in the strategy while reusing an injected DbContext left 1 order and 2 outbox messages, one for an order that never committed. A new context per attempt left 1 and 1.

Duong Quang Hung · 17 December 2026 · Tested with Npgsql.EntityFrameworkCore.PostgreSQL 10 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryingStrategyTests.cs)

Two common pieces of advice for EF Core on PostgreSQL meet in every message handler that uses an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html):

- turn on connection resiliency with `EnableRetryOnFailure`;
- save the order and its outbox message in one explicit transaction.

Put together, they fail in two ways. The first is loud. The second is quiet, and it corrupts the outbox. I tested both with Npgsql.EntityFrameworkCore.PostgreSQL 10 on PostgreSQL 17, in [one test class](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryingStrategyTests.cs), several times with identical results.

The transient failure is real, not mocked. An EF Core interceptor terminates the context's own PostgreSQL backend just before the first outbox insert, so the connection dies in the middle of the transaction. That is what a database failover or a dropped connection does.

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

A retrying strategy can retry a `SaveChanges` that runs on its own, but it cannot retry half of your transaction, so it refuses to run inside one. The fix, from the message and from Microsoft's [connection resiliency docs](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency), is to hand the whole transaction to the strategy as a delegate. On a transient failure, the strategy runs the delegate again from the top.

## The quiet one: the retried block reuses the change tracker

This is the obvious way to apply that fix in a handler that already has a `DbContext` injected:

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

The change tracker at the start of the second attempt explains it:

1. The first attempt's first `SaveChanges` succeeded inside the transaction, so EF marked that order `Unchanged`.
2. The connection then died during the outbox insert, and the transaction was gone with it, order included.
3. The failed `SaveChanges` left its outbox message `Added`.
4. The retry created a new order with a new id. Its first `SaveChanges` saved everything that was `Added`: the new order, plus the leftover outbox message pointing at the first order's id. That is why there were three outbox insert commands across the two attempts.

A relay would publish that leftover message like any other, so downstream services would get an event for an order that never committed, next to the real one.

The first order is also left behind as a ghost, tracked as `Unchanged` but not in the database. Any later change to it would produce an update that matches no row.

EF's logs show a transient failure and a retry: `CommandError` and `SaveChangesFailed` at Error level, and `ExecutionStrategyRetrying` at Information. Nothing in them says the retry also committed leftovers from the failed attempt.

## The fix: every attempt starts from an empty change tracker

```
new DbContext per attempt:          attempts 2, 1 order, 1 outbox message, 0 orphans
ChangeTracker.Clear() first:        attempts 2, 1 order, 1 outbox message, 0 orphans
```

Both worked in the test, and in both the change tracker was empty at the start of each attempt.

- **A new context per attempt** is the pattern in Microsoft's example, which creates the `DbContext` inside the delegate. The page doesn't say that this is what makes the retry safe. With dependency injection that means `IDbContextFactory`, with only `CreateExecutionStrategy()` called on another context. This is the safer default.
- **`ChangeTracker.Clear()`** at the top of the delegate fits a scoped, injected context, but it throws away everything else tracked in that scope. That includes entities loaded earlier, changes not yet saved, and anything a framework added to the same context before your handler ran. MassTransit's EF Core bus outbox, for example, puts its own outbox rows into your `DbContext` (see [the MassTransit outbox review](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html)). Use it only when you know the context holds nothing but what the block itself adds.

Either way, load what the block needs inside the block.

## A stable key turns the quiet failure into a loud one

The orphan appears partly because the order id is generated inside the delegate, so each attempt has a new key. In a message handler, the id often comes from the incoming message instead. With that stable id and a reused context, the second attempt failed at once:

```
InvalidOperationException: The instance of entity type 'Order' cannot be tracked because another instance
with the same key value for {'Id'} is already being tracked.
in the database: 0 orders, 0 outbox messages
```

Nothing was written, and the exception is not transient, so the strategy stops there. The message handler fails, and its own retry, with a fresh scope and context, would start clean. That is a much better failure than an orphan.

A stable key also matters for the next section.

## What retrying cannot fix

- **A failure during commit.** If the connection drops while the commit is in flight, nobody knows whether it committed. By default the strategy retries as if it had rolled back. The docs list the options:

  - keys that make a duplicate insert fail;
  - `ExecuteInTransactionAsync` with a `verifySucceeded` check;
  - a transactions table.

  The keys must be stable across attempts, generated outside the delegate (for example from the incoming message id). A `Guid.NewGuid()` inside the delegate, as in the snippet above, gives every attempt a new key, and a duplicate would go in without an error. This test killed the connection before the commit, not during it. The [Npgsql transient errors post](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) tests that case with plain Npgsql.

- **Side effects inside the delegate.** The block can run more than once. An HTTP call or a direct publish to the broker inside it happens again on every attempt. That is one more reason to go through the outbox.

- **State captured from outside the delegate.** Counters, lists and flags keep their values from the failed attempt, just like the change tracker.

## Checklist

- [ ]  Every explicit transaction under `EnableRetryOnFailure` runs inside `CreateExecutionStrategy().ExecuteAsync`.
- [ ]  Each attempt uses a new `DbContext` (or a cleared one that holds nothing else) and loads its own data.
- [ ]  Keys come from the incoming message, not from inside the delegate.
- [ ]  Nothing in the delegate has side effects outside the database transaction.
- [ ]  Commit failures are handled with stable keys or a `verifySucceeded` check.
- [ ]  A test kills the connection mid-transaction and counts the rows, not just the exceptions.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Measured: [EnableRetryOnFailure against a frozen PostgreSQL doubled an insert and reported success](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

Measured: [at SERIALIZABLE, retrying only the write still lost 19 of 20 updates; retrying the whole unit gave the right total](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Counted: [a SaveChanges of one row is 1 round trip to PostgreSQL (2 for an order and its outbox row), 4 inside your own transaction, and 7 with two calls](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
