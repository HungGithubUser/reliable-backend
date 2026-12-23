# Outbox relay latency in .NET: polling vs PostgreSQL LISTEN/NOTIFY, measured

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with Npgsql 10 on PostgreSQL 17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html
- Summary: A polling outbox relay adds half its interval to every message. Measured in .NET with Npgsql and PostgreSQL 17: a committed row waits 99–114 ms (median) for a 200 ms polling relay, under 1 ms with LISTEN/NOTIFY, and the cost: NOTIFY serializes commits, halving throughput at 32 concurrent writers.

Duong Quang Hung · 16 December 2026 · Tested with Npgsql 10 on PostgreSQL 17 · Code: [OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs), [RelayLatencyTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayLatencyTests.cs)

A polling outbox relay adds, on average, half its polling interval to every message: a row committed just after a poll waits for the next one. Poll faster and you query an empty table all day; poll slower and every event is late. PostgreSQL has a built-in way out, `LISTEN`/`NOTIFY`: the database tells the relay that something was committed. I added it to the reliable-orders relay and measured both sides of the trade: how much latency it removes, and what it costs the transactions that write to the outbox.

## The result

Time from commit until the relay hands the row to the publisher, 50 rows per run committed at random moments, three runs each (PostgreSQL 17 in Docker on a 16-core Windows machine with WSL 2):

| Relay waits by | Median | p95 |
|---|---|---|
| Polling every 200 ms | 99–114 ms | 192–201 ms |
| LISTEN/NOTIFY | 0.6–0.7 ms | 1.0–1.3 ms |

The publisher in this test is an in-memory stub, so these figures are the wait before the relay picks a row up. The Kafka produce (`acks=all`) comes on top, the same in both modes.

The polling numbers are what the arithmetic predicts: a median of about half the interval, a worst case of about the whole interval. With notifications, the relay starts its query within a millisecond of the commit. (In the first run, one row in each mode took 2.95 s, the same delay with and without notifications, so it was the machine and not the relay; the other two runs had no such outlier.)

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

Three properties of `NOTIFY` make this safe. It is **transactional**: the notification is delivered when the inserting transaction commits, and never if it rolls back, so the relay is not woken for rows it cannot see yet (a test inserts a row, rolls back, and checks nothing is published). Identical notifications within one transaction are **collapsed** into one. And the payload is empty on purpose: the notification only says "look", the relay still reads the table, so nothing depends on notifications being complete.

## The listening relay

The relay keeps one dedicated connection that has run `LISTEN outbox`, and when a poll finds nothing, it waits on that connection instead of sleeping:

```csharp
if (_options.ListenForNotifications) await ListenAsync(ct);   // before the first poll
while (!ct.IsCancellationRequested)
{
    var published = await PublishBatchAsync(BatchSize, ct);
    if (published > 0) continue;                 // drain the backlog first
    await _listener.WaitAsync(idleWait, ct);     // a notification, or the fallback poll after 5 s
}
```

Three details make it robust:

- **Listen before the first poll.** Then a commit can never fall between "the table was empty" and "now I am listening". Notifications that arrive while a batch is being published are queued on the connection, and the next `WaitAsync` returns at once.
- **Keep the fallback poll.** If the listening connection drops, notifications sent while it was down are gone. The relay reconnects and, in the meantime, still polls every 5 seconds, so a lost notification makes a message late, never lost.
- **Back off without listening.** When Kafka is down, the relay sleeps with exponential backoff and ignores notifications. Otherwise every committed order would wake it into another failing publish.

The test `A_listening_relay_publishes_a_new_row_long_before_its_next_poll` sets the fallback poll to 10 seconds and checks that every row is published within one.

## The cost: NOTIFY serializes commits

This is the part that is easy to miss. In PostgreSQL 17's `async.c`, `PreCommit_Notify` takes an exclusive lock and holds it until after the commit, so that notifications enter the queue in commit order. The lock is on "database 0", shared by the whole server, so **commits of transactions that sent a notification happen one at a time**. With an outbox trigger, that is every business transaction.

I measured it with 8,000 single-row insert transactions, on a table with and without the trigger, alternating which runs first:

| Concurrent writers | Without trigger | With NOTIFY trigger |
|---|---|---|
| 1 | 2,900–4,500 commits/s | 3,800–4,600 commits/s |
| 8 | 11,300–25,000 commits/s | 14,300–16,700 commits/s |
| 32 | 36,000–43,000 commits/s | 16,800–18,500 commits/s |

One writer sees no consistent difference. Eight writers were too noisy on my machine to call either way. At 32 concurrent writers, the trigger cut commit throughput by more than half, and a serialized step does not get faster with more cores. Real transactions do more work than a single-row insert, so the serialized part is a smaller share of their time, but the ceiling is still there.

## Which one to use

- **Moderate write concurrency**, which is most services (at 1 and 8 writers I could not measure a clear cost): LISTEN/NOTIFY. Sub-millisecond relay latency, no busy polling, a fallback for safety. It is the default in reliable-orders.
- **Many concurrent writers close to your database's limit**: drop the trigger and poll (`Outbox:ListenForNotifications=false`). A 50 ms poll on a partial index of unpublished rows is cheap, and by the same arithmetic as the 200 ms row it should give a median of about 25 ms.
- **You need both**: read the write-ahead log with logical replication or Debezium. That costs no extra lock on the write path and is low-latency, at the price of a connector and a replication slot to operate. The trade-offs in detail: [polling vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html).

Whichever you choose, the relay must still ask for unpublished rows, not for rows newer than the last one it saw. A notification tells the relay *when* to look, not *what* is there. Why that matters: [The outbox relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).

## Checklist

- [ ]  You know your relay's commit-to-publish latency, and it is not just "half the polling interval" by accident.
- [ ]  If you use LISTEN/NOTIFY, the relay listens before its first poll and keeps a fallback poll.
- [ ]  The notification payload carries nothing the relay depends on; the table is the source of truth.
- [ ]  You measured commit throughput with the trigger at your real write concurrency.
- [ ]  The relay ignores notifications while it is backing off from a broker outage.

The full relay, with batching, ordering and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Note: through PgBouncer in transaction mode, [LISTEN heard nothing in my test](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-pgbouncer-transaction-mode-advisory-lock-set-prepared-statements.html); connect listeners directly.

Correction, 23 December 2026: the table was headed "commit-to-publish latency". The publisher in the test is an in-memory stub, so the figures are the wait until the relay picks a row up, without the Kafka produce. The description said "108 ms median"; the measured range is 99–114 ms.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
