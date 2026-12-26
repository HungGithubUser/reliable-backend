# "The connection pool has been exhausted": Npgsql and parallel .NET message handlers, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html
- Summary: Don't hold a connection during a slow call: 20 of 30 handlers failed on a pool of 10. With the call made before opening the connection, all 30 succeeded.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/ConnectionPoolTests.cs)

A consumer that processes messages in parallel works fine in testing. Then, under a burst in production, a large share of handlers fail with *"The connection pool has been exhausted"*. Should you raise `Max Pool Size`?

**Often not. First look at what the handlers do while they hold a connection.** I ran 30 handlers at once against a pool of 10. Each did one short query and one slow call of 5 seconds:

- **[Slow call while holding the connection](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#held):** 20 of 30 failed after 3 seconds.
- **[Slow call before opening the connection](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#outside):** all 30 succeeded in 5 seconds, with the same pool.
- **[Only 10 handlers at a time](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#limit):** no errors, but 15 seconds.

**Does the error also come when there is little load?** Then [look for a leak first](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#which): a connection that is never disposed never goes back to the pool, and no other fix on this page helps.

I measured the three cases in the list with Npgsql against real PostgreSQL 17, in [three tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/ConnectionPoolTests.cs) that each ran twice with identical results. The handlers are concurrent tasks standing in for a consumer with 30-way parallelism. The code below is illustrative: in the tests the database work is a `select 1` and the slow call is a delay.

## Is it a leak or a slow call?

| When the error comes | Likely cause | What to do |
|---|---|---|
| Only under load, and it goes away afterwards | Connections are held during slow work | [Move the slow call out](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#outside), or [limit concurrency](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#limit) |
| Also with little load, and it does not recover by itself | A leak: a connection is never disposed | Find the connection opened without `await using` |

In a separate test I leaked one connection per message, one message at a time. A pool of 10 was exhausted after 10 messages, also with the slow call moved out or a limit of 10 handlers. A pool of 20 only lasted until 20.

**With EF Core** you rarely open a connection yourself. EF [generally opens one just before each operation and closes it right afterwards](https://learn.microsoft.com/en-us/ef/core/performance/advanced-performance-topics#connection-pooling-considerations). So look at the exceptions: a transaction you keep open across a slow call, and code that opens a connection by hand. In [one Stack Overflow case](https://stackoverflow.com/questions/76588191), middleware opened a connection to check that the database exists, and never closed it.

### See how many connections are in use

Use the `dotnet-counters` tool:

```
dotnet tool install -g dotnet-counters
dotnet counters monitor --counters Npgsql -p <PID>
```

Npgsql 10 splits [`db.client.connection.count`](https://www.npgsql.org/doc/diagnostics/metrics.html) into `used` and `idle` (attribute `db.client.connection.state`). **If `used` stays up after the traffic has stopped, look for a leak.** In a separate test (not in the linked file), I leaked 5 connections from a pool of 5. Npgsql still counted all 5 as `used` after a healthy pool beside it had closed its idle connections, and the next open failed with the pool error.

**PostgreSQL itself does not show every leak.** In [`pg_stat_activity`](https://www.postgresql.org/docs/17/monitoring-stats.html) a leaked connection with no open transaction is `idle`, just like a healthy pooled one. With a transaction left open, it is `idle in transaction`. Many sessions in that state under load are handlers doing something else while they hold a transaction.

## The setup: 30 handlers, 10 connections

The pool has `Maximum Pool Size=10` (Npgsql's error message calls it `Max Pool Size`, but a connection string with that spelling is refused) and `Timeout=3` ([the defaults](https://www.npgsql.org/doc/connection-string-parameters.html) are 100 and 15 seconds). Each handler needs the database briefly, for one query inside a transaction. The slow call stands in for an HTTP API, a payment provider or a file upload. The only difference between the tests is where that call happens.

Before each measured run the pool is warmed up to ten open connections, so the numbers show waiting for the pool and not [opening connections](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-exhausted-parallel-handlers.html#timeout).

![30 requests, 10 connections, a 5-second slow call. Holding the connection during the call: 10 finish and 20 fail after 3 seconds. Taking it only when needed: all 30 succeed in 5 seconds.](https://hunggithubuser.github.io/reliable-backend/blog/img/thirty-requests-ten-connections.svg)

The two main tests side by side.

## Holding the connection across the slow call: 20 of 30 fail after 3 seconds

```csharp
await using var conn = await db.OpenConnectionAsync();
await using var tx = await conn.BeginTransactionAsync();
await SaveSomething(conn, tx);
await paymentApi.ChargeAsync(order);     // 5 s, while holding the connection and the transaction
await tx.CommitAsync();
```

The first ten handlers get a connection and keep it for five seconds. The other twenty wait for one, and after 3.0 seconds, the `Timeout`, all twenty fail:

```
10 succeeded, 20 failed at 3.0 s
NpgsqlException (inner TimeoutException): "The connection pool has been exhausted, either raise 'Max Pool Size'
(currently 10) or 'Timeout' (currently 3 seconds) in your connection string."
```

The ten that got a connection did one trivial query each. All the time went to the slow call, and in a real handler those ten connections would sit idle in transaction.

### Retries can make it worse

The test asserts that these exceptions have `IsTransient = true`, because the inner exception is a `TimeoutException` ([Npgsql marks those as transient](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html)). So a retry policy that checks it, or EF Core's retrying execution strategy if you enabled it, will retry them. With a backoff that can even succeed once the first wave finishes, but under sustained load each retry is one more waiter on a full pool. I did not measure retries here.

## Making the slow call outside the connection: 30 of 30 in 5 seconds

```csharp
var receipt = await paymentApi.ChargeAsync(order, idempotencyKey: order.Id);  // the slow call first, holding nothing

await using var conn = await db.OpenConnectionAsync();
await using var tx = await conn.BeginTransactionAsync();
await SaveSomething(conn, tx, receipt);   // insert keyed by order.Id, on conflict do nothing: a redelivery runs this again
                                          // 0 rows inserted: already saved, so skip the other writes too
await tx.CommitAsync();
```

Same thirty handlers, same pool of ten: **all 30 succeeded, all done after 5.0 seconds**, the length of the slow call. Each handler needs a connection only briefly (the 5.0 s total implies a few milliseconds each), so ten connections serve thirty handlers without anyone waiting long. The pool was never the bottleneck; holding connections during I/O was.

### What changes on failure

Now the charge can succeed and the database write can fail afterwards. There are two usual answers:

- **An idempotency key on the external call**, as in the snippet, so a redelivered message can retry it safely. Keys expire: Stripe removes them [after at least 24 hours](https://docs.stripe.com/api/idempotent_requests), and a message replayed later than that charges again, so look the payment up at the provider first. Your own database has no receipt: that write is the one that failed.
- **Record the intent first** and call the API from [an outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Keeping the transaction open across the call does not solve it: a commit can fail after the charge just the same.

## Limiting concurrency to the pool size: no errors, three times slower

```csharp
await limit.WaitAsync();          // one SemaphoreSlim(10), shared by all handlers
try { /* the first version: connection held across the slow call */ }
finally { limit.Release(); }
```

With the original handler, but only ten running at once: **30 of 30 succeeded, all done after 15.0 seconds**, three waves of ten, five seconds each. No handler waits for the pool any more; it waits for the semaphore, without a timeout. That wait has its own risk: it can outlast a broker's message lock or visibility timeout and cause redeliveries.

This is the right fix when a handler genuinely needs one connection (never two) the whole time and nothing else in the process shares the pool. In message processing it is often simply the consumer's concurrency setting. But it caps throughput at pool size divided by handler time.

Why never two: if each of the ten handlers holds one connection and asks for a second, such as a second `DbContext` inside a transaction, all of them wait for each other until `Timeout`. In a separate test with `Timeout=15`, 30 handlers and a limit of 10, nothing finished in the first 15 seconds, and 13 to 26 of the 30 handlers failed with the pool error. With one connection for both, all 30 succeeded within a second (6 runs each). So use one connection for both. If you cannot, keep the limit below the pool size: with a limit of 9 or 5, all 30 succeeded.

## Raising `Max Pool Size` works until PostgreSQL is full

Add up the pools of all instances, plus migrations, admin tools and other clients. When that reaches PostgreSQL's `max_connections` (100 by default, a few reserved for superusers; managed services set their own), new connections are refused. And an idle-in-transaction connection keeps any locks it has taken and holds back vacuum.

## `Timeout` also covers opening connections

The first version of these tests did not warm the pool, and even handlers that held nothing failed. In a debug run, ten connections opened at once from cold all failed after about 3.3 seconds with *"The operation has timed out"*; with thirty, after a warmer start, the first opens took 1.3 seconds. That is this Docker-on-Windows environment, not a typical connection setup time.

Npgsql's `Timeout` applies whether the wait is for a free pooled connection or for opening a new one. So if opening connections is slow where you run, for example over TLS to a remote database, a short `Timeout` can fail requests at a cold start (a deploy, a scale-out) that the pool could serve once warm. Measure your own connection setup time before choosing a short timeout.

## Checklist

- [ ]  No handler holds a connection or a transaction across an HTTP call, a queue publish or any other slow I/O.
- [ ]  Consumer concurrency per instance is at or below its pool size, if handlers must hold connections.
- [ ]  Pool size times instances, plus other clients, stays below PostgreSQL's `max_connections`.
- [ ]  You know whether your retry policy retries pool-exhausted errors (they are flagged transient), and it backs off.
- [ ]  `Timeout` leaves room for opening connections at startup.

Related:

- [Which Npgsql errors are transient](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html)
- [Lost updates in parallel message handlers](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-lost-updates-concurrent-handlers-postgresql.html)
- [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html): workers that hold a connection for as long as each job runs
- [Npgsql through PgBouncer transaction pooling](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html): leaked SETs, two lock holders and prepared statements
- [What the pool does after a PostgreSQL restart](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-connection-pool-after-postgresql-restart.html)

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html). Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
