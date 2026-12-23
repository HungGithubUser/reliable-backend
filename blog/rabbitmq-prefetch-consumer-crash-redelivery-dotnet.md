# What a RabbitMQ consumer crash redelivers, and what autoAck loses: tested in .NET

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html
- Summary: Tested with RabbitMQ.Client 7 on a real broker: with manual acks and prefetch 5, a crash requeues exactly the 5 held messages, flagged Redelivered; with autoAck the broker pushed all 10 despite prefetch 5, and after the crash none came back. How to choose a prefetch.

Duong Quang Hung · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs)

A consumer process dies: a deploy, an out-of-memory kill, a node drained. What happens to the messages it had already received depends on two settings in `BasicConsumeAsync` and `BasicQosAsync`: whether you acknowledge manually, and the prefetch. I tested both on a real broker with RabbitMQ.Client 7.3.1 and RabbitMQ 4.1, in [two tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs), with ten messages in a queue and a "crash" simulated by closing the consumer's own connection without acknowledging. A killed process drops the TCP connection instead of closing it politely; the broker requeues the same way, but only once it notices. Results were identical over two runs.

## Manual acks: nothing lost, and the redelivered ones say so

```csharp
await channel.BasicQosAsync(0, prefetchCount: 5, global: false);
consumer.ReceivedAsync += async (_, ea) =>
{
    await HandleAsync(ea);
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false); // only after the work is done
};
await channel.BasicConsumeAsync(queue, autoAck: false, consumer);
```

The first consumer acknowledges its first two deliveries and then stops acknowledging, standing in for a handler that dies mid-work. With a prefetch of 5 the broker keeps exactly five unacknowledged messages in flight: it delivered 7 in total (2 acked, 5 held) and no more. Then the channel closes.

A second consumer then receives **8 messages: the 5 the first one was holding, plus the 3 it never got**, and exactly those 5 (the test compares the message ids) arrive with `Redelivered = true`. Nothing is lost. RabbitMQ's documentation [describes this](https://www.rabbitmq.com/docs/confirms): any delivery that was not acked is requeued when its channel or connection closes. In a real crash the broker first has to notice the connection is gone, which takes a heartbeat timeout or a TCP error, so the requeue is not instant.

The price is duplicates: some of those 5 may have been fully processed, with only the ack missing. `Redelivered` is a hint, not proof; the docs say only that the message may have been delivered before, not that it was processed. A handler that must not apply a message twice still needs to be [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), and `Redelivered = true` is a good moment to log or check more carefully.

## autoAck: the broker pushes everything, and a crash loses it

```csharp
await channel.BasicConsumeAsync(queue, autoAck: true, consumer); // fire and forget
```

Same ten messages, same prefetch of 5, but with `autoAck: true`. The first consumer receives **all 10**, despite the prefetch of 5: with automatic acknowledgements there is no limit on unacknowledged messages, because nothing is unacknowledged; in RabbitMQ's words, ["there is no such limit by definition"](https://www.rabbitmq.com/docs/confirms). Then its connection closes.

The second consumer receives **nothing**. In automatic mode a message counts as delivered as soon as it is sent, so the broker had already removed all ten from the queue. **Whatever the handler had not finished is gone**: if it had completed two, the other eight existed only in the dead process's memory, and nothing on the broker side reports the loss. The docs call automatic acknowledgement unsafe for that reason, and recommend it only for consumers that can process deliveries efficiently and at a steady rate.

It is also why autoAck can overload a consumer: the broker sends as fast as it can, and a slow handler builds an in-memory backlog. Every message in that backlog is a message a crash loses.

## Choosing a prefetch

With manual acks, the prefetch is the upper bound on how many messages a crash sends back per consumer (a process with several consumers returns up to that many times the prefetch), and so on how many duplicates it can produce. A lower value means fewer redeliveries and less memory per consumer; a higher value keeps the consumer busy while acks travel back. RabbitMQ's [guidance](https://www.rabbitmq.com/docs/confirms) is that values from 100 to 300 usually give optimal throughput without much risk of overwhelming consumers, that 1 is the most conservative, and that the right value is found by trial for each workload. A prefetch of 0 means unlimited: nothing is lost with manual acks, but a consumer can pile up a large in-memory backlog, and a crash then redelivers all of it at once. [Quorum queues cap the prefetch at 2,000](https://www.rabbitmq.com/docs/confirms) (the tests use a classic queue).

One RabbitMQ-specific detail: the prefetch applies to each consumer separately, not to the whole channel, which is what `global: false` asks for anyway; the per-channel mode is deprecated, and disabled by default from RabbitMQ 4.3.

## Checklist

- [ ]  Consumers use `autoAck: false`, unless losing messages is acceptable, and ack only after the work, including database commits, is done.
- [ ]  A prefetch is set explicitly, not left at 0 (unlimited), and chosen with the crash redelivery count in mind.
- [ ]  Handlers are idempotent, because a crash redelivers up to *prefetch* messages per consumer that may already be processed.
- [ ]  Messages that fail repeatedly go to a dead-letter queue instead of being requeued forever.

That last point, and how to retry with a delay, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html); the publishing side is in [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

A consumer that is alive but too slow is handled by a different mechanism, the delivery acknowledgement timeout: [RabbitMQ consumer timeout in .NET, tested on 4.1 and 4.4](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).

The Redis Streams version, measured: [a crashed consumer's message stays pending until someone runs XAUTOCLAIM](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
