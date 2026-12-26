# Outbox relay in .NET: polling vs Debezium, and when each is worth it

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html
- Summary: Already running Kafka Connect? Debezium is usually the better relay. If not, polling is far less work to run. Latency, WAL retention and failover.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · PostgreSQL 17, Debezium 3.8, Confluent.Kafka · Code: [OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs)

Something must read the outbox rows your transactions wrote and publish them to the broker. In .NET there are two usual options (a third, [reading the WAL from your own service](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html#npgsql), is further down):

- A **polling relay** is a background service in your app that queries the outbox table.
- **Debezium** is a change data capture platform. Its PostgreSQL connector, usually run in Kafka Connect, reads the write-ahead log (WAL) and turns outbox inserts into Kafka messages.

**If your team already runs Kafka Connect, Debezium is usually the better relay.** If it does not, a polling relay with the right query gives you most of the benefit for a fraction of the operational work, and LISTEN/NOTIFY adds low latency below about 1,000 commits a second. Both are correct when done right, but they fail in different places.

The polling side comes from running it in [reliable-orders](https://github.com/HungGithubUser/reliable-orders). The Debezium side comes from its documentation (version 3.8). I ran the parts that are easy to get wrong with Debezium 3.8.0 and PostgreSQL 17: the format of the payload, [heartbeats](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html#where-debezium-fails), and [the switch from polling](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html#switching-from-polling-to-debezium-later) (publication settings, slot name and [the order of events](https://github.com/HungGithubUser/reliable-orders/blob/d58b5041afd5084922ff8eb40f26d3e96652de2f/lab/SwitchTests.cs)). I did not measure Debezium's latency or throughput.

## The short answer

|  | Polling relay in your service | Debezium (PostgreSQL connector + Outbox Event Router) |
|---|---|---|
| Runs where | Inside your .NET service, a `BackgroundService` | Kafka Connect cluster (or Debezium Server), Java |
| Latency | Until the relay picks a row up: half the poll interval on average; a median of about 1 ms with LISTEN/NOTIFY ([measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html)) | Low: changes are streamed from the WAL as they commit (from the docs, not measured here) |
| Commit-order gap | Avoid it yourself: read *unpublished* rows, never "id > last seen" ([why](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html)) | None: the WAL is read in commit order |
| Writes per event | Insert, mark published, delete later | Insert (and optionally delete) |
| New failure mode | A slow relay builds a backlog in the table | A stopped connector makes the replication slot retain WAL until the disk fills |
| Who can debug it | Any .NET developer on the team | Someone who knows Kafka Connect, replication slots and SMTs |

## How to choose

- **Choose Debezium** if you already run Kafka Connect, if several services need the same change stream, if you need very low latency at high write concurrency, or if your outbox write rate is high enough that update-and-delete churn matters.
- **Choose a polling relay** if you are a .NET team without Kafka Connect, your write rate is moderate (most services), and you want the relay to be code your team owns. Use the unpublished-rows query, LISTEN/NOTIFY for latency, a dedicated producer with `LingerMs = 0`, and alerts on the oldest unpublished row. Pipelining is faster, but [it can reorder one order's events after an outage](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html), so use it only if your consumers check a per-order version.
- **Either way**, make consumers idempotent, keep one aggregate's events in order with the message key, and test what happens when the broker or the relay is down for an hour.

### What it costs a .NET team

The deciding factor is usually operational, not technical.

Debezium means a Kafka Connect cluster (or Debezium Server, which runs it standalone), its configuration and offset storage, connector upgrades and JVM tuning, plus someone on call who understands replication slots. Its embedded engine is a Java library, so a .NET service cannot host it in-process the way a Java service can.

**You can read the WAL without Java.** Npgsql has [a logical replication client](https://www.npgsql.org/doc/replication.html) that streams inserts from a publication and a replication slot into your C# code. The rest is your work:

- Set `wal_level = logical` and create the publication and the slot. Rows from before the slot are not sent.
- Publish to Kafka, and confirm the position (`SetReplicationStatus`) only after Kafka has the message. The sample in the docs confirms each message at once; copied as it is, it can lose events.
- Reconnect after an error, and expect duplicates: what you did not confirm is sent again. [Only one receiver can read a slot at a time](https://www.postgresql.org/docs/current/logicaldecoding-explanation.html).
- Change the code that reads the columns when the outbox table changes.

The slot keeps WAL while your service is down, just as with Debezium. Consider this only if polling with LISTEN/NOTIFY is not enough and you do not want to run Debezium (from the docs, not tested).

A polling relay is about 150 lines of C# without comments ([OutboxRelay.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxRelay.cs)) in your own repository, deployed with the service, visible in your traces and logs, and testable with Testcontainers like the rest of your code. When it breaks, the person who gets paged can read it.

## Where a polling relay fails

- **Skipped rows.** A relay that remembers the highest id it published loses rows that commit out of id order. This bug is easy to miss, because it never throws. The fix is to select unpublished rows (`where published_at is null ... for update skip locked`), as reliable-orders does. A [test of both approaches](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) commits two transactions out of order on a real PostgreSQL.
- **Two relays at once.** `skip locked` stops them publishing the same row twice, but they can publish one order's events out of order. Run one at a time. [Leader election with an advisory lock, tested](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html), shows how, and two ways it goes wrong.
- **Latency or load.** Poll every 200 ms and the median message waits about 100 ms; poll every 10 ms and you run a query 100 times a second on an empty table. LISTEN/NOTIFY fixes this, at the price of serializing commits that fire the trigger, which put a ceiling of about 1,000 commits a second on my machine ([cost measured here](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html)).
- **Throughput.** A relay that awaits each Kafka publish waits out librdkafka's 5 ms `linger.ms` per message: under 200 messages a second until I set `LingerMs = 0`, then 2,400 to 5,400, depending on the machine ([measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)). Debezium produces in batches by design.
- **Table bloat.** Marking rows published is an update, and cleanup is a delete: dead tuples that autovacuum must keep up with. A partial index on unpublished rows keeps the relay's query fast as long as vacuum can remove the dead rows; a transaction left open for hours prevents that.

## What Debezium does for an outbox

The PostgreSQL connector uses logical decoding, normally with the `pgoutput` plugin that ships with PostgreSQL 10 and later. The connector's default `plugin.name` is `decoderbufs`; on managed PostgreSQL the docs (for example for Amazon RDS) tell you to set it to `pgoutput` explicitly. The connector holds a **replication slot**: PostgreSQL keeps every WAL segment the slot has not confirmed yet.

The **Outbox Event Router**, a single message transform (SMT), then turns each inserted row into a message. By default it expects an outbox table with the columns `id`, `aggregatetype`, `aggregateid`, `type` and `payload`, and it:

- routes each row to a topic named after its aggregate type: `outbox.event.${routedByValue}`, so an `aggregatetype` of `order` lands in `outbox.event.order`;
- uses `aggregateid` as the Kafka message key, so all events of one order go to one partition and stay in order;
- puts the row's `id` in a message header named `id`, which your consumers can use for deduplication;
- filters out `DELETE` operations on the outbox table, so deleting the rows does not produce messages.

Look at one real message before you point a .NET consumer at the topic. A JSON payload, also from a `jsonb` column, [can arrive escaped](https://debezium.io/documentation/reference/stable/transformations/outbox-event-router.html#expanding-escaped-json-string-as-json), as a string and not as an object. With the default settings of the Debezium 3.8 image, it arrived as an escaped string inside a schema.

**If your consumers only need the JSON text, set `value.converter` to Kafka Connect's `StringConverter`.** In my test, every message then had the same JSON as the `jsonb` column, in 3 of 3 runs.

The router can also expand the payload: `table.expand.json.payload` set to `true`, with `JsonConverter` and `value.converter.schemas.enable` set to `false`. That gives real JSON too, but it derives a schema from each payload, and the result can differ from what you stored. In 3 of 3 runs:

- A field with `null` and a field with an empty array were gone. That is the default; `table.json.payload.null.behavior` and `table.json.payload.empty.array.behavior` [change it](https://debezium.io/documentation/reference/stable/transformations/outbox-event-router.html#outbox-event-router-configuration-options) (not tested).
- In an array of objects with different fields, each object got the missing fields as `null`.
- A payload with an array of mixed types, such as `[1, "x"]`, was not expanded and arrived as an escaped string.

### The outbox table can stay empty

Because deletes are filtered out, you can insert the outbox row and delete it again in the same transaction, or soon after. The WAL still carries the insert, and Debezium still publishes it: a row inserted and deleted in one transaction arrived in 9 of 9 runs. With polling, a row must live until the relay has seen it.

The WAL is then the only copy of the message. If you lose the slot before Debezium has read it, there is no row left to publish again.

## Where Debezium fails

- **A stopped connector fills the database's disk.** The docs say that replication slots retain all WAL entries Debezium needs, even during Debezium outages. While a connector is stopped, for example over a weekend, it is the database's disk that fills, not Kafka's. Alert on slot lag (`pg_replication_slots`). On PostgreSQL 13 and later, consider `max_slot_wal_keep_size`: it invalidates the slot instead of filling the disk. Debezium then needs a new slot, and events that the old one had not delivered can come only from rows still in the outbox table, for example with a new snapshot.
- **A quiet outbox in a busy database.** If the outbox sees little traffic while other tables see a lot, the slot's confirmed position can lag and WAL piles up. Debezium's heartbeats are off by default. **Set `heartbeat.interval.ms`, and also `heartbeat.action.query`**: an SQL statement that writes to a small heartbeat table in the same database as the outbox. Create that table yourself and [add it to the publication](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html#switching-from-polling-to-debezium-later). [The docs](https://debezium.io/documentation/reference/stable/connectors/postgresql.html#postgresql-wal-disk-space) ask for such writes when the traffic is in another database. If the publication contains only the outbox, you also need them when the busy table is in the same database. I wrote about 30 MB to such a table and waited 45 seconds. With the interval alone, the slot was still 30 MB behind. With the query, it had caught up. Both in 3 of 3 runs.
- **The initial snapshot can republish old events.** The default `snapshot.mode` is `initial`: on first start the connector reads the existing rows of captured tables. `no_data` skips the snapshot; the docs say to use it only when everything you need is still in the WAL.
- **A failover can lose the slot.** Logical replication slots historically lived only on the primary, so a failover lost the slot and its position. PostgreSQL 17 added failover slots. Debezium supports them with `slot.failover=true`, plus `synchronized_standby_slots` on the primary and `sync_replication_slots` with [the other settings PostgreSQL lists](https://www.postgresql.org/docs/current/logicaldecoding-explanation.html) on the standby. `slot.failover` does not change a slot that already exists: if you create it by hand, pass `failover => true` to `pg_create_logical_replication_slot`. On older versions, plan what happens after a failover before you need to.
- **Duplicates still happen.** Kafka Connect records its position periodically, so after a crash some events are read again. Debezium's PostgreSQL connector [can take part in Kafka Connect's exactly-once delivery](https://debezium.io/documentation/reference/stable/configuration/eos.html), which you must switch on in the workers (not tested here). It covers the write to Kafka, not what your consumer does with the message. So make consumers idempotent either way; Debezium gives you the `id` header to deduplicate on.

## Switching from polling to Debezium later

Both read the same outbox table. Debezium can take it over if the columns match what the Outbox Event Router expects (or you configure its field names), and if the topic, key, payload and headers match what your consumers read today. The consumer on [the outbox page](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#consumer) reads the headers `message-id` and `type`, which the router does not send by default. Add them with [`table.fields.additional.placement`](https://debezium.io/documentation/reference/stable/transformations/outbox-event-router.html) set to `id:header:message-id,type:header:type`, and set `key.converter` to Kafka Connect's `StringConverter`, so that the key stays plain text. I tested this with Debezium 3.8 and that consumer: it handled every message, in 3 of 3 runs. With only one of the two settings it handled none and kept trying the same messages. For the table on that page, also set `table.field.event.key` to `order_id`, `route.by.field` to `type` and `route.topic.replacement` to your topic.

Create the publication first, for the outbox table only (`create publication dbz_publication for table outbox`), then the replication slot. If you use a [heartbeat table](https://debezium.io/documentation/reference/stable/connectors/postgresql.html#postgresql-wal-disk-space), add it to the publication too.

If you let Debezium create the publication, set `publication.autocreate.mode` to `filtered` and list the outbox table with its schema in `table.include.list` (`public.outbox`). The default, `all_tables`, publishes every table, and PostgreSQL then [refuses updates and deletes](https://www.postgresql.org/docs/17/logical-replication-publication.html) on any table without a primary key or another replica identity. With Debezium 3.8 and PostgreSQL 17, updates and deletes on such a table failed with SQLSTATE 55000 in 3 of 3 runs.

If order matters, do not start Debezium while events from before the slot are still on their way: a newer event of the same order can overtake them. The same key can also go to another partition, because Kafka Connect uses the Java producer's partitioner, and [Confluent.Kafka uses a different one by default](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html). So switch in this order:

1. Create the slot with the plugin `pgoutput` and exactly the name in the connector's `slot.name` (default `debezium`). Set the connector's `plugin.name` to `pgoutput` too. With another name, Debezium makes its own slot when it starts. In our test (Debezium 3.8, PostgreSQL 17, five runs) it then never sent the 200 events committed after the relay stopped and before Debezium started, and it logged no error. With the right name it sent all 200. A wrong plugin is easier to notice: the connector stops with `replication slot "debezium" already exists`. After the start, check `pg_replication_slots`: your slot must be the active one, and there must be no second one.
2. Let the polling relay publish every row older than the slot: with `no_data`, Debezium starts at the slot and never sees those rows. That includes rows the relay has parked: send or settle them first. Then stop the relay in all instances.
3. Wait until every consumer group has handled everything in the topic. New events wait in the outbox table and in the WAL.
4. Start Debezium with `snapshot.mode` set to `no_data`. The default would send every row still in the table again. From now on nothing sets `published_at`, so change any cleanup job or alert that uses it. If you ever go back to the polling relay, first mark the rows that Debezium sent, or it sends them all again. Expect duplicates of what the relay published after the slot was created, and a router warning for each row it marked as published.

I tested this with 100 orders, Debezium 3.8 and a consumer that skips events it has already handled, ten runs per case. With these steps, every order stayed in order and nothing was lost. When Debezium started while the relay still had a backlog of 4,000 older rows, all 100 orders were handled out of order. When those rows were published but not yet handled, it was 27 to 49 orders.

## Checklist

- [ ]  Your relay reads unpublished rows or the WAL, never "id > last seen".
- [ ]  With Debezium: an alert on replication slot lag, and a decision on `max_slot_wal_keep_size`.
- [ ]  With Debezium: `snapshot.mode` chosen on purpose, and a plan for failover on your PostgreSQL version.
- [ ]  With Debezium: the publication contains only the tables you capture, plus the heartbeat table if you use one.
- [ ]  With polling: only one relay publishes at a time.
- [ ]  With polling: you measured relay throughput and latency, and it drains your worst plausible backlog in minutes.
- [ ]  Consumers deduplicate, on the outbox id or a per-aggregate version.
- [ ]  Someone on the team can debug the relay you chose at 3 a.m.

The polling relay used throughout this article, with the table design and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
