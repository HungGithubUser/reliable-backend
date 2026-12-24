# One line took my .NET outbox relay from 170 to 4,000 Kafka messages a second

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-24
- Tested: Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html
- Summary: If you await each ProduceAsync, the default linger.ms of 5 ms caps you near 170 msg/s. linger.ms=0 made my outbox relay about 13 to 20 times faster.

Duong Quang Hung · 16 December 2026 · Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Your outbox relay is correct: it reads unpublished rows in order, publishes each one, waits for Kafka to confirm, then marks them. But it is stuck at under 200 messages a second. Why?

**Because Confluent.Kafka waits up to 5 ms to fill each batch.** That is the default `linger.ms`. My relay was capped at about **170 messages a second**, with the broker less than a millisecond away. If your relay awaits every `ProduceAsync`, set this on its producer:

```csharp
new ProducerConfig
{
    BootstrapServers = options.BootstrapServers,
    Acks = Acks.All,
    EnableIdempotence = true,
    MessageTimeoutMs = 30_000, // default 5 minutes; the relay's transaction stays open while it waits
    LingerMs = 0,   // this producer awaits every message: there is never a second one to batch
}
```

Same code, same ordering, same delivery guarantees: about 20 times faster in these runs, and about 13 times with durable database settings. Nothing else about the relay changed, and the test suite (including a test that freezes the broker mid-run and checks nothing is lost) stayed green.

Only do this for a producer that really awaits each message. A producer shared with code that fires many messages at once loses the batching that `linger.ms` exists for. Give the relay its own producer instance, as reliable-orders does.

## The numbers: 170, 4,000 or up to 46,000 messages a second

I drained a backlog of 10,000 outbox rows (2,000 orders, 5 events each) into a single Kafka broker with `acks=all` and the idempotent producer. Two runs per setting:

| Relay | linger.ms | 10,000 messages took | Throughput |
|---|---|---|---|
| Await every message | 5 (default) | 57–59 s | 169–176 msg/s |
| Await every message | 0 | 2.2–2.7 s | 3,700–4,500 msg/s |
| Pipelined, batch of 100 | 5 | 0.77–0.82 s | 12,200–13,100 msg/s |
| Pipelined, batch of 500 | 5 | 0.22–0.24 s | 41,200–46,100 msg/s |

PostgreSQL ran with `fsync` off in these runs, the default of Testcontainers for .NET. I measured again with durable settings on a busier machine, six runs each: 156–163 messages a second with the default linger, 1,800–2,300 with `linger.ms=0`, 5,900–8,700 pipelined in batches of 100, and 20,000–29,000 in batches of 500. In the same session with `fsync` off, only the batches of 100 were clearly faster.

Kafka and PostgreSQL ran in local Docker containers on a 16-core Windows machine (WSL 2), so the network round trip was well under a millisecond. The ratios matter more than my absolute numbers, so run it on your own hardware.

The benchmark is a test in the repo, [RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs), behind an environment variable because it takes two minutes: `ORDERS_BENCH=1 dotnet test -c Release --filter RelayThroughputBenchmark`. The repo now starts PostgreSQL with durable settings, so compare your result with the durable numbers above, not with the table.

## Why awaiting each message costs 5 ms

Confluent.Kafka is a wrapper around librdkafka, and librdkafka does not send a message the moment you produce it. It waits up to `linger.ms` for more messages to arrive, so it can send them together in one request. Since librdkafka 1.5.0 that wait is **5 ms** by default. It was 0.5 ms before; the [changelog](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CHANGELOG.md) says the change was made to improve batch sizes and throughput.

For a producer that fires many messages without waiting, 5 ms is a good trade. A relay that does this is a different case:

```csharp
foreach (var message in batch)
    await producer.ProduceAsync(topic, ToKafka(message), ct);  // waits for the delivery report
```

`ProduceAsync` completes when the broker has acknowledged the message. While the relay awaits it, nothing else is queued, so librdkafka has nothing to batch. It waits out the full 5 ms, sends one message, and only then can the relay produce the next one.

That is 5 ms of linger plus the round trip, per message. 10,000 messages took almost a minute, which works out to about 5.8 ms each.

**To check your own relay before you change it**, set `StatisticsIntervalMs` on the producer and log what `SetStatisticsHandler` receives. In that JSON, [`int_latency` is the time in the producer's own queue and `rtt` the round trip to the broker](https://github.com/confluentinc/librdkafka/blob/v2.16.0/STATISTICS.md), both in microseconds and listed per broker. Compare their `avg` values: if the first is around 5,000 and the second much lower, it is the linger (from the docs, not tested).

## Pipelining is another 3 to 13 times faster, but can reorder after an outage

The bottom two rows of the table come from a different relay. It queues the whole batch with `ProduceAsync` and then awaits all the delivery reports together, so librdkafka can pack many messages into each request:

```csharp
var deliveries = new Task[batch.Count];
for (var i = 0; i < batch.Count; i++)
{
    deliveries[i] = _producer.ProduceAsync(_options.Topic, ToKafka(batch[i]), ct);
}

try { await Task.WhenAll(deliveries); }
catch { /* rethrown below, in batch order */ }
foreach (var delivery in deliveries) await delivery; // first failure wins; the relay then marks nothing
```

That relay keeps the default `linger.ms`.

With the idempotent producer, messages for one partition stay in order even with several requests in flight. A second test in the repo checks that on a real broker.

**The cost shows up during an outage.** If Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1, queued a moment later, still gets through once the broker is back. The relay sees a failure, keeps the batch unpublished, and publishes N again, now *after* N+1. A consumer that cannot handle that sees `OrderPaid` before `OrderPlaced`.

librdkafka has a setting that sounds like the cure, `enable.gapless.guarantee`. Its [documentation](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) marks it experimental and says that messages failing on `message.timeout.ms` are not covered, which is exactly this case. The repository still sets it when it pipelines, for other failures.

**If order matters only within one order, there is a middle way:** send different orders at the same time, but await each message before you produce the next one of the same order. Then N+1 is never on its way while N can still time out. The gain depends on how many different orders are in a batch. I have not built or measured this.

Because pipelining can reorder, in reliable-orders it is a switch (`Kafka:PipelinedPublish`) and off by default. Turn it on when the sequential relay is too slow and the consumers check a per-entity version, or can otherwise tolerate the rare reordering. The read model in reliable-orders cannot: it refuses an `OrderPaid` that arrives before its `OrderPlaced`.

## On a real network, expect well under 1,000 a second without pipelining

My broker was less than a millisecond away. In production, with brokers in another availability zone and `acks=all` waiting for replicas, a few milliseconds per acknowledged request is common. I did not measure that.

The sequential relay pays that once per message, so expect well under 1,000 messages a second even with `linger.ms=0`. The pipelined relay pays it once per request and barely notices. That is usually the point where pipelining starts to be worth its caveat.

## When 170 a second is a problem: the backlog after an outage

Whether 170 messages a second is enough depends on your traffic. The real problem is catching up. If the relay was stopped for ten minutes at 100 events a second, 60,000 rows are waiting, and 100 new ones still arrive every second. At 170 a second the relay needs about 14 minutes to catch up; at 2,000 it needs about half a minute.

## Checklist

- [ ]  If your relay awaits each `ProduceAsync`, its producer sets `LingerMs = 0` and is not shared.
- [ ]  You know your relay's throughput, measured, and how long it needs to drain the backlog of your longest plausible broker outage.
- [ ]  If you pipeline, your consumers tolerate reordering after a failed send, or `message.timeout.ms` is longer than any outage you expect.
- [ ]  An alert fires when the oldest unpublished outbox row is older than a few minutes.

The full pattern, with the table design, the relay and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). If you already use MassTransit, Wolverine or NServiceBus, their outboxes publish for you; it is still worth checking how they produce to Kafka and what their throughput is under your settings.

Related: [what ProduceAsync does when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html), measured.

Correction, 23 December 2026: the first version did not say that PostgreSQL ran with `fsync` off. The durable measurement is now below the table; the conclusions are the same.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
