# What a RabbitMQ consumer crash redelivers, and what autoAck loses: tested in .NET

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html
- Summary: With autoAck all 10 messages were gone, despite a prefetch of 5. With manual acks, exactly the 5 held messages came back, marked Redelivered. .NET test.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs)

A consumer process dies: a deploy, an out-of-memory kill, a drained node. What happens to the messages it had already received? **That depends on whether you acknowledge manually** (`autoAck` in `BasicConsumeAsync`) and on the prefetch (`BasicQosAsync`). I put ten messages in a classic queue on RabbitMQ 4.1, set a prefetch of 5, and closed the consumer's connection while it was working:

- **`autoAck: false`: nothing lost.** The 5 messages it was holding came back, marked `Redelivered = true`.
- **`autoAck: true`: everything delivered is gone.** The broker had pushed all 10 despite the prefetch, and none came back.

So use manual acks, ack after the work is done, and make handlers idempotent: one consumer's crash sends back up to a full prefetch of messages.

The [two tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerRedeliveryTests.cs) use RabbitMQ.Client 7.3.1, and the results were identical over two runs. The "crash" is a closed connection. A killed process drops the TCP connection instead, and the broker requeues the same way once it notices, through a heartbeat timeout or a TCP error. The [docs for 4.4](https://www.rabbitmq.com/docs/confirms) describe the same rules; I ran these two tests only on 4.1.

## Manual acks: nothing lost, and the redelivered ones say so

```csharp
await channel.BasicQosAsync(0, prefetchCount: 5, global: false);
consumer.ReceivedAsync += async (_, ea) =>
{
    // the token is cancelled when the client sees that the connection is lost. Pass it on to every database and HTTP call:
    // a handler that hangs and ignores it blocks the reconnect (7.3.0 and later)
    await HandleAsync(ea, ea.CancellationToken);   // on an error: BasicNackAsync with requeue: false (to a DLX), or it stays unacked
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false); // only after the work is done
};
await channel.BasicConsumeAsync(queue, autoAck: false, consumer);
```

In the test, the first consumer acknowledges its first two deliveries and then stops. The broker delivered 7 in total (2 acked, 5 held) and no more: a prefetch of 5 allows five unacknowledged messages. Then the connection closes.

A second consumer then receives **8 messages: the 5 the first one was holding, plus the 3 it never got**. Exactly those 5 arrive with `Redelivered = true` (the test compares the message ids). RabbitMQ's documentation [describes this](https://www.rabbitmq.com/docs/confirms): any delivery that was not acked is requeued when its channel or connection closes.

### The price is duplicates

Some of those 5 may have been fully processed, with only the ack missing. `Redelivered` is a hint, not proof: the docs say only that the message may have been delivered before, not that it was processed. A handler that must not apply a message twice still needs to be [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), and `Redelivered = true` is a good moment to log or check more carefully. The order can change too: another running consumer may already have handled later messages (not tested here).

**A lost connection is enough; the process does not have to die.** The broker requeues the messages, while your handler keeps running. The message is then delivered again, also if the handler finished its work. The late ack may not warn you. In a later local test I cut the connection during a 60-second handler (10 runs per version). With RabbitMQ.Client 7.2.2 the client had already reconnected, and it [dropped the late ack without an error](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.2.2/projects/RabbitMQ.Client/Impl/RecoveryAwareChannel.cs). With 7.3.1 the ack threw `AlreadyClosedException`, because that version [reconnects only after the handler has ended](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#hanging-handler). The messages it had already prefetched go through the handler first too: with five messages of 5 seconds each and a handler that ignored the token, the client was back after 30 seconds, and all five were handled twice (6 of 6 runs). An ack from work that goes on after the handler has returned still raised no error on 7.3.1.

### Quorum queues limit redeliveries to 20

The tests use a classic queue. On a quorum queue, from RabbitMQ 4.0, a crash also counts towards [a delivery limit of 20](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). A message that keeps killing its consumer is then dropped, or dead-lettered if the queue has a dead-letter exchange. The other messages in the prefetch are counted at every crash too, so good messages can be dropped with it. I sent 30 good messages with a prefetch of 30 and cut the connection each time one was finished: after 21 cuts, 9 were dead-lettered, and the work on 8 of them had never started (5 of 5 runs each on 4.1.8 and 4.4.2). So give the queue a dead-letter exchange. A lower prefetch puts fewer messages at risk.

## autoAck: the broker pushes everything, and a crash loses it

```csharp
await channel.BasicConsumeAsync(queue, autoAck: true, consumer); // fire and forget
```

With the same ten messages and the same prefetch of 5, the first consumer receives **all 10**. The prefetch limits unacknowledged messages, and with automatic acknowledgements nothing is unacknowledged; in RabbitMQ's words, ["there is no such limit by definition"](https://www.rabbitmq.com/docs/confirms). Then its connection closes.

The second consumer receives **nothing**. In automatic mode a message counts as delivered as soon as it is sent, so the broker had already removed all ten from the queue. **Whatever the handler had not finished is gone**: if it had completed two, the other eight existed only in the dead process's memory, and nothing on the broker side reports the loss.

It is also why autoAck can overload a consumer: the broker sends as fast as it can, and a slow handler builds an in-memory backlog that a crash then loses. The docs call automatic acknowledgement unsafe, and recommend it only for consumers that can process deliveries efficiently and at a steady rate.

## Choosing a prefetch: throughput against duplicates after a crash

With manual acks, a crash sends back up to the prefetch for each consumer in the process.

- **A lower value** means fewer redeliveries and less memory per consumer. 1 is the most conservative. With slow handlers and several consumers it also [spreads the work better](https://www.rabbitmq.com/tutorials/tutorial-two-dotnet#fair-dispatch): a message waiting in one busy consumer cannot go to an idle one.
- **A higher value** keeps the consumer busy while acks travel back. RabbitMQ's [guidance](https://www.rabbitmq.com/docs/confirms) is that 100 to 300 usually gives optimal throughput without much risk of overwhelming consumers, and that the right value is found by trial for each workload.
- **0 means unlimited.** With manual acks nothing is lost, but a consumer can pile up a large in-memory backlog, and a crash then redelivers all of it at once. [Quorum queues cap the prefetch at 2,000](https://www.rabbitmq.com/docs/confirms).

The prefetch applies to each consumer separately, not to the whole channel. That is what `global: false` asks for; the per-channel mode is deprecated, and disabled by default from RabbitMQ 4.3.

**A prefetch of 5 does not run 5 handlers at once.** By default the .NET client runs one handler at a time per channel, and the other four messages wait in its memory. To run more, set `consumerDispatchConcurrency` in `CreateChannelOptions`, with a prefetch at least as high. You then lose the processing order, and handlers must be thread-safe. The value on `ConnectionFactory` is not enough if you also pass your own `CreateChannelOptions`: its constructor [sets 1 again](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/CreateChannelOptions.cs).

### A deploy does not have to look like a crash

[Cancel the consumer](https://www.rabbitmq.com/docs/consumers#unsubscribing) first, let the running handlers finish and ack, and only then close the channel. Cancelling stops new deliveries, but the messages you already prefetched still go to your handler. With a prefetch of 100 and handlers of one second, one at a time, that can take 100 seconds.

If your shutdown time is shorter, close the channel earlier, and let the handler return at once when `ea.CancellationToken.IsCancellationRequested` is true: closing the channel cancels that token. Without that check, RabbitMQ.Client 7.3.1 [still runs the handler for every message in its memory](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/ConsumerDispatching/AsyncConsumerDispatcher.cs), and `CloseAsync` [waits for that](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/Impl/Channel.cs#L270-L282). Everything not acked goes back to the queue, so a message whose handler was still running is handled twice (from the client source, not tested).

## Checklist

- [ ]  Consumers use `autoAck: false`, unless losing messages is acceptable, and ack only after the work, including database commits, is done.
- [ ]  A prefetch is set explicitly, not left at 0 (unlimited), and chosen with the crash redelivery count in mind.
- [ ]  Handlers are idempotent, because a crash redelivers up to *prefetch* messages per consumer that may already be processed.
- [ ]  Messages that fail repeatedly go to a dead-letter queue instead of being requeued forever.

That last point, and how to retry with a delay, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html); the publishing side is in [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

A consumer that is alive but too slow is handled by a different mechanism, the delivery acknowledgement timeout (from 4.3 only on quorum queues): [RabbitMQ consumer timeout in .NET, tested on 4.1 and 4.4](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).

The Redis Streams version, measured: [a crashed consumer's message stays pending until someone runs XAUTOCLAIM](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
