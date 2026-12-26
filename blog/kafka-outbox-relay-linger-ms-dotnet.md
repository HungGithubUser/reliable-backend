# One line made my .NET Kafka outbox relay over 10 times faster

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html
- Summary: If you await each ProduceAsync, the default linger.ms of 5 ms caps you under 200 msg/s. linger.ms=0 made my outbox relay 14 to 29 times faster.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Your outbox relay is correct: it reads unpublished rows in order, publishes each one, waits for Kafka to confirm, then marks them. But it is stuck at under 200 messages a second. Why?

**Because Confluent.Kafka waits up to 5 ms to fill each batch.** That is the default `linger.ms`. My relay was capped at about **180 messages a second**, with the broker less than a millisecond away. If your relay awaits every `ProduceAsync`, set this on its producer:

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

Changing only `LingerMs` made the relay 14 to 29 times faster, depending on the machine. The ordering and the delivery guarantees are the same. The test suite stayed green, including a test that freezes the broker mid-run and checks that nothing is lost.

Only do this for a producer that really awaits each message. A producer shared with code that fires many messages at once loses the batching that `linger.ms` exists for. Give the relay its own producer instance, as reliable-orders does.

## The numbers: under 200 messages a second, or 2,400 to 5,400

I drained a backlog of 10,000 outbox rows (2,000 orders, 5 events each) into a single Kafka broker with `acks=all` and the idempotent producer. Kafka, PostgreSQL (with durable settings) and the relay shared one machine. These are six runs on GitHub's machines with 4 virtual processors, each setting twice per run:

| Relay | linger.ms | 10,000 messages took | Throughput |
|---|---|---|---|
| Await every message | 5 (default) | 53–57 s | 176–189 msg/s |
| Await every message | 0 | 1.9–4.2 s | 2,400–5,400 msg/s |
| Pipelined, batch of 100 | 5 | 0.78–0.98 s | 10,200–12,800 msg/s |
| Pipelined, batch of 500 | 5 | 0.24–0.35 s | 28,500–42,000 msg/s |

With the default, every machine gave nearly the same rate, because the wait is fixed. Without the wait, the rate depended on the machine.

### What sets the rate once the wait is gone

I took the relay with `linger.ms=0` and batches of 100 rows, and changed one thing at a time. That was six more runs on the same kind of machine, with each case three times per run. I compared the middle times:

- **Other programs kept all processors busy:** it took 10 to 13 times as long. So expect less on a busy machine.
- **Only the producer, no database:** it still took 80 to 92% of the time. So most of the time goes to sending each message and waiting for the broker's answer.
- **Only the database, no broker:** it took 8 to 10% of the time, with commits that wait for the disk. So on these machines, PostgreSQL and its disk are not what holds this relay back.
- **Batches of 10 rows:** 1.4 to 1.8 times as long, because there are more transactions. Batches of 500 made almost no difference.
- **Kafka told to write every message to disk before it answers** (`flush.messages=1`, not the default): two to three times as long.

One check failed. With a database that does not wait for the disk, the relay should be a little faster, but in five of the six runs it took about three times as long. I do not know why, so I conclude nothing from it.

The ratios matter more than my absolute numbers, so run it on your own hardware.

The benchmark is a test in the repo, [RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs), behind an environment variable because it takes two minutes: `ORDERS_BENCH=1 dotnet test tests/Orders.Tests -c Release --filter RelayThroughputBenchmark --logger "console;verbosity=detailed"`.

## Why awaiting each message costs 5 ms

Confluent.Kafka is a wrapper around librdkafka, and librdkafka does not send a message the moment you produce it. It waits up to `linger.ms` for more messages to arrive, so it can send them together in one request. Since librdkafka 1.5.0 that wait is **5 ms** by default. It was 0.5 ms before; the [changelog](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CHANGELOG.md) says the change was made to improve batch sizes and throughput.

For a producer that fires many messages without waiting, 5 ms is a good trade. For a relay that awaits each message, it is not:

```csharp
foreach (var message in batch)
    await producer.ProduceAsync(topic, ToKafka(message), ct);  // waits for the delivery report
```

`ProduceAsync` completes when the broker has acknowledged the message. While the relay awaits it, nothing else is queued, so librdkafka has nothing to batch. It waits out the full 5 ms, sends one message, and only then can the relay produce the next one.

That is 5 ms of linger plus the round trip for every message: 5.3 to 5.7 ms in these runs.

**To check your own relay before you change it**, set `StatisticsIntervalMs` on the producer and log what `SetStatisticsHandler` receives. In that JSON, [`int_latency` is the time in the producer's own queue and `rtt` the round trip to the broker](https://github.com/confluentinc/librdkafka/blob/v2.16.0/STATISTICS.md), both in microseconds and listed per broker. Compare their `avg` values: if the first is around 5,000 and the second much lower, it is the linger (from the docs, not tested).

## Pipelining is another 2 to 15 times faster, but can reorder after an outage

The bottom two rows of the table come from a different relay. It queues the whole batch with `ProduceAsync` and then awaits all the delivery reports together, so librdkafka can pack many messages into each request:

```csharp
var deliveries = new Task[batch.Count];
for (var i = 0; i < batch.Count; i++)
{
    deliveries[i] = _producer.ProduceAsync(_options.Topic, ToKafka(batch[i]), ct);
}

try { await Task.WhenAll(deliveries); }
catch { /* rethrown below, in batch order */ }
foreach (var delivery in deliveries) await delivery; // first failure wins; the relay marks only the rows before it
```

That relay keeps the default `linger.ms`.

With the idempotent producer, messages for one partition stay in order even with several requests in flight. A second test in the repo checks that on a real broker.

**The cost shows up during an outage.** If Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1, queued a moment later, still gets through once the broker is back. The relay sees a failure, marks only the rows before N, and publishes N again, now *after* N+1. A consumer that cannot handle that sees `OrderPaid` before `OrderPlaced`.

librdkafka has a setting that sounds like the cure, `enable.gapless.guarantee`. Its [documentation](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CONFIGURATION.md) marks it experimental and says that messages failing on `message.timeout.ms` are not covered, which is exactly this case. The repository still sets it when it pipelines, for other failures. Such a failure ends the producer, so the repository then builds a new one. In a separate test without that step, one message was too large, and all 5 `ProduceAsync` calls after it failed, in 3 of 3 runs.

**If order matters only within one order, there is a middle way:** send different orders at the same time, but await each message before you produce the next one of the same order. Then N+1 is never on its way while N can still time out. The gain depends on how many different orders are in a batch. I have not built or measured this.

Because pipelining can reorder, in reliable-orders it is a switch (`Kafka:PipelinedPublish`) and off by default. Turn it on only when the sequential relay is too slow and the consumers can tolerate the rare reordering. The read model in reliable-orders cannot: it refuses an `OrderPaid` that arrives before its `OrderPlaced`. A version check is enough only if every event carries the full state: it skips the late message, and [data that only that message carried is lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version).

## On a real network, expect well under 1,000 a second without pipelining

My broker was less than a millisecond away. In production, with brokers in another availability zone and `acks=all` waiting for replicas, a few milliseconds per acknowledged request is common. I did not measure that.

The sequential relay pays that once per message, so expect well under 1,000 messages a second even with `linger.ms=0`. The pipelined relay pays it once per request and barely notices. That is usually the point where pipelining starts to be worth its caveat.

## When 180 a second is a problem: the backlog after an outage

Whether 180 messages a second is enough depends on your traffic. The real problem is catching up. If the relay was stopped for ten minutes at 100 events a second, 60,000 rows are waiting, and 100 new ones still arrive every second. At 180 a second the relay needs about 13 minutes to catch up; at 2,400 it needs about half a minute.

## Checklist

- [ ]  If your relay awaits each `ProduceAsync`, its producer sets `LingerMs = 0` and is not shared.
- [ ]  You know your relay's throughput, measured, and how long it needs to drain the backlog of your longest plausible broker outage.
- [ ]  If you pipeline, your consumers tolerate reordering after a failed send. A `message.timeout.ms` longer than any outage also prevents that reordering, but then the relay's transaction stays open for the whole outage.
- [ ]  An alert fires when the oldest unpublished outbox row is older than a few minutes.

The full pattern, with the table design, the relay and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). If you already use MassTransit, Wolverine or NServiceBus, their outboxes publish for you. Still check how they produce to Kafka, and how fast they are with your settings.

Related: [what ProduceAsync does when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html), measured.

Correction, 25 December 2026: the first title said "from 170 to 4,000 messages a second". That was from two runs on my own machine, with PostgreSQL not waiting for the disk. Six runs on GitHub's machines show that the second number depends on the machine, so the title now gives the gain, and the speeds above are from those runs. Other pages on this site said that a database that waits for its disk halves the rate. The runs above do not support that.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
