# Kafka cooperative-sticky rebalancing in .NET: what changes in your handlers, and the rolling-deploy trap

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-26
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers), some tests on Kafka 4.1 and 4.4
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html
- Summary: A rolling deploy that switches to CooperativeSticky leaves the new pods idle. Stop all consumers first. Also: your rebalance handlers get only changes.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers), some tests on Kafka 4.1 and 4.4 · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CooperativeRebalanceTests.cs)

With Confluent.Kafka's default settings, each time a consumer joins or leaves, every consumer gives up all its partitions and the group hands them out again. That happens for each pod of a rolling deploy and on every scale-out. `PartitionAssignmentStrategy.CooperativeSticky` moves only the partitions that change owner. It is one line. What else changes?

- **Your rebalance handlers get changes, not the whole assignment.** When a second consumer joined a group with four partitions, the default took all four from the first one. CooperativeSticky took only the two that moved. [Code that replaces its list of partitions breaks.](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#handlers)
- **You cannot switch a running group with a rolling deploy.** While one consumer with the old setting is left, new ones fail with `InconsistentGroupProtocol` and get no partitions. [Stop all consumers, wait until the group is empty, then start the new version.](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#switch) The Java client does not have this trap.
- **On a broker of version 4.0 or later, look at the new consumer protocol first.** A group with the default setting moved to it with a rolling deploy. A group that uses CooperativeSticky could not: [it needs a full stop again](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#on-newer-brokers-group-protocol-consumer).
- **It helps most when a pod is killed and replaced.** With the default, the healthy consumers then [stood still for 43 seconds](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#is-it-faster-not-in-this-test). With CooperativeSticky they did not stop. When a consumer just joined, it was not faster.

## What the handlers see when a second consumer joins

Consumer A owns all four partitions of a topic. Consumer B joins the same group. Each records what its `SetPartitionsAssignedHandler` and `SetPartitionsRevokedHandler` are called with:

|  | Eager (the default, `range,roundrobin`) | CooperativeSticky |
|---|---|---|
| A, first | assigned [0,1,2,3] | assigned [0,1,2,3] |
| A, when B joins | revoked **[0,1,2,3]**, then assigned [2,3] | revoked **[0,1]**, then assigned [] twice |
| B | assigned [0,1] | assigned [], then assigned [0,1] |

With the eager assignor, A gives up partitions 2 and 3 only to get them straight back. Its revoked handler has to treat all four as lost: finish or abandon in-flight work, store final offsets, and throw away per-partition state such as caches or [per-key queues](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). Then it has to rebuild that state.

With CooperativeSticky the revoked handler gets exactly the partitions that move to B. A keeps 2 and 3; they only wait while the handler runs.

### What your handler code has to allow for

A loop that handles one message at a time and keeps no state per partition does not need a revoked handler. With one, [`Close()` can hang](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do) when a new instance joins during the last handler. I saw that only with the default assignor: in the same set-up it hung in 31 of 60 stops, and with CooperativeSticky in 0 of 108. A second test on Kafka 4.4 also counted messages: with CooperativeSticky, 40 stops while a new instance joined gave no hang, no lost message and none handled twice. It depends on timing, so test your own stop.

- **The handlers are incremental.** "Assigned" means "these are added", not "this is your assignment". Code that rebuilds its state from the assigned list, `_owned = partitions`, is right with eager and wrong with cooperative, where it would throw away 2 and 3. Keep a set and add and remove from it. Do not copy `consumer.Assignment` inside a handler: the client [applies the change after your handler returns](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs#L220-L253), so there it is still the old list (from the source, not tested).
- **The assigned handler is called with an empty list**, here twice on A and once on B. Code that assumes at least one partition, or logs "assignment changed" as an incident, needs to handle that.
- **Set a lost handler too.** A consumer that fell out of the group has lost its partitions, and another one probably has them already. Without `SetPartitionsLostHandler`, [your revoked handler is called instead](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/ConsumerBuilder.cs#L624-L643), and a commit there fails. I tested it with a consumer that did not poll for longer than `max.poll.interval.ms`, while another one took over its partition: with `UnknownMemberId` every time, in five runs. In the lost handler, drop the state and do not commit.
- **Do not commit the old offset later either.** Once that consumer was back in the group, committing its old offset succeeded, also when the partition belonged to the other consumer. It moved the group from offset 10 back to 4, so the next consumer to start there would handle those messages again. So when partitions are lost, also cancel work on them that still runs on other threads, or at least do not let it commit.
- **The return value is restricted.** In cooperative mode a revoked handler may not return a new assignment, and the assigned handler must return exactly the partitions it was given, only with offsets changed. [Both](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs#L196-L199) [throw](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs#L229-L249) `InvalidOperationException` otherwise.

## A rolling deploy that switches the strategy leaves the new pods idle

The third test starts A with the eager assignor and B, in the same group, with CooperativeSticky. That is what a rolling deploy of the change does for a few minutes. B never joins. Every attempt fails with:

```
InconsistentGroupProtocol: JoinGroup failed: Broker: Inconsistent group protocol
```

A keeps all four partitions and B owns nothing. The only sign is an exception from B's `Consume`, every few seconds. In a real deploy, the remaining old pods carry the whole load. What the new pods do depends on your loop:

- **It catches and logs a `ConsumeException`:** they start, pass their health checks and consume nothing.
- **It does not:** the exception ends the loop, and by default [a failed `BackgroundService` stops the host](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html), so they restart again and again.

It clears up once the last old consumer has left. In a separate run on Kafka 3.7, B kept trying and got all four partitions 1.1 s after A closed.

### Listing both strategies does not work in .NET

The Java client avoids this with a two-step rollout: first deploy with both assignors listed, then remove the old one. librdkafka, the C library inside Confluent.Kafka, [refuses a configuration that mixes them](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_assignor.c#L654-L662): "online migration between assignors with different protocol types is not supported".

### What works: stop every old consumer, then start the new ones

In the fourth test, once every eager member has left the group, a CooperativeSticky consumer with the **same group id** joins cleanly and gets all partitions, with no errors. The group keeps its committed offsets.

So scale the consumers to zero (or deploy with a recreate strategy), wait until the group is empty (`kafka-consumer-groups --bootstrap-server $BROKER --describe --group my-group --state` shows `Empty`), then start the new version. A consumer that was killed, or stopped without `Close()`, still counts as a member until its session times out, 45 seconds by default. In my test the new version got `InconsistentGroupProtocol` for about 45 seconds after such an exit, and its partition within about a second after a `Close()`.

If a short stop is not acceptable, run the new version under a new group id with offsets copied over, which is more work and easy to get wrong.

A rollback needs the same stop. I tested it separately, 3 runs each: next to a running CooperativeSticky consumer, the eager one got only `InconsistentGroupProtocol`. It got its partitions about a second after the other one closed, and 43 seconds after it was killed.

### After the switch: an idle consumer stays in the group after `Close()`

If a CooperativeSticky consumer has no partitions, for example because you run more pods than partitions, `Close()` does not tell the broker that it leaves. Until its session times out, every rebalance in the group waits for it, also in an ordinary rolling deploy. This is [a librdkafka bug](https://github.com/confluentinc/librdkafka/pull/5613), fixed on 18 December 2026 but not in a release yet (checked on 24 December); 2.16.0 still has it. The default assignor does not. This is from librdkafka's changelog, not tested here.

## Is it faster? After a killed pod, yes

I ran three consumers with one partition each, sent a message to each partition every 0.2 seconds, killed one consumer with SIGKILL and started a replacement at once. The session timeout was the default, 45 seconds. Three runs each:

| Longest gap on the two healthy partitions | Default | CooperativeSticky |
|---|---|---|
| Killed, replacement starts at once | **43 s** | 0.2 s |
| Killed, no replacement | 0.2 s | 0.2 s |

With the default, the replacement starts a rebalance, the healthy consumers give up their partitions, and the group waits for the dead one until its session times out. With CooperativeSticky they keep reading while the group waits. The dead consumer's own partition waited 44 to 46 seconds in every run.

The same test on Kafka 4.4, with the [new consumer protocol](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#on-newer-brokers-group-protocol-consumer) added. Median of five runs, replacement at once:

| Longest gap on the healthy partitions | Default | CooperativeSticky | New protocol |
|---|---|---|---|
| 3 partitions, session timeout 45 s | **42 s** | 0.2 s | 0.2 s |
| 3 partitions, session timeout 10 s | **8 s** | 0.2 s | 0.2 s |
| 6 partitions, session timeout 45 s | **43 s** | 0.2 s | 3 s, only the partition that moved |

So the session timeout decides how long the default stands still.

### When a consumer just joins: no difference

I measured the longest pause in A's consumption while B joined, with a producer sending a steady stream of messages (`ORDERS_BENCH=1`, two runs each). The longest gaps were 14–23 ms with eager and 14–104 ms with cooperative: no real difference, and noise from a local broker and a no-op handler.

With nothing to do on revoke, an eager rebalance on a fast network is short. Cooperative's benefit is the work it avoids: draining in-flight messages, committing, clearing and rebuilding state for partitions that did not need to move. A consumer that processes in parallel must wait for in-flight work in its revoked handler. With eager it pays that on every partition, with cooperative only on the moving ones, if the code is written for it.

KafkaFlow 4.2.0, a .NET library, [stops all its workers](https://github.com/Farfetch/kafkaflow/blob/4.2.0/src/KafkaFlow/Consumers/ConsumerManager.cs#L105-L126) with cooperative too. In my test with slow handlers and full buffers, it then [lost messages](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html#libraries) on the partitions it kept.

For a case with real state, see [Confluent's benchmark](https://www.confluent.io/blog/cooperative-rebalancing-in-kafka-streams-consumer-ksqldb/) from 2020: a stateful Kafka Streams (Java) app with 10 instances, restarted one by one, paused for 37 seconds in total with eager and 3.5 seconds with cooperative. That is their measurement, not mine.

## On newer brokers: group.protocol=consumer

librdkafka also supports the new consumer group protocol from KIP-848 (`group.protocol=consumer`), where the broker computes assignments and rebalances are incremental by design. With it, `partition.assignment.strategy` is not used and `group.remote.assignor` replaces it. librdkafka's docs ask for [a broker of version 4.0 or later](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#next-generation-consumer-group-protocol-kip-848). Check yours first: on Kafka 3.7 a consumer with the new protocol got no partitions and gave no error at all, in 60 seconds.

If your broker is 4.0 or later, look at this *before* you switch to CooperativeSticky. A group with the default assignor can move to the new protocol [with a rolling deploy](https://kafka.apache.org/41/operations/consumer-rebalance-protocol/). In a separate test I replaced three consumers one by one, with Confluent.Kafka 2.16 on Kafka 4.1, 3 runs: all 3,500 messages were handled once, and no partition waited longer than 5 seconds. Rolling back worked too.

**A group that already uses CooperativeSticky cannot do this.** Every new consumer stopped with a fatal `GroupIdNotFound` error. The broker's log says "Cannot upgrade classic group", because this assignor embeds its own metadata. The new consumers did not recover: after the last old one had left, nobody consumed.

For such a group, stop all consumers, wait until the group is [empty](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#switch), and then start the new version. With a stop in between, the new consumers went on at the committed offsets, in 3 of 3 runs.

In the same change that sets `group.protocol=consumer`, remove `session.timeout.ms`, `heartbeat.interval.ms` and `partition.assignment.strategy`. With any of them the consumer does not start (`InvalidOperationException`). Do not remove `CooperativeSticky` in a rolling deploy of its own: that is a switch back to the default, with the same `InconsistentGroupProtocol`. If you subscribe with a regex, it must now match the whole topic name: `^topic` gets no partitions, `^topic.*` does (from librdkafka's docs, not tested).

The [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) says the default is still `classic`, but will change to `consumer` in a later release. Then a package upgrade alone would change the protocol. I cannot test that yet, but from the results above I expect:

- A consumer with `CooperativeSticky` in its settings does not start, because the new protocol refuses that setting.
- A consumer on an old broker, such as Kafka 3.7, may get no partitions and no error.

So set `GroupProtocol = GroupProtocol.Classic` yourself now, and move to the new protocol when you choose to. The handlers get only changes there too, so the handler rules above stay useful.

The session timeout is then a setting on the broker, [`group.consumer.session.timeout.ms`](https://kafka.apache.org/44/configuration/broker-configs/), 45 seconds by default. To go lower, first lower `group.consumer.min.session.timeout.ms`, which is also 45 seconds.

## Checklist

- [ ]  Rebalance handlers treat their lists as changes (add, remove), not as the full assignment, and accept an empty list.
- [ ]  The revoked handler finishes or abandons in-flight work and stores offsets for exactly the partitions it is given (not when they were lost).
- [ ]  Switching assignor is planned as a stop-and-start, not a rolling deploy, and the new version starts only when the group is empty. The same goes for a move from CooperativeSticky to `group.protocol=consumer`.
- [ ]  `InconsistentGroupProtocol` and a consumer with no partitions for minutes raise an alert.

The offsets your revoked handler stores are the subject of [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), and keeping per-key order while processing in parallel is in [the parallel consumer post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). A rebalance never moves a key to another partition, but changing the partition count does: [adding Kafka partitions breaks per-key ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
