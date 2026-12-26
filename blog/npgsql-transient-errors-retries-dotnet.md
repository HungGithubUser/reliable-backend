# Npgsql transient errors in .NET: what IsTransient really covers, and the two retry traps

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with Npgsql 10.0.4 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html
- Summary: Npgsql 10 calls 40001, 40P01 and 57P01 transient, but not 57014 (statement_timeout) or 23505. The full list of codes, and why to retry the whole transaction.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Npgsql 10.0.4 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/TransientErrorTests.cs)

A .NET service on PostgreSQL usually has a retry somewhere: a Polly policy, or EF Core's `EnableRetryOnFailure`. EF Core decides what to retry mainly with one property, `NpgsqlException.IsTransient`, and your own policy should too. What does it say for the failures a service actually meets, and is a retry then safe?

- **Transient:** deadlocks, serialization failures, killed connections and Npgsql's own command timeout.
- **Not transient:** PostgreSQL's `statement_timeout`, a unique violation, and [any statement you retry inside a failed transaction](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#transaction). Retry the whole transaction instead.
- **Transient does not mean "nothing was saved".** [A failed commit may have committed](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#commit), so a write needs a key or a check before you repeat it.

I tested this on real PostgreSQL 17 with Npgsql 10, in [six tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/TransientErrorTests.cs). The unknown commit is simulated there, by running the same insert twice. The two samples below ran in a separate test, where the connection was really cut during the commit (the first without the token on its last line, which I tested on its own).

## Which error codes IsTransient covers

| Failure | What Npgsql throws | IsTransient |
|---|---|---|
| Deadlock | `PostgresException` 40P01 | true |
| Serialization failure (SERIALIZABLE write skew) | `PostgresException` 40001, on commit | true |
| Connection killed mid-transaction (`pg_terminate_backend`, as in a restart or failover) | `PostgresException` 57P01 admin_shutdown | true |
| Npgsql's `CommandTimeout` expires | `NpgsqlException` wrapping `TimeoutException` | true |
| PostgreSQL's `statement_timeout` expires | `PostgresException` 57014 query_canceled | **false** |
| Unique violation | `PostgresException` 23505 | false |
| Any statement after an error in the same transaction | `PostgresException` 25P02 in_failed_sql_transaction | **false** |

The rules are short enough to read in the source:

- A `PostgresException` is transient for a [fixed list of SQLSTATE codes](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/PostgresException.cs#L205-L238): mainly deadlocks, serialization failures, lock timeouts, shutdowns and connection errors. A full disk (53100) and too many connections (53300) are on it too. A write on a read-only standby after a failover (25006) is not, so [it needs its own fix](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html#what-to-do).
- The full list in Npgsql 10.0.4: 08000, 08001, 08003, 08004, 08006, 08007, 40001, 40P01, 53000, 53100, 53200, 53300, 53400, 55000, 55006, 55P03, 57P01, 57P02, 57P03, 57P05, 58000, 58030. I read it in the source and tested only 40001, 40P01 and 57P01.
- Any other `NpgsqlException` is transient when it [wraps an `IOException`, `SocketException` or `TimeoutException`](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/NpgsqlException.cs#L45-L46).
- EF Core's Npgsql provider retries on exactly that, [plus a bare `TimeoutException`](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlTransientExceptionDetector.cs). So it does not retry the `ObjectDisposedException` that [a bug in Npgsql 10.0.2](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html) can cause after a restart. Update to 10.0.4 or later.

### The two timeouts disagree

The same slow query is retried when the client gives up (`CommandTimeout`) and not retried when the server gives up (`statement_timeout`, often set per role or database by a DBA). Neither answer is wrong: a query that hit a server-side limit will probably hit it again.

A query that is always slower than `CommandTimeout` will hit it again too, but that one is retried. With the defaults of `EnableRetryOnFailure()` it runs seven times, 30 seconds each, plus [the delays](https://github.com/dotnet/efcore/blob/v10.0.4/src/EFCore/Storage/ExecutionStrategy.cs#L427-L443): about four and a half minutes before the caller sees an error (calculated, not run). Fix such a query or give it a higher timeout.

If you do want queries that hit `statement_timeout` retried, pass `57014` in the `errorCodesToAdd` parameter of `EnableRetryOnFailure` ([source](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/NpgsqlRetryingExecutionStrategy.cs)). It has a price. In a separate test (not in the linked file; EF Core provider 10.0.1 with Npgsql 10.0.2, default retry settings), a query that always hit a 1-second limit ran 7 times with 57014 added, and the caller waited about 64 seconds for the error. PostgreSQL uses the same code when somebody cancels the query by hand, and in that test the cancelled query was started again too.

## Trap 1: retry the transaction, not the statement

The deadlock test aborts one of two transactions with 40P01, transient. The obvious fix is a retry around the command that failed. It runs an `UPDATE` again on the same connection, and gets 25P02: *current transaction is aborted, commands ignored until end of transaction block*. That is not transient, so the retry policy gives up, and the log shows the 25P02, not the deadlock that caused it.

In PostgreSQL an error aborts the whole transaction, unless a savepoint was set before it (EF Core's `SaveChanges` sets one inside your transaction). So retry the whole unit of work: open a transaction, redo every step, commit. With EF Core that means putting the transaction inside the execution strategy, as the [EF Core docs](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency) describe; the strategy then invokes the whole delegate again:

```csharp
await using var outer = await factory.CreateDbContextAsync(ct);
var strategy = outer.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async ct =>
{
    await using var db = await factory.CreateDbContextAsync(ct);   // a new, empty change tracker on every attempt
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await db.Orders.AnyAsync(o => o.Id == message.OrderId, ct))
        return;                                                    // an earlier attempt or delivery already committed
    // load, decide, change: everything, because a retry starts again from here
    db.Orders.Add(new Order { Id = message.OrderId, Customer = message.Customer });
    await db.SaveChangesAsync(ct);                                 // 23505 here: the order may already be saved, see below
    await tx.CommitAsync(ct);
}, ct);   // without this token, a wait between retries (up to 30 s) ignores a shutdown
```

**This only retries if `EnableRetryOnFailure()` is set in your `UseNpgsql` options.** Without it, the code compiles and runs, but only once: when I killed the connection during the insert, the caller got an `InvalidOperationException` and nothing was saved. With it, the second attempt saved the order. A Polly policy that handles only `NpgsqlException`, like the one below, does not replace it here: it does not match that `InvalidOperationException`. Once `EnableRetryOnFailure()` is on, EF Core refuses any transaction you open outside an execution strategy, so check the rest of your code too.

The new `DbContext` per attempt matters: [with a reused one, the retry saved a leftover outbox message](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html). In a separate test I cut the connection before, during and after the `COMMIT`, and the order was saved exactly once each time. But the sample can still report an error for a saved order: if the first commit is still running when the retry starts, `AnyAsync` does not see the order, and the insert fails with 23505, which is not retried. Let the message be delivered again: it was then skipped. Or insert the order with `on conflict do nothing` and stop at 0 rows, [as below](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#commit); that gave no error.

With plain Npgsql and Polly the shape is the same: the policy wraps a method that opens the connection, begins the transaction and commits, never a single command inside it. In the killed-connection test the connection died before the commit, and nothing from the transaction was in the table. So that retry is safe. The next case is different.

## Trap 2: a failed commit may have committed

If the connection breaks after the server committed but before the client got the answer, the client sees a transient error and cannot know the outcome. By default EF Core's execution strategy [retries as if the transaction was rolled back](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency), which can insert a second row or apply a second payment.

A single write without a transaction has the same problem, because it commits by itself: [a retried one-row `SaveChanges` inserted two rows](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

The fix is to make the transaction safe to run twice. Give the row a key the caller chooses (an order id, a message id, an idempotency key from the request) instead of one the database generates, and let the second attempt find it:

```sql
insert into orders (id, customer_id, total) values (@id, @customer, @total)
on conflict (id) do nothing;
```

An update that adds or subtracts, such as `stock = stock - 1`, has no key to collide on. [Insert the message id in the same transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice) first, in the same way.

**Then look at the number of rows inserted.** If it is 0, an earlier attempt already committed, so stop there: `do nothing` protects this one row, and an outbox message or a stock update later in the same transaction would be written a second time.

The whole unit with plain Npgsql and Polly 8. In a separate test I cut the connection before, during and after the `COMMIT`: the order and its outbox message were saved exactly once, in 9 of 9 runs. With an id made by the database, a cut during or after the commit saved both twice:

```csharp
var retry = new ResiliencePipelineBuilder()
    .AddRetry(new RetryStrategyOptions
    {
        ShouldHandle = new PredicateBuilder().Handle<NpgsqlException>(e => e.IsTransient),
        MaxRetryAttempts = 5,                // waits 2 to 5 s in total; 8 retries wait 18 to 36 s. Must outlast a failover
        Delay = TimeSpan.FromMilliseconds(200),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true,
    })
    .Build();

await retry.ExecuteAsync(async token =>
{
    await using var conn = await db.OpenConnectionAsync(token);   // db is the NpgsqlDataSource
    await using var tx = await conn.BeginTransactionAsync(token);
    await using var insert = new NpgsqlCommand(
        "insert into orders (id, customer_id, total) values (@id, @customer, @total) on conflict (id) do nothing", conn, tx);
    insert.Parameters.AddWithValue("id", order.Id);
    insert.Parameters.AddWithValue("customer", order.Customer);
    insert.Parameters.AddWithValue("total", order.Total);
    if (await insert.ExecuteNonQueryAsync(token) == 0)
        return;                          // an earlier attempt or delivery already committed
    // the other writes of this unit, such as the outbox message
    await tx.CommitAsync(token);
}, ct);
```

The last of the six linked tests runs the same keyed insert twice, as a retry after an unknown commit would, and ends with exactly one row. The same idea protects message handlers, where a redelivered message is the same problem: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## Checklist

- [ ]  Retries decide on `IsTransient` (or EF Core's strategy), not on a hand-made list of messages.
- [ ]  The retried unit is the whole transaction, never a statement inside one.
- [ ]  Writes that can be retried are keyed by the caller, so a second attempt after an unknown commit is a no-op. Updates that add or subtract save the message id in the same transaction.
- [ ]  Only one place retries: if [the consumer already retries the whole message](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up), a second retry inside it multiplies the attempts.
- [ ]  Retries are bounded, with backoff, and the last failure is logged with the original error. EF Core logs each retry as `ExecutionStrategyRetrying`, at Information level: a log filter set to Warning hides it.
- [ ]  Someone has decided whether `statement_timeout` failures should be retried.

What the service does when the database is down for longer than a retry covers is tested in [DatabaseOutageTests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DatabaseOutageTests.cs); why the outbox makes that safe is in [the outbox pattern in .NET](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Related, all measured:

- One transient error you can cause yourself: pool exhaustion from handlers that hold connections during slow calls, ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).
- [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html): a COMMIT that timed out on the client, marked transient, was committed on the server.
- [The 40001 serialization failure under REPEATABLE READ and SERIALIZABLE with EF Core's retrying execution strategy](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).
- [The Npgsql pool after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html): one failed request when quiet, one per busy connection.

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
