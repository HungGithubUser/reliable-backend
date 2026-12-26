# The Npgsql connection pool after a PostgreSQL restart: one failed request, or one per busy connection

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html
- Summary: Npgsql hands out a dead connection, then empties the pool at the first failure: 1 of 20 sequential requests failed, but 10 of 10 concurrent ones.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/PostgresRestartPoolTests.cs)

A .NET service has a warm Npgsql connection pool. PostgreSQL restarts: a failover, a minor version upgrade, a container that was moved. The server is back half a second later. What happens to the connections that were sitting idle in the pool?

**They are dead, and Npgsql hands one out anyway.** The first request that uses one fails. Npgsql then empties the whole pool, and new requests get fresh connections. So the cost depends on how busy you are:

- **Requests one at a time:** one failed request, although all 10 pooled connections were dead.
- **[A busy service](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html#busy):** one failed request for every connection that was taken from the pool before that first failure. In my test, 10 of 10.
- **[EF Core with `EnableRetryOnFailure()`](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html#ef):** no failed request. A retry is the fix, but [a write needs a key or a check first](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#commit).

[Shorter pool lifetimes or a keepalive](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html#settings) help only if they act before the next request, and with real traffic they rarely do.

**Do requests keep failing with `ObjectDisposedException` (`ManualResetEventSlim`)?** That is [a bug in Npgsql 10.0.2](https://github.com/npgsql/npgsql/issues/6506), which EF Core provider 10.0.1 brings in: a damaged connection stays in the pool. It followed 8 of 3,600 Docker restarts in a separate test. [Clear the pool](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html#what-to-do) to stop the errors, then update. 10.0.3 has the fix, but use 10.0.4 or later, which [also fixes a timeout bug](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html). EF Core provider 10.0.4 brings it in.

## The results

Each scenario opens 10 connections, uses them, and closes them, so the pool holds 10 idle connections. Then PostgreSQL restarts, and the test sends 20 requests: open, `SELECT 1` (or an EF query), close.

| Scenario (10 idle connections before) | Failed of the next 20 requests | Error |
|---|---|---|
| Restart, requests one at a time | **1** (the first) | `PostgresException` 57P01 |
| Restart, wait 3 s, then one at a time | 1 (the first) | `PostgresException` 57P01 |
| Restart, first 10 requests at once | **10** (all 10 of the burst) | `PostgresException` 57P01 |
| `pg_terminate_backend` on all 10, one at a time | 1 | `PostgresException` 57P01 |
| `pg_terminate_backend` on all 10, 10 at once | 10 | `PostgresException` 57P01 |
| `kill -9` of one backend (PostgreSQL then resets all), one at a time | 1 | `NpgsqlException` <- `EndOfStreamException`, no SqlState |
| Restart, then `NpgsqlConnection.ClearPool` | 0 |  |
| Restart, `Connection Idle Lifetime=2;Connection Pruning Interval=1` | 1 right away, 0 after 3 s | `PostgresException` 57P01 |
| Restart, `Connection Lifetime=2` | 1 right away, 0 after 3 s | `PostgresException` 57P01 |
| Restart, `Keepalive=1` | 1 right away (0 if the restart takes longer than the 1 s), 0 after 3 s | `PostgresException` 57P01 |
| Restart, `Tcp Keepalive=true`, after 3 s | 1 | `PostgresException` 57P01 |
| EF Core, no retry strategy | 1 | `InvalidOperationException` <- `PostgresException` 57P01 |
| EF Core, `EnableRetryOnFailure()` | **0** (1 hidden retry) |  |

Every error was marked transient (`IsTransient` was true), and every failed request failed fast, in 0 to 6 milliseconds. Nothing waited for a timeout.

## How I tested, and what the client sees

This is [a Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/PostgresRestartPoolTests.cs) in reliable-orders. I measured with Npgsql 10.0.2 (pulled in by Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1), EF Core 10.0.4 and `postgres:17-alpine`; the test now uses Npgsql 10.0.4. The restart is `docker stop` and `docker start` of the same container, on the same host port. It took 0.5 to 0.8 seconds, from `docker stop` until a new connection succeeded; in separate runs with `fsync` on (Testcontainers turns it off, and so does the linked test) up to 2.1 seconds. A small, empty database restarts fast. A real one takes longer, but the pool behaves the same once the server is back.

I ran the final test five times; the last two runs also label whether the open or the query threw. The pass/fail counts of the 20-request scenarios were the same in all five runs. The counts during the restart varied a little, and the times are ranges over the five runs.

The `postgres` image stops with SIGINT, which is PostgreSQL's [fast shutdown](https://www.postgresql.org/docs/17/server-shutdown.html): the server "disallows new connections and sends all existing server processes SIGTERM". Each backend tells its client goodbye with error 57P01, `admin_shutdown`, and exits. A client that is idle does not read that message. It stays in the socket until the next request reads it.

## 1. Npgsql hands out a dead connection, and Open succeeds

In the two runs that label which step threw, `OpenAsync` succeeded and the query failed, in every scenario. That matches the source. When Npgsql takes an idle connection from the pool, it checks two things only: whether the connection is already marked broken, and whether it is older than `Connection Lifetime` ([`CheckIdleConnector` in PoolingDataSource.cs](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PoolingDataSource.cs#L216-L239)). There is no round trip to the server. A connection is marked broken while idle only by the `Keepalive` feature, as a comment in that method says.

Waiting does not help by itself. With the default settings and 3 seconds of quiet after the restart, the first request still failed. Nothing had looked at the idle connections in the meantime.

## 2. One failure empties the whole pool

With requests one at a time, only the first of 20 failed. If Npgsql did not clear the pool, requests 2 to 10 would have got the other dead connections from the pool too; they did not.

The clear is in [NpgsqlConnector.Break](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/Internal/NpgsqlConnector.cs#L2486-L2497). When a connection breaks with a transient `NpgsqlException`, or with a `PostgresException` that Npgsql counts as a critical failure, it marks the database offline and calls `DataSource.Clear()`. 57P01 is on the [critical list](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PostgresErrorCodes.cs#L468-L477), next to 57P02 (crash shutdown), 57P03 (cannot connect now), and the classes 53, 58, F0 and XX. [`Clear`](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PoolingDataSource.cs#L331-L350) closes the idle connections and bumps a counter, so connections that are in use are closed when they come back.

57P01 already goes through the transient branch: it is a `PostgresException`, which is an `NpgsqlException` with `IsTransient` true. The critical list matters for codes that are not transient.

The `kill -9` case also goes through the transient branch, but looked different on the client. It got no 57P01, only an end of stream: `NpgsqlException` wrapping `EndOfStreamException`, with no SqlState. Npgsql marks that transient because the inner exception is an `IOException` ([NpgsqlException.IsTransient](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/NpgsqlException.cs#L45-L46)), so it cleared the pool too, and again 1 of 20 failed.

## 3. A busy service loses one request per connection in use

Clearing the pool only saves requests that have not taken a connection yet. In the burst case, 10 requests each opened a connection, all 10 got a dead one from the pool, and then all 10 ran their query. All 10 failed with 57P01. The 10 requests after them all succeeded.

So a restart costs about as many requests as took a pooled connection before the first failure cleared the pool. I measured the worst case: the test holds all 10 connections open until every request has one, then sends the queries, and all 10 failed.

## 4. The pool settings help only if they act before the next request

From the [connection string parameters](https://www.npgsql.org/doc/connection-string-parameters.html) page:

- `Connection Idle Lifetime`: "The time (in seconds) to wait before closing idle connections in the pool if the count of all connections exceeds `Minimum Pool Size`." Default 300.
- `Connection Pruning Interval`: "How many seconds the pool waits before attempting to prune idle connections that are beyond idle lifetime". Default 10.
- `Connection Lifetime`: "Connections which have exceeded this value will be destroyed instead of returned from the pool." Default 3600 (1 hour) since 9.0.
- `Keepalive`: "The number of seconds of connection inactivity before Npgsql sends a keepalive query." Default 0 (disabled). The [keepalive page](https://www.npgsql.org/doc/keepalive.html) says it makes Npgsql "initiate periodic ping roundtrips" and is "by default disabled".
- `Tcp Keepalive`: "Whether to use TCP keepalive with system defaults if overrides isn't specified." Default false.

I set the lifetimes and `Keepalive` to 1 or 2 seconds. Idle lifetime and keepalive act on timers in the background; connection lifetime is checked by age when an idle connection is taken from the pool.

**Requests right after the restart:** these came 0.5 to 0.8 seconds after the connections were last used. No setting had acted yet in my five local runs, and the first request failed as before. It is a race, though, and the length of the restart decides it. In 40 runs on GitHub's machines (25 December 2026) the 1-second keepalive ping got there first in the 34 runs where the restart took 1.2 seconds or more, and no request failed. In the 6 runs with a restart of 0.5 seconds or less, the first request failed. The test accepts either outcome.

**Requests 3 seconds later:** idle lifetime, connection lifetime and keepalive had each removed the dead connections, and all 20 succeeded.

With the defaults, idle connections live 300 seconds, any connection lives an hour, and keepalive is off. A service that gets traffic every second will hit the dead connection long before any of these fire. Setting them that low to cover a restart means closing and reopening connections all day.

`Tcp Keepalive=true` changed nothing. It uses the operating system's settings, and on Linux those wait far longer than 3 seconds before the first probe. It also detects an unreachable peer, not a server that closed the connection politely.

`NpgsqlConnection.ClearPool` right after the restart gave 0 failures. But you have to know the restart happened. If you know, for example because your platform tells you about a planned failover, it works. Otherwise Npgsql does the same thing for you after the first failure. If you build an `NpgsqlDataSource` yourself, call `dataSource.Clear()` instead: `ClearPool` and `ClearAllPools` only know pools made from a connection string, and silently skip yours ([source](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PoolManager.cs)). In a separate test, three restarts each: after either of them one request still failed, after `dataSource.Clear()` none did. EF Core with `UseNpgsql(connectionString)` uses a connection-string pool, so `ClearAllPools` works there, but not once you add `ConfigureDataSource`, `MapEnum` or a plugin such as `UseNodaTime` ([source](https://github.com/npgsql/efcore.pg/blob/v10.0.4/src/EFCore.PG/Storage/Internal/NpgsqlDataSourceManager.cs); one request still failed with each). In that case build the data source yourself, with the same enums and plugins on its builder, pass it to `UseNpgsql(dataSource)` and call `Clear()` on it: no request failed. Clear after the restart, not before it: connections opened in between are dead again.

## 5. EF Core's `EnableRetryOnFailure` hides it completely

Without a retry strategy, EF's first query after the restart threw `InvalidOperationException` ("An exception has been raised that is likely due to a transient failure."), wrapping the 57P01. Version 10 of EF's Npgsql provider does that wrapping for any error it considers transient; [version 11 no longer does](https://www.npgsql.org/efcore/release-notes/11.0.html) (on 11.0.0, a 57P01 in `SaveChanges` came as a `DbUpdateException`), so look for the `PostgresException` inside, not for the outer type ([NpgsqlExecutionStrategy](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlExecutionStrategy.cs#L48-L50)).

With `EnableRetryOnFailure()` and its defaults, all 20 queries succeeded. An interceptor counted 21 commands for 20 requests and 1 failed command, the 57P01. The retry went out at once: EF's first retry has no delay, because the delay formula starts at 2^0 − 1 = 0 ([`GetNextDelay`](https://github.com/dotnet/efcore/blob/v10.0.4/src/EFCore/Storage/ExecutionStrategy.cs#L427-L443)). The retry got a new connection, because the pool had been cleared. The first request took 136 to 200 milliseconds, against under 10 for a normal one; I did not look into where that time went.

EF retries this because the provider's check is simply "`NpgsqlException` with `IsTransient`, or a `TimeoutException`" ([NpgsqlTransientExceptionDetector](https://github.com/npgsql/efcore.pg/blob/v10.0.1/src/EFCore.PG/Storage/Internal/NpgsqlTransientExceptionDetector.cs#L17-L18)), and `PostgresException.IsTransient` is true for 57P01, 57P02 and 57P03, among others ([PostgresException.cs](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/PostgresException.cs#L205-L237)).

### Is the retry safe?

A query is safe to retry. For a write sent on a dead pooled connection, as in this test, the failed attempt never reached the new server, so a retry is probably safe too; I only sent reads. It is not safe for a write whose COMMIT was in flight when the server went down and whose reply was lost: that needs a key or a check ([how](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html#commit)).

With `EnableRetryOnFailure`, a transaction you start yourself must run inside `CreateExecutionStrategy().Execute`, or EF throws. A timeout on a frozen server is a different case, because the first attempt may still run. See [EF Core retries against a frozen PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

## 6. Requests during the restart

A third test sends one request every 100 milliseconds, starting 1 second before `docker stop` and ending 2 seconds after the server accepts connections again (at 1.5 to 1.7 seconds).

| Client | Requests | Failed | Slowest request |
|---|---|---|---|
| Npgsql | 35 to 36 | 4 to 6 | 5 to 9 ms |
| EF Core, no retry | 35 to 36 | 4 to 6 | 5 to 13 ms |
| EF Core, `EnableRetryOnFailure()` | 24 to 27 | **0** | 1034 to 1104 ms |

Without retries, the failures were one 57P01 (the request that found the dead pooled connection) followed by 3 to 5 failed opens: `NpgsqlException` wrapping a `SocketException`, while nothing listened on the port. Once, in an earlier version of the test, one open got 57P03, `cannot_connect_now`, instead: the server was listening but still starting. In the five final runs, 57P03 showed up only once, in the EF retry case below. All of these were transient, and none took longer than 13 milliseconds. In these five runs the failures stopped by the time the server accepted connections again.

**Added on 25 December 2026:** with Npgsql 10.0.2 that is not certain. In 1 of 20 later runs on GitHub's machines, 29 more requests failed with `ObjectDisposedException` after the server was back, until the test ended. It looks like the bug described at the top of this page. In 20 runs with 10.0.4 it did not happen.

With `EnableRetryOnFailure()`, no request failed. The interceptor saw 2 failures in each run: the 57P01, then one failed open (a `SocketException`, or 57P03 in one run). EF's first retry is immediate and hits the server while it is down; the second waits about a second, and by then the server was back. So the slowest request took about a second, and fewer requests went out in the same time.

## What to do

- **Expect one failed request per busy connection after a restart, even with a healthy pool.** The errors are fast and transient: 57P01, or an `NpgsqlException` with an `IOException` inside.
- **Retry transient errors with a backoff.** Reads can simply be repeated; a write needs a key or a check. With EF Core, `EnableRetryOnFailure()` turned every failure in this test into a success. During the restart, its first, immediate retry failed in all five runs, and the second, about a second later, succeeded; a restart of 2 seconds would need the third. One immediate retry is not enough. With plain Npgsql, retry on `NpgsqlException { IsTransient: true }`. See [Npgsql transient errors and retries](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html) for what counts as transient and when a write is safe to repeat.
- **Do not lower the pool lifetimes to cover restarts.** They only help when they fire between the restart and the next request, and with real traffic they rarely do.
- **Clear the pool when you know a failover happened**, if your platform tells you: `dataSource.Clear()`, or `NpgsqlConnection.ClearPool` if you open connections from a connection string. `ClearPool` avoided every failure here.
- **After a failover, writes can fail with 25006, "cannot execute … in a read-only transaction".** This happens when Npgsql reconnects to the old primary after it came back as a standby, for example because DNS still points to it. Those connections work, so they stay in the pool: Npgsql does not see 25006 as transient and does not clear the pool. I tested this with two PostgreSQL 17 servers, five runs: I killed the primary, promoted the standby, and brought the old primary back as a standby. With one host name, every write failed with 25006. When the name pointed to the new primary, they still failed, for the 30 seconds I watched. After clearing the pool, all writes worked. So:
  - With all hosts in the connection string, add [`Target Session Attributes=primary`](https://www.npgsql.org/doc/failover-and-load-balancing.html). Npgsql then asks each server for its role, and remembers the answer for 10 seconds by default. In the test, one write failed when the old primary was killed, and the next ones went to the new primary. The list of hosts alone is not enough: without the setting, every write after the failover went to the old server and failed with 25006.
  - With one host name, that setting [throws `NotSupportedException`](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/NpgsqlConnectionStringBuilder.cs#L1508-L1514). Clear the pool each time a write fails with 25006, wait, and retry the whole transaction. New connections look the name up again, so this works once DNS points to the new primary. Until then the retry fails with 25006 again, as it did in the test. So clearing the pool once, right after the failover, can be too early.
- **Turn on `Keepalive` if connections sit idle for long and something in between may drop them.** It is the only setting that makes Npgsql itself test idle connections. It marks a connection broken at its next ping, so it helps only if a ping happens between the break and the next request. The Npgsql docs [prefer it](https://www.npgsql.org/doc/connection-string-parameters.html) to `Tcp Keepalive Time`, the TCP variant.
- **Keep your retry budget longer than your restart.** EF's defaults (6 retries, up to 30 seconds between them) covered a half-second restart easily. By the formula above, the delays add up to just under a minute, and an [Amazon RDS Multi-AZ failover typically takes 60 to 120 seconds](https://docs.aws.amazon.com/AmazonRDS/latest/UserGuide/Concepts.MultiAZ.Failover.html). By the same formula, `EnableRetryOnFailure(9)` waits about two and a half minutes (calculated, not run). That suits a background worker. A web request should fail earlier. If retries end before the server is back, the request fails anyway; see [Npgsql against a frozen PostgreSQL](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html) for how the timeouts add up, and [a pool exhausted by parallel handlers](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html) for what slow requests do to the pool.

## What this test does not cover

- A restart that takes longer than about two seconds, such as a managed database failover. The pool behaves the same once the server is back, but more requests fail during the outage, and retries may run out.
- A server that disappears without closing connections, such as a network partition, a host that loses power, or many managed failovers. There the client gets no 57P01 and no end of stream; it waits for a timeout instead, and `Tcp Keepalive` may matter.
- A failover of a managed database, a DNS cache that keeps the old address, or a proxy such as PgBouncer between the client and the server. The 25006 test above used two containers, and changed the name in `/etc/hosts`.
- `Minimum Pool Size` above 0. The docs say idle pruning stops at that size. `Clear` closes all idle connections regardless, so I expect the same one failure, but I did not test it.
- Requests inside an explicit transaction, and writes in general. A transaction that started before the restart is gone; I only sent single queries.
- Multiplexing (`Multiplexing=true`), which uses the pool differently. [Npgsql 11 removed it](https://www.npgsql.org/doc/release-notes/11.0.html).
- Where the extra 136 to 200 milliseconds of EF's retried request went.
- The tables come from one machine, Docker on WSL2, a tiny database, five runs. The counts of the 20-request scenarios were the same in all five; the counts during the restart and the times varied a little. The test asserts the failure counts, not the error types or timings, which come from its output.

More: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
