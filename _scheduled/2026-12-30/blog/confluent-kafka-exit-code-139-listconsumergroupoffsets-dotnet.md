# Exit code 139 with Confluent.Kafka: the admin call that kills a .NET process

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-30
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html
- Summary: ListConsumerGroupOffsetsAsync can end your .NET process without an exception, in Confluent.Kafka 2.0.2 to 2.16.0. How to recognise and avoid it.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 30 December 2026 · The service test is [on GitHub](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/NewKafkaStartTests.cs)

Your .NET service stops with exit code 139. There is no exception. In Kubernetes the pod restarts, and the old log just stops.

**If the service uses Confluent.Kafka, search the code for `ListConsumerGroupOffsetsAsync`. On a normal admin client, that call can crash the process while Kafka has no coordinator ready (the broker that keeps the group's offsets). Read the offsets with `Consumer.Committed` instead.**

No stable release has the fix yet (25 December 2026). The newest is 2.16.0.

## Is this your crash?

Exit code 139 means a segmentation fault, nearly always in native code. `try/catch` does not help. (137 is a kill, often for memory; 134 is an abort.) Any native library can cause a 139, so check three things.

**1. The exit code of the previous container.**

```bash
kubectl get pod <pod> -o jsonpath='{.status.containerStatuses[*].lastState.terminated.exitCode}'
kubectl logs <pod> --previous --tail=20
```

**2. The call.** Look in lag monitors, health checks and test helpers.

```bash
grep -rn "ListConsumerGroupOffsetsAsync" --include="*.cs" .
dotnet list package --include-transitive | grep Confluent.Kafka
# published folder: packages that make the call
grep -rl "ListConsumerGroupOffsetsAsync" --include="*.dll" .
```

`Confluent.Kafka.dll` itself always matches. **If nothing else does, look for another bug.** (A single-file publish hides the match.)

**3. The moment.** It fits if Kafka was just starting or restarting.

For proof you need a native stack, from an operating system core dump or `gdb`. Another bug names another library. .NET's own `DOTNET_DbgEnableMiniDump=1` wrote no dump here.

```
Thread 9 "rdk:main" received signal SIGSEGV, Segmentation fault.
#0  rd_kafka_cgrp_op ()
#1  rd_kafka_handle_OffsetFetch ()
#2  rd_kafka_ListConsumerGroupOffsetsResponse_parse ()
```

## Which versions crash

Processes that died with 139, each on a new `apache/kafka:3.9.1` broker, calling every 250 ms for 25 seconds:

| Confluent.Kafka | Admin client | Admin client on a consumer's handle | Committed on a consumer |
|---|---|---|---|
| 2.0.2 | **5 of 5** | 0 of 5 | 0 of 5 |
| 2.12.0 | **5 of 5** | 0 of 5 | 0 of 5 |
| 2.15.1 | **5 of 5** | 0 of 5 | 0 of 5 |
| 2.16.0 | **5 of 5** | 0 of 5 | 0 of 5 |
| 2.16.0 with librdkafka 2.17.0-RC1 | 0 of 5 | 0 of 5 | 0 of 5 |

The versions in between contain the same faulty code. 2.16.0 also died in 5 of 5 runs against Kafka 4.4.0, and 5 of 5 on Alpine.

**You are not affected** if nothing in your process makes this call. Consuming, producing and `Committed` are safe from this fault. Versions before 2.0.2 do not have the call.

**A Kafka that has been running for a while hides the fault:** 0 of 5 crashed when another group had already read from the broker. A restart can bring it back: our sample service died in 3 of 6 broker restarts. On a three-broker cluster, [a Rust lag exporter reported the same crash](https://github.com/softwaremill/klag-exporter/issues/111) when one broker shut down.

## Why it happens

Confluent.Kafka runs on librdkafka, a C library. When the broker answers "not the coordinator for this group", librdkafka tells the client's own consumer group to look for the coordinator again. An admin client has no consumer group, so it follows a null pointer. One built on a producer's handle has none either, and died in 2 of 2 runs.

[The fix](https://github.com/confluentinc/librdkafka/pull/5611) was merged on 14 October 2026, after 2.16.0. It is in the release candidates of librdkafka 2.17.0. Confluent.Kafka 2.16.0 and older do not have it.

## The workaround

Ask through a consumer that has the group's id but never subscribes. It does not join the group, so it causes no rebalance. `partitions` is your list of `TopicPartition`:

```csharp
using var reader = new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
{
    BootstrapServers = servers,
    GroupId = "orders-service",   // the group you want to read
    EnableAutoCommit = false,
}).Build();

try
{
    var offsets = reader.Committed(partitions, TimeSpan.FromSeconds(5));
}
catch (KafkaException e)
{
    // Not ready yet, for example NotCoordinatorForGroup: log it and try again later.
}
```

To read several groups, build the admin client on a consumer's handle. That consumer may have another group id (2.16.0: 0 of 5 crashed):

```csharp
using var admin = new DependentAdminClientBuilder(reader.Handle).Build();
```

**Know the limits:**

- Both can throw while the coordinator is not ready: retry later.
- `Committed` blocks its thread, up to the timeout, and throws if one partition has an error.
- A partition without a committed offset gives `Offset.Unset` (-1001), not 0.
- **OAUTHBEARER with a token handler:** a consumer runs that handler only inside `Consume`, which this reader never calls. By the source, both ways then time out. Set the token yourself with `reader.OAuthBearerSetToken(...)`, and again before it expires (not tested).
- Both need `Describe` permission on the group. Without it, `Committed` only gave `Local_TimedOut` in a test; the call on the handle gave `GroupAuthorizationFailed`.
- Admin calls to a coordinator have a second bug, a failed assertion, with [an open fix](https://github.com/confluentinc/librdkafka/pull/5397). The handle does not protect you from it. `Committed` is not an admin call.

## How to test for it

**A default Testcontainers setup hides this crash.** It creates the internal offsets topic with 1 partition; a real broker uses 50. With 1 partition, 0 of 5 runs crashed. With 50, 5 of 5 did.

```csharp
await using var broker = new KafkaBuilder("apache/kafka:3.9.1")
    .WithEnvironment("KAFKA_OFFSETS_TOPIC_NUM_PARTITIONS", "50")
    .Build();
```

Use a new broker for each run. Run your service as a separate process, because a crash inside the test host ends all your tests.

This hid the fault from us: our public example had it until 25 December 2026. [Its lag monitor](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/ConsumerLagMonitor.cs) now uses `Committed`; [this test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/NewKafkaStartTests.cs) fails on the old code.

## What was not tested

Several brokers, TLS or SASL, Windows, macOS and ARM. Versions not in the table were only checked in the source. All on one machine; only the service test is public.

Related: the [Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
