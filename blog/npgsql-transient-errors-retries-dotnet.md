# Npgsql transient errors in .NET: what IsTransient really covers, and the two retry traps

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with Npgsql 10.0.4 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html
- Summary: Tested on PostgreSQL 17 with Npgsql 10: deadlocks, serialization failures and killed connections are transient, a server statement_timeout is not, and a retried statement inside an aborted transaction fails with 25P02. Plus the commit that may have succeeded, and how to make retries safe.

Duong Quang Hung · 16 December 2026 · Tested with Npgsql 10.0.4 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/TransientErrorTests.cs)

Every .NET service on PostgreSQL ends up with a retry somewhere, usually a Polly policy or EF Core's `EnableRetryOnFailure`, and both decide what to retry with one property: `NpgsqlException.IsTransient`. I tested what it says for the failures a service actually meets, on real PostgreSQL 17 with Npgsql 10, in [six tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/TransientErrorTests.cs). Two of the results are easy to miss, and two traps sit right next to the retry.

## What IsTransient says, tested

| Failure | What Npgsql throws | IsTransient |
|---|---|---|
| Deadlock | `PostgresException` 40P01 | true |
| Serialization failure (SERIALIZABLE write skew) | `PostgresException` 40001, on commit | true |
| Connection killed mid-transaction (`pg_terminate_backend`, as in a restart or failover) | `PostgresException` 57P01 admin_shutdown | true |
| Npgsql's `CommandTimeout` expires | `NpgsqlException` wrapping `TimeoutException` | true |
| PostgreSQL's `statement_timeout` expires | `PostgresException` 57014 query_canceled | **false** |
| Unique violation | `PostgresException` 23505 | false |
| Any statement after an error in the same transaction | `PostgresException` 25P02 in_failed_sql_transaction | **false** |

The rules are short enough to read in the source. A `PostgresException` is transient for a [fixed list of SQLSTATE codes](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/PostgresException.cs#L205-L238): deadlocks, serialization failures, lock timeouts, resource limits, shutdowns and connection errors. Any other `NpgsqlException` is transient when it [wraps an `IOException`, `SocketException` or `TimeoutException`](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/NpgsqlException.cs#L45-L46). EF Core's Npgsql provider retries on exactly that, [plus a bare `TimeoutException`](https://github.com/npgsql/efcore.pg/blob/v11.0.0/src/EFCore.PG/Storage/Internal/NpgsqlTransientExceptionDetector.cs).

**The two timeouts disagree.** The same slow query is retried when the client gives up (`CommandTimeout`) and not retried when the server gives up (`statement_timeout`, often set per role or database by a DBA). Neither answer is wrong: a query that hit a server-side limit will probably hit it again. But if you set `statement_timeout` to protect the database, know that it also switches retries off for those queries.

## Trap 1: retry the transaction, not the statement

The deadlock test aborts one of two transactions with 40P01, transient. The obvious fix, a retry around the command that failed, then runs the same `UPDATE` again on the same connection, and gets 25P02: *current transaction is aborted, commands ignored until end of transaction block*. Not transient, so the retry policy gives up, and the log shows the 25P02, not the deadlock that caused it.

In PostgreSQL an error ends the transaction. Everything it did is gone, so the only thing that can be retried is the whole unit of work: open a transaction, redo every step, commit. With EF Core that means putting the transaction inside the execution strategy, as the [EF Core docs](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency) describe; the strategy then invokes the whole delegate again:

```csharp
var strategy = db.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    // load, decide, change: everything, because a retry starts again from here
    await db.SaveChangesAsync();
    await tx.CommitAsync();
});
```

With plain Npgsql and Polly the shape is the same: the policy wraps a method that opens the connection, begins the transaction and commits, never a single command inside it. The killed-connection test shows why that is safe: after a 57P01 nothing from the transaction is in the table.

## Trap 2: a failed commit may have committed

There is one moment where "the transaction was rolled back" is not guaranteed: the connection breaks after the server committed but before the client got the answer. The client sees a transient error and cannot know the outcome. The [EF Core docs](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency) say it directly: by default the execution strategy retries as if the transaction was rolled back, which can insert a second row or apply a second payment.

The fix is to make the transaction safe to run twice. Give the row a key the caller chooses (an order id, a message id, an idempotency key from the request) instead of one the database generates, and let the second attempt find it:

```sql
insert into orders (id, customer_id, total) values (@id, @customer, @total)
on conflict (id) do nothing;
```

The last test runs the same keyed transaction twice, as a retry after an unknown commit would, and ends with exactly one row. The same idea protects message handlers, where a redelivered message is the same problem: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## Checklist

- [ ]  Retries decide on `IsTransient` (or EF Core's strategy), not on a hand-made list of messages.
- [ ]  The retried unit is the whole transaction, never a statement inside one.
- [ ]  Writes that can be retried are keyed by the caller, so a second attempt after an unknown commit is a no-op.
- [ ]  Retries are bounded, with backoff, and the last failure is logged with the original error.
- [ ]  Someone has decided whether `statement_timeout` failures should be retried.

What the service does when the database is down for longer than a retry covers is tested in [DatabaseOutageTests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/DatabaseOutageTests.cs); why the outbox makes that safe is in [the outbox pattern in .NET](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). All 40 checks on one page: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

One transient error you can cause yourself: pool exhaustion from handlers that hold connections during slow calls, measured in ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

The same rule with EF Core's retrying execution strategy, and the change tracker trap that comes with it: [EnableRetryOnFailure with an outbox transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html).

Related: [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html). A COMMIT that timed out on the client, marked transient, was committed on the server.

Measured: [what a retried SaveChanges did when PostgreSQL froze mid-insert](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

Measured: [the Npgsql pool after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html) (one failed request when quiet, one per busy connection).

Measured: [the 40001 serialization failure under REPEATABLE READ and SERIALIZABLE with EF Core's retrying execution strategy](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
