# EF Core EnableRetryOnFailure against a frozen PostgreSQL: a silent duplicate insert, and errors for rows that were saved

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html
- Summary: When PostgreSQL froze in SaveChanges, the retry saved a row with a database-generated key twice, with no error. Fix: a client key plus verifySucceeded.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryOnFrozenDatabaseTests.cs)

Is `EnableRetryOnFailure` safe for an insert? Not by itself. EF Core retries when Npgsql reports a transient error, and a client-side timeout counts as one. But a timeout only tells you the client stopped waiting. If the server had the statement and ran it later, the retry runs it a second time.

I froze PostgreSQL while `SaveChanges` inserted one row, unfroze it while EF was retrying, and counted the rows:

- **[Database-generated key](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#db-key):** two rows, and EF reported success.
- **[Client-generated key](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#client-key):** one row, but the caller got a unique violation (23505) for a row that was saved.
- **[Client key plus `verifySucceeded`](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#verify):** one row and a correct answer. This is the documented fix.

SQL Server differs. EF Core's SQL Server provider leaves the command timeout (error -2) out of its retry list, because it "can be thrown even if the operation completed successfully" ([source](https://github.com/dotnet/efcore/blob/v10.0.4/src/EFCore.SqlServer/Storage/Internal/SqlServerTransientExceptionDetector.cs#L696-L699)). With Npgsql, [a timeout is transient](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/NpgsqlException.cs#L45-L46), so it is retried.

## The results

| Case | What the caller saw | Rows |
|---|---|---|
| Database-generated key, frozen 12 s | success after 13.1 s | **2** |
| Client-generated key, frozen 12 s | `DbUpdateException`, 23505 unique violation, after 12.1 s | 1 |
| Database-generated key, frozen 60 s | `RetryLimitExceededException` after 20.0 s | 1 |
| Client key with `ExecuteInTransaction` + `verifySucceeded`, frozen at COMMIT for 12 s | success after 12.1 s | 1 |

In three of the four cases what the caller was told was misleading or wrong.

I measured with Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 (the repository now has 10.0.4). The test uses `postgres:17-alpine`, `docker pause` for the freeze, `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 1 s)`, and `Command Timeout=3;Timeout=3` on the connection string to keep it short. An interceptor logs each attempt. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryOnFrozenDatabaseTests.cs) is in reliable-orders.

The three plain cases gave the same result in all ten runs while I built the test. The final version, with the attempt log and the `verifySucceeded` case, ran twice; the timelines below are from its second run, with the connection warm-up entries left out.

On a loaded GitHub Actions runner I have also seen the retries run out before the server was back. The caller then got `RetryLimitExceededException`, and there was one row. The test accepts that result too in the first two cases.

## 1. A database-generated key: a silent duplicate

```
INSERT@0.0s; command failed NpgsqlException@9.0s;
open@9.0s; open failed NpgsqlException@12.0s;
open@13.0s; INSERT@13.0s   -> success after 13.1 s, 2 rows
```

1. The first INSERT went out at 0 seconds into the frozen server. Npgsql gave up at 9 seconds: the 3-second command timeout plus two 3-second attempts to open the cancel connection, as measured and explained in [the Npgsql frozen-server test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html).
2. EF retried at once (its first retry has no delay). Its first reconnect timed out at 12 seconds.
3. The next one, at 13 seconds, found the server running again, and the second INSERT succeeded.

The first INSERT was not lost either. I did not watch it on the server, but the row count says it ran, and case 2 below shows when: by 12 seconds, when the server resumed, it had committed. With a serial or identity key, the two rows got different ids, and nothing stopped the second one.

### How to find it in your logs

The caller gets no error, but EF Core does log the failed attempt. Look for these lines around the time of the duplicate (texts from the EF Core 10 and Npgsql 10 source):

- `Failed executing DbCommand`, at level Error, with your `INSERT`. This line does not say why it failed.
- `A transient exception occurred during execution. The operation will be retried after ...ms.` This is the retry, and it is only at level Information. The reason is in the same entry: `Exception while reading from stream`, with `Timeout during reading attempt` inside it, is Npgsql's timeout.

An `INSERT` that timed out and was then retried is a row to check. If your logs leave out level Information for `Microsoft.EntityFrameworkCore`, you only have the first line. Then check every failed `INSERT` for which the caller got no error.

### The insert committed without a COMMIT

EF sent no BEGIN. Since EF Core 7, a `SaveChanges` that needs only one statement runs without an explicit transaction, so that statement commits by itself. The attempt log shows no transaction.

With a `SaveChanges` of several statements, or `AutoTransactionBehavior.Always`, EF wraps them in a transaction, and a first attempt that times out before COMMIT is rolled back. Then the duplicate needs the freeze to hit the COMMIT itself, which is case 4.

## 2. A client-generated key: saved, but the caller gets an error

```
INSERT@0.1s; command failed NpgsqlException@9.1s;
open@9.1s; INSERT@12.0s; command failed PostgresException@12.0s   -> 23505 after 12.1 s
```

With a `Guid` key set by the application, the retry hit the primary key of the row the first attempt had written. EF does not retry a unique violation, so `SaveChanges` threw `DbUpdateException` with SQL state 23505. The payment was saved once, and the caller was told it failed. If the caller tries again with a new id, the duplicate comes back under that new id.

So a client key turns a silent duplicate into a misleading error. That is better, but the error still needs handling: on a 23505 for your own key, read the row back with a new `DbContext`, and if it is yours, treat the save as done. Check `PostgresException.ConstraintName` first, because another unique index gives the same 23505.

## 3. Retries used up: an error, and the row saved later

```
INSERT@0.0s; command failed@9.0s;
open failed@12.0s; open failed@16.0s; open failed@20.0s
-> RetryLimitExceededException after 20.0 s; 1 row after the unfreeze at 60 s
```

With the server frozen for 60 seconds, each retry failed at its connection open after 3 seconds. The first retry started at once, the later ones after a 1-second delay. EF gave up at 20 seconds. Forty seconds later the server resumed and ran the first INSERT. The caller got `RetryLimitExceededException`, and the row exists.

With the defaults, the window is longer but the shape is the same. EF Core's default is 6 retries with up to 30 seconds between them, and Npgsql's default timeouts are 30 seconds for a command and 15 for a connection open. A first attempt on a frozen server then takes about 60 seconds (30 + 2 × 15) before EF even retries. In a separate test with the defaults and a server that stayed frozen, all 7 attempts together took 207 to 208 seconds, about three and a half minutes (5 runs).

## 4. `verifySucceeded`: the documented fix worked

The EF Core docs on [connection resiliency](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency) cover this case. They say that if the connection drops while a transaction is committing, "the resulting state of the transaction is unknown". The fix they describe is `ExecuteInTransaction` with a `verifySucceeded` function. When the commit fails with a transient error, EF calls it to ask the database whether the commit happened:

```
await db.Database.CreateExecutionStrategy().ExecuteInTransactionAsync(
    ct => db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct),
    ct => db.Payments.AsNoTracking().AnyAsync(p => p.Id == paymentId, ct),
    ct);   // your own token: without it, nothing here can be cancelled
db.ChangeTracker.AcceptAllChanges();
```

The payment is already added to `db`, and `paymentId` is its key, taken from the message or request. A new `Guid` per delivery protects nothing. Reusing `db` works here because the block has one `SaveChanges`, and `acceptAllChangesOnSuccess: false` keeps the payment ready for a retry. A block that does more needs [a new `DbContext` per attempt](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html).

### What happened when the COMMIT was frozen

I froze the server at the moment EF sent COMMIT, using a transaction interceptor. The INSERT was done; only the COMMIT's outcome was unknown.

```
BEGIN@0.0s; INSERT@0.0s; COMMIT@0.0s; frozen@0.0s;
Commit failed NpgsqlException@9.0s; verifySucceeded called@9.0s;
SELECT@12.0s; verifySucceeded returned True@12.1s   -> success, 1 row
```

The commit timed out at 9 seconds, and EF called `verifySucceeded`. Its connection open waited until the server resumed at 12 seconds, only just inside its 3-second timeout. The query then found the row, and EF reported success without running the INSERT again. One row, and the caller was told the truth.

If that open times out, EF retries the check: it runs `verifySucceeded` through the same retrying strategy. That happened in 1 of 40 later runs on GitHub's machines (25 December 2026). The second check found the row, and there was still one row. The docs warn about exactly this: the context used for the check needs an execution strategy, because the connection is likely to fail again.

### What `verifySucceeded` needs from you

- **Something to look for.** With a client-generated key that is easy. With a database-generated key, check a unique business reference, such as the payment reference, or, as the docs suggest, write a row with a known id in the same transaction and check for that.
- **A unique constraint on it.** The check can answer "no" while the first COMMIT is still on its way. I tested that in a separate test, with a proxy that held the COMMIT back, 3 runs each:
  - **No unique constraint:** two rows, and EF reported success.
  - **Client key as primary key:** one row. The retry's `INSERT` waited for the first transaction and then failed with a 23505. Handle it as in case 2.
  - **The same key, but the COMMIT did not arrive while EF retried:** each `INSERT` timed out, and the caller got a `RetryLimitExceededException`. That too means "maybe": the COMMIT can still arrive.
- **A check at the start as well, in a message handler.** EF calls `verifySucceeded` only when the commit itself failed. In an earlier version of this test, where the freeze hit before BEGIN, it was not called. A redelivered message also starts from the top, so first look whether the row is already there. Two at once can both miss it; the loser gets the 23505.

## What to do

- **Give rows an identity the retry cannot change.** A client-generated key, or a unique business key such as a payment reference, turns a duplicate into a 23505 error.
- **Use `ExecuteInTransaction` with `verifySucceeded`** for writes that must not happen twice, together with that key.
- **Or record a request id** in a table with a unique constraint, in the same transaction as the write, so a repeat of the same request fails or is skipped.
- **Treat "failed" as "maybe".** After `RetryLimitExceededException`, a timeout or a cancelled call, the write may still happen, or already be saved: EF does not call `verifySucceeded` after a cancel. Check before you tell a user it failed or retry with a new id. In a message handler, an [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) handles the redelivery that follows.
- For what counts as transient, see [Npgsql transient errors and retries](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html).

## What this test does not cover

- Other failures than a frozen server. A server that refuses connections, or a dropped connection that resets the socket, takes other paths; there the first statement may never arrive.
- Updates. An increment repeated is wrong and has no key to collide on. Even an update that sets a value can overwrite a newer value written in between, as late as case 3's row, which landed 40 seconds after the caller gave up. With a concurrency token, the retry finds 0 rows and throws `DbUpdateConcurrencyException` for an update that succeeded.
- That the first INSERT ran when the server resumed is inferred from the row counts and the 23505, not observed on the server.
- The `verifySucceeded` times above come from two runs. In both, the check connected with about 0.1 seconds to spare.
- One machine, Docker on WSL2, short timeouts.

More: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The same retry-after-commit duplicate, one layer up: [HttpClient AddStandardResilienceHandler retrying a POST](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
