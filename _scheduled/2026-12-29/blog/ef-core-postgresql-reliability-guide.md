# EF Core and PostgreSQL reliability in .NET: what the tests showed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html
- Summary: A guide to EF Core, Npgsql and PostgreSQL reliability in .NET: lost updates and concurrency, retries and transient errors, connection pools and restarts, and queues, locks and the outbox on Postgres. Each measured claim is backed by tests against a real PostgreSQL.

Duong Quang Hung · 17 December 2026 · A guide to the EF Core, Npgsql and PostgreSQL articles on this site · [the tests](https://github.com/HungGithubUser/reliable-orders)

The database behind a message handler fails in its own ways: two handlers overwrite each other, a retry writes a row twice, a restart empties the connection pool. I tested these with EF Core and Npgsql against a real PostgreSQL, and this page groups the articles by the question they answer. Articles that make a measured claim link the tests behind them, in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). The summaries below repeat what each article measured, under the conditions it states; the details and limits are in the articles.

## Start here

1. [Lost updates in parallel message handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html): read-modify-write in EF Core silently loses updates, and what to use instead.
2. [EnableRetryOnFailure against a frozen PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html): a retry that inserts the same row twice and reports success.
3. ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html): why parallel handlers run out of connections, and the fix that served all 30.

## Lost updates and concurrency

- [Lost updates in parallel .NET message handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html): twenty concurrent handlers reserving stock with EF Core on PostgreSQL 17. Without a concurrency token 19 of 20 updates vanished silently; an xmin token with retries was correct but hit 84 to 159 conflicts in a forced burst; `ExecuteUpdateAsync` with the rule in WHERE was correct with none.
- [EF Core with SERIALIZABLE on PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-serializable-repeatable-read-40001-retry-postgresql.html): with Npgsql EF Core 10, 20 concurrent read-modify-write handlers on one row. Read committed lost updates; repeatable read and serializable failed with 40001 instead. Wrapping the whole unit in the retrying execution strategy gave the right total; retrying only the write still lost 19 updates, even at serializable.
- [Optimistic concurrency in event sourcing](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html): event sourcing does not prevent the lost update by itself. Expected versions, retrying the decision instead of the write, and the same idea in EF Core and Marten.

## Retries and transient errors

- [Npgsql transient errors](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html): on PostgreSQL 17 with Npgsql 10, deadlocks, serialization failures and killed connections are transient, a server `statement_timeout` is not, and a retried statement inside an aborted transaction fails with 25P02.
- [EnableRetryOnFailure against a frozen PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html): with Npgsql EF Core 10, when PostgreSQL froze during SaveChanges, the retry doubled a row with a database-generated key and reported success; with a client key it threw 23505 for a row that was saved. `ExecuteInTransaction` with `verifySucceeded` got it right.
- [EnableRetryOnFailure with an outbox transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html): on PostgreSQL 17 with a real dropped connection, the retrying strategy refused explicit transactions, and wrapping the transaction in the strategy while reusing an injected DbContext left 1 order and 2 outbox messages, one for an order that never committed. A new context per attempt left 1 and 1.
- [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html): with default settings a command against a frozen PostgreSQL 17 failed after Command Timeout plus twice Timeout (60 s), because of the cancel request. A COMMIT that timed out on the client was committed on the server, and the error is marked transient, so retry policies run the transaction again.

## Connection pools and restarts

- [The Npgsql pool after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html): with Npgsql 10, the pool handed out a dead connection without a round trip to the server, then emptied itself after the first failure. 1 of 20 sequential requests failed, all 10 of a concurrent burst failed, and EF Core's `EnableRetryOnFailure` hid every failure for these reads.
- ["The connection pool has been exhausted"](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html): 30 parallel handlers, a pool of 10, a 5 s API call. Holding the connection across the call failed 20 of 30 after 3 s with transient-flagged errors; making the call outside the connection served all 30 in 5 s; limiting concurrency took 15 s.
- [EF Core and Npgsql round trips at 100 ms latency](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html): counted with Toxiproxy, a SaveChanges of one row was 1 round trip, 4 inside your own transaction and 7 with two calls; a new connection was 4, and 5 for the first one of a pool.
- [Npgsql through PgBouncer transaction pooling](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html): with PgBouncer 1.26.1 in transaction mode, two instances both got one session advisory lock, a SET reached another client, Npgsql's default reset released someone else's lock, and with `max_prepared_statements=0` a prepared command returned another client's result.

## Queues, locks and the outbox on Postgres

- [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html): eight workers claiming 400 short jobs. A naive select-then-update ran each job 5 to 8 times on average; FOR UPDATE ran each once but one at a time, and 2 to 4 of 8 workers never got a job; `FOR UPDATE SKIP LOCKED` ran each once with every worker busy, 4 to 8 times faster.
- [Leader election with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html): a lock taken on a pooled connection was still held after the using block until the connection was reused, and when the leader's lock connection was killed, a leader publishing through other connections kept writing next to the new leader for the rest of the test.
- [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html): a relay that reads "id > last seen id" loses rows that commit late, with no error, because sequence order is not commit order in PostgreSQL. Three fixes, each proven with tests on PostgreSQL 17.

## What to check in your own code

- Counters, stock and balances change with one atomic update, with the business rule in the WHERE clause; other entities that concurrent handlers modify have a concurrency token.
- Under repeatable read or serializable, or with an explicit transaction under `EnableRetryOnFailure`, the whole unit is retried (begin, read, decide, write, commit) with a new DbContext per attempt, and nothing is read before the retried block.
- Inserts are not trusted to `EnableRetryOnFailure` alone: rows have a client-generated or unique business key, or the write uses `ExecuteInTransaction` with `verifySucceeded`.
- A failed or timed-out COMMIT is treated as unknown, not failed, and retried transactions are idempotent.
- Transient errors are retried with backoff, and the retry budget is longer than a restart; one immediate retry is not enough.
- No handler holds a connection or a transaction across an HTTP call, a queue publish or any other slow I/O.
- Work is claimed from a table with `FOR UPDATE SKIP LOCKED`, and a session advisory lock lives on a dedicated connection, never a pooled one and never through PgBouncer in transaction mode.
- The outbox relay selects unpublished rows, not "id > last seen id", and there is an alert on the oldest unpublished row.

## Checking your own service

The questions behind all of these, in one list: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). For a second pair of eyes on a real service: [the reliability review](https://hunggithubuser.github.io/reliable-backend/review.html). The messaging side is in [MassTransit reliability in .NET](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html), [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [Kafka in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
