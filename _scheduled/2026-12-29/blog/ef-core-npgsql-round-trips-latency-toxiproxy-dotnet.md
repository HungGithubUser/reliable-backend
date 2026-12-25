# EF Core and Npgsql round trips at 100 ms latency: your own transaction turns 1 into 4

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-29
- Tested: Measured with a Toxiproxy and PostgreSQL Testcontainers test project
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html
- Summary: An EF Core SaveChanges of one row is 1 round trip, but 4 in your own transaction and 7 with two SaveChanges. A new connection takes 4 to 5 without TLS.

Duong Quang Hung · 29 December 2026 · Measured with [a Toxiproxy and PostgreSQL Testcontainers test project](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/NetworkLatency.Tests)

**Saving an order and its outbox row took 203 ms with one `SaveChanges`, and 710 ms with two in my own transaction.** Both ways are atomic. The difference is 2 round trips to the database against 7, on a link with 100 ms of delay.

On localhost you do not notice this. With the database in another zone or region, you pay for every round trip. So I counted them for the common EF Core and Npgsql operations, with PostgreSQL behind [Toxiproxy](https://github.com/Shopify/toxiproxy) and a fixed 100 ms delay.

Most counts were what you would guess. Three results surprised me:

- **Your own transaction.** A `SaveChanges` of one row is 1 round trip, but inside your own `BeginTransaction` / `Commit` it is [4](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html#transaction), and two `SaveChanges` calls in one transaction are 7.
- **A new connection** is [4 round trips](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html#connection), and 5 for the first one of a pool.
- **A slow link with a short `Timeout`:** queries [kept working while no new connection could be opened](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html#timeout).

The cheapest fix needs no setting: put all rows that belong together in one `SaveChanges`.

Measured with Npgsql's EF Core provider 10.0.1, .NET 10 and PostgreSQL 17.

## The results

I ran the final version of the test project three times, and the table gives all three runs. [How I counted](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-npgsql-round-trips-latency-toxiproxy-dotnet.html#setup) is further down.

| Operation | Round trips, run 1 | Run 2 | Run 3 |
|---|---|---|---|
| Open: first connection of a new pool | **5.0** | 5.0 | 5.0 |
| Open: new physical connection, `SSL Mode=Prefer` (the default), server without TLS | **4.0** | 4.0 | 4.0 |
| Open: new physical connection, `SSL Mode=Disable` | 3.0 | 3.0 | 3.0 |
| Open + close from a warm pool | 0.0 | 0.0 | 0.0 |
| Npgsql: `SELECT 1` | 1.0 | 1.0 | 1.0 |
| Npgsql: `BeginTransaction` only | 0.0 | 0.0 | 0.0 |
| Npgsql: `BeginTransaction` + 1 insert + `Commit` | 2.0 | 2.0 | 2.0 |
| Npgsql: 3 inserts, one command each | 3.0 | 3.0 | 3.0 |
| Npgsql: 3 inserts in one `NpgsqlBatch` | 1.0 | 1.0 | 1.0 |
| EF: `SaveChanges`, 1 new row | **1.0** | 1.0 | 1.0 |
| EF: `SaveChanges`, 100 new rows | 2.0 | 2.0 | 1.9 |
| EF: 20 × (`Add` + `SaveChanges`) | 20.3 | 20.2 | 19.9 |
| EF: `SaveChanges`, order + outbox row | **2.0** | 2.0 | 2.0 |
| EF: `BeginTransaction` + `SaveChanges` (1 row) + `Commit` | **4.0** | 4.0 | 4.0 |
| EF: `BeginTransaction` + 2 × `SaveChanges` (1 row each) + `Commit` | **7.1** | 7.1 | 7.0 |
| EF: the same, `AutoSavepointsEnabled = false` | **3.0** | 3.0 | 3.0 |
| EF + `EnableRetryOnFailure`: `SaveChanges`, 1 new row | 1.0 | 1.0 | 1.0 |
| EF + `EnableRetryOnFailure`: `ExecuteInTransactionAsync` (order + outbox row) | **4.1** | 4.1 | 4.0 |
| EF: load 1 order, change it, `SaveChanges` | 2.0 | 2.0 | 2.0 |
| EF: `ExecuteUpdateAsync` | 1.0 | 1.0 | 1.0 |
| EF: check-then-insert (`AnyAsync`, then `SaveChanges`) | 2.0 | 2.0 | 2.0 |
| EF: `SingleAsync` by id | 1.0 | 1.0 | 1.0 |
| EF: `FindAsync` twice, same id | 1.0 | 1.0 | 1.0 |
| EF: `Include(Lines)` + `Include(Payments)`, single query | 1.0 | 1.0 | 1.0 |
| EF: the same with `AsSplitQuery` | 3.0 | 3.0 | 3.0 |
| EF: N+1, 10 orders then the lines of each | 11.2 | 11.2 | 11.1 |

The numbers are not rounded to integers by the test; they come out that close. A few lines of run 3, trimmed:

```
scenario                                                      baseline ms  with latency, ms    round trips
EF: SaveChanges, 1 new row                                            2.9  102 / 102 / 116             1.0
EF: SaveChanges, order + outbox row (the outbox pattern)              4.1  204 / 203 / 203             2.0
EF: BeginTransaction + SaveChanges (1 row) + Commit                   5.3  406 / 406 / 407             4.0
EF: BeginTransaction + 2 x SaveChanges (1 row each) + Commit          9.0  710 / 710 / 711             7.0
EF: same, with AutoSavepointsEnabled = false                          4.6  305 / 305 / 305             3.0
```

## 1. Your own transaction turns 1 round trip into 4

A bare `SaveChanges` with one new row was 1 round trip. The server log shows one `INSERT`, with no `BEGIN` or `COMMIT`. That is the EF Core 7 change ["Unneeded transactions are eliminated"](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-7.0/whatsnew#unneeded-transactions-are-eliminated): a single statement is atomic on its own, so EF does not start a transaction for it.

Put the same call inside your own transaction:

```
await using var tx = await db.Database.BeginTransactionAsync();
db.Add(order);
await db.SaveChangesAsync();
await tx.CommitAsync();
```

That was 4 round trips, not 2. With two `SaveChanges` calls in the transaction it was 7. The server log for the two-call version explains it:

```
statement: BEGIN TRANSACTION ISOLATION LEVEL READ COMMITTED
execute <unnamed>: SAVEPOINT "__EFSavePoint"
execute <unnamed>: INSERT INTO "Orders" ("Id", "Customer", "Total") [...]
execute <unnamed>: RELEASE SAVEPOINT "__EFSavePoint"
execute <unnamed>: SAVEPOINT "__EFSavePoint"
execute <unnamed>: INSERT INTO "Outbox" ("Id", "Payload", "Type") [...]
execute <unnamed>: RELEASE SAVEPOINT "__EFSavePoint"
statement: COMMIT
```

Each `SaveChanges` became three round trips: create a savepoint, insert, release the savepoint. Plus one for the commit: 3 + 3 + 1 = 7.

The savepoint is documented behaviour. The EF Core [transactions page](https://learn.microsoft.com/en-us/ef/core/saving/transactions#savepoints) says: "When `SaveChanges` is invoked and a transaction is already in progress on the context, EF automatically creates a *savepoint* before saving any data." If `SaveChanges` fails, EF rolls back to the savepoint, so the transaction is as it was before the call and you can correct and retry. What the page does not say is that the savepoint and its release are each a round trip of their own. On this provider and version they were.

`BEGIN` itself cost nothing. `BeginTransaction` alone measured 0.0 round trips with raw Npgsql, and in the EF Core traces the `BEGIN` still showed up in the server log, so it travelled with the next command. Npgsql does this on purpose: it [keeps `BEGIN` in its buffer](https://github.com/npgsql/npgsql/issues/2892) until the next command, to save a round trip.

**Why is the savepoint not free too?** Npgsql can do the same for savepoints: its own [`SaveAsync`](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/NpgsqlTransaction.cs) sends nothing until the next command. But EF Core does not call it. It [runs `SAVEPOINT` as a command of its own](https://github.com/dotnet/efcore/blob/v10.0.4/src/EFCore.Relational/Storage/RelationalTransaction.cs) and waits for the answer. An [open EF Core issue](https://github.com/dotnet/efcore/issues/21120) proposes to use the provider's method instead.

## 2. The same two rows cost 2, 3, 4 or 7

An order and its outbox row, written atomically, four ways:

| How | Round trips | What the server received |
|---|---|---|
| One `SaveChanges` with both rows | **2** | `BEGIN`, 2 inserts, `COMMIT` |
| `BeginTransaction`, 2 × `SaveChanges`, `Commit`, `AutoSavepointsEnabled = false` | **3** | `BEGIN`, insert, insert, `COMMIT` |
| `ExecuteInTransactionAsync` with one `SaveChanges` of both rows | **4** | `BEGIN`, `SAVEPOINT`, 2 inserts, `RELEASE SAVEPOINT`, `COMMIT` |
| `BeginTransaction`, 2 × `SaveChanges`, `Commit` | **7** | as in the log above |

### One `SaveChanges`: 2 round trips

This is the cheapest way and needs no transaction code. EF Core wraps a multi-statement `SaveChanges` in a transaction by default ("all changes in a single call to `SaveChanges` are applied in a transaction", [same page](https://learn.microsoft.com/en-us/ef/core/saving/transactions#default-transaction-behavior)), and sends the inserts as one batch. 100 new rows also cost 2 round trips. That does not go on for ever: the provider puts at most 1,000 rows in one batch by default, so a larger save needs more round trips (from its source, not measured).

The outbox payload must be complete before the insert. If it contains the order's id, your code has to create that id, such as the `Guid` in this test. An id that the database generates is not known until the order is saved.

### `AutoSavepointsEnabled = false`: 3 instead of 7, with a warning

This setting removes the savepoints. The [API reference](https://learn.microsoft.com/en-us/dotnet/api/microsoft.entityframeworkcore.infrastructure.databasefacade.autosavepointsenabled) says the default is `true` and: "Setting this value to `false` should only be done with caution since the database could be left in a corrupted state if `SaveChanges()` fails."

What a failure does without the savepoint depends on who raises it (both from the docs; I did not test a failing `SaveChanges` with the setting off):

- **PostgreSQL**, for example a unique violation: the error aborts the transaction. With the savepoint, EF Core rolls back to it and the transaction can go on. Without it, every later command fails with 25P02 until you roll the whole transaction back.
- **EF Core itself**, such as a `DbUpdateConcurrencyException`: without the savepoint, the rows written before the failure stay in the transaction.

If your code rolls back the whole transaction on any exception and never continues in it, the savepoint has nothing to do for you. If you catch a `DbUpdateException` or a `DbUpdateConcurrencyException` and go on inside the same transaction, keep it on.

### `ExecuteInTransactionAsync`: 4, and you get a commit check

This is the method the [connection resiliency page](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue) gives for verifying a commit whose outcome is unknown when `EnableRetryOnFailure` is on. It starts a transaction for you, so the `SaveChanges` inside it gets a savepoint too: 4 round trips for what a plain `SaveChanges` does in 2.

You get the `verifySucceeded` check for those 2 extra round trips. It does not replace a unique key: without one, a late COMMIT [still gave me two rows](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-on-failure-frozen-postgresql-duplicate-insert.html#verify). [EnableRetryOnFailure with an outbox transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html) covers what goes wrong there.

## 3. A new connection is 4 round trips, and 5 for the first one of a pool

Opening a connection from a warm pool cost 0 round trips. Opening a new physical connection (measured with `Pooling=false`) cost 4. With `SSL Mode=Disable` it cost 3.

The difference of 1 is most likely the SSL request. Npgsql's default is `SSL Mode=Prefer` ([security page](https://www.npgsql.org/doc/security.html): "The default mode is `Prefer`, which allows SSL but does not require it"). In the PostgreSQL protocol the client first sends an SSLRequest, and "the server then responds with a single byte containing `S` or `N`" ([message flow](https://www.postgresql.org/docs/17/protocol-flow.html)). The test server has no TLS, so it answered no, and that question was one round trip.

The other 3 are the startup and the authentication. SCRAM-SHA-256 is the default of the PostgreSQL 17 image (no test checks it). With it, the [Npgsql source](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/Internal/NpgsqlConnector.Auth.cs) shows three waits for the server:

1. Send the startup message, get the request to log in.
2. Send the first SCRAM message, get the server's challenge.
3. Send the proof of the password, get the final answer.

That matches the count. The test did not capture those messages one by one.

The first connection of a new pool cost 5. The server log shows what the extra one is: a multi-statement query that starts with `SELECT version();`, which is Npgsql loading the type catalog. It appeared once in the trace of a new pool.

### After a deploy, every request in the first burst pays

The pool is empty then. I sent 20 parallel requests, each doing open, `SELECT 1`, close, with 100 ms latency:

|  | Per-request median, run 1 | Run 2 | Run 3 |
|---|---|---|---|
| Cold pool | **629 ms** | 623 ms | 621 ms |
| Warm pool | **102 ms** | 101 ms | 102 ms |

About 620 ms against 100 ms: the time of 6 round trips (probably 4 for the open, 1 for the type load and 1 for the query; the burst was not traced). All 20 requests paid it, not only the first: in run 3, the slowest cold request took 624 ms and the median 621 ms.

## 4. On a slow link, queries worked and new connections did not

The last test raises the latency to 700 ms and uses `Timeout=2;Command Timeout=30`. These two settings have different scopes. From Npgsql's [connection string parameters](https://www.npgsql.org/doc/connection-string-parameters.html):

- `Timeout` is "the time to wait (in seconds) while trying to establish a connection" (default 15).
- `Command Timeout` is "the time to wait (in seconds) while trying to execute a command" (default 30).

One connection was opened before the link got slow.

|  | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| `SELECT 1` on the existing connection | ok, 702 ms | ok, 702 ms | ok, 702 ms |
| Opening a second connection, `Timeout=2` | **failed after 2814 ms** | failed after 2814 ms | failed after 2816 ms |
| The same open with `Timeout=15` (the default) | ok, 3521 ms | ok, 3517 ms | ok, 3521 ms |

The failure was an `NpgsqlException`, "The operation has timed out", with an inner `TimeoutException`.

So the test client worked on the connection it already had, and could not get a new one. A pool in that state cannot grow under load, and cannot replace a connection it has closed. With the defaults Npgsql does close connections: `Connection Idle Lifetime` is 300 seconds and `Connection Lifetime` is 3600 seconds since Npgsql 9.0 (same parameters page). I did not test how the pool behaves over that time.

### Why: `Timeout` covers all round trips of an open together

A query is one round trip, so it took 0.7 seconds and was nowhere near its 30-second limit. An open is several. Both counts below are derived from the 100 ms runs, not counted on this link:

- **The open with the default `Timeout`** took 3.5 seconds, the time of 5 round trips of 700 ms. It used a different connection string, so it was the first connection of its own pool and also loaded the types.
- **The open that failed** was on a pool that already had a connection, so it needed the 4 round trips counted at 100 ms: 2.8 seconds.

Both need more than 2 seconds.

### `Timeout=2` took 2.8 seconds to fail

The open failed at 2,814 ms, not at 2.0 seconds, and about the same in all three runs. That is just when it would have finished. The [source of Npgsql 10.0.2](https://github.com/npgsql/npgsql/blob/v10.0.2/src/Npgsql/Internal/NpgsqlConnector.Auth.cs) suggests why. Npgsql checks the total time between steps, and the password exchange is one step with three answers from the server. Each wait has its own limit, and no single wait of 0.7 seconds was too long. Only after the third answer does Npgsql check the total again, and by then 2.8 seconds had passed. I read this in the source and did not trace it. Do not assume `Timeout` is an exact upper bound. [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html) measured the same kind of gap for `Command Timeout`.

## 5. Batches, split queries and N+1 cost what you would expect

- **One `SaveChanges` per row is one round trip per row.** 20 × (`Add` + `SaveChanges`) was 20 round trips; 100 rows in one `SaveChanges` was 2.
- **A batch is one round trip.** 3 inserts as 3 commands: 3. The same 3 in one `NpgsqlBatch`: 1.
- **Load, change, save is 2; `ExecuteUpdateAsync` is 1.** Check-then-insert with `AnyAsync` is 2 as well.
- **A split query is 1 plus 1 per included collection.** Two includes: 1 round trip as a single query, 3 with `AsSplitQuery`. The [EF Core docs](https://learn.microsoft.com/en-us/ef/core/querying/single-split-queries#characteristics-of-split-queries) say it: "Each query currently implies an additional network roundtrip to your database."
- **N+1 is N+1.** 10 orders and then the lines of each: 11.
- **`FindAsync` twice for the same id is 1.** The second call was answered from the change tracker.

## What to do

### Saving

- **Write the order and the outbox row in one `SaveChanges`.** It is atomic by default and was 2 round trips. The explicit transaction with two `SaveChanges` calls did the same work in 7.
- **If you need your own transaction, call `SaveChanges` once inside it.** Every extra call added 3 round trips here: the insert and its two savepoint commands.
- **Turn off `AutoSavepointsEnabled` only where you roll back the whole transaction on any failure.** It took 7 down to 3. Read the warning in the API reference first, and set it per context where you need it.
- **Count the price of `ExecuteInTransactionAsync`.** 4 round trips instead of 2 for the same two rows. That may be fine; it should be a decision.
- **Use `ExecuteUpdateAsync` where you do not need the entity.** 1 round trip instead of 2. It skips the concurrency token and commits by itself, so put the rule in the `WHERE` and make a repeat harmless ([lost updates post](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html#atomic)).

### Loading

- **Look for `SaveChanges` and lazy or explicit loads inside loops.** Those are the 20 and the 11 in the table. At 100 ms that was 2 seconds and 1.1 seconds; the count is the same at any latency.
- **Choose split queries knowing the cost.** They avoid the cartesian explosion, and they add a round trip per collection. The queries can also see different data if something is saved in between, unless you run them in a snapshot (in PostgreSQL, repeatable read) transaction. [EF Core 11 throws a `DbQueryConcurrencyException`](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/breaking-changes#split-query-concurrency-exception) when it cannot match the rows because of that; earlier versions could silently return an empty collection.

### Connections

- **Do not let the first requests after a deploy open the connections.** A request on a cold pool took about 620 ms against 100 ms. Opening a few connections at startup, before the service takes traffic, moves that cost out of the requests. I did not test `Minimum Pool Size` or a warm-up, so measure it in your service.
- **Size `Timeout` for a whole open, not for one round trip.** An open was 4 to 5 round trips here, before the TCP and TLS handshakes that this test does not count. If you lower `Timeout`, test it on a slow link: here it left a service that answered queries and could not open connections.
- **Do not copy `SSL Mode=Disable` from this table.** It saved one round trip per new connection against a server without TLS. With pooling, that is paid once per physical connection, and in production you most likely want TLS on.

If the pool is the problem and not the latency, see ["The connection pool has been exhausted", measured](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

## How I counted

PostgreSQL 17 (`postgres:17-alpine`, `log_statement=all`, no TLS) and Toxiproxy 2.12.0 run on one Docker network, both started by Testcontainers. The tests connect to the proxy, and the proxy forwards to PostgreSQL. The test drives Toxiproxy over its HTTP API and adds one toxic:

```
POST /proxies/pg/toxics
{ "name": "latency", "type": "latency", "stream": "downstream",
  "toxicity": 1.0, "attributes": { "latency": 100, "jitter": 0 } }
```

Toxiproxy's [README](https://github.com/Shopify/toxiproxy/blob/main/README.md) describes the latency toxic as "Add a delay to data on a single proxy stream", and says that `downstream` "applies the toxic on the `server -> client` connection". So everything PostgreSQL sends back arrives 100 ms later, and one request with one response costs 100 ms more than without the toxic.

Each scenario runs once to warm up, then 5 times without the toxic (the baseline is the median), then 3 times with it. Round trips = (median with latency − baseline) / 100. A second test prints what PostgreSQL logged for the less obvious scenarios, so the counts can be checked against the statements the server received.

The EF Core scenarios use a new `DbContext` each time and a connection from a warm pool, the way a request handler would. The model is an `Order` with lines and payments, and an `OutboxMessage`.

All 4 tests in [the test project](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/NetworkLatency.Tests) passed in each of the three runs, in about 45 seconds per run.

## What this test does not cover

- **The TCP handshake.** Toxiproxy accepts the TCP connection itself, next to the test, so the handshake is not delayed. A real remote open costs one more round trip than the table says.
- **TLS.** The test server has no TLS. With TLS on, the handshake adds round trips to every new connection. Not measured.
- **Delay in both directions.** The delay is only on what the server sends. That is why one round trip costs 100 ms here; on a real link with 100 ms each way it costs 200 ms. The counts do not change.
- **Other authentication methods and GSS.** SCRAM-SHA-256 only. Another method changes the open count, and Npgsql 10 defaults to `GSS Encryption Mode=Prefer`, which may cost another round trip where Kerberos credentials are present. Not measured.
- **Large results and bandwidth.** A large result arrives in several chunks, and Toxiproxy delays each from its own arrival, so they do not add up. Limited bandwidth was not tested.
- **Durable commits.** PostgreSQL ran with the Testcontainers defaults, which turn off fsync and synchronous_commit. The baseline times are without the disk flush of a durable commit; the round-trip counts are differences, so they do not change.
- **Other providers and versions.** The savepoint and `BEGIN` behaviour is as measured with Npgsql.EntityFrameworkCore.PostgreSQL 10.0.1 (which depends on EF Core 10.0.4 and Npgsql 10.0.2) on PostgreSQL 17. Version 11.0.0 is out and was not tested; in its [source](https://github.com/dotnet/efcore/blob/v11.0.0/src/EFCore.Relational/Storage/RelationalTransaction.cs), EF Core still sends each savepoint as a command of its own. SQL Server and others may differ.
- **A failing `SaveChanges` with `AutoSavepointsEnabled = false`,** and a trace of the `Timeout=2` open that failed at 2.8 seconds.
- **Other machines.** One laptop, Docker in WSL 2, three runs. The counts are stable; the millisecond figures belong to this machine.

More: [EF Core EnableRetryOnFailure with an outbox transaction](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html), [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html) and [Npgsql pool exhaustion with parallel handlers](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
