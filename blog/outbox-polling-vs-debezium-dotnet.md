# Outbox relay in .NET: polling vs Debezium, and when each is worth it

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html
- Summary: A polling relay in your .NET service or Debezium reading the PostgreSQL WAL: latency, commit order, WAL retention, snapshots, failover slots and what each costs a .NET team to run, with a checklist.

Duong Quang Hung · 16 December 2026 · PostgreSQL, Debezium 3.x docs, Confluent.Kafka · Code: [OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs)

Every outbox has the same second half: something must read the rows your transactions wrote and publish them to the broker. In .NET you have two real options. A **polling relay** is a background service in your app that queries the outbox table. **Debezium** is a Kafka Connect connector that reads PostgreSQL's write-ahead log and turns outbox inserts into Kafka messages. Both are correct when done right. They fail in different places, and they cost different teams different amounts of work. This is the comparison I wish I had had, written from running the polling side in [reliable-orders](https://github.com/HungGithubUser/reliable-orders) and from the Debezium documentation (version 3.x) for the other side.

## The short answer

|  | Polling relay in your service | Debezium (PostgreSQL connector + Outbox Event Router) |
|---|---|---|
| Runs where | Inside your .NET service, a `BackgroundService` | Kafka Connect cluster (or Debezium Server), Java |
| Latency | Until the relay picks a row up: half the poll interval on average; under 1 ms with LISTEN/NOTIFY ([measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html)) | Low: changes are streamed from the WAL as they commit |
| Commit-order gap | Avoid it yourself: read *unpublished* rows, never "id > last seen" ([why](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html)) | None: the WAL is read in commit order |
| Writes per event | Insert, mark published, delete later | Insert (and optionally delete) |
| New failure mode | A slow relay builds a backlog in the table | A stopped connector makes the replication slot retain WAL until the disk fills |
| Who can debug it | Any .NET developer on the team | Someone who knows Kafka Connect, replication slots and SMTs |

If your team already runs Kafka Connect, Debezium is usually the better relay. If it does not, a polling relay with the right query and LISTEN/NOTIFY gives you most of the benefit for a fraction of the operational surface. The rest of this article is the detail behind that.

## What Debezium actually does for an outbox

The PostgreSQL connector uses logical decoding, normally with the `pgoutput` plugin that ships with PostgreSQL 10 and later. The connector's default `plugin.name` is `decoderbufs`; on managed PostgreSQL the docs (for example for Amazon RDS) tell you to set it to `pgoutput` explicitly. The connector holds a **replication slot**: PostgreSQL keeps every WAL segment the slot has not confirmed yet.

On top of the raw change stream sits the **Outbox Event Router**, a single message transform. By default it expects an outbox table with the columns `id`, `aggregatetype`, `aggregateid`, `type` and `payload`, and it:

- routes each row to a topic named after its aggregate type: `outbox.event.${routedByValue}`, so an `aggregatetype` of `order` lands in `outbox.event.order`;
- uses `aggregateid` as the Kafka message key, so all events of one order go to one partition and stay in order;
- puts the row's `id` in a message header named `id`, which your consumers can use for deduplication;
- filters out `DELETE` operations on the outbox table, so deleting the rows does not produce messages.

That last point allows a pattern a polling relay cannot use: insert the outbox row and delete it again in the same transaction, or soon after. The WAL still carries the insert, Debezium still publishes it, and the table stays empty. With polling, a row must live until the relay has seen it.

## Where each one fails

### The polling relay

- **Skipped rows.** A relay that remembers the highest id it published loses rows that commit out of id order. This is the most common outbox bug I find, and it never throws. The fix is to select unpublished rows (`where published_at is null ... for update skip locked`), which reliable-orders does, with a test that commits two transactions out of order on a real PostgreSQL.
- **Latency or load.** Poll every 200 ms and the median message waits about 100 ms; poll every 10 ms and you run a query 100 times a second on an empty table. LISTEN/NOTIFY fixes this, at the price of serializing commits that fire the trigger; I measured that cost [here](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html).
- **Throughput.** A relay that awaits each Kafka publish waits out librdkafka's 5 ms `linger.ms` per message: 170 messages a second until I set `LingerMs = 0`, then about 4,000 ([measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)). Debezium produces in batches by design.
- **Table bloat.** Marking rows published is an update, and cleanup is a delete: dead tuples that autovacuum must keep up with. A partial index on unpublished rows keeps the relay's query fast regardless.

### Debezium

- **WAL retention.** The docs are explicit: replication slots retain all WAL entries Debezium needs, even during Debezium outages. A connector that is stopped over a weekend keeps PostgreSQL from recycling WAL, and the database's disk is what fills, not Kafka's. Alert on slot lag (`pg_replication_slots`), and on PostgreSQL 13 and later consider `max_slot_wal_keep_size`, which invalidates the slot instead of filling the disk, after which you must recover the missed events yourself.
- **A quiet outbox in a busy database.** If the outbox sees little traffic while other tables see a lot, the slot's confirmed position can lag and WAL piles up. Debezium's heartbeat settings exist for this; check them if your outbox is low-volume.
- **The initial snapshot.** The default `snapshot.mode` is `initial`: on first start the connector reads the existing rows of captured tables. For an outbox that can mean republishing old events. `no_data` skips the snapshot; the docs say to use it only when everything you need is still in the WAL.
- **Failover.** Logical replication slots historically lived only on the primary, so a failover lost the slot and its position. PostgreSQL 17 added failover slots; Debezium supports them with `slot.failover=true`, plus `synchronized_standby_slots` on the primary. On older versions, plan what happens after a failover before you need to.
- **Duplicates still happen.** Kafka Connect records its position periodically, so after a crash some events are read again. Your consumers must be idempotent either way; Debezium just gives you the `id` header to deduplicate on.

## What it costs a .NET team

The technical comparison is close. The deciding factor is usually operational. Debezium means a Kafka Connect cluster (or Debezium Server, which runs it standalone), its configuration and offset storage, connector upgrades, and JVM tuning, plus someone on call who understands replication slots. Debezium's embedded engine is a Java library, so a .NET service cannot host it in-process the way a Java service can.

A polling relay is about 150 lines of C# ([OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs)) in your own repository, deployed with the service, visible in your traces and logs, and testable with Testcontainers like the rest of your code. When it breaks, the person who gets paged can read it.

## How to choose

- **Choose Debezium** if you already run Kafka Connect, if several services need the same change stream, if you need very low latency at high write concurrency, or if your outbox write rate is high enough that update-and-delete churn matters.
- **Choose a polling relay** if you are a .NET team without Kafka Connect, your write rate is moderate (most services), and you want the relay to be code your team owns. Use the unpublished-rows query, LISTEN/NOTIFY for latency, a dedicated producer with `LingerMs = 0` or pipelining, and alerts on the oldest unpublished row.
- **Either way**, make consumers idempotent, keep one aggregate's events in order with the message key, and test what happens when the broker or the relay is down for an hour.

Switching later is not a rewrite: both read the same outbox table. If you start with polling and outgrow it, Debezium can take over the table, as long as the columns match what the Outbox Event Router expects (or you configure its field names).

## Checklist

- [ ]  Your relay reads unpublished rows or the WAL, never "id > last seen".
- [ ]  With Debezium: an alert on replication slot lag, and a decision on `max_slot_wal_keep_size`.
- [ ]  With Debezium: `snapshot.mode` chosen on purpose, and a plan for failover on your PostgreSQL version.
- [ ]  With polling: you measured relay throughput and latency, and it drains your worst plausible backlog in minutes.
- [ ]  Consumers deduplicate, on the outbox id or a per-aggregate version.
- [ ]  Someone on the team can debug the relay you chose at 3 a.m.

The polling relay used throughout this article, with the table design and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Running one polling relay at a time with a PostgreSQL advisory lock, and the two ways that goes wrong: [leader election with an advisory lock, tested](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
