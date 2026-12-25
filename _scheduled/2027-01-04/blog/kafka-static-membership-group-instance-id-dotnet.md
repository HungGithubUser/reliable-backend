# Kafka static membership in .NET (group.instance.id), measured: a rolling restart without a rebalance, and the 45–48 s catch

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2027-01-04
- Tested: Measured with KafkaStaticMembership.Tests
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html
- Summary: With group.instance.id set, a consumer back after 2 s caused no rebalance. The catch: one that stays away holds its partitions for 45 to 48 s by default.

Duong Quang Hung · 4 January 2027 · Measured with [KafkaStaticMembership.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaStaticMembership.Tests)

Restart one consumer of a Kafka consumer group and the whole group rebalances: the consumer leaves, the others are told to give up their partitions, and everything is handed out again. Static membership is the setting meant to stop that: you give each consumer a fixed `group.instance.id` (`GroupInstanceId` in Confluent.Kafka). What is it worth during a rolling restart, and what does it cost?

**It helped most when a consumer was killed and restarted. Without it the whole group stopped for 40 to 42 seconds; with it the other consumers never paused.** The cost: a consumer that does not come back holds its partitions for 45 to 48 seconds, even after a clean `Close`. Both times are with the default 45-second session timeout. The static restarts were tested with a 10-second one.

In detail, with three consumers on six partitions and each consumer down for two seconds:

- **Clean restart, no static membership:** the other two consumers had their partitions revoked and reassigned on every restart, once or twice. The pause that caused was too short to measure. The restarting consumer's partitions went unread for 1.5 to 3.0 seconds.
- **Killed and restarted, no static membership:** the whole group stopped reading, for 4 to 7 seconds with a 10-second session timeout and for 40 to 42 seconds with the default one.
- **Static membership, clean or killed:** the other two consumers got no rebalance event at all and never paused. The restarting consumer's partitions went unread for the 2.1 to 2.3 seconds it was away.
- **[The cost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html#catch):** a static member that does not come back keeps its partitions until its session times out. With the default `session.timeout.ms` they went unread for 45 to 48 seconds, and calling `Close` did not shorten that.

Tested with Confluent.Kafka 2.16.0, .NET 10, Kafka from `confluentinc/cp-kafka:7.7.1`, the default assignor and the classic group protocol. Unless a separate test is named, the numbers are from [KafkaStaticMembership.Tests](https://github.com/HungGithubUser/reliable-orders/tree/main/tests/KafkaStaticMembership.Tests).

## The configuration

```
var config = new ConsumerConfig
{
    BootstrapServers = bootstrapServers,
    GroupId = "orders",
    // Unique per running instance, the same after a restart.
    GroupInstanceId = instanceId,
    // Longer than a restart takes; also how long a dead consumer's partitions wait.
    SessionTimeoutMs = 45_000,
};
```

With this, a consumer can "leave and rejoin a group within the configured `session.timeout.ms` without prompting a group rebalance" ([librdkafka configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md)).

**Where `instanceId` comes from decides whether this works.** It needs a name that survives a restart, such as the pod name of a Kubernetes StatefulSet or a host name on fixed machines. A value that changes on every start, such as a GUID or the pod name of a Deployment, makes every restart a new member. I did not test that case, but the librdkafka introduction lists "a new group member joining the group" among the things that still trigger a rebalance, and the old id stays in the group until its session times out. In the [broker source](https://github.com/apache/kafka/blob/3.7.1/core/src/main/scala/kafka/coordinator/group/GroupCoordinator.scala) the new rebalance waits for that old id. With the default assignor that means the whole group stops until the timeout, even after a clean `Close`, which is worse than no static membership.

**Raising the timeout has two limits.** Above 5 minutes you must raise `MaxPollIntervalMs` too, because librdkafka [requires it to be at least the session timeout](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_conf.c#L4493-L4496), and the broker allows at most 30 minutes by default ([`group.max.session.timeout.ms`](https://kafka.apache.org/37/configuration/broker-configs/#brokerconfigs_group.max.session.timeout.ms)). Neither was tested here.

## The test

Testcontainers starts a broker. A topic has six partitions, and a producer writes to every partition in turn, with a one-millisecond pause between messages, for the whole test. Three consumers share one group, two partitions each. In the static rolling restarts a second group of the same kind runs beside it and is never restarted, to show which gaps come from the machine. The longest gaps on the other consumers' partitions were at most 9 ms above the untouched group's in the same period. Each consumer records the calls to its `SetPartitionsAssignedHandler` and `SetPartitionsRevokedHandler`, and the time of every message it consumes.

From those times the test computes, for each partition, the longest stretch in which no consumer read a message from it. With nothing restarting, that was 18 to 112 ms, which is the resolution of everything below.

A restart is: stop one consumer, wait two seconds, start a new one in its place, wait until all six partitions are owned again. A rolling restart does that to each of the three in turn. A consumer stops in one of two ways:

- **Close:** `consumer.Close()` and then `Dispose()`, as a graceful shutdown does.
- **No Close:** only `Dispose()`. The [documentation of `Close`](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/IConsumer.cs#L669-L689) says that without it "the group will rebalance after a timeout specified by the group's `session.timeout.ms`". The broker is told nothing, which is what it sees when a process is killed.

With static membership, consumer *n* always starts with `GroupInstanceId = "orders-consumer-n"`. Without it, the property is left unset; such a member is called dynamic. The rolling restarts run with `session.timeout.ms=10000` to keep the test short; the tests with the default say so.

## Rolling restart: what the other consumers saw

Per restart, over six runs of three restarts each, on GitHub's machines:

|  | Rebalance events on the other two consumers | Longest gap, their partitions | Longest gap, the restarted consumer's partitions |
|---|---|---|---|
| Dynamic, Close | revoked and assigned once each; twice each in one restart of three | 27–66 ms | 1.5–3.0 s |
| Dynamic, no Close | revoked and assigned once each | **4.0–7.1 s** | 8.4–10.1 s |
| Static, Close | **none** | 11–67 ms | 2.1–2.2 s |
| Static, no Close | **none** | 20–74 ms | 2.1–2.3 s |

### A killed consumer and its replacement stopped the whole group

This is the row that matters, "Dynamic, no Close". The consumer is gone without leaving, and the broker still counts it as a member until its session expires. Then:

1. Two seconds later its replacement joins as a new member, which starts a rebalance.
2. The other two consumers give up their partitions, as the default assignor has them do, and ask to rejoin.
3. The rebalance does not finish until the dead member's session has run out. Meanwhile nobody reads anything.

That took 4.0 to 7.1 seconds on the partitions of the two healthy consumers, with a 10-second session timeout. With the default `session.timeout.ms`, which the configuration reference gives as 45000, I ran one restart of this kind six times. The partitions of the two healthy consumers went unread for 42.0 to 42.1 s in five runs and 39.8 s in the sixth, and those of the killed one for 45.1 s and 44.5 s.

The same mechanism fits a number I could only infer in [the SIGTERM and SIGKILL post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html), where a consumer restarted after a SIGKILL waited 42.8 seconds for its partition.

With static membership the same kill and restart caused no rebalance. The replacement came back with the same `group.instance.id`, the broker gave it the old member's two partitions, and the other consumers saw no event and no gap. This is the case where static membership earned its place in the test: an out-of-memory kill, a node that disappears, or a pod killed after its grace period ran out, followed by a quick restart. It does not protect the message that was in the handler: with the default offset settings [a SIGKILL lost that message](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#sigkill). Store the offset after the handler instead; then the message runs again after the restart, so the handler must be safe to run twice.

### A clean rebalance did not pause the others

Without static membership, every restart revoked both partitions from both other consumers and assigned them again. But the longest gap on those partitions was 27 to 66 ms, about the same as with nothing restarting. With all members alive and a revoked handler that does nothing, the rebalance itself was over inside the measurement noise. I found the same when I [measured cooperative-sticky rebalancing](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html).

So on a clean restart, static membership did not buy consumption time in this test. It bought the absence of the events: no revoked handler running on consumers that were not being restarted. What that is worth depends on what the handler does. If it waits for in-flight messages, commits, and throws away per-partition state that has to be rebuilt, every restart of one pod makes every other pod do that work. With static membership none of them did.

Why some restarts produced two rebalances: consumers learn about a rebalance from the response to their next heartbeat, and heartbeats go out every 3 seconds by default (`heartbeat.interval.ms`). When the others noticed the leave before the replacement arrived, they rebalanced once for the leave and once for the join: 4 revoked events and 10 revoked partitions instead of 2 and 4. When the replacement arrived first, one rebalance covered both.

### The restarted consumer's partitions wait either way

Static membership does not make the restarting consumer's own partitions available sooner. Nobody else reads them while it is away, so they waited the full two seconds plus the time to start, 2.1 to 2.3 s. Without static membership and with a clean close, the others took them over after 1.5 to 3.0 s. Two seconds of downtime puts both in the same range. With a longer restart, static membership is slower: the next section measures what happens to a static member's partitions when it stays away.

## The catch: a member that does not come back holds its partitions

One of the three consumers stops and is not restarted. How long before the other two own its partitions?

|  | `session.timeout.ms` | Partitions unread for |
|---|---|---|
| Dynamic, Close | 10000 | 1.0–3.1 s |
| Dynamic, Close, `heartbeat.interval.ms=1000` | 10000 | 1.0 s |
| Dynamic, no Close | 10000 | 12.0–12.1 s |
| Static, Close | 10000 | 12.0–12.1 s |
| Static, no Close | 10000 | 12.1 s |
| Static, Close | default (45000) | **45.0–48.4 s** |

**A dynamic member that closes leaves the group,** and the others have its partitions within one heartbeat interval. The test closed the consumer at three points in the 3-second heartbeat cycle and got about 3, 2 and 1 s; with `heartbeat.interval.ms=1000` it got 1.0 s.

**A static member that closes does not leave.** The [librdkafka introduction](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#static-consumer-groups) says so directly: consumers with `group.instance.id` set "will not send a leave group request on close". The measurement agrees. Close or no Close made no difference, 12.0 to 12.1 s against 12.1 s, and both match a dynamic member that was killed. With the default session timeout the partitions sat unread for 48.0 to 48.1 s in the six runs on GitHub's machines, and for 45.0 to 48.4 s in eight earlier runs on my own (48 s in seven of them).

The zero to three seconds on top of the session timeout fit the heartbeat cycle: the other consumers learn on their next heartbeat that the member was removed. I did not vary that part.

### What this means for scaling down and slow deploys

- **Scaling a group down,** or deleting a pod that will not be replaced, leaves that pod's partitions unread for the session timeout even though the consumer shut down cleanly. Kafka's Java admin client can remove a member at once ([`removeMembersFromConsumerGroup`](https://kafka.apache.org/37/javadoc/org/apache/kafka/clients/admin/Admin.html)); I found no such call in Confluent.Kafka 2.16.0 (the 4.x prerelease has one) and did not test it.
- **A deploy where the new version takes longer to start than `session.timeout.ms`** does the same: the member expires, the group rebalances, and the returning consumer causes a second rebalance when it joins.

The configuration reference recommends a larger `session.timeout.ms` with static membership to avoid rebalances during restarts. A larger timeout is also a longer wait when a consumer really is dead. It is added to the wait for a stuck handler too: past `max.poll.interval.ms` a dynamic member leaves the group at once, while a static member [only stops its heartbeats](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_cgrp.c#L5787-L5796), so the others get its partitions after the session timeout on top. That is from the source, not measured.

## The second catch: two consumers with the same id

The last test starts a second consumer with `GroupInstanceId = "orders-consumer-0"` while the first one is still running. The second took over the first one's two partitions, and the other members saw no rebalance. The first one got a fatal error:

```
FATAL FencedInstanceId: OffsetCommit failed: Broker: Static consumer fenced by other consumer with same group.instance.id
```

A fatal error means that consumer instance is finished; it cannot consume or commit any more. That is the right outcome when a replacement starts before the old process is fully gone. It goes wrong when two live instances are given the same id by mistake, for example a copied configuration value or an id taken from something that is not unique per instance. Each one that starts fences the other.

So the id has to be unique per running consumer and stable across its restarts, and a fatal error in the error handler should stop the process, not be logged and ignored. Do not build a new consumer with the same id after `FencedInstanceId`: it fences the one that replaced it. In a separate test I rebuilt the fenced consumer three times in a row. Each time it took over the partitions, and the consumer that was running got the fatal error one to two seconds later. When I only disposed the fenced one, its replacement kept reading for the 10 seconds I watched, and a commit at the end succeeded. The [librdkafka introduction](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#fatal-consumer-errors) says to "terminate the application since it has been replaced by a newer instance".

There is also [an open report](https://github.com/confluentinc/librdkafka/issues/3437) from 2021, from a node-rdkafka user whose client uses the same library, of a static consumer that got this error right after its own session timed out. No cause is confirmed there, and I did not test it. So an alert on this error may not always mean that two instances share an id.

On this client and broker the newcomer wins; the librdkafka introduction notes that with the newer `group.protocol=consumer` it is the new member that gets fenced. I did not test that protocol.

## When not to use it

- **Instances without a stable identity.** Without an id that is the same after a restart there is nothing for the broker to recognise.
- **Groups that scale down often.** Every removed consumer leaves its partitions unread for the session timeout: 12 s at a 10-second timeout and 45 to 48 s at the default in this test.
- **Restarts that take longer than the session timeout,** unless you raise the timeout to cover them and accept the same wait when a consumer dies.
- **When the rebalance costs you nothing.** If the revoked handler does no real work and consumers always close cleanly, the clean-restart rows above show little to gain. The gain was in the kill-and-restart row and in the handler work that is skipped.

## What this test does not cover

- One broker on the same machine, three consumers, six partitions, handlers that do nothing. Six runs of every test on GitHub's machines, plus eight earlier runs on my own of the static member that does not come back at the default timeout.
- The default assignor (`range,roundrobin`) only. With [CooperativeSticky](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html) the other consumers keep the partitions that do not move, so the kill-and-restart row may look different. Not tested here.
- `group.protocol=consumer` (KIP-848), where the broker owns the session timeout and fencing works the other way round.
- A downtime longer than the session timeout followed by a rejoin, a changed subscription, and scaling out. The documentation says each of these rebalances a static group; I did not measure them.
- Real pods. The test stops and starts consumers inside one process; it does not send signals or run a StatefulSet.

## Checklist

- [ ]  Every consumer calls `Close` on shutdown, and you know what happens in the group when one is killed instead.
- [ ]  With static membership, `group.instance.id` is unique per running instance and the same after a restart.
- [ ]  `session.timeout.ms` is longer than a normal restart, and the team knows it is also how long a dead or removed consumer's partitions wait.
- [ ]  A fatal consumer error (`FencedInstanceId`) stops the process and raises an alert.
- [ ]  Scale-down of a static group is planned with the session timeout in mind.

More: [Kafka consumer shutdown in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html), [a slow Kafka handler and max.poll.interval.ms](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html) and [Kafka in .NET, tested: where messages get lost, duplicated or stuck](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
