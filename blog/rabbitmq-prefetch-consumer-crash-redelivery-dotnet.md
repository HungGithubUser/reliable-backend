# What a RabbitMQ consumer crash redelivers, and what autoAck loses: tested in .NET

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html
- Summary: Tested with RabbitMQ.Client 7 on a real broker: with manual acks and prefetch 5, a crash requeues exactly the 5 held messages, flagged Redelivered; with autoAck the broker pushed all 10 despite prefetch 5, and after the crash none came back. How to choose a prefetch.

Duong Quang Hung · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs)

A consumer process dies: a deploy, an out-of-memory kill, a drained node. What happens to the messages it had already received? **That depends on whether you acknowledge manually** (`autoAck` in `BasicConsumeAsync`) and on the prefetch (`BasicQosAsync`). I put ten messages in a classic queue on RabbitMQ 4.1, set a prefetch of 5, and closed the consumer's connection while it was working:

- **`autoAck: false`: nothing lost.** The 5 messages it was holding came back, marked `Redelivered = true`.
- **`autoAck: true`: everything delivered is gone.** The broker had pushed all 10 despite the prefetch, and none came back.

So use manual acks, ack after the work is done, and make handlers idempotent: one consumer's crash sends back up to a full prefetch of messages.

The [two tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs) use RabbitMQ.Client 7.3.1, and the results were identical over two runs. The "crash" is a closed connection; a killed process drops the TCP connection instead, and the broker requeues the same way once it notices. The [docs for 4.4](https://www.rabbitmq.com/docs/confirms) describe the same rules; I ran only 4.1.

## Manual acks: nothing lost, and the redelivered ones say so

```csharp
await channel.BasicQosAsync(0, prefetchCount: 5, global: false);
consumer.ReceivedAsync += async (_, ea) =>
{
    await HandleAsync(ea);   // on an error: BasicNackAsync with requeue: false (to a DLX), or it stays unacked
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false); // only after the work is done
};
await channel.BasicConsumeAsync(queue, autoAck: false, consumer);
```

In the test, the first consumer acknowledges its first two deliveries and then stops. The broker delivered 7 in total (2 acked, 5 held) and no more: a prefetch of 5 allows five unacknowledged messages. Then the connection closes.

A second consumer then receives **8 messages: the 5 the first one was holding, plus the 3 it never got**. Exactly those 5 arrive with `Redelivered = true` (the test compares the message ids). RabbitMQ's documentation [describes this](https://www.rabbitmq.com/docs/confirms): any delivery that was not acked is requeued when its channel or connection closes. In a real crash the broker first has to notice, through a heartbeat timeout or a TCP error.

### The price is duplicates

Some of those 5 may have been fully processed, with only the ack missing. `Redelivered` is a hint, not proof: the docs say only that the message may have been delivered before, not that it was processed. A handler that must not apply a message twice still needs to be [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), and `Redelivered = true` is a good moment to log or check more carefully.

### Quorum queues limit failed deliveries to 20

The tests use a classic queue. On a quorum queue, from RabbitMQ 4.0, a crash also counts towards [a delivery limit of 20](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). A message that keeps killing its consumer is then dropped, or dead-lettered if the queue has a dead-letter exchange.

## autoAck: the broker pushes everything, and a crash loses it

```csharp
await channel.BasicConsumeAsync(queue, autoAck: true, consumer); // fire and forget
```

With the same ten messages and the same prefetch of 5, the first consumer receives **all 10**. The prefetch limits unacknowledged messages, and with automatic acknowledgements nothing is unacknowledged; in RabbitMQ's words, ["there is no such limit by definition"](https://www.rabbitmq.com/docs/confirms). Then its connection closes.

The second consumer receives **nothing**. In automatic mode a message counts as delivered as soon as it is sent, so the broker had already removed all ten from the queue. **Whatever the handler had not finished is gone**: if it had completed two, the other eight existed only in the dead process's memory, and nothing on the broker side reports the loss.

It is also why autoAck can overload a consumer: the broker sends as fast as it can, and a slow handler builds an in-memory backlog that a crash then loses. The docs call automatic acknowledgement unsafe, and recommend it only for consumers that can process deliveries efficiently and at a steady rate.

## Choosing a prefetch: throughput against duplicates after a crash

With manual acks, a process with several consumers sends back up to that many times the prefetch.

- **A lower value** means fewer redeliveries and less memory per consumer. 1 is the most conservative.
- **A higher value** keeps the consumer busy while acks travel back. RabbitMQ's [guidance](https://www.rabbitmq.com/docs/confirms) is that 100 to 300 usually gives optimal throughput without much risk of overwhelming consumers, and that the right value is found by trial for each workload.
- **0 means unlimited.** With manual acks nothing is lost, but a consumer can pile up a large in-memory backlog, and a crash then redelivers all of it at once. [Quorum queues cap the prefetch at 2,000](https://www.rabbitmq.com/docs/confirms).

The prefetch applies to each consumer separately, not to the whole channel. That is what `global: false` asks for; the per-channel mode is deprecated, and disabled by default from RabbitMQ 4.3.

A deploy does not have to look like a crash. [Cancel the consumer](https://www.rabbitmq.com/docs/consumers#unsubscribing) first, let the running handlers finish and ack, and only then close the channel.

## Checklist

- [ ]  Consumers use `autoAck: false`, unless losing messages is acceptable, and ack only after the work, including database commits, is done.
- [ ]  A prefetch is set explicitly, not left at 0 (unlimited), and chosen with the crash redelivery count in mind.
- [ ]  Handlers are idempotent, because a crash redelivers up to *prefetch* messages per consumer that may already be processed.
- [ ]  Messages that fail repeatedly go to a dead-letter queue instead of being requeued forever.

That last point, and how to retry with a delay, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html); the publishing side is in [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

A consumer that is alive but too slow is handled by a different mechanism, the delivery acknowledgement timeout (from 4.3 only on quorum queues): [RabbitMQ consumer timeout in .NET, tested on 4.1 and 4.4](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).

The Redis Streams version, measured: [a crashed consumer's message stays pending until someone runs XAUTOCLAIM](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
