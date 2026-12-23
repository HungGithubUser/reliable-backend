# A new Kafka consumer group in .NET skips messages by default: auto.offset.reset, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html
- Summary: Tested with Confluent.Kafka 2.16: with the default auto.offset.reset (latest), a new consumer group skipped all 10 existing messages, and even 10 written after it was told it owns the partition but before it looked up where to start. With earliest it got all 30.

Duong Quang Hung · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetResetTests.cs)

You deploy a new service that consumes an existing Kafka topic, or rename a consumer group id during a refactoring. It starts cleanly, processes new messages, and never sees the ones that were already there. Nothing fails. The setting is `auto.offset.reset`, and in Confluent.Kafka (librdkafka) it [defaults to `largest`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), the end of the partition. I measured what that means for a new group with Confluent.Kafka 2.16 on a real broker, in [one test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetResetTests.cs) run for both settings, three times each, with identical results. The Java consumer defaults to `latest` as well, so none of this is specific to .NET.

## What auto.offset.reset decides

librdkafka applies it when there is no initial offset or the desired offset is out of range. In practice: a brand-new group, a group id that changed, offsets the broker deleted after the group had been empty for longer than its offset retention (`offsets.retention.minutes`, 7 days by default), and, the nastiest case, a running consumer whose position falls out of range because topic retention deleted the messages it had not read yet. With `latest`, that lagging consumer jumps to the end and skips its whole remaining backlog. A group that resumes from valid committed offsets is not affected.

## The test

Ten messages exist before the new consumer starts. Ten more are written from inside the consumer's partitions-assigned handler: after the group has told the consumer it owns the partition, but before Confluent.Kafka assigns it and librdkafka looks up where to start. Once the consumer is running, ten more:

```
auto.offset.reset default (latest): before 0/10, while assigning 0/10, after 10/10
auto.offset.reset = Earliest:       before 10/10, while assigning 10/10, after 10/10
```

With the default, the new group skipped all ten existing messages, which is what `latest` means, and also the ten written after it already owned the partition. The starting point is the end of the partition when the consumer first looks up its start offset, just after assignment, not when the service started or subscribed. Everything written between starting the service and that lookup is skipped. The test broker completed the join in under 0.1 s; Kafka brokers by default delay the first rebalance of a new group by `group.initial.rebalance.delay.ms` (3 seconds), so on a default broker that window is at least a few seconds. Only messages produced after the lookup arrived.

## Which to choose

- **`earliest`** for consumers that must not miss anything: business events, order processing, anything that feeds a database. It can only recover what is still retained, and a new group then processes the whole retained topic first, which on long-retention or compacted topics can be a large replay. Handlers must be idempotent and able to cope with old events; for a new group, setting its offsets deliberately before the first start (`kafka-consumer-groups --reset-offsets`) can be the better choice.
- **`latest`** only where old messages are worthless: live dashboards, cache invalidation, notifications that are pointless if late.
- **`error`** if a missing offset should be a decision instead of a silent default: `Consume` throws a `ConsumeException`, the partition stops fetching, and the application must `Seek` or assign an explicit offset. Without that handling you get a stuck partition and an exception loop.

Whatever you choose, make it explicit in configuration, so the choice is visible in review. It also matters after [adding partitions](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html): new partitions have no committed offset either, and consumers find them on their metadata refresh (`topic.metadata.refresh.interval.ms`, 5 minutes by default), so with `latest` up to that long of writes to the new partitions can be skipped.

## Checklist

- [ ]  Every consumer sets `AutoOffsetReset` explicitly.
- [ ]  Consumers of business events use `Earliest`, with idempotent handlers.
- [ ]  A group id change is treated as a migration: either commit the old group's offsets for the new group first, or accept reprocessing from the start.
- [ ]  The broker's offset retention is longer than any consumer can be stopped, and consumer lag stays well within topic retention.

Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
