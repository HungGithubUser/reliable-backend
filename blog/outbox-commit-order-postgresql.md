# The outbox relay that silently skips messages: sequence ids and commit order in PostgreSQL

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested on PostgreSQL 17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html
- Summary: A relay that reads "id > last seen id" loses rows that commit late, with no error. Read unpublished rows instead, or use a pg_snapshot_xmin watermark.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested on PostgreSQL 17 · Code: [CommitOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CommitOrderTests.cs)

This outbox relay looks correct, passes every test you are likely to write for it, and loses messages in production:

```sql
-- remember the highest id published so far, then ask for anything newer
select id, type, payload from outbox where id > @lastPublishedId order by id limit 100;
```

**A row whose transaction commits late is skipped for good.** Its id is lower than the highest id already published, so the relay never asks for it. Nothing throws. The lost row is still in the table, and nothing points at it.

The fix for most outboxes is to [ask for unpublished rows, not newer rows](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html#unpublished). If you need a position instead of a mark, use [a watermark on the transaction id](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html#watermark), or [read the write-ahead log](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html#wal).

The same bug shows up in projections that read an events table by its global position, in change feeds built on an `updated_at` or a `bigserial` column, and in sync jobs that keep a "last seen id".

## Why it loses rows: ids are handed out before the commit

A sequence (`bigserial`, `identity`) hands out a number when the row is **inserted**. The row becomes visible to other sessions when its transaction **commits**. Those two orders are not the same:

1. Transaction A inserts an outbox row and gets id 1. It still has work to do, so it has not committed.
2. Transaction B inserts a row, gets id 2, and commits.
3. The relay asks for `id > 0`. It sees only id 2, publishes it, and remembers 2.
4. A commits. Id 1 is now visible, but the relay only ever asks for `id > 2`.

Id 1 is never published. The first test in [CommitOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CommitOrderTests.cs) does exactly this with two real connections to PostgreSQL 17, and the relay publishes `[2]`.

In production the window is the time between a transaction's insert and its commit: usually milliseconds, longer under load, during a slow external call inside the transaction, or when a lock wait stalls the commit. Lower traffic makes it rarer, not impossible, which is why it so often turns up only after go-live.

`created_at` does not help either. In PostgreSQL, `now()` is the start time of the transaction, so a long transaction writes an *older* timestamp than rows that committed before it.

Two workarounds do not close the hole either (by reasoning, not tested). Reading only rows older than a few seconds fails as soon as one transaction stays open longer than that. Waiting until a missing id appears can wait forever, because [a rolled-back transaction does not give its number back](https://www.postgresql.org/docs/17/functions-sequence.html).

## Fix 1: ask for unpublished rows, not newer rows

The relay in reliable-orders does not keep a watermark at all. It marks each row when it is published and asks for rows that are not marked:

```sql
select id, stream_id, type, payload from outbox
where published_at is null
order by seq
limit 100
for update skip locked;
```

The order of the steps around it matters too:

```sql
-- one transaction per batch
begin;
-- 42 is an example: use a number that nothing else in this database locks
select pg_try_advisory_xact_lock(42);   -- false: another relay is publishing, so roll back and stop here
-- run the select above, publish in order, stop at the first failure,
-- wait for the broker, and mark only the rows it confirmed
update outbox set published_at = now() where id = any(@publishedIds);
commit;                                 -- a crash before this publishes the batch again
```

A row that commits late is simply picked up by the next poll (test `Asking_for_unpublished_rows_instead_of_newer_rows_loses_nothing`). This is the simplest fix, and the one I would choose for an outbox, because you need a published marker for cleanup and monitoring anyway. A partial index keeps the query cheap however large the table grows: `create index outbox_unpublished_seq on outbox (seq) where published_at is null`. On a large table in use, write `create index concurrently`. Without it, every transaction that writes to the outbox [waits until the index is built](https://www.postgresql.org/docs/17/sql-createindex.html#SQL-CREATEINDEX-CONCURRENTLY). It cannot run inside a transaction, and a build that fails leaves an invalid index: drop that one before you try again.

**Changing an existing "last id" relay?** A new `published_at` column [is null in every old row](https://www.postgresql.org/docs/17/sql-altertable.html). Two ways to deal with that (by reasoning, not tested):

- **Let the relay publish the whole table again.** That brings back the skipped rows, but only do it if every consumer is idempotent and can handle old events arriving late.
- **Stop the old relay, and compare the table with what the consumers received.** Before the new relay starts, set `published_at` on the rows that arrived, and on no others. The new relay then sends the rest, also the skipped rows, so the consumers must be able to handle old events arriving late. If you cannot compare, mark the rows up to the old relay's last id: the skipped ones then stay lost.

Run one relay at a time. `skip locked` stops two relays publishing the same row twice, but they can still publish one order's events out of order ([one relay with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html)). The lock needs a time limit for a machine that vanishes, or no relay publishes for about two hours with Linux defaults: [how to set it per transaction](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html#alternatives).

### Rows that commit late are published late

So the outbox is not read in strict `seq` order (`seq` is an identity column, handed out at insert). For messages about *different* orders that does not matter. For messages about the *same* order it would, and in reliable-orders it cannot happen:

- **Between transactions:** two transactions appending to the same order collide on the unique `(stream_id, version)` constraint. A test checks that the second one waits until the first commits and then fails, so events of one order always commit in sequence. The outbox rows do too: each transaction inserts its event first, so it takes its `seq` numbers only after it got past that constraint.
- **Within one transaction:** rows keep the order of their inserts.

If your write model has no such constraint, two writers to the same entity can commit in either order, and no relay can fix that afterwards. For an entity that already has a row, [update that row first and insert the message after it](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#write), in one transaction: the second writer then waits before it takes its `seq`.

## Fix 2: a watermark that is safe

Sometimes a watermark is what you want: a reader that cannot write to the table, a projection over an events table, many independent consumers each with their own position. Then the watermark may only pass a row when no earlier row can still appear.

PostgreSQL 13 and later expose what you need. Store the id of the inserting transaction on each row, and read only rows from transactions older than every transaction still running:

```sql
-- id is the sequence here (seq in the Fix 1 table)
-- stop the old reader first; rows that are already there get 0
alter table outbox add column tx xid8 not null default '0',
  alter column tx set default pg_current_xact_id();
create index on outbox (tx, id);   -- on a large live table: create index concurrently

select tx, id, type, payload from outbox
where (tx, id) > (@lastTx, @lastId)
  and tx < pg_snapshot_xmin(pg_current_snapshot())
order by tx, id
limit 100;
```

`pg_snapshot_xmin` is the oldest transaction that is still running. Every transaction below it has finished, and transaction ids only go up, so no new row can ever appear below it. The watermark becomes the pair `(tx, id)` of the last row you published. Save it only after the broker confirmed that row.

Rows that were in the table before you added `tx` all get 0, which is lower than any real transaction id. Start with the watermark `(0, last id)`, where the last id is the last row your old reader published. Starting at `(0, 0)` publishes all old rows again. With `(0, last id)`, rows below that id that the old reader skipped stay lost, also one that committed just after you stopped it. So compare the old rows with what the consumers received, and publish the missing ones yourself. Do not add the column with `pg_current_xact_id()` as its only default: old rows then get the id of the `alter table`, and a transaction that was already open has a lower one. In my test the reader skipped its row in 10 of 10 runs. With the statement above, it read that row once in 10 of 10.

### The filter alone still loses rows

Both halves matter. Two tests use a nasty interleaving: an *older* transaction takes the *higher* id and commits while a younger one, holding the lower id, is still open. With the xmin filter but a watermark on the id alone, the reader publishes id 2, remembers 2, and loses id 1 again. Ordered and remembered by `(tx, id)`, it publishes both.

(Comparing `xid8` to a parameter takes a typed one in .NET: `NpgsqlDbType.Xid8` with a `ulong`. The test casts with `tx::text::numeric` instead, which cannot use an index on `(tx, id)` to find the starting point.)

### The order is by transaction id, not by commit

A transaction gets its id at its first write. If it then waits for another writer of the same entity, its later change is published first. To keep one entity in order, every writer takes an advisory lock on it as the first statement of its transaction: `select pg_advisory_xact_lock(7, @entityId)`. The 7 is any number that nothing else in this database uses for such locks. The id must be an `int`; for a `uuid`, use `hashtext(@entityId::text)`.

**`select ... for update` as the first statement is not enough.** A session can get its transaction id while it still waits for that row. With 24 writers on 10 entities, 16 to 17% of the events were read out of order. With 4 writers it was 16 to 23 of about 12,000 events. With the advisory lock there were none (5 runs each, on GitHub's machines). No event was skipped in any of them.

### One long write transaction stalls every reader

The price is latency: one long-running write transaction anywhere on the PostgreSQL server, in any of its databases, holds every reader back until it ends. Alert on transaction age (`pg_stat_activity.xact_start`) if you go this way; a transaction that wrote something and was forgotten in a psql session will stall your pipeline.

Transaction ids also belong to one cluster. After a dump and restore, or a move to a new cluster, reset `tx` and the watermark: the new cluster counts from its own ids, and rows below an old watermark are skipped silently.

## Fix 3: read the write-ahead log

Change data capture (Debezium, or PostgreSQL logical replication directly) reads changes from the write-ahead log in commit order, so it has no visibility gap at all. It also brings a connector to run, a replication slot that retains WAL while the connector is down, and more moving parts to monitor.

It is worth it when you already run Kafka Connect or need very low latency. For most .NET services, polling with Fix 1 is enough (the full comparison: [polling vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html)).

## Checklist

- [ ]  No reader asks for "id > last seen" or "timestamp > last seen" on rows written by concurrent transactions.
- [ ]  The outbox relay selects unpublished rows, or its watermark is `(xid8, id)` with a `pg_snapshot_xmin` filter.
- [ ]  Writes to one entity are serialized: for Fix 1, a unique version or a row lock is enough if the outbox row is inserted after it; Fix 2 needs an advisory lock on the entity as the first statement.
- [ ]  There is an alert on long-running transactions, and on the oldest unpublished outbox row.
- [ ]  There is a test with two open transactions that commit out of id order. Single-connection tests cannot find this bug.

The relay itself, with the table design and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: the relay query in Fix 1 was `order by created_at, id`, which can swap events written in one transaction; it is now `order by seq`, an identity column. And a long transaction stalls the Fix 2 watermark from any database on the server, not only this one.

Correction, 25 December 2026: for Fix 2, this article said that `select ... for update` before any write keeps one entity in order. With several writers it does not. Use an advisory lock.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
