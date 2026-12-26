# Outbox relay latency in .NET: polling vs PostgreSQL LISTEN/NOTIFY, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with Npgsql 10 on PostgreSQL 17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html
- Summary: LISTEN/NOTIFY cut the median wait from about 110 ms (200 ms polling) to about 1 ms, but capped commits at about 1,000 a second on my SSD.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 · Code: [OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs), [RelayLatencyTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayLatencyTests.cs)

A polling outbox relay adds, on average, half its polling interval to every message: a row committed just after a poll waits for the next one. Poll faster and you query an empty table all day; poll slower and every event is late. With PostgreSQL's `LISTEN`/`NOTIFY`, the database tells the relay that something was committed. Is it worth it?

**It cuts the median wait from about 110 ms to about 1 ms, but it puts a ceiling on your commits.** PostgreSQL commits transactions that sent a notification one at a time, and each one waits for its own disk flush. On my SSD that ceiling was about 1,000 commits a second, for the whole server. Without the trigger, 32 concurrent writers reached 4,600 to 8,900.

So use it if your peak stays well below that ceiling, and [keep polling if it does not](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html#choose). I measured both sides with the relay in reliable-orders.

## The result: a median of about 1 ms instead of about 110 ms

Time from commit until the relay hands the row to the publisher, 50 rows per run committed at random moments, three runs each (PostgreSQL 17 with its default durable settings, in Docker on a 16-core Windows machine with WSL 2):

| Relay waits by | Median | p95 |
|---|---|---|
| Polling every 200 ms | 106–110 ms | 193–198 ms |
| LISTEN/NOTIFY | 1.1–1.3 ms | 1.5–1.9 ms |

The publisher in this test is an in-memory stub, so these figures are the wait before the relay picks a row up. The Kafka produce (`acks=all`) comes on top, the same in both modes.

## The cost: NOTIFY serializes commits

This is the part that is easy to miss. In PostgreSQL 17's `async.c`, `PreCommit_Notify` takes an exclusive lock and holds it until after the commit, so that notifications enter the queue in commit order. The lock is on "database 0", shared by the whole server, so **commits of transactions that sent a notification happen one at a time**. With an outbox trigger, that is every business transaction.

I ran 8,000 single-row insert transactions on a table with and without the trigger, alternating which runs first, four runs each. The table and the flush counts below are from a separate check that also read `pg_stat_wal`. The benchmark in the repo does three runs and prints commits a second.

| Concurrent writers | Without trigger | With NOTIFY trigger |
|---|---|---|
| 1 | 660–770 commits/s | 570–690 commits/s |
| 8 | 2,100–3,200 commits/s | 910–1,300 commits/s |
| 32 | 4,600–8,900 commits/s | 560–1,200 commits/s |

One writer pays little. Eight writers lost half to two thirds of their throughput, and 32 writers were 4 to 9 times slower.

### Why: every commit needs its own disk flush

Normally one flush of the write-ahead log commits many waiting transactions together. At 32 writers without the trigger, PostgreSQL needed 230 to 890 flushes for the 8,000 commits. With the trigger it needed 7,300 to 8,400, about one for each commit, because the lock is held during the flush.

So the ceiling depends on your disk, and more writers do not raise it. My flushes took 0.6 to 1.6 ms on average. In an earlier run, while other work kept the disk busy, a flush took 6 ms and 32 writers with the trigger reached only 160 commits a second. To find your own ceiling, run `pg_test_fsync` on the database's disk: it is at most one second divided by the time of one `fdatasync`. With synchronous replication it is lower: each commit also waits for the standby while it holds the lock (from the source, not tested).

**Upgrading to PostgreSQL 19 does not remove this ceiling**, although you may read that it does. [The change in 19](https://github.com/postgres/postgres/commit/282b1cde9dedf456ecf02eb27caf086023a7bb71) stops waking sessions that do not listen on the channel, which helps when many sessions listen on different channels. Outbox relays all listen on the same one, and the [source of 19](https://github.com/postgres/postgres/blob/REL_19_STABLE/src/backend/commands/async.c) still takes the same lock at commit. (From the source; I measured only 17.)

## Which one to use

- **Your peak of transactions that write to the outbox is well below the ceiling:** LISTEN/NOTIFY. A wait of about 1 ms, no busy polling, a fallback for safety. It is the default in reliable-orders.
- **Your peak is near the ceiling, or you do not know it**: poll (`Outbox:ListenForNotifications=false`), and then drop the trigger. Turning off the option alone is not enough: the trigger is what costs. In reliable-orders, also remove it from `Schema.cs`, which creates it again at every start. A 50 ms poll on a partial index of unpublished rows is cheap, and it should give a median of about 25 ms, half the interval, as in the 200 ms row.
- **You need both, and can change the writers**: drop the trigger, and let each app instance send one `NOTIFY` for many commits, in its own transaction after they have committed. Only that transaction takes the lock. If the app crashes first, the notification is lost and the fallback poll finds the row. [DBOS describes this](https://dbos.dev/blog/postgres-listen-notify-scalability) for its own streams; I have not tested it.
- **You need both, and cannot change the writers**: read the write-ahead log with logical replication or Debezium. That costs no extra lock on the write path and is low-latency, at the price of a connector and a replication slot to operate. The trade-offs in detail: [polling vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html).

Whichever you choose, the relay must still ask for unpublished rows, not for rows newer than the last one it saw. A notification tells the relay *when* to look, not *what* is there. Why that matters: [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## The trigger

The notification comes from a statement-level trigger on the outbox table, so no application code has to remember to send it:

```sql
create or replace function outbox_notify() returns trigger language plpgsql as $$
begin
    perform pg_notify('outbox', '');
    return null;
end $$;

create or replace trigger outbox_notify
    after insert on outbox for each statement execute function outbox_notify();
```

Three properties make this safe:

- **`NOTIFY` is transactional.** The notification is delivered when the inserting transaction commits, and never if it rolls back, so the relay is not woken for rows it cannot see yet. A test inserts a row, rolls back, and checks that a listening connection hears nothing and nothing is published.
- **Identical notifications within one transaction are collapsed** into one.
- **The payload is empty on purpose.** The notification only says "look". The relay still reads the table, so nothing depends on notifications being complete.

## The listening relay

The relay keeps one dedicated connection that has run `LISTEN outbox`, and when a poll finds nothing, it waits on that connection instead of sleeping. The core of the loop:

```csharp
if (_options.ListenForNotifications) await ListenAsync(ct);   // catches its own errors; before the first poll
while (!ct.IsCancellationRequested)
{
    try
    {
        var published = await PublishBatchAsync(BatchSize, ct);
        backoff = TimeSpan.FromMilliseconds(200);
        if (published > 0) continue;             // drain the backlog first
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        log.LogWarning(ex, "Outbox relay failed, retrying in {Delay}", backoff);
        await Task.Delay(backoff, ct);           // Kafka is down: notifications must not cut this short
        backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, 10_000));
        continue;
    }
    // Waits on _listener for a notification, or 5 s for the fallback poll.
    // If the listening connection is broken, it logs that and runs LISTEN again on a new one.
    await WaitForWorkAsync(idleWait, ct);
}
```

What makes it robust:

- **Listen before the first poll.** Then a commit can never fall between "the table was empty" and "now I am listening". Notifications that arrive while a batch is being published are queued on the connection, and the next `WaitAsync` returns at once.
- **Keep the fallback poll.** If the listening connection drops, notifications sent while it was down are gone. The relay reconnects and, in the meantime, still polls every 5 seconds, so a lost notification makes a message late, never lost.
- **Connect the listener straight to PostgreSQL.** Through PgBouncer in transaction mode, [`LISTEN` heard nothing in my test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html), without an error.
- **Never leave a transaction open on that connection.** PostgreSQL then cannot clean up its notification queue, and when the queue is full, [transactions that call `NOTIFY` fail at commit](https://www.postgresql.org/docs/17/sql-notify.html). With the trigger, those are your business transactions. The queue is large, 8 GB by default, and `select pg_notification_queue_usage()` shows how full it is (from the docs, not tested).
- **Back off without listening.** When Kafka is down, the relay sleeps with exponential backoff and ignores notifications. Otherwise every committed order would wake it into another failing publish.

The test `A_listening_relay_publishes_a_new_row_long_before_its_next_poll` sets the fallback poll to 10 seconds and checks that every row is published within one.

### Set `Keepalive` shorter than the fallback poll

A firewall can cut an idle connection without closing it. I tested that with a proxy that goes silent: `WaitAsync` with a 5 s timeout kept returning `false` for the 50 s I watched, with no error. Every message then waits for the fallback poll, and nothing is logged.

Npgsql's `Keepalive=30` did not help, because each 5 s wait ends before a keepalive is due. With `Keepalive=2` on the listening connection, `WaitAsync` threw after 4 s, and a relay that catches this can reconnect.

The relay's own queries can hang too. When PostgreSQL stops answering, a command with Npgsql 10's default settings [fails after 60 seconds, not 30](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html).

## Checklist

- [ ]  You measured your relay's commit-to-publish latency.
- [ ]  If you use LISTEN/NOTIFY, the relay listens before its first poll and keeps a fallback poll.
- [ ]  The listening connection's `Keepalive` is shorter than the fallback poll.
- [ ]  The notification payload carries nothing the relay depends on; the table is the source of truth.
- [ ]  You measured commit throughput with the trigger at your real write concurrency.
- [ ]  The relay ignores notifications while it is backing off from a broker outage.

The full relay, with batching, ordering and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Correction, 23 December 2026: the table was headed "commit-to-publish latency". The publisher in the test is an in-memory stub, so the figures are the wait until the relay picks a row up, without the Kafka produce. The description said "108 ms median"; the measured range was 99–114 ms, and 106–110 ms in the rerun with durable settings.

Second correction, 23 December 2026: the first version of both tables was measured on a PostgreSQL started by Testcontainers for .NET, which turns off `fsync`, `full_page_writes` and `synchronous_commit` by default. Commits did not wait for the disk, so the cost of NOTIFY looked much smaller: 16,800–18,500 commits/s with the trigger at 32 writers, and no clear cost at 8. I measured everything again with the three settings on, and replaced both tables and the advice. If you benchmark commits with Testcontainers, check `show fsync` first.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
