# Kafka producer retries without idempotence: 50 successes, 52 messages, reordered in 2 of 3 runs

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Measured with a Kafka Testcontainers test; Tested with Confluent.Kafka 2.16 against a frozen broker
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html
- Summary: Tested with Confluent.Kafka 2.16 against a frozen broker: with enable.idempotence=false (the default), all 50 ProduceAsync calls reported success once, but the partition held 52 messages and replayed 0,1 after 1 in 2 of 3 runs; with idempotence on it held 50, in order.

Duong Quang Hung · 17 December 2026 · Measured with [a Kafka Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaRetryOrderingTests.cs)

librdkafka retries failed produce requests by itself. With `enable.idempotence=false`, which is still the default, its [configuration reference](https://github.com/confluentinc/librdkafka/blob/master/CONFIGURATION.md) warns that "retrying may cause reordering unless `enable.idempotence` is set to true". I wanted to see what that looks like, and whether the application can tell.

The test sends 50 messages to a topic with one partition, one message per produce request (`BatchNumMessages = 1`), while the broker is frozen with `docker pause`. The freeze lasts 70 seconds, longer than `socket.timeout.ms` (60 seconds by default), so the requests in flight time out and librdkafka retries them on a new connection. Then the test reads the partition back in offset order.

The test uses Confluent.Kafka 2.16.0 on .NET 10, one `cp-kafka:7.7.1` broker, default producer settings apart from `BatchNumMessages = 1` and `LingerMs = 0` (librdkafka's default linger is 5 ms). Each variant ran three times. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/KafkaRetryOrderingTests.cs) is in reliable-orders.

## The results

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

## 1. The application saw 50 successes; the partition held 52 messages

Every `ProduceAsync` reported a single success, `Persisted`, and the reported offsets increased with the message number. Nothing in the delivery results marked a duplicate. (The test checked only that the offsets increased; it did not print them, so I cannot say which copy each offset pointed to.) Only reading the partition showed it.

In two of the three runs, a consumer reading this partition sees message 0, then 1, then 0 again, then 1 again. In the third run the copies sat side by side (0, 0, 1, 1): duplicates, but nothing out of order. If the messages are state changes for one entity, such as "order created" then "order paid", it applies an older state after a newer one, unless it checks versions or deduplicates.

## 2. Only the first two messages were duplicated

All 50 requests were queued during the freeze, but only two came out twice, in all three runs. The test does not show why; this is my reading, based on the Kafka source rather than measured. The broker reads one request at a time per connection: [SocketServer](https://github.com/apache/kafka/blob/3.7/core/src/main/scala/kafka/network/SocketServer.scala) mutes a connection when it receives a request and unmutes it after the response is sent. And [Selector](https://github.com/apache/kafka/blob/3.7/clients/src/main/java/org/apache/kafka/common/network/Selector.java) keeps a connection the client has closed "until a send fails or all outstanding receives are processed". librdkafka had given up on the old connection after 60 seconds. On resume the broker wrote request 0, sent a response that the closed socket rejected, wrote request 1, failed to send its response, and closed the connection, dropping requests 2 to 49. Those arrived once, through the retry. In the third run the old and new connections were handled at the same time, which fits 0, 0, 1, 1.

So the count of 2 belongs to this setup. With other timings, more requests may be duplicated, or none.

## 3. Idempotence removed both the duplicates and the reordering

With `EnableIdempotence = true`, the broker recognised the retried requests by producer id and sequence number, and the partition held the 50 messages once, in order. With idempotence on, librdkafka also keeps at most 5 requests in flight per connection, against 1,000,000 by default without it. It is the same setting that removed the duplicate in the [frozen-broker ProduceAsync test](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html).

It needs `acks=all` (librdkafka's default already), at most 5 requests in flight per connection and retries enabled. librdkafka sets these when idempotence is on, and fails at startup if your configuration conflicts.

## What to do

- **Set `EnableIdempotence = true`** on producers whose messages must not be duplicated or reordered within a partition. In this test it made the difference between 52 messages, reordered in two runs out of three, and 50 in order.
- **Do not trust the producer's success count** as a count of messages in the topic. Retries below the API can add copies that the application never sees.
- **Make consumers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html)** anyway. Idempotence covers librdkafka's internal retries within one producer session. A retry by your own code, or a new producer instance after a crash, is a new message to the broker.
- For ordering per key, see [Kafka ordering in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html).
- Some failures no retry will fix: see [Kafka 'Message size too large' in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html), where the same error comes from two different limits.

## What this test does not cover

- One broker, one partition, one message per request. With batching, a duplicated batch duplicates every message in it.
- A frozen broker. A broker that refuses connections or fails over to another leader is a different path.
- Why exactly two messages were duplicated is my reading of the Kafka source, not measured. Nor did I capture librdkafka's debug log of the reconnect.

More: [the Kafka .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/kafka-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
