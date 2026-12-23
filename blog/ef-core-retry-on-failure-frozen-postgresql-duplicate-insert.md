# EF Core EnableRetryOnFailure against a frozen PostgreSQL: a silent duplicate insert, and errors for rows that were saved

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Measured with a PostgreSQL Testcontainers test; Tested with Npgsql EF Core 10
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html
- Summary: Tested with Npgsql EF Core 10: when PostgreSQL froze during SaveChanges, the retry doubled a row with a database-generated key and reported success; with a client key it threw 23505 for a row that was saved. ExecuteInTransaction with verifySucceeded got it right.

Duong Quang Hung · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryOnFrozenDatabaseTests.cs)

EF Core's `EnableRetryOnFailure` retries an operation when Npgsql reports a transient error, and a client-side timeout counts as one. But a timeout only tells you the client stopped waiting. If the server had the statement and ran it later, the retry runs it a second time.

I froze PostgreSQL with `docker pause` while `SaveChanges` inserted one row, unfroze it while EF was retrying, and counted the rows. The test uses Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1, `postgres:17-alpine`, `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 1 s)`, and `Command Timeout=3;Timeout=3` on the connection string to keep it short. An interceptor logs each attempt. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/RetryOnFrozenDatabaseTests.cs) is in reliable-orders.

The three plain cases gave the same result in all ten runs while I built the test. The final version, with the attempt log and the `verifySucceeded` case, ran twice; the timelines below are from its second run, with the connection warm-up entries left out.

## The results

| Case | What the caller saw | Rows |
|---|---|---|
| Database-generated key, frozen 12 s | success after 13.1 s | **2** |
| Client-generated key, frozen 12 s | `DbUpdateException`, 23505 unique violation, after 12.1 s | 1 |
| Database-generated key, frozen 60 s | `RetryLimitExceededException` after 20.0 s | 1 |
| Client key with `ExecuteInTransaction` + `verifySucceeded`, frozen at COMMIT for 12 s | success after 12.1 s | 1 |

In three of the four cases what the caller was told was misleading or wrong.

## 1. A database-generated key: a silent duplicate

```
INSERT@0.0s; command failed NpgsqlException@9.0s;
open@9.0s; open failed NpgsqlException@12.0s;
open@13.0s; INSERT@13.0s   -> success after 13.1 s, 2 rows
```

The first INSERT went out at 0 seconds into the frozen server. Npgsql gave up at 9 seconds: the 3-second command timeout plus two 3-second attempts to open the cancel connection, as measured and explained in [the Npgsql frozen-server test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html). EF retried at once (its first retry has no delay). Its first reconnect timed out at 12 seconds, and the next one, at 13 seconds, found the server running again. The second INSERT succeeded.

The first INSERT was not lost either. I did not watch it on the server, but the row count says it ran, and case 2 below shows when: by 12 seconds, when the server resumed, it had committed. It committed on its own because EF sent no BEGIN. Since EF Core 7, a `SaveChanges` that needs only one statement runs without an explicit transaction, and the attempt log shows none. With a serial or identity key, the two rows got different ids, and nothing stopped the second one.

That detail matters. With a `SaveChanges` of several statements, or `AutoTransactionBehavior.Always`, EF wraps them in a transaction, and a first attempt that times out before COMMIT is rolled back. Then the duplicate needs the freeze to hit the COMMIT itself, which is case 4.

## 2. A client-generated key: saved, but the caller gets an error

```
INSERT@0.1s; command failed NpgsqlException@9.1s;
open@9.1s; INSERT@12.0s; command failed PostgresException@12.0s   -> 23505 after 12.1 s
```

With a `Guid` key set by the application, the retry hit the primary key of the row the first attempt had written. EF does not retry a unique violation, so `SaveChanges` threw `DbUpdateException` with SQL state 23505. The payment was saved once, and the caller was told it failed. If the caller then reports a failure to the user, or tries again with a new id, the duplicate comes back under that new id.

So a client key turns a silent duplicate into a misleading error. That is better, because the duplicate is gone, but the error still needs handling: on a 23505 for your own key, read the row back, and if it is yours, treat the save as done.

## 3. Retries used up: an error, and the row saved later

```
INSERT@0.0s; command failed@9.0s;
open failed@12.0s; open failed@16.0s; open failed@20.0s
-> RetryLimitExceededException after 20.0 s; 1 row after the unfreeze at 60 s
```

With the server frozen for 60 seconds, each retry failed at its connection open after 3 seconds. The first retry started at once, the later ones after a 1-second delay. EF gave up at 20 seconds. Forty seconds later the server resumed and ran the first INSERT. The caller got `RetryLimitExceededException`, and the row exists.

With the defaults, the window is longer but the shape is the same. EF Core's default is 6 retries with up to 30 seconds between them, and Npgsql's default timeouts are 30 seconds for a command and 15 for a connection open. By the same arithmetic, a first attempt on a frozen server would take about 60 seconds (30 + 2 × 15) before EF even retries; I did not run the defaults.

## 4. `verifySucceeded`: the documented fix worked

The EF Core docs on [connection resiliency](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency) cover this case. They say that if the connection drops while a transaction is committing, "the resulting state of the transaction is unknown". The fix they describe is `ExecuteInTransaction` with a `verifySucceeded` function, which EF calls when the commit fails, to ask the database whether it happened:

```
await db.Database.CreateExecutionStrategy().ExecuteInTransactionAsync(
    ct => db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct),
    ct => db.Payments.AsNoTracking().AnyAsync(p => p.Id == paymentId, ct));
db.ChangeTracker.AcceptAllChanges();
```

To test it, I froze the server at the moment EF sent COMMIT, using a transaction interceptor. The INSERT was done; only the COMMIT's outcome was unknown.

```
BEGIN@0.0s; INSERT@0.0s; COMMIT@0.0s; frozen@0.0s;
Commit failed NpgsqlException@9.0s; verifySucceeded called@9.0s;
SELECT@12.0s; verifySucceeded returned True@12.1s   -> success, 1 row
```

The commit timed out at 9 seconds, and EF called `verifySucceeded`. Its connection open waited until the server resumed at 12 seconds, only just inside its 3-second timeout. The query then found the row, and EF reported success without running the INSERT again. One row, and the caller was told the truth.

Had that open timed out, EF would have retried the check: it runs `verifySucceeded` through the same retrying strategy. The docs warn about exactly this: the context used for the check needs an execution strategy, because the connection is likely to fail again. EF calls `verifySucceeded` only when the commit itself failed; in an earlier version of this test, where the freeze hit before BEGIN, it was not called.

It needs something to look for. With a client-generated key that is easy. With a database-generated key, check a unique business reference, such as the payment reference, or, as the docs suggest, write a row with a known id in the same transaction and check for that.

## What to do

- **Do not treat `EnableRetryOnFailure` as safe for inserts by itself.** In this test it doubled a row with a database-generated key and reported success.
- **Give rows an identity the retry cannot change.** A client-generated key, or a unique business key such as a payment reference, turns a duplicate into a 23505 error.
- **Use `ExecuteInTransaction` with `verifySucceeded`** for writes that must not happen twice. It turned an unknown commit into a correct answer here.
- **Or record a request id** in a table with a unique constraint, in the same transaction as the write, so a repeat of the same request fails or is skipped.
- **Treat "failed" as "maybe".** After `RetryLimitExceededException` or a timeout, the write may still happen. Check before you tell a user it failed or retry with a new id. In a message handler, an [idempotent consumer](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) handles the redelivery that follows.
- For the retry strategy with explicit transactions and an outbox, see [EF Core's retry strategy with a transaction and an outbox](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html), and for what counts as transient, [Npgsql transient errors and retries](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html).

## What this test does not cover

- A frozen server. A server that refuses connections, or a dropped connection that resets the socket, takes other paths; there the first statement may never arrive.
- Updates. An increment repeated is wrong and has no key to collide on. Even an update that sets a value can overwrite a newer value written in between, as late as case 3's row, which landed 40 seconds after the caller gave up. With a concurrency token, the retry finds 0 rows and throws `DbUpdateConcurrencyException` for an update that succeeded.
- That the first INSERT ran when the server resumed is inferred from the row counts and the 23505, not observed on the server.
- The `verifySucceeded` case ran twice, and in both its check connected with about 0.1 seconds to spare.
- One machine, Docker on WSL2, short timeouts. With the defaults the times are longer.

More: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The same retry-after-commit duplicate, one layer up: [HttpClient AddStandardResilienceHandler retrying a POST](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
