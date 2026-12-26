# Kafka producer retries without idempotence: 50 successes, 52 messages, reordered in 2 of 3 runs

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a Kafka Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html
- Summary: Confluent.Kafka has idempotence off by default. After a 70 s broker freeze, 50 successful sends left 52 messages. With EnableIdempotence = true: 50.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaRetryOrderingTests.cs)

librdkafka, the C library inside Confluent.Kafka, retries failed produce requests by itself. What does that do to your topic when idempotence is off, which is still the default? And can your application tell?

- **Idempotence off** (`enable.idempotence=false`): all 50 `ProduceAsync` calls reported success, but the partition held 52 messages. In two of three runs they were also out of order. Your application cannot tell.
- **Idempotence on:** 50 messages, in order, in all three runs. The fix is one setting: `EnableIdempotence = true`.

This applies to you if you use Confluent.Kafka 2.x and your producer does not set `EnableIdempotence`. librdkafka's [configuration reference](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) warns that "retrying may cause reordering unless `enable.idempotence` is set to true". The Java producer has it [on by default](https://kafka.apache.org/39/getting-started/upgrade/) (in 3.0.1, 3.1.1, 3.2.0 and later), so advice written for Java can mislead you here.

The [4.4.0 preview](https://www.nuget.org/packages/Confluent.Kafka/4.4.0-beta.1) of Confluent.Kafka is a new client, not built on librdkafka. Its source has idempotence [on by default](https://github.com/confluentinc/kafka-clients/blob/4b6d604aea95330f88c1fc11c2e6be0ca30de079/rust/src/producer/producer_config.rs#L424); I have not tested it.

## The test: 50 messages sent to a frozen broker

The test sends 50 messages to a topic with one partition, one message per produce request, while the broker is frozen with `docker pause`. The freeze lasts 70 seconds, longer than `socket.timeout.ms` (60 seconds by default). So the requests in flight time out, and librdkafka retries them on a new connection. Then the test reads the partition back in offset order.

It uses Confluent.Kafka 2.16.0 on .NET 10 and one `cp-kafka:7.7.1` broker. The producer settings are the defaults apart from `BatchNumMessages = 1` and `LingerMs = 0` (librdkafka's default linger is 5 ms). Each variant ran three times.

```
idempotence off (default):
  all 50 ProduceAsync calls: Persisted, reported offsets in increasing order
  partition: 52 messages, 50 distinct, 2 duplicates (all 3 runs)
  starts:    0,1,0,1,2,3,4,...   (2 runs)
             0,0,1,1,2,3,4,...   (1 run)

idempotence on:
  all 50 ProduceAsync calls: Persisted
  partition: 50 messages, in order (all 3 runs)
```

## The application saw 50 successes; the partition held 52 messages

Every `ProduceAsync` reported a single success, `Persisted`, and the reported offsets increased with the message number. Only reading the partition showed the duplicates. (The test did not print the offsets, so I cannot say which copy each one pointed to.)

In two of the three runs, a consumer reading this partition sees message 0, then 1, then 0 again, then 1 again. In the third run the copies sat side by side (0, 0, 1, 1): duplicates, but nothing out of order.

If the messages are state changes for one entity, such as "order created" then "order paid", the consumer applies an older state after a newer one, unless it checks versions or deduplicates.

## Idempotence removed both the duplicates and the reordering

With `EnableIdempotence = true`, the broker recognised the retried requests by producer id and sequence number, and the partition held the 50 messages once, in order. It is the same setting that removed the duplicate in the [frozen-broker ProduceAsync test](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html).

Idempotence needs other settings, which librdkafka adjusts for you:

- `acks=all`, which is librdkafka's default already;
- at most 5 requests in flight per connection, against 1,000,000 by default without idempotence;
- retries enabled.

If your own configuration conflicts, for example with `acks=1`, creating the producer fails. Brokers older than 2.8.0 also [require the `IDEMPOTENT_WRITE` permission](https://kafka.apache.org/39/getting-started/upgrade/), if you use ACLs.

After a fatal error, a running idempotent producer cannot send any more: create a new one. Check `IsFatal` in `SetErrorHandler`, not in the exception from `ProduceAsync`. When I injected a fatal error, it was true in the handler and false in every exception, in 5 of 5 runs. In the handler, only log the error and set a flag; replace the producer before your next send. `Dispose` inside the handler would wait for itself (from the source, not tested).

## What to do

- **Set `EnableIdempotence = true`** on producers whose messages must not be duplicated or reordered within a partition.
- **Do not use `MaxInFlight = 1` instead.** It is older advice against [reordering](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#reordering), and it does not stop duplicates: a request that [timed out in flight](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#error-timed-out-in-flight-tofrom-broker) may already be written when it is sent again. This is from librdkafka's documentation; I did not test it here.
- **Do not trust the producer's success count** as a count of messages in the topic. Retries below the API can add copies that the application never sees.
- **Do not count on it for retries in your own code.** Idempotence covers librdkafka's internal retries within one producer session. A second `ProduceAsync` call, or a new producer instance after a crash, is a new message to the broker. The call can fail with [a timeout while the message was written](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#message-timeout-considerations), so sending it again can still add a duplicate, behind newer messages.
- **So make consumers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html)** anyway.
- For ordering per key, see [Kafka ordering in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html).

## Why only the first two messages were duplicated

All 50 requests were queued during the freeze, but only two came out twice, in all three runs. The test does not show why. This is my reading of the Kafka source, not a measurement:

- The broker reads one request at a time per connection: [SocketServer](https://github.com/apache/kafka/blob/3.7/core/src/main/scala/kafka/network/SocketServer.scala) mutes a connection when it receives a request and unmutes it after the response is sent.
- [Selector](https://github.com/apache/kafka/blob/3.7/clients/src/main/java/org/apache/kafka/common/network/Selector.java) keeps a connection the client has closed "until a send fails or all outstanding receives are processed". librdkafka had given up on the old connection after 60 seconds.
- On resume the broker wrote request 0 and sent a response that the closed socket rejected. It wrote request 1, failed to send its response, and closed the connection, dropping requests 2 to 49. Those arrived once, through the retry.
- In the third run the old and new connections were handled at the same time, which fits 0, 0, 1, 1.

So the count of 2 belongs to this setup. With other timings, more requests may be duplicated, or none.

## What this test does not cover

- One broker, one partition, one message per request. With batching, a duplicated batch duplicates every message in it.
- A frozen broker. A broker that refuses connections or fails over to another leader is a different path.
- librdkafka's debug log of the reconnect, which I did not capture.

More: [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
