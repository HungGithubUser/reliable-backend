# A new Kafka consumer group in .NET skips messages by default: auto.offset.reset, tested

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html
- Summary: Confluent.Kafka defaults to latest, so a new group skipped all 10 existing messages and 10 written while it started. With Earliest it got all 30.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with Confluent.Kafka 2.16.0 on a real broker (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetResetTests.cs)

You deploy a new service that consumes an existing Kafka topic, or rename a consumer group id during a refactoring. It starts cleanly, processes new messages, and never sees the ones that were already there. Nothing fails.

**The cause is `auto.offset.reset`. In Confluent.Kafka (librdkafka) it [defaults to `largest`](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md), also called `latest`: the end of the partition.** In my test a new group skipped all ten messages that existed before it started, and ten more that were written while it was starting. With `AutoOffsetReset.Earliest` it got all of them.

So set `AutoOffsetReset = AutoOffsetReset.Earliest` for business events, and make the handler idempotent. For a group that already runs, [check its offsets first](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html#first): a partition without a committed offset is then read from the start, and old messages are handled again.

**Already set `Earliest`, and still no old messages?** Then the group probably has committed offsets, and the setting is ignored. Check with `kafka-consumer-groups --bootstrap-server $BROKER --describe --group my-group`. A number under `CURRENT-OFFSET` is where the group resumes. A `-`, or no row for the partition, [means nothing is committed](https://github.com/apache/kafka/blob/4.1.0/tools/src/main/java/org/apache/kafka/tools/consumer/group/ConsumerGroupCommand.java), and the setting decides (from the tool's source, not tested). To get skipped messages back, [reset the group's offsets](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html#reset).

I ran [one test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OffsetResetTests.cs) three times for each setting, with identical results. The Java consumer also defaults to `latest`.

## When auto.offset.reset applies

librdkafka applies it when there is no initial offset or the desired offset is out of range. In practice:

- **A new group**, or a group id that changed.
- **Expired offsets.** The broker deletes a group's offsets after the group has been empty for longer than its offset retention (`offsets.retention.minutes`, 7 days by default).
- **A consumer that is too far behind**, the nastiest case. Topic retention deletes messages that a running consumer had not read yet, and its position falls out of range. With `latest`, it jumps to the end and skips its whole remaining backlog.
- **A partition where the group has not handled a message yet.** Nothing was committed there. With `latest`, a message that arrives while the service is stopped for a deploy is skipped too (seen in one extra run, outside the test).

## The test: also messages written during startup are skipped

Ten messages exist before the new consumer starts. Ten more are written from inside the consumer's partitions-assigned handler: after the group has told the consumer it owns the partition, but before Confluent.Kafka assigns it and librdkafka looks up where to start. Once the consumer is running, ten more:

```
auto.offset.reset default (latest): before 0/10, while assigning 0/10, after 10/10
auto.offset.reset = Earliest:       before 10/10, while assigning 10/10, after 10/10
```

With the default, the group starts at the end of the partition as it is when the consumer first looks up its start offset, just after assignment. So everything written between starting the service and that lookup is skipped.

The test broker completed the join in under 0.1 s. Kafka brokers by default delay the first rebalance of a new group by `group.initial.rebalance.delay.ms` (3 seconds), so on a default broker that window is at least a few seconds.

## Which to choose

- **`earliest`** for consumers that must not miss anything: business events, order processing, anything that feeds a database. A new group first processes everything the topic still holds. On long-retention or compacted topics that can be a large replay, so handlers must be idempotent and able to cope with old events.
- **`latest`** only where old messages are worthless: live dashboards, cache invalidation, notifications that are pointless if late.
- **`error`** if a missing offset should be a decision instead of a silent default. `Consume` throws one `ConsumeException` (`Local_AutoOffsetReset`) and the partition stops fetching. If you only log it, the partition stays silent and stuck. `Seek` does not help here: it threw `Local_State` in a separate check on 2.16.0. `Assign` with an explicit offset worked with the default assignor, but it replaces the whole assignment, so pass all partitions the consumer owns. With CooperativeSticky it is refused (from the source).

Java examples may use `none` or `by_duration`. Those are [Java client values](https://github.com/apache/kafka/blob/4.1.0/clients/src/main/java/org/apache/kafka/clients/consumer/ConsumerConfig.java); [librdkafka 2.16.0 does not list them](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) (from the docs, not tested). Use `error` instead of `none`. To start from a point in time, set the group's offsets as shown below.

Whatever you choose, set it explicitly in the `ConsumerConfig`, next to `GroupId`, so the choice is visible in review.

### A new or renamed group: set its offsets before the first start

On a large topic it can be better to set a new group's offsets before its first start, with `kafka-consumer-groups --reset-offsets`. The same tool can copy the committed offsets of a renamed group. Stop the group's consumers first. Without `--execute` the tool only shows what it would do.

```bash
# stop the old consumers first
kafka-consumer-groups --bootstrap-server $BROKER --group old-group \
  --reset-offsets --to-current --all-topics --export --dry-run > offsets.csv
# look at offsets.csv, then:
kafka-consumer-groups --bootstrap-server $BROKER --group new-group \
  --reset-offsets --from-file offsets.csv --execute
```

To read skipped messages again, rewind the group to a time, with its consumers stopped. The time is UTC, also when your machine is in another time zone, unless you add an offset such as `+07:00`. Everything after that time comes again (tested on Kafka 3.7).

```bash
kafka-consumer-groups --bootstrap-server $BROKER --group my-group --topic my-topic \
  --reset-offsets --to-datetime 2026-12-23T08:00:00.000 --dry-run
```

This changes nothing yet. Compare the new offsets with `CURRENT-OFFSET` from `--describe`: where the new one is higher, the group moves forward and skips messages that were never handled. In my test that happened to a partition that was behind, and to one that had no message after that time. Leave such a partition out: `--topic my-topic:0,3` resets only partitions 0 and 3. Then run it again with `--execute` instead of `--dry-run`.

The tool refuses while a consumer is running, or was killed less than its session timeout ago (45 seconds by default). It then prints an error and changes nothing, but still ends with exit code 0. So a script must read the output.

### Adding partitions has the same gap

After [adding partitions](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html), the new partitions have no committed offset either. Consumers find them on their metadata refresh (`topic.metadata.refresh.interval.ms`, 5 minutes by default). With `latest`, up to that long of writes to the new partitions can be skipped, and some were also lost when the producers waited until the group owned them. Set `Earliest` before you add them.

## Checklist

- [ ]  Every consumer sets `AutoOffsetReset` explicitly.
- [ ]  Consumers of business events use `Earliest`, with idempotent handlers.
- [ ]  A group id change is treated as a migration: either commit the old group's offsets for the new group first, or accept reprocessing from the start.
- [ ]  The broker's offset retention is longer than any consumer can be stopped, and consumer lag stays well within topic retention.
- [ ]  Where you use `Latest`, it is fine to miss messages: a partition without a committed offset skips everything sent while the consumer is stopped.

Related: [when a Kafka consumer commits offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html) and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
