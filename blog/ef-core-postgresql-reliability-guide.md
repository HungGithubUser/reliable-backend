# EF Core and PostgreSQL reliability in .NET: what the tests showed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html
- Summary: Lost updates, duplicate rows, an exhausted pool, failed retries: find your symptom, read the one-line answer, then open the test and the fix.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · A guide to the EF Core, Npgsql and PostgreSQL articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

What do you see in your service? Find the symptom, read the one-line answer, and open the post for the test and the fix.

- [**Updates disappear, or totals are wrong**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html#lost): two handlers read the same row before either of them wrote.
- [**A row, a message or a job appears twice**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html#twice): a retry of a write that had already been saved, or two workers that claimed the same job.
- [**Queries fail or hang**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html#errors): an exhausted pool, a restart, a frozen server, or a transaction that must be retried as a whole.
- [**A lock or the outbox misbehaves**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html#locks): two leaders, a setting that leaks through PgBouncer, or a skipped outbox row.
- [**You are configuring a new service**](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html#settings): the settings that matter most, in one table.

The tests use EF Core 10 and Npgsql 10 against a real PostgreSQL 17, unless a line says otherwise. Each post that makes a measured claim links its tests and gives the conditions and limits. For slow queries, such as a missing index or N+1, start with Microsoft's [Efficient Querying](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying).

## Updates disappear, or totals are wrong

- [Stock or a balance is wrong after a burst](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html): of twenty concurrent handlers, 19 lost their update without any error. `ExecuteUpdateAsync` with the rule in WHERE was correct with no conflicts. An xmin token with retries was also correct, but hit 84 to 159 conflicts in a forced burst.
- [Would SERIALIZABLE fix it?](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html) Only if you retry the whole unit, including the read. Repeatable read and serializable failed with 40001 instead of losing updates; retrying only the write still lost 19 updates, even at serializable. For a counter, an atomic update is simpler. Use serializable when the decision also depends on rows you only read, because a concurrency token guards only the rows you update. Every handler that reads or changes those rows then has to use it.
- [Two requests both succeed, and together they are impossible](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html): event sourcing does not prevent this by itself. Append with the version you read, and when you lose, reload and decide again. The same idea in EF Core and Marten is in the post.

## A row, a message or a job appears twice

- [One `SaveChanges` inserted two rows](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html): PostgreSQL froze, and `EnableRetryOnFailure` ran the insert again and reported success. With a client-generated key the caller got 23505 for a row that was saved. That key plus `ExecuteInTransaction` with `verifySucceeded` got it right. Without the key, that check can still leave two rows.
- [An outbox message for an order that does not exist](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html): the retried block reused an injected DbContext, which left 1 order and 2 outbox messages. A new context per attempt left 1 and 1. The same post covers the error you get for an explicit transaction under a retrying strategy.
- [Jobs in a table run more than once](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html): with eight workers and a plain select, each job ran 5 to 7 times on average. `FOR UPDATE` ran each once, but one at a time. `FOR UPDATE SKIP LOCKED` ran each once with every worker busy, 4 to 8 times faster.
- [A Hangfire job ran twice](https://hunggithubuser.github.io/reliable-backend/blog/hangfire-postgresql-duplicate-job-execution-dotnet.html): with Hangfire.PostgreSql 1.21.1, a job longer than the invisibility timeout (30 minutes by default) was started again while it still ran, and a graceful shutdown re-ran the job at once. Set `UseSlidingInvisibilityTimeout = true`, and make every job safe to run twice.

## Queries fail or hang

- ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html): 30 parallel handlers held a pool of 10 across a 5 s API call, and 20 of them failed after 3 s. Making the call outside the connection served all 30 in 5 s; limiting concurrency took 15 s. If the error also comes with little load, [look for a leak first](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#which): a connection that is never disposed.
- [Requests fail after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html): the pool hands out a dead connection, then empties itself after the first failure. 1 of 20 sequential requests failed, and all 10 of a concurrent burst. `EnableRetryOnFailure` hid every failure for these reads. It does not retry the `ObjectDisposedException` that [a bug in Npgsql 10.0.2](https://github.com/npgsql/npgsql/issues/6506) can cause after a restart: update to 10.0.4 or later.
- [A 30-second timeout takes 60 seconds, or a failed COMMIT was saved](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html): on a frozen server a command fails after Command Timeout plus twice Timeout. A COMMIT that timed out on the client was committed on the server, and the error is marked transient, so retry policies run the transaction again.
- [An `UPDATE` hangs while the server is healthy](https://hunggithubuser.github.io/reliable-backend/postgresql.html#check): it probably waits for a lock. The first query there shows who holds it, often a transaction that was left open.
- ["Deadlock detected" (40P01)](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html#deadlock): two transactions locked the same rows in a different order. A retry of the whole transaction works, but each deadlock first costs about a second. Lock rows in a fixed order, such as by id: no deadlock in 15 rounds, against 15 in 15 without it.
- [Which errors should you retry, and why do you see 25P02?](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) Deadlocks, serialization failures and killed connections are transient; a server `statement_timeout` is not. 25P02 means that one statement was retried inside a failed transaction: retry the whole transaction.

## A lock or the outbox misbehaves

- [Two leaders at once, or a lock that nobody holds](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html): a lock taken on a pooled connection was still held after the using block. When its lock connection was killed, the old leader kept writing next to the new one, because it published through other connections.
- [Strange results behind PgBouncer](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html): in transaction mode (1.26.1), two instances both got one session advisory lock, a SET reached another client, and Npgsql's default reset released someone else's lock. With `max_prepared_statements=0` a prepared command returned another client's result. Use transaction-level locks and `SET LOCAL` there. Separately, run PgBouncer 1.26.2 or later: it [fixes ten security bugs](https://www.pgbouncer.org/changelog.html), and one of those affects only transaction and statement pooling.
- [The outbox relay skips a row](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html): a relay that reads "id > last seen id" loses rows that commit late, with no error, because sequence order is not commit order in PostgreSQL. Ask for unpublished rows instead; the post has three fixes.

## The settings that matter most

| Setting (default) | Set it to | Otherwise |
|---|---|---|
| `EnableRetryOnFailure` (off) | On, once inserts have a key that the caller chooses, updates that add or subtract [save the message id in the same transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice), and your own transactions run inside the strategy. Retry in one place only: leave it off if [the consumer already retries the whole message](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up) | Off: a restart fails requests. On without the key or the message id: a retry can insert twice, or take stock twice. On also has a cost, see below the table |
| Concurrency token (none) | `[Timestamp]` on a `uint` property (PostgreSQL's xmin), for entities that concurrent handlers modify | The last writer silently wins |
| `Maximum Pool Size` (100) | Small enough that pool × instances, plus other clients, stays below `max_connections` (also 100) | PostgreSQL refuses new connections |
| `Command Timeout` (30 s) and `Timeout` (15 s) | Choose them together: a frozen server costs the first plus twice the second | A request waits a full minute |
| `No Reset On Close` (false) | `true` behind PgBouncer in transaction mode, with no plain SET, session lock or LISTEN | The reset hits other clients |
| `idle_in_transaction_session_timeout` (off) | Longer than your longest job or outbox relay batch | Too short: it ends healthy workers. Off: a vanished worker can hold its job for hours |

**What `EnableRetryOnFailure` costs.** With the defaults, a call to a frozen server can take about three and a half minutes (measured). EF also [buffers each result](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency), so streaming a large query no longer saves memory. In my test, streaming 200,000 rows of 1,000 characters took 542 to 574 MB at its peak with retry on, and 121 to 190 MB with retry off. Use a context without retry for large exports.

## What to check in your own code

- Counters, stock and balances change with one atomic update, with the business rule in the WHERE clause and [the message id saved in the same transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice). Without the id, a retry or a second delivery takes the stock twice.
- Under repeatable read or serializable, or with an explicit transaction under `EnableRetryOnFailure`, the whole unit is retried (begin, read, decide, write, commit) with a new DbContext per attempt, and nothing is read before the retried block.
- Rows inserted under `EnableRetryOnFailure` have a client-generated or unique business key. `ExecuteInTransaction` with `verifySucceeded` does not replace that key: without it, a COMMIT that arrived late still gave two rows.
- A failed or timed-out COMMIT is treated as unknown, not failed, and retried transactions are idempotent.
- Transient errors are retried with backoff, and the retry budget is longer than a restart; one immediate retry is not enough.
- No handler holds a connection or a transaction across an HTTP call, a queue publish or any other slow I/O.
- Work is claimed from a table with `FOR UPDATE SKIP LOCKED`, and a session advisory lock lives on a dedicated connection, never a pooled one and never through PgBouncer in transaction mode.
- The outbox relay selects unpublished rows, not "id > last seen id", and there is an alert on the oldest unpublished row.

## Checking your own service

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). The messaging side is in [MassTransit reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html), [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
