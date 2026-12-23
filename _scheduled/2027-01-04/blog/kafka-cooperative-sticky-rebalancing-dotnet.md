# Kafka cooperative-sticky rebalancing in .NET: what changes in your handlers, and the rolling-deploy trap

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-cooperative-sticky-rebalancing-dotnet.html
- Summary: Tested on a real broker with Confluent.Kafka 2.16: with the eager default a joining consumer revokes every partition, with CooperativeSticky only the ones that move. Handlers become incremental and get empty lists, and a rolling switch fails with InconsistentGroupProtocol: the new pods sit idle.

Duong Quang Hung · 16 December 2026 · Tested with Confluent.Kafka 2.16 on Confluent Platform 7.7 (Kafka 3.7, Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CooperativeRebalanceTests.cs)

Every time a consumer joins or leaves a Kafka consumer group, during each pod of a rolling deploy and on every scale-out, the group rebalances. With Confluent.Kafka's default settings that rebalance takes every partition away from every consumer and hands them out again. `PartitionAssignmentStrategy.CooperativeSticky` moves only the partitions that change owner. It is a one-line setting, but it changes what your rebalance handlers are given, and switching a running group to it has a trap the Java client does not have. I tested both on a real broker with Confluent.Kafka 2.16, in [five tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/CooperativeRebalanceTests.cs).

## What the handlers see when a second consumer joins

Consumer A owns all four partitions of a topic. Consumer B joins the same group. Each records what its `SetPartitionsAssignedHandler` and `SetPartitionsRevokedHandler` are called with:

|  | Eager (the default, `range,roundrobin`) | CooperativeSticky |
|---|---|---|
| A, first | assigned [0,1,2,3] | assigned [0,1,2,3] |
| A, when B joins | revoked **[0,1,2,3]**, then assigned [2,3] | revoked **[0,1]**, then assigned [] twice |
| B | assigned [0,1] | assigned [], then assigned [0,1] |

With the eager assignor, A gives up partitions 2 and 3 only to get them straight back. Its revoked handler has to treat all four as lost: finish or abandon in-flight work, store final offsets, throw away per-partition state such as caches or [per-key queues](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html), and rebuild it afterwards. With CooperativeSticky the revoked handler gets exactly the partitions that move to B, and partitions 2 and 3 are never interrupted.

Two details from the test results that code has to allow for:

- **The handlers are incremental.** "Assigned" means "these are added", not "this is your assignment". Code that rebuilds its state from the assigned list, `_owned = partitions`, is right with eager and wrong with cooperative, where it would throw away 2 and 3. Keep a set and add and remove from it, or read `consumer.Assignment`.
- **The assigned handler is called with an empty list**, here twice on A and once on B. Code that assumes at least one partition, or logs "assignment changed" as an incident, needs to handle that.

The client also enforces the incremental model. In cooperative mode a revoked handler may not return a new assignment, and the assigned handler must return exactly the partitions it was given, only with offsets changed; [both](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs#L196-L199) [throw](https://github.com/confluentinc/confluent-kafka-dotnet/blob/v2.16.0/src/Confluent.Kafka/Consumer.cs#L229-L249) `InvalidOperationException` otherwise.

## The trap: a rolling deploy that switches the strategy

The third test starts A with the eager assignor and B, in the same group, with CooperativeSticky, which is what a rolling deploy of the change does for a few minutes. B never joins. Every attempt fails with:

```
InconsistentGroupProtocol: JoinGroup failed: Broker: Inconsistent group protocol
```

A keeps all four partitions, B owns nothing, and the only sign is B's error handler logging every few seconds. In a real deploy that means the new pods start, pass their health checks and consume nothing, while the remaining old pods carry the whole load.

The Java client avoids this with a two-step rollout: first deploy with both assignors listed, then remove the old one. In .NET that is not available. librdkafka [refuses a configuration that mixes them](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_assignor.c#L654-L662): "online migration between assignors with different protocol types is not supported", and its [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) says cooperative and eager strategies must not be mixed.

What does work, the fourth test: once every eager member has left the group, a CooperativeSticky consumer with the **same group id** joins cleanly and gets all partitions, with no errors. The group keeps its committed offsets. So the switch is a stop-and-start, not a rolling deploy: scale the consumers to zero (or deploy with a recreate strategy), then start the new version. If a short stop is not acceptable, run the new version under a new group id with offsets copied over, which is more work and easy to get wrong.

## Is it faster? Not in this test

I expected the measurement to show cooperative's advantage directly, so I measured the longest pause in A's consumption while B joined, with a producer sending a steady stream of messages (`ORDERS_BENCH=1`, two runs each). The longest gaps were 14–23 ms with eager and 14–104 ms with cooperative: no real difference, and noise from a local broker and a no-op handler.

That is the honest result: with nothing to do on revoke, an eager rebalance on a fast network is short. Cooperative's benefit is the work it avoids: draining in-flight messages, committing, clearing and rebuilding state for partitions that did not need to move. With a revoked handler that waits for in-flight work, as any consumer that processes in parallel must, that work is paid on every partition with eager, and only on the moving ones with cooperative. The tests show which partitions each handler gets; what that costs depends on what your handler does.

If the rebalances you want to avoid come from restarts, there is a separate setting for that: with [static membership (`group.instance.id`)](https://hunggithubuser.github.io/reliable-backend/blog/kafka-static-membership-group-instance-id-dotnet.html) a restarted consumer caused no rebalance at all in my test, at the price of a longer wait when a member does not come back.

## On newer brokers: group.protocol=consumer

librdkafka also supports the new consumer group protocol from KIP-848 (`group.protocol=consumer`), where the broker computes assignments and rebalances are incremental by design. It needs a broker that supports it; with it, `partition.assignment.strategy` is not used and `group.remote.assignor` replaces it. The [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) says the default is still `classic` but will change in later releases, so the incremental handler model above is worth getting right now either way. I have not tested the new protocol here.

Rebalances move partitions between consumers; changing the partition count moves keys between partitions, which is a bigger change: [adding Kafka partitions breaks per-key ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-adding-partitions-key-ordering-dotnet.html).

## Checklist

- [ ]  Rebalance handlers treat their lists as changes (add, remove), not as the full assignment, and accept an empty list.
- [ ]  The revoked handler finishes or abandons in-flight work and stores offsets for exactly the partitions it is given.
- [ ]  Switching assignor is planned as a stop-and-start, not a rolling deploy.
- [ ]  `InconsistentGroupProtocol` and a consumer with no partitions for minutes raise an alert.

The offsets your revoked handler stores are the subject of [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html), and keeping per-key order while processing in parallel is in [the parallel consumer post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
