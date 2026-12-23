# Kafka cooperative-sticky rebalancing in .NET: what changes in your handlers, and the rolling-deploy trap

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-23
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html
- Summary: A rolling deploy that switches to CooperativeSticky leaves the new pods idle. Stop all consumers first. Also: your rebalance handlers get only changes.

Duong Quang Hung · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CooperativeRebalanceTests.cs)

With Confluent.Kafka's default settings, each time a consumer joins or leaves, every consumer gives up all its partitions and the group hands them out again. That happens for each pod of a rolling deploy and on every scale-out. `PartitionAssignmentStrategy.CooperativeSticky` moves only the partitions that change owner. It is one line. What else changes?

- **Your rebalance handlers get changes, not the whole assignment.** When a second consumer joined a group with four partitions, the default took all four from the first one. CooperativeSticky took only the two that moved. [Code that replaces its list of partitions breaks.](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#handlers)
- **You cannot switch a running group with a rolling deploy.** While one consumer with the old setting is left, new ones fail with `InconsistentGroupProtocol` and get no partitions. [Stop all consumers, wait until the group is empty, then start the new version.](https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html#switch) The Java client does not have this trap.
- **It was not faster in this test**, where the handlers had nothing to do.

I tested this on a real broker with Confluent.Kafka 2.16, in [five tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CooperativeRebalanceTests.cs).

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

- **The handlers are incremental.** "Assigned" means "these are added", not "this is your assignment". Code that rebuilds its state from the assigned list, `_owned = partitions`, is right with eager and wrong with cooperative, where it would throw away 2 and 3. Keep a set and add and remove from it, or read `consumer.Assignment`.
- **The assigned handler is called with an empty list**, here twice on A and once on B. Code that assumes at least one partition, or logs "assignment changed" as an incident, needs to handle that.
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

The Java client avoids this with a two-step rollout: first deploy with both assignors listed, then remove the old one. librdkafka, the C library inside Confluent.Kafka, [refuses a configuration that mixes them](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_assignor.c#L654-L662): "online migration between assignors with different protocol types is not supported". Its [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) says cooperative and eager strategies must not be mixed.

### What works: stop every old consumer, then start the new ones

In the fourth test, once every eager member has left the group, a CooperativeSticky consumer with the **same group id** joins cleanly and gets all partitions, with no errors. The group keeps its committed offsets.

So scale the consumers to zero (or deploy with a recreate strategy), wait until the group is empty (`kafka-consumer-groups --describe --group my-group --state` shows `Empty`), then start the new version. A consumer that was killed, or stopped without `Close()`, still counts as a member until its session times out, 45 seconds by default. In my test the new version got `InconsistentGroupProtocol` for about 45 seconds after such an exit, and its partition within about a second after a `Close()`.

A rollback needs the same stop (the same rule the other way round, not tested). If a short stop is not acceptable, run the new version under a new group id with offsets copied over, which is more work and easy to get wrong.

## Is it faster? Not in this test

I measured the longest pause in A's consumption while B joined, with a producer sending a steady stream of messages (`ORDERS_BENCH=1`, two runs each). The longest gaps were 14–23 ms with eager and 14–104 ms with cooperative: no real difference, and noise from a local broker and a no-op handler.

With nothing to do on revoke, an eager rebalance on a fast network is short. Cooperative's benefit is the work it avoids: draining in-flight messages, committing, clearing and rebuilding state for partitions that did not need to move. A consumer that processes in parallel must wait for in-flight work in its revoked handler. With eager it pays that on every partition, with cooperative only on the moving ones. The tests show which partitions each handler gets; what that costs depends on what your handler does.

If the rebalances you want to avoid come from restarts, there is a separate setting for that: with [static membership (`group.instance.id`)](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html) a restarted consumer caused no rebalance at all in my test, at the price of a longer wait when a member does not come back.

## On newer brokers: group.protocol=consumer

librdkafka also supports the new consumer group protocol from KIP-848 (`group.protocol=consumer`), where the broker computes assignments and rebalances are incremental by design. With it, `partition.assignment.strategy` is not used and `group.remote.assignor` replaces it. librdkafka's docs ask for [a broker of version 4.0 or later](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#next-generation-consumer-group-protocol-kip-848).

If you have such a broker, look at this before you plan a stop for CooperativeSticky: the Kafka docs say a group can move to the new protocol [with a rolling deploy, without downtime](https://kafka.apache.org/41/operations/consumer-rebalance-protocol/), but only if its current assignor does not embed custom metadata. Remove `session.timeout.ms`, `heartbeat.interval.ms` and `partition.assignment.strategy` first: the new protocol does not accept them. I have not tested it here.

The [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) says the default is still `classic` but will change in later releases, so the incremental handler model above is worth getting right now either way.

Rebalances move partitions between consumers; changing the partition count moves keys between partitions, which is a bigger change: [adding Kafka partitions breaks per-key ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html).

## Checklist

- [ ]  Rebalance handlers treat their lists as changes (add, remove), not as the full assignment, and accept an empty list.
- [ ]  The revoked handler finishes or abandons in-flight work and stores offsets for exactly the partitions it is given (not when they were lost).
- [ ]  Switching assignor is planned as a stop-and-start, not a rolling deploy, and the new version starts only when the group is empty.
- [ ]  `InconsistentGroupProtocol` and a consumer with no partitions for minutes raise an alert.

The offsets your revoked handler stores are the subject of [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), and keeping per-key order while processing in parallel is in [the parallel consumer post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
