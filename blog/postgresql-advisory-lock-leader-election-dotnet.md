# Leader election with a PostgreSQL advisory lock in .NET: which connection holds it matters

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html
- Summary: Safe only for work on the connection that holds the lock. When it died, a leader writing through other connections kept writing beside the new one.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/AdvisoryLockLeaderTests.cs)

You want one active instance, for example of a polling [outbox relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), so that two relays don't duplicate and reorder messages. Every instance calls `pg_try_advisory_lock(key)`, the one that gets `true` leads, and the others retry. Is that safe?

**Only for database work that goes through the connection holding the lock.** Tested with Npgsql on PostgreSQL 17:

- **Lock on a pooled connection:** it was still held after the `using` block, by a session nobody was using.
- **Lock connection killed, leader writing through other connections:** two leaders wrote side by side for the rest of the test.
- **Lock connection killed, leader writing through it:** the old leader stopped, and wrote no row after the new one took over.

So: open one connection for the lock, keep it open while you lead, and do the leader's database work on it. A publish to a broker is not covered, so consumers must still tolerate duplicates.

The final version of the two tests ran three times with the same outcome each time. Row counts differ slightly between runs, and the figures below are from those runs.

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

Disposing the connection returns it to the pool but keeps the physical connection open. The session stays alive in the pool, and so does the lock. The instance that took it thinks it no longer holds anything, and every other instance keeps getting `false`.

Restarting the instance that took it releases the lock, and so does ending its session on the server with `pg_terminate_backend`. Otherwise the lock goes away only when:

- **the connection is reused.** Npgsql then resets it with `DISCARD ALL`, or an equivalent list of commands when prepared statements are in use. In PostgreSQL that includes `pg_advisory_unlock_all()`. According to Npgsql's [performance docs](https://www.npgsql.org/doc/performance.html), the reset is sent with the first statement after the connection is reopened, not when it is closed;
- **or the pool closes idle connections**, after `Connection Idle Lifetime`, 300 seconds by default, and only above `Minimum Pool Size`.

With `No Reset On Close=true` the reset never happens, so the lock survives reuse too, as the second column shows.

A session-level lock needs a connection that the leader opens for that purpose and keeps open for as long as it leads. Give that connection `Pooling=false`, so that disposing it ends the session and releases the lock (checked in a separate test).

**Pick a key that nothing else uses.** It is only a number, shared by everything that uses the same database. If a library or another job also locks `42`, one of the two never starts, and no error tells you why. The lock is also [local to one database](https://www.postgresql.org/docs/17/view-pg-locks.html), so all instances must connect to the same one (from the docs, not tested).

## When the leader's lock connection dies

Two relay instances, A and B:

- Each opens a dedicated connection and calls `pg_try_advisory_lock` on it every 200 ms.
- Once leader, an instance "publishes" every 50 ms by inserting a row.
- A becomes leader first.

Then the test kills A's lock connection with `pg_terminate_backend`. An idle-session killer such as `idle_session_timeout`, or a proxy's idle timeout, does the same to a connection that sits idle while it holds the lock. An observer session polls `pg_locks` every 10 ms for A's backend.

### A publishes through a separate pooled connection: two leaders

```
+0.00 s  test sends pg_terminate_backend for A's lock connection
+0.00 s  observer: A's session no longer holds the lock
+0.19 s  B became leader (its next poll)
rows written by A after the kill: 57; while B was leader: 53-54; rows by B: 51-54
```

The lock connection was idle, so its session ended at once and released the lock. B took it at its next 200 ms poll.

A never noticed. Nothing in its publishing loop touches the dead connection, so both instances published side by side for the remaining three seconds of the test.

This is the natural way to write a relay: take the lock once, set an `isLeader` flag, and do the work through the normal data source. Every check the code makes still says A is the leader.

### A publishes through the lock connection: one leader

```
+0.00 s  test sends pg_terminate_backend for A's lock connection
+0.19 s  observer: A's session no longer holds the lock
+0.19 s  B became leader
+0.20 s  A stopped: PostgresException: 57P01: terminating connection due to administrator command
rows written by A after the kill: 3-4; while B was leader: 0; rows by B: 57-58
```

A's work went through the session that held the lock, so nothing A wrote could land after the lock was gone. Its next insert failed, and A stopped.

The core of that variant, from the test, without its logging:

```csharp
await using var lockConn = await pool.OpenConnectionAsync();
while (!stop.IsCancellationRequested)
{
    await using var take = new NpgsqlCommand($"select pg_try_advisory_lock({key})", lockConn);
    if ((bool)(await take.ExecuteScalarAsync())!) break;
    await Task.Delay(200);
}
while (!stop.IsCancellationRequested)
{
    await using var insert = new NpgsqlCommand($"insert into {table} values (@i, @t)", lockConn);   // the lock connection
    insert.Parameters.AddWithValue("i", name); insert.Parameters.AddWithValue("t", clock.Elapsed.TotalSeconds);
    await insert.ExecuteNonQueryAsync();
    await Task.Delay(50);
}
```

The test's data source is a normal pool. In a relay, open `lockConn` with `Pooling=false`, as above. When that connection breaks, you are no longer the leader: dispose it, open a new one and start again at the first loop.

The 0.19 seconds is not how long the session lived after the kill: the clock starts before the test sends `pg_terminate_backend`, and in this variant it first had to open a connection for that. A wrote 3 to 4 more rows in that time, all before B took over. In a separate test, measured on the server, such a session was gone about 2 milliseconds after the signal, and at most 13 in 60 kills.

## When the connection dies silently, each side finds out at its own time

A killed session is the easy case, because PostgreSQL knows at once. If A's machine vanishes or the network splits, nobody is told.

- **PostgreSQL keeps A's session and the lock until it notices.** With its `tcp_keepalives_*` settings left at 0 (use the operating system default), that takes about 2 hours 11 minutes on Linux: 7,200 seconds idle, then 9 probes 75 seconds apart. If A is gone, nothing is published meanwhile. To bound that, set `tcp_keepalives_idle`, `tcp_keepalives_interval` and `tcp_keepalives_count` on the server, **and `tcp_user_timeout`**, in milliseconds, to the same total: idle time plus probes times interval. You need both. `tcp_user_timeout` alone does not help an idle connection. The keepalive settings alone do not help if A vanishes while a statement runs, because the server then waits for its answer to be acknowledged: in 5 of 5 runs the lock was still held 3 minutes after the cut, when I stopped watching. With `tcp_user_timeout` at 11 seconds as well, it was free after about 13 seconds.
- **A, if it is still running, does not notice that its idle lock connection is dead.** Npgsql's `Keepalive` and `Tcp Keepalive` are both off by default.

A must stop before the server gives the lock away, or there are two leaders. Npgsql's `Keepalive` gives up only after its own interval *plus* `Command Timeout`, 30 seconds by default and never less than 3. Keep that sum below the time the server needs: its idle time plus the number of probes times their interval. A failed keepalive only breaks the lock connection, so watch its `StateChange` event and stop publishing when it closes.

That sum is for an idle lock connection. While a statement runs on it, `Keepalive` does nothing, and Npgsql gives up only after [`Command Timeout` plus twice `Timeout`](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html#timeout): 33 seconds with `Command Timeout=3` and the default `Timeout`. If you publish in parallel with statements on that connection, lower `Timeout` too, and keep this second sum below the server's time as well.

I tested this with Npgsql 10.0.4 by dropping all packets while a statement ran, 3 runs for each setting. The server probed after 5 seconds idle, then 3 times, 2 seconds apart, with `tcp_user_timeout` at 11 seconds. It released the lock about 13 seconds after the cut. With the default `Timeout`, `StateChange` fired only after 32.5 seconds: 19 seconds in which a second leader could work beside the first. With `Timeout=3` it fired after about 9 seconds, before the server released the lock.

I checked this once on 23 December 2026, by cutting a client container off the network (PostgreSQL 17.12, Npgsql 10.0.2). The server probed after 5 seconds idle, then 3 times, 2 seconds apart:

- The server released the lock within 6 seconds of the cut.
- A client with `Keepalive=5` and the default `Command Timeout` saw its connection close after 31 seconds: about 25 seconds in which a second leader could work beside it. With `Command Timeout=3` it took 4 seconds.
- On a server with only `tcp_user_timeout` set, to 5 seconds, the lock was still held 89 seconds after the cut.

I repeated the first two on 25 December 2026 on GitHub's machines, with 30 cuts for each setting, at different moments. With `Command Timeout=3` the client closed its connection first every time, about 3 seconds before the server released the lock. With the default, the server released it first every time, about 24 seconds before the client noticed. With `tcp_user_timeout` set to 11 seconds too, the client with `Command Timeout=3` was still first in 30 of 30.

## What the lock fences, and what it doesn't

Working through the lock connection fences writes to *this database*, and only those. A real relay does two things per message: it publishes to Kafka or RabbitMQ, then marks the row as sent.

The publish does not go through the database connection. A deposed leader in the middle of a batch can still publish after B has taken over, until its next database call fails. An advisory lock narrows that window but cannot close it. What makes the outbox safe in the end is [consumers that tolerate duplicates](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), and also old messages that arrive late: a deposed leader can publish an older message after the new one has published newer ones.

### Failover and PgBouncer

Two more failures that my tests on this page do not cover:

- **A database failover** normally ends all of A's connections, not only the lock connection. A reconnects to the new primary, and unless the relay re-checks the lock, it carries on next to B there as well. If the old primary keeps running, A can keep its lock there while B takes the same lock on the new one: two leaders.
- **PgBouncer in transaction mode** hands a client a different server connection for every transaction. A session-level advisory lock is meaningless behind it.

### If the leader must write through other connections: a term number

Skip this part if all the leader's writes go through the lock connection. If they must use other connections, give them their own fence: a table row with a term number that each new leader raises. Every write reads that row `for share` in its own transaction, and stops if the term is no longer its own. In 30 takeovers in a separate test, no row by the old leader was committed after the new leader had raised the term. Without the fence there were 211 to 230 such rows per ten takeovers, and with a plain `select` of the term still 6 to 10.

In that test the old leader wrote one row at a time. If your leader writes in parallel, raise the term with a table lock. Do it on the lock connection, in one transaction, after you get the advisory lock and before your first write. On another connection, an instance that has just lost the lock could still raise the term and shut out the real leader.

```sql
-- once
create table fence (id int primary key, term bigint not null);
insert into fence values (1, 0);

-- first in the transaction of every write; stop if it is not your own term
select term from fence where id = 1 for share;

-- a new leader, on the lock connection
begin;
lock table fence in exclusive mode;   -- waits for running writes, and makes new ones wait
update fence set term = term + 1 where id = 1 returning term;
commit;
```

With the `update` alone, the new leader can wait for ever while the old one writes in parallel, because each new `for share` gets in ahead of it. With eight overlapping writers it still had not succeeded after 20 seconds, in 3 of 3 runs. With the table lock it took 0.2 seconds.

With eight parallel writers on each side, this whole recipe gave no late row in 30 takeovers. Without the check there were about 90 per takeover.

It has limits, also tested:

- **The lock covers the whole table**, so give each leader election its own fence table. With one shared table, a hanging writer of the other election blocked the takeover.
- **The new leader waits for writes that are already running.** When one of them hung, the `lock table` failed after 30 seconds, Npgsql's default command timeout, and nobody could write meanwhile. Set `transaction_timeout` for the writers (PostgreSQL 17 and later): with 3 seconds the takeover went through. Make it longer than your longest healthy write, because it closes the connection of any transaction that takes longer.
- **PostgreSQL 16 does not have that setting.** Set two others for the writers: `statement_timeout` against a hung statement, and `idle_in_transaction_session_timeout` against a client that freezes between two statements. You need both. With 2 seconds each, the takeover went through in both cases. Make them longer than your longest healthy statement and pause. They do not limit the whole transaction: a writer that kept sending short statements still blocked the takeover.
- **Set these limits on the writers' connections, not for the whole role or database.** A limit on the role or the database also applies to the lock connection. The takeover itself usually still worked, because the hung writer reaches its limit first. But when the new leader ran one statement of 5 seconds with a `transaction_timeout` of 3 seconds, the server closed its session, and it lost the lock. If the limits must be on the role, set them to 0 on the lock connection, in its connection string: `Options=-c transaction_timeout=0` on PostgreSQL 17, and `Options=-c statement_timeout=0 -c idle_in_transaction_session_timeout=0` on PostgreSQL 16 (both tested).
- **A setting on the role reaches only new connections.** The old leader's open connections stayed without a limit, and the takeover failed. So restart the instances after you set it.
- **None of these timeouts helps in one case:** a client that freezes while the server is sending it a large result. The takeover then failed on PostgreSQL 16 and 17.

If raising the term fails, do not write. The next step depends on the session:

- **The server closed it (25P04 or 25P03):** the advisory lock is gone too. Open a new connection and take the lock again before anything else.
- **It is still open:** roll back first, or the next try fails with 25P02. Then try again, or close the lock connection so that another instance can lead. Closing helps only with `Pooling=false`: another instance then got the lock at once, but with a pooled connection not in the 20 seconds that I waited (3 runs each).

While a writer still hangs, the next try has to wait for it too. End that writer's session with `pg_terminate_backend`: in the test the next try then worked at once.

## Alternatives

- **Transaction-level locks.** `pg_try_advisory_xact_lock` is released when the transaction ends, so it cannot leak through the pool. Taken at the start of each batch's transaction, it lets one relay at a time run a batch, with no long-lived leader. Four conditions apply:
  - Call it inside an explicit transaction. In autocommit mode the lock is released as soon as that single statement finishes.
  - Take it before selecting the pending rows, under READ COMMITTED. Under REPEATABLE READ the snapshot can predate the previous holder's commit, so the next relay may publish the same batch again.
  - The transaction stays open across the broker publish. If the session dies meanwhile, the lock is free before the publish is done.
  - If the machine [vanishes silently](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html#silent) during the publish, PostgreSQL keeps this lock too. You can set the limits for this transaction only, without rights on the server: `set_config('tcp_keepalives_idle', '10', true)`, the same for `tcp_keepalives_interval` (5) and `tcp_keepalives_count` (4), and `tcp_user_timeout` (30000) for a machine that vanished before it acknowledged the last answer. [Another relay then took over](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/VanishedRelayTests.cs) after about 31 seconds. Behind PgBouncer, these settings only watch the pooler, so set its own `tcp_keepidle`, `tcp_keepintvl`, `tcp_keepcnt` and `tcp_user_timeout` as well.
- **A library.** [DistributedLock.Postgres](https://github.com/madelson/DistributedLock/blob/master/docs/DistributedLock.Postgres.md) takes the same advisory locks and manages the connection for you. Watch the handle's [`HandleLostToken`](https://github.com/madelson/DistributedLock/blob/master/src/DistributedLock.Core/IDistributedSynchronizationHandle.cs), which reports a lost connection, and stop working when it is cancelled. If you give it a connection string, your writes go through other connections, so they still need the [fence](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html#fence) above (from its docs, not tested).
- **Row locks.** Claiming outbox rows with `FOR UPDATE SKIP LOCKED` lets several relays run at once without a leader (see [PostgreSQL as a job queue](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-job-queue-skip-locked-dotnet.html)). The price is that order is only roughly kept, which matters for an outbox; see [sequence ids and commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  A session-level advisory lock is taken on a dedicated connection with `Pooling=false` that stays open for as long as the instance leads.
- [ ]  The leader's database work goes through the lock connection, so losing the lock stops the writes. Writes on other connections check the leader's term in their own transaction.
- [ ]  After a reconnect or failover, the relay takes the lock again before it does anything else.
- [ ]  Consumers tolerate the duplicates a deposed leader can still publish.
- [ ]  Server-side `tcp_keepalives_*` settings bound how long a vanished leader keeps the lock, and the leader notices a dead lock connection sooner than the server does.
- [ ]  No PgBouncer in transaction mode between the relay and a session-level lock.

All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Behind PgBouncer? Measured: [in transaction pooling, two instances both got the same session advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: this article said A's busy session kept the lock for 0.19 seconds after `pg_terminate_backend` returned. The test's clock starts before the kill is sent, so that time includes opening a connection and sending it. The result (no row by A after B became leader) is unchanged. It also said that `tcp_user_timeout` alone bounds how long a vanished leader keeps the lock; on an idle connection it does not.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
