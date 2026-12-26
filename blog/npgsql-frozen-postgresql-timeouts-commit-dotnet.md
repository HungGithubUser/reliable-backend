# Npgsql when PostgreSQL stops answering: a 30-second timeout that takes 60 seconds, and a COMMIT that failed but committed

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html
- Summary: With default settings, a command that fails after 30 seconds most likely hit a slow query or a lock. After 60 seconds, suspect the server or the network.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FrozenDatabaseTests.cs)

**Do you see `Exception while reading from stream` with `Timeout during reading attempt` inside? Look at how long that one command took, without retries.** With the default settings, about 30 seconds most likely means a slow query or a lock. About 60 seconds points to the server or the network. [How to tell them apart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#slow-or-frozen).

What does Npgsql do when PostgreSQL does not crash, but stops *answering*? That happens in a network partition, a hung VM, or a failover that stalls: the TCP connection stays open and nothing comes back. I froze PostgreSQL 17 with `docker pause` and measured Npgsql 10.0.4:

- **[The wait is longer than your timeout.](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#timeout)** A command fails after `Command Timeout` plus twice `Timeout`. With the defaults that is 60 seconds, not 30.
- **[A COMMIT that timed out can still commit.](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#commit)** The client got an error, and the row was there when the server came back. The error is marked transient, so retry policies run the transaction again.
- **[The pool hands out connections to the frozen server.](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#pool)** `OpenAsync` succeeds, and the first query fails.

**What to change:** lower `Timeout` together with `Command Timeout`, treat a failed COMMIT as unknown, and let health checks run a query. [Details and keepalives](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#set).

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

Each test has its own PostgreSQL container. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FrozenDatabaseTests.cs) is in reliable-orders. The default query and the default COMMIT ran three or more times, with timings identical to the tenth of a second. The other variants ran once or twice, with the same pattern.

## 1. On a frozen server, a command takes Command Timeout plus twice Timeout

The defaults are 30 seconds for `Command Timeout` and 15 for the connection `Timeout`. The measured times fit one pattern:

- The query with the defaults failed after 60 seconds (30 + 2 × 15).
- The COMMIT with `Command Timeout=3` failed after 33 (3 + 2 × 15).
- With `Command Timeout=3` and `Timeout=5`, it failed after 13 (3 + 2 × 5).

### The extra time is the cancel request

The documentation does not explain this, but [the Npgsql source](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/Internal/NpgsqlConnector.cs) does. When the command timeout expires, Npgsql tries to cancel the query the PostgreSQL way: it opens a *second* connection and sends a cancel request on it. Opening that connection is bounded by `Timeout`. Against a frozen server, the TCP connect succeeds and the encryption handshake hangs.

With `GSS Encryption Mode=Prefer`, the default, Npgsql then tries once more without GSS encryption, with a new full `Timeout`. Only after that does it give up and break the connection. This second attempt came with Npgsql 10: the 9.0.4 source has one attempt, and 11.0.0 still has two. I measured only Npgsql 10.

The measurements match: disabling either GSS encryption or SSL removed the retry, and the COMMIT failed after 18 seconds (3 + 15).

### "Timeout during reading attempt": slow query or frozen server?

Both give the same error: `Exception while reading from stream`, with `Timeout during reading attempt` inside. The time usually tells them apart (the slow case is [from the source](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/Internal/NpgsqlConnector.cs#L1809-L1820), I did not time it). Look at one command that had not returned any rows yet, not at a whole request with its retries:

- **About `Command Timeout`, 30 seconds by default:** most likely the query was slow or waited for a lock. The server cancelled it, and the connection stays usable. If the query does not stop within `Cancellation Timeout` (2 seconds by default), Npgsql closes the connection. One exception: a host that refuses new connections also fails this fast.
- **Much longer, 60 seconds by default:** the cancel request got no answer either. Suspect the server or the network.

### What does not shorten the wait

- **`Cancellation Timeout=-1`** made no difference. The [documentation](https://www.npgsql.org/doc/connection-string-parameters.html) describes it as skipping the wait for a cancellation response, and that wait only starts *after* a cancel request has been delivered.
- **A `CancellationToken`** takes the same route: when it fires, Npgsql first tries the same cancel request. In a separate test a 5-second token ended the query after 35 seconds with the defaults, and after 15 with `Timeout=5`: the token's time plus twice `Timeout`. That test ran without pooling. With a connection reused from the pool it can take longer: [an open issue](https://github.com/npgsql/npgsql/issues/6662) reports that during the first command the token does nothing until `Command Timeout` has run out, so 60 seconds with the defaults (on 10.0.3, not tested here).
- **`WaitAsync(TimeSpan.FromSeconds(5))`** on the command's task did return after 5 seconds, but it only stops the waiting. The query keeps running and holds its connection, and a write can still take effect later. I did not test what happens when your code then disposes that connection.

The source also shows that the cancel attempt runs synchronously, so for those seconds it blocks a thread-pool thread even in async code.

### What that means for a latency budget

If you set `Command Timeout` to 5 seconds, expect 35 seconds on a frozen server, unless you also lower `Timeout` or disable GSS encryption. That applies when the cancel connection hangs. If the host refuses the connection, the cancel attempt fails fast.

## 2. A COMMIT that times out can still commit

The server was frozen, the COMMIT was sent, and the client gave up with a transient `NpgsqlException`. When the server was unfrozen, the row was there. This happened in every run and every variant.

The COMMIT must have reached the server's socket buffer before the client gave up: when the server resumed, it read it and committed. In a partition that drops packets, the COMMIT might never arrive, and the transaction would roll back instead. The client cannot know which way it went. This is the database version of [a cancelled publish that is still delivered](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html).

### A retry then runs the transaction twice

The exception is marked `IsTransient=True`. Retry policies, including EF Core's `EnableRetryOnFailure`, retry transient errors by running the whole unit again. If the transaction inserts a row with a database-generated key, the retry inserts a second row. If the block sends an email before the COMMIT, the email goes out twice.

The caller also waits longer. With the defaults the first attempt takes a minute, and each later one fails after 15 seconds, when it tries to open a new connection. With EF Core's six default retries and their delays, that adds up to about three and a half minutes. I measured 207 to 208 seconds for one `SaveChanges` on a server that stayed frozen (5 runs).

### The fixes are the ones for any unknown commit

- Make the write idempotent with a client-generated key, so the retry gets a unique violation (23505), which you treat as saved after reading the row. That case is [tested here](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#client-key), and the [EF Core retry post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html) shows why the key must be stable across attempts.
- An update that adds or subtracts has no such key: a retry took stock twice, without an error. [Save the message id in the same transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#twice).
- With that key in place, you can also check before a retry whether the commit happened. EF Core's `ExecuteInTransaction` with a `verifySucceeded` callback does this. The check alone is not enough: [a COMMIT that arrives after it](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#verify) still gives a second row.
- Keep side effects out of the transaction's retry loop. Put them in an [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), written in the same transaction.

## 3. The pool hands out connections to a frozen server

Opening a pooled connection does not talk to the server, so `OpenAsync` returned in under a millisecond during the freeze. The failure only came on the first query. A health check that only opens a connection says nothing about whether the database answers.

After the timeout, Npgsql had broken and closed the connection. According to the source, a timeout like this also clears the pool, unless you set `Cancellation Timeout=-1`. In the pooled test, the next open and query after the server came back made a fresh connection and worked in 0.2 to 0.3 seconds. Nothing needed a restart.

A fresh connection with `Timeout=5` failed after 5.0 seconds, as configured, also with `IsTransient=True`. Use 10.0.4 or later: older versions can sometimes wait much longer. On 10.0.3, [a user saw it](https://github.com/npgsql/npgsql/issues/6655) in 2% of opens with `Timeout=1`.

## What to set

- **Choose `Command Timeout` and `Timeout` together.** On a frozen server, expect `Command Timeout + 2 × Timeout` with default encryption settings. If you do not use GSS encryption (Kerberos), `GSS Encryption Mode=Disable` removed one `Timeout` in the test. Leave SSL on. `Timeout` also limits the wait for a free connection [when the pool is exhausted](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html), so do not set it too low. Test your own values with `docker pause`.
- **Do not use `Command Timeout=0` to get rid of timeout errors.** It means [no limit](https://www.npgsql.org/doc/connection-string-parameters.html), so on a frozen server the query can wait until the server comes back (from the docs, not tested). Give a long query its own high `CommandTimeout` instead.
- **Treat a failed COMMIT as *unknown***, not *failed*, and make retried transactions idempotent.
- **Health checks should run a query**, not just open a connection. Give them a low `Command Timeout` and a low `Timeout`, or the check itself hangs for the extra time in section 1. Use this check for alerts, or for readiness if the service can do nothing without the database. Do not use it as a Kubernetes [liveness probe](https://kubernetes.io/docs/concepts/workloads/pods/probes/): a database outage can then restart all your instances, and that does not bring the database back (from the docs, not tested).
- **Know what each keepalive can do.** I tested both separately, also with a firewall rule that drops all packets.
  - TCP keepalive (Npgsql's `Tcp Keepalive`) did nothing on a frozen server, because its network stack still answers. When packets were dropped, it ended a query that was already running after 23 seconds instead of 39. That was with `Tcp Keepalive=true`, `Tcp Keepalive Time=5`, `Tcp Keepalive Interval=1` and `Timeout=5`. With `Tcp Keepalive=true` alone, the operating system's times count: on Linux, about two hours before the first probe. It did not help a query sent after the cut.
  - Npgsql's `Keepalive` is a round trip to the server on an idle connection. With `Keepalive=5` and `Command Timeout=3`, the idle connection was closed after 8 seconds, on a frozen and on an unreachable server. It did not shorten the wait of a running command.
- **On the server**, the three `tcp_keepalives_*` settings let PostgreSQL drop dead clients, for example [an advisory-lock leader](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html) that vanished. Set `tcp_user_timeout` too, for a client that vanishes while a statement runs. Alone it does not help an idle one.

## What this test does not cover

- `docker pause` freezes the server process, but the container's network stack keeps accepting bytes. That is also why the cancel connection's TCP connect succeeded and then hung. A real network partition can drop packets instead, which changes when writes fail. For a query the wait was the same in a separate test: 60 seconds with the defaults. I have not tested a COMMIT that way.
- One Npgsql version (10) with default settings apart from those listed. No PgBouncer in between.

More: [Npgsql connection pool exhaustion](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

What EF Core's retry does with this: [a silent duplicate insert, and errors for rows that were saved](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html).

The opposite case, a server that restarts and closes connections: [the Npgsql pool after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said Npgsql's `Keepalive`, like TCP keepalive, cannot detect a hung server process. That was wrong. It is a round trip to the server, and in a test it closed an idle connection to a frozen server.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
