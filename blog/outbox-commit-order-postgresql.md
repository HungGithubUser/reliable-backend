# The outbox relay that silently skips messages: sequence ids and commit order in PostgreSQL

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested on PostgreSQL 17
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html
- Summary: A relay or projection that reads "id > last seen id" loses rows that commit late, with no error. Why sequence order is not commit order in PostgreSQL, and three fixes (unpublished rows, an xid8 and pg_snapshot_xmin watermark, the WAL), each proven with tests on PostgreSQL 17.

Duong Quang Hung · 16 December 2026 · Tested on PostgreSQL 17 · Code: [CommitOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CommitOrderTests.cs)

Here is an outbox relay that looks correct, passes every test you are likely to write for it, and loses messages in production:

```sql
-- remember the highest id published so far, then ask for anything newer
select id, type, payload from outbox where id > @lastPublishedId order by id limit 100;
```

The same pattern shows up in projections that read an events table by its global position, in change feeds built on an `updated_at` or a `bigserial` column, and in sync jobs that keep a "last seen id". It never throws. The lost row is still in the table, and nothing points at it.

## Why it loses rows

A sequence (`bigserial`, `identity`) hands out a number when the row is **inserted**. The row becomes visible to other sessions when its transaction **commits**. Those two orders are not the same:

1. Transaction A inserts an outbox row and gets id 1. It still has work to do, so it has not committed.
2. Transaction B inserts a row, gets id 2, and commits.
3. The relay asks for `id > 0`. It sees only id 2, publishes it, and remembers 2.
4. A commits. Id 1 is now visible, but the relay only ever asks for `id > 2`.

Id 1 is never published. The first test in [CommitOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CommitOrderTests.cs) does exactly this with two real connections to PostgreSQL 17, and the relay publishes `[2]`. In production the window is the time between a transaction's insert and its commit: usually milliseconds, longer under load, during a slow external call inside the transaction, or when a lock wait stalls the commit. Lower traffic makes it rarer, not impossible, which is why it so often turns up only after go-live.

`created_at` does not help either. In PostgreSQL, `now()` is the start time of the transaction, so a long transaction writes an *older* timestamp than rows that committed before it.

## Fix 1: ask for unpublished rows, not newer rows

The relay in reliable-orders does not keep a watermark at all. It marks each row when it is published and asks for rows that are not marked:

```sql
select id, stream_id, type, payload from outbox
where published_at is null
order by seq
limit 100
for update skip locked;
```

A row that commits late is simply picked up by the next poll (test `Asking_for_unpublished_rows_instead_of_newer_rows_loses_nothing`). This is the simplest fix, and the one I would choose for an outbox: you need a published marker for cleanup and monitoring anyway, and a partial index on unpublished rows keeps the query cheap however large the table grows.

It does give up one thing: rows that commit late are published late, so the outbox is not read in strict `seq` order (`seq` is an identity column, handed out at insert). For messages about *different* orders that does not matter. For messages about the *same* order it would, so a test checks that it cannot happen: two transactions appending to the same order collide on the unique `(stream_id, version)` constraint, the second one waits until the first commits and then fails. Events of one order therefore always commit in sequence, and the outbox rows written in the same transactions do too: each transaction inserts its event first, so it takes its `seq` numbers only after it got past that constraint. Rows written in one transaction keep the order of their inserts. If your write model has no such constraint, two writers to the same entity can commit in either order, and no relay can fix that afterwards.

## Fix 2: a watermark that is safe

Sometimes a watermark is what you want: a reader that cannot write to the table, a projection over an events table, many independent consumers each with their own position. Then the watermark must only pass rows that can no longer be joined by a late commit. PostgreSQL 13 and later expose what you need. Store the id of the inserting transaction on each row, and read only rows from transactions older than every transaction still running:

```sql
alter table outbox add column tx xid8 not null default pg_current_xact_id();

select tx, id, type, payload from outbox
where (tx, id) > (@lastTx, @lastId)
  and tx < pg_snapshot_xmin(pg_current_snapshot())
order by tx, id
limit 100;
```

`pg_snapshot_xmin` is the oldest transaction that is still running. Every transaction below it has finished, and transaction ids only go up, so no new row can ever appear below it. The watermark becomes the pair `(tx, id)` of the last row read.

Both halves matter. Two tests use a nasty interleaving: an *older* transaction takes the *higher* id and commits while a younger one, holding the lower id, is still open. With the xmin filter but a watermark on the id alone, the reader publishes id 2, remembers 2, and loses id 1 again. Ordered and remembered by `(tx, id)`, it publishes both. (Comparing `xid8` to a parameter is awkward from .NET; the test casts it with `tx::text::numeric`.)

The price is latency: one long-running write transaction anywhere on the PostgreSQL server, in any of its databases, holds every reader back until it ends. Alert on transaction age (`pg_stat_activity.xact_start`) if you go this way; a forgotten open transaction in a psql session will stall your pipeline.

## Fix 3: read the write-ahead log

Change data capture (Debezium, or PostgreSQL logical replication directly) reads changes from the write-ahead log in commit order, so it has no visibility gap at all. It also brings a connector to run, a replication slot that retains WAL while the connector is down, and more moving parts to monitor. It is worth it when you already run Kafka Connect or need very low latency; for most .NET services, polling with Fix 1 is enough (the full comparison: [polling vs Debezium](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html)).

## Checklist

- [ ]  No reader asks for "id > last seen" or "timestamp > last seen" on rows written by concurrent transactions.
- [ ]  The outbox relay selects unpublished rows, or its watermark is `(xid8, id)` with a `pg_snapshot_xmin` filter.
- [ ]  Writes to one entity are serialized (a unique version, or a row lock), so its messages commit in order.
- [ ]  There is an alert on long-running transactions, and on the oldest unpublished outbox row.
- [ ]  There is a test with two open transactions that commit out of id order. Single-connection tests cannot find this bug.

The relay itself, with the table design and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Part of the [EF Core and PostgreSQL reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-postgresql-reliability-guide.html).

Correction, 23 December 2026: the relay query in Fix 1 was `order by created_at, id`, which can swap events written in one transaction; it is now `order by seq`, an identity column. And a long transaction stalls the Fix 2 watermark from any database on the server, not only this one.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
