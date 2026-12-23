# Leader election with a PostgreSQL advisory lock in .NET: which connection holds it matters

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html
- Summary: Tested with Npgsql on PostgreSQL 17: an advisory lock taken on a pooled connection was still held after the using block until the connection was reused, and when the leader's lock connection was killed, a leader publishing through other connections kept writing next to the new leader for the rest of the test.

Duong Quang Hung · 17 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/AdvisoryLockLeaderTests.cs)

A polling [outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) often runs as a single active instance, so that concurrent relays don't duplicate and reorder messages. With PostgreSQL already there, the usual way to pick that instance is a session-level advisory lock:

- every instance calls `pg_try_advisory_lock(key)`;
- the one that gets `true` leads;
- the others retry.

It is a few lines of code. What it protects depends on which connection holds the lock and on where the leader does its work.

I tested this with Npgsql on PostgreSQL 17, in [one test class](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/AdvisoryLockLeaderTests.cs) with two tests:

- what happens to a lock taken on a pooled connection;
- what happens when the leader's lock connection is killed.

The final version of the tests ran three times with the same outcome each time. Row counts differ slightly between runs, and the figures below are from those runs.

## A lock taken inside a using block outlives it

A lock taken the usual Npgsql way:

```csharp
await using (var conn = await dataSource.OpenConnectionAsync())
{
    await using var cmd = new NpgsqlCommand("select pg_try_advisory_lock(42)", conn);
    var leader = (bool)(await cmd.ExecuteScalarAsync())!;
}   // conn goes back to the pool here
```

Checked from a separate session through `pg_locks`. The test also checks that the second open gets the same physical connection (the same backend pid):

```
                                        default    No Reset On Close=true
lock held after the using block:        True       True
2 s later:                              True       True
after the pooled connection was reused: False      True
```

Disposing the connection returns it to the pool but keeps the physical connection open. The session stays alive in the pool, and so does the lock.

Npgsql does reset pooled connections. The reset is `DISCARD ALL`, or an equivalent list of commands when prepared statements are in use, and in PostgreSQL that includes `pg_advisory_unlock_all()`. But according to Npgsql's [performance docs](https://www.npgsql.org/doc/performance.html), the reset is buffered and sent with the first statement after the connection is reopened, not when it is closed.

Until someone borrows the connection again, the lock is held by an idle pooled session that belongs to no one. The instance that took it thinks it no longer holds anything, and every other instance keeps getting `false`. The lock goes away only when the connection is reused, or when the pool closes idle connections (after `Connection Idle Lifetime`, 300 seconds by default).

With `No Reset On Close=true` the reset never happens, so the lock survives reuse too, as the second column shows.

A session-level lock needs a connection that the leader opens for that purpose and keeps open for as long as it leads.

## When the leader's lock connection dies

Two relay instances, A and B:

- Each opens a dedicated connection and calls `pg_try_advisory_lock` on it every 200 ms.
- Once leader, an instance "publishes" every 50 ms by inserting a row.
- A becomes leader first.

Later the test kills A's lock connection with `pg_terminate_backend`. That is what an idle-session killer such as `idle_session_timeout` or a proxy's idle timeout does to a connection that sits idle while it holds the lock. An observer session polls `pg_locks` every 10 ms for A's backend.

What happens next depends on where A does its work.

### A publishes through a separate pooled connection: two leaders

```
+0.00 s  test sends pg_terminate_backend for A's lock connection
+0.00 s  observer: A's session no longer holds the lock
+0.19 s  B became leader (its next poll)
rows written by A after the kill: 57; while B was leader: 53-54; rows by B: 51-54
```

The lock connection was idle, so its session ended at once and released the lock. B took it at its next 200 ms poll.

A never noticed. Nothing in its publishing loop touches the dead connection, so it kept going on pooled connections. For the remaining three seconds of the test, both instances published side by side.

This is the natural way to write a relay: take the lock once, set an `isLeader` flag, and do the work through the normal data source. Every check the code makes still says A is the leader.

### A publishes through the lock connection: one leader

```
+0.00 s  test sends pg_terminate_backend for A's lock connection
+0.19 s  observer: A's session no longer holds the lock
+0.19 s  B became leader
+0.20 s  A stopped: PostgresException: 57P01: terminating connection due to administrator command
rows written by A after the kill: 3-4; while B was leader: 0; rows by B: 57-58
```

Because A's work went through the session that held the lock, nothing A wrote could land after the lock was gone. Its next insert failed, and A stopped.

The 0.19 seconds is not how long the session lived after the kill. The test reads its clock before it sends `pg_terminate_backend`, and in this variant the pool had no idle connection, so the command first had to open one. The 0.19 seconds include that. A wrote 3 to 4 more rows in that time, all before B took over.

I did not measure how long the session lived after the signal. In an earlier version of the test, B's takeover in this variant took 0.39 seconds.

## What the lock fences, and what it doesn't

The second variant fences writes to *this database*, and only those. A real relay does two things per message: it publishes to Kafka or RabbitMQ, then marks the row as sent.

The publish does not go through the database connection. A deposed leader in the middle of a batch can still publish after B has taken over, until its next database call fails. An advisory lock narrows that window but cannot close it. What makes the outbox safe in the end is [consumers that tolerate duplicates](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

Some failures are not covered by this test:

- **A database failover** kills all of A's connections, not only the lock connection. A reconnects to the new primary, and unless the relay re-checks the lock, it carries on next to B there as well.
- **PgBouncer in transaction mode** hands a client a different server connection for every transaction. A session-level advisory lock is meaningless behind it.
- **A vanished machine.** If A's machine disappears without closing its socket, the server keeps A's session and the lock until it notices. With PostgreSQL's `tcp_keepalives_*` settings left at 0 (use the operating system default), that takes about 2 hours 11 minutes on Linux: 7,200 seconds idle, then 9 probes 75 seconds apart. Meanwhile nothing is published.
  - Set `tcp_keepalives_idle`, `tcp_keepalives_interval` and `tcp_keepalives_count` on the server, or `tcp_user_timeout`, to bound that.
  - Npgsql's client-side `Keepalive` and `Tcp Keepalive` solve the opposite problem: a live leader noticing that its own idle lock connection is dead. Make the leader's detection faster than the server's, or a network split leaves a window with two leaders.

## Alternatives

- **Transaction-level locks.** `pg_try_advisory_xact_lock` is released when the transaction ends, so it cannot leak through the pool. Taken at the start of each batch's transaction, it lets one relay at a time run a batch, with no long-lived leader. Three conditions apply:
  - Call it inside an explicit transaction. In autocommit mode the lock is released as soon as that single statement finishes.
  - Take it before selecting the pending rows, under READ COMMITTED. Under REPEATABLE READ the snapshot can predate the previous holder's commit, so the next relay may publish the same batch again.
  - The transaction stays open across the broker publish.
- **Row locks.** Claiming outbox rows with `FOR UPDATE SKIP LOCKED` lets several relays run at once without a leader (see [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html)). The price is that order is only roughly kept, which matters for an outbox; see [sequence ids and commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  A session-level advisory lock is taken on a dedicated connection that stays open for as long as the instance leads, never on a pooled connection that gets disposed.
- [ ]  The leader's database work goes through the lock connection, so losing the lock stops the writes.
- [ ]  After a reconnect or failover, the relay takes the lock again before it does anything else.
- [ ]  Consumers tolerate the duplicates a deposed leader can still publish.
- [ ]  Server-side keepalive or `tcp_user_timeout` bounds how long a vanished leader keeps the lock.
- [ ]  No PgBouncer in transaction mode between the relay and a session-level lock.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Behind PgBouncer? Measured: [in transaction pooling, two instances both got the same session advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said A's busy session kept the lock for 0.19 seconds after `pg_terminate_backend` returned. The test's clock starts before the kill is sent, so that time includes opening a connection and sending it. The result (no row by A after B became leader) is unchanged.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
