# One line took my .NET outbox relay from 170 to 4,000 Kafka messages a second

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html
- Summary: An outbox relay that awaits each Confluent.Kafka ProduceAsync pays librdkafka's default linger.ms of 5 ms per message. Measured in .NET: 170 msg/s with the default, about 4,000 with linger.ms=0, 12,000 to 46,000 pipelined, and the ordering catch that comes with pipelining.

Duong Quang Hung · 16 December 2026 · Measured with Confluent.Kafka 2.16 against Confluent Platform 7.7.1 (Apache Kafka 3.7) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

The outbox relay in my sample service did everything the articles tell you to: read unpublished rows in order, publish each one, wait for Kafka to confirm, then mark them. It was correct. It was also capped at about **170 messages a second** with the broker less than a millisecond away, and one setting explained almost all of it.

## The numbers

I drained a backlog of 10,000 outbox rows (2,000 orders, 5 events each) into a single Kafka broker with `acks=all` and the idempotent producer. Kafka and PostgreSQL ran in local Docker containers on a 16-core Windows machine (WSL 2), so the network round trip was well under a millisecond. Two runs per setting:

| Relay | linger.ms | 10,000 messages took | Throughput |
|---|---|---|---|
| Await every message | 5 (default) | 57–59 s | 169–176 msg/s |
| Await every message | 0 | 2.2–2.7 s | 3,700–4,500 msg/s |
| Pipelined, batch of 100 | 5 | 0.77–0.82 s | 12,200–13,100 msg/s |
| Pipelined, batch of 500 | 5 | 0.22–0.24 s | 41,200–46,100 msg/s |

The benchmark is a test in the repo, [RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs), behind an environment variable because it takes two minutes: `ORDERS_BENCH=1 dotnet test -c Release --filter RelayThroughputBenchmark`. Run it on your own hardware; the ratios matter more than my absolute numbers.

## Why awaiting each message costs 5 ms

Confluent.Kafka is a wrapper around librdkafka, and librdkafka does not send a message the moment you produce it. It waits up to `linger.ms` for more messages to arrive, so it can send them together in one request. Since librdkafka 1.5.0 that wait is **5 ms** by default (it was 0.5 ms before; the changelog says the change was made to improve batch sizes and throughput).

For a producer that fires many messages without waiting, 5 ms is a good trade. A relay that does this is a different case:

```csharp
foreach (var message in batch)
    await producer.ProduceAsync(topic, ToKafka(message), ct);  // waits for the delivery report
```

`ProduceAsync` completes when the broker has acknowledged the message. While the relay awaits it, nothing else is queued, so librdkafka has nothing to batch: it waits out the full 5 ms, sends one message, and only then can the relay produce the next one. That is 5 ms of linger plus the round trip, per message. 10,000 messages took almost a minute, which works out to about 5.8 ms each.

## The one-line fix

```csharp
new ProducerConfig
{
    BootstrapServers = options.BootstrapServers,
    Acks = Acks.All,
    EnableIdempotence = true,
    LingerMs = 0,   // this producer awaits every message: there is never a second one to batch
}
```

Same code, same ordering, same delivery guarantees: about 20 times faster. Nothing else about the relay changed, and the test suite (including a test that freezes the broker mid-run and checks nothing is lost) stayed green.

Only do this for a producer that really awaits each message. A producer shared with code that fires many messages at once loses the batching that `linger.ms` exists for; give the relay its own producer instance, as reliable-orders does.

## Should you pipeline instead?

The bottom two rows of the table come from a different relay: it queues the whole batch with `ProduceAsync` and then awaits all the delivery reports together, so librdkafka can pack many messages into each request. That is another 3 to 10 times faster, and with the idempotent producer, messages for one partition stay in order even with several requests in flight. A second test in the repo checks that on a real broker.

The cost shows up during an outage. If Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1, queued a moment later, still gets through once the broker is back. The relay sees a failure, keeps the batch unpublished, and publishes N again, now *after* N+1. A consumer that cannot handle that sees `OrderPaid` before `OrderPlaced`.

librdkafka has a setting that sounds like the cure, `enable.gapless.guarantee`. Its documentation marks it experimental and says that messages failing on `message.timeout.ms` are not covered, which is exactly this case. So in reliable-orders, pipelining is a switch (`Kafka:PipelinedPublish`) and off by default. Turn it on when the sequential relay is too slow and the consumers check a per-entity version, or can otherwise tolerate the rare reordering.

## What changes on a real network

My broker was less than a millisecond away. In production, with brokers in another availability zone and `acks=all` waiting for replicas, a few milliseconds per acknowledged request is common. The sequential relay pays that once per message, so expect well under 1,000 messages a second even with `linger.ms=0`, while the pipelined relay pays it once per request and barely notices. That is usually the point where pipelining starts to be worth its caveat.

Whether 170 messages a second is a problem depends on your traffic, of course. The real problem is the backlog after an outage: if the relay was stopped for ten minutes at 100 events a second, 60,000 rows are waiting. At 170 a second the relay needs six minutes to catch up; at 4,000 it needs fifteen seconds.

## Checklist

- [ ]  If your relay awaits each `ProduceAsync`, its producer sets `LingerMs = 0` and is not shared.
- [ ]  You know your relay's throughput, measured, and how long it needs to drain the backlog of your longest plausible broker outage.
- [ ]  If you pipeline, your consumers tolerate reordering after a broker timeout, or `message.timeout.ms` is longer than any outage you expect.
- [ ]  An alert fires when the oldest unpublished outbox row is older than a few minutes.

The full pattern, with the table design, the relay and the idempotent consumer, is in [The outbox pattern in .NET without a framework](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). If you already use MassTransit, Wolverine or NServiceBus, their outboxes publish for you; it is still worth checking how they produce to Kafka and what their throughput is under your settings.

Related: [what ProduceAsync does when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html), measured.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
