# Npgsql when PostgreSQL stops answering: a 30-second timeout that takes 60 seconds, and a COMMIT that failed but committed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Measured with a PostgreSQL Testcontainers test; Measured with Npgsql 10 against a frozen PostgreSQL 17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html
- Summary: Measured with Npgsql 10 against a frozen PostgreSQL 17: with default settings a command fails after Command Timeout plus twice Timeout (60 s), because of the cancel request; a COMMIT that timed out on the client was committed on the server, and the error is marked transient, so retry policies run the transaction again.

Duong Quang Hung · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FrozenDatabaseTests.cs)

Most database outage tests kill the server. Then the client gets a connection error at once, and the retry logic does its job. A server that stops *answering* is different: a network partition, a hung VM, or a failover that stalls. The TCP connection stays open and nothing comes back.

I froze PostgreSQL 17 with `docker pause` and measured what Npgsql 10 does. The answers include a timeout that takes twice as long as configured, and a COMMIT that failed on the client and committed on the server.

Each test has its own PostgreSQL container. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FrozenDatabaseTests.cs) is in reliable-orders. The default query and the default COMMIT ran three or more times, with timings identical to the tenth of a second. The other variants ran once or twice, with the same pattern.

## The results

```
Open, Timeout=5                       failed after  5.0 s   NpgsqlException, IsTransient=True
Query, defaults                       failed after 60.0 s   NpgsqlException, IsTransient=True
Query, Cancellation Timeout=-1        failed after 60.0 s
COMMIT, Command Timeout=3             failed after 33.0 s   and the row WAS committed
COMMIT, ... Cancellation Timeout=-1   failed after 33.0 s   committed
COMMIT, ... Timeout=5                 failed after 13.0 s   committed
COMMIT, ... GSS Encryption Mode=Disable  failed after 18.0 s   committed
COMMIT, ... SSL Mode=Disable          failed after 18.0 s   committed
Pooled: Open took 0.000 s during the freeze; the query failed; after recovery the next Open+query worked
```

## 1. On a frozen server, a command takes Command Timeout plus twice Timeout

The default `Command Timeout` is 30 seconds, but the query on the frozen server failed after 60. With `Command Timeout=3`, the COMMIT failed after 33. With `Command Timeout=3` and `Timeout=5`, it failed after 13.

All three fit the same pattern: Command Timeout plus twice the connection `Timeout` (15 seconds by default). `Cancellation Timeout=-1`, which the [documentation](https://www.npgsql.org/doc/connection-string-parameters.html) describes as skipping the wait for a cancellation response, made no difference.

The documentation does not explain this, but [the Npgsql source](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/Internal/NpgsqlConnector.cs) does. When the command timeout expires, Npgsql tries to cancel the query the PostgreSQL way: it opens a *second* connection and sends a cancel request on it. Opening that connection is bounded by `Timeout`. With the default settings (SSL Mode=Prefer, GSS Encryption Mode=Prefer), a failed attempt is retried once on a fresh `Timeout`. Against a frozen server, the TCP connect succeeds and the encryption handshake hangs, twice. Only then does Npgsql give up and break the connection.

The measurements match: disabling either GSS encryption or SSL removed the retry, and the COMMIT failed after 18 seconds (3 + 15). `Cancellation Timeout` only governs the wait *after* a cancel request has been delivered, so `-1` changed nothing. The source also shows that the cancel attempt runs synchronously, so for those seconds it blocks a thread-pool thread even in async code.

In practice: with default settings, a request that hits a frozen database waits a full minute before it sees an error. If you set `Command Timeout` to 5 seconds to meet a latency budget, expect 35 seconds on a frozen server, unless you also lower `Timeout` or disable the encryption you do not use. That applies when the cancel connection hangs. If the host refuses the connection, the cancel attempt fails fast.

## 2. A COMMIT that times out can still commit

The COMMIT was sent, the server was frozen before it answered, and the client gave up with a transient `NpgsqlException`. When the server was unfrozen, the row was there. This happened in every run and every variant.

The COMMIT must have reached the server's socket buffer before the client gave up: when the server resumed, it read it and committed. In a partition that drops packets, the COMMIT might never arrive and the transaction would roll back instead. The client cannot know which way it went. This is the database version of [a cancelled publish that is still delivered](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html).

The exception is marked `IsTransient=True`. Retry policies, including EF Core's `EnableRetryOnFailure`, retry transient errors by running the whole transaction again. With default timeouts each attempt takes a minute on a frozen server, so a few retries add up to several minutes before the caller sees an error. If that transaction inserts a row with a database-generated key, or sends an email after the commit, the retry does it twice.

The fixes are the ones for any unknown commit outcome:

- Make the write idempotent with a client-generated key, so the retry hits the primary key. That case is [tested here](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html), and the [EF Core retry post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html) shows why the key must be stable across attempts.
- Or, before retrying, check whether the commit happened. EF Core's `ExecuteInTransaction` with a `verifySucceeded` callback does this.
- Keep side effects out of the transaction's retry loop. Put them in an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), written in the same transaction.

## 3. The pool hands out connections to a frozen server

Opening a pooled connection does not talk to the server, so `OpenAsync` returned in under a millisecond during the freeze. The failure only came on the first query. A health check that only opens a connection says nothing about whether the database answers: run a query, with a short timeout.

After the timeout, Npgsql had broken and closed the connection. According to the source, a timeout like this also clears the pool. In the pooled test, the next open and query after the server came back made a fresh connection and worked in 0.2 to 0.3 seconds. Nothing needed a restart.

A fresh connection with `Timeout=5` failed after 5.0 seconds, as configured, also with `IsTransient=True`.

## What to set

- Choose `Command Timeout` and `Timeout` together. On a frozen server, expect `Command Timeout + 2 × Timeout` with default encryption settings. If you do not use GSS encryption, `GSS Encryption Mode=Disable` removed one `Timeout` in the test. Test your own values with `docker pause`.
- Treat a failed COMMIT as *unknown*, not *failed*, and make retried transactions idempotent.
- Health checks should run a query, not just open a connection.
- TCP keepalive (Npgsql's `Tcp Keepalive`) detects a peer that is unreachable, not a server process that hangs while its network stack still answers, as in this test. Npgsql's `Keepalive` is different: it is a round trip to the server on an idle connection, so against a hung server it should time out after `Command Timeout` and break that idle connection. It does not shorten the wait of a command that is already running. I did not test either setting here. On the server, `tcp_keepalives_*` and `tcp_user_timeout` help PostgreSQL drop dead clients, for example [an advisory-lock leader](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) that vanished.

## What this test does not cover

- `docker pause` freezes the server process, but the container's network stack keeps accepting bytes. That is also why the cancel connection's TCP connect succeeded and then hung. A real network partition can drop packets instead, which changes when writes fail. The waiting behaviour on reads should be similar, but I have not tested a packet-dropping partition.
- One Npgsql version (10) with default settings apart from those listed. No PgBouncer in between.

More: [Npgsql connection pool exhaustion](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

What EF Core's retry does with this: [a silent duplicate insert, and errors for rows that were saved](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

The opposite case, a server that restarts and closes connections: [the Npgsql pool after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said Npgsql's `Keepalive`, like TCP keepalive, cannot detect a hung server process. It is a round trip to the server, so it should; the keepalive point above now says so. Not tested.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
