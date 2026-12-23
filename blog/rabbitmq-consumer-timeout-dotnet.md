# RabbitMQ consumer timeout in .NET: tested on 4.1 and 4.4, and the late ack that raises no error

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html
- Summary: Tested with RabbitMQ.Client 7 and a 5 s x-consumer-timeout on a quorum queue: RabbitMQ 4.4 redelivered after about 5 s, cancelled the consumer, and the late ack raised no error; 4.1, which checks once a minute, acted after 60 s and closed the whole channel with PRECONDITION_FAILED.

Duong Quang Hung · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerTimeoutTests.cs)

A handler holds a RabbitMQ message for longer than the consumer timeout, 30 minutes by default, without acking it. **The broker takes the message back and gives it to another consumer, so it is processed twice.** Whether your code notices depends on the broker version. With a quorum queue, manual acks and RabbitMQ.Client 7.3.1, I measured:

- **RabbitMQ 4.4: quiet.** The broker cancels the consumer when the timeout expires. The channel stays open, and the late ack raises no error.
- **RabbitMQ 4.1: loud.** The broker checks once a minute, then closes the whole channel with `406 PRECONDITION_FAILED`. The late ack throws `AlreadyClosedException`.

The change came in RabbitMQ 4.3, according to its [release notes](https://github.com/rabbitmq/rabbitmq-server/blob/main/release-notes/4.3.0.md). From that version **classic queues have no consumer timeout at all**. I did not test classic queues, 4.2 or 4.3.

**What to do:** set the timeout well above your slowest handler, handle the consumer's cancellation, and [keep handlers idempotent](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#what-to-do).

## The test: a 5-second timeout and a handler that holds one message

A quorum queue has three messages and two consumers on the same connection. The slow consumer (prefetch 1, manual acks) takes order-1 and holds it, like a handler that is still working. The other consumer acks everything immediately, and gets order-2 and order-3 straight away. When order-1 shows up at the other consumer, the slow consumer acks it late.

```csharp
await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
{
    ["x-queue-type"] = "quorum",
    ["x-consumer-timeout"] = 5000,   // milliseconds, per-queue since RabbitMQ 3.12; test value, use well above your slowest handler
});
```

[The same test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerTimeoutTests.cs) ran three times on each version with the same timings.

## RabbitMQ 4.4: on time, consumer cancelled, and the late ack raises no error

```
  0.1s slow got order-1, starts working
  5.0s other got order-1 redelivered=True
  5.0s slow consumer unregistered, channel open: True
  6.1s slow acks late: no error (channel still open)
```

About five seconds after the slow consumer received order-1, the other consumer received it with `Redelivered = true`. At the same moment the slow consumer's `UnregisteredAsync` event fired while its channel stayed open. The test never cancels that consumer, so the broker did. That matches [the current documentation](https://www.rabbitmq.com/docs/consumers): the consumer is cancelled if the client supports consumer cancel notifications, otherwise its channel is closed.

Two things go wrong without an error in your handler:

- **The message is handled twice.** The slow handler finished and acked, and the channel was still open a second later. AMQP acks get no reply, so the test cannot tell whether the broker applied or discarded this one. The other consumer had already processed the same order.
- **The consumer stops consuming.** A cancelled consumer gets no further deliveries. If it was the instance's only consumer on that queue, the process keeps running and does nothing. This follows from what a cancel is; the test did not wait to observe it.

## RabbitMQ 4.1: checked once a minute, and the whole channel closes

```
  0.0s slow got order-1, starts working
 60.0s slow channel closed: 406 PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out. Timeout value used: 5000 ms.
 60.0s slow consumer unregistered, channel open: False
 60.0s other got order-1 redelivered=True
 60.0s slow acks late: AlreadyClosedException
```

With the same 5-second timeout, the broker acted 60.0 seconds after the channel opened in every run. The [older documentation](https://www.rabbitmq.com/docs/3.13/consumers) explains it, and the 4.0, 4.1 and 4.2 docs say the same: the timeout is evaluated at one minute intervals, and values below one minute are not supported (below five minutes not recommended). So my value is outside what 4.1 supports. With a realistic value, expect the timeout to fire up to a minute after it expires.

Closing the channel ends every consumer on it (the test had one). The unregistered event fired here too, but because the channel shut down, not because of a cancel.

## What to do

- **Know which version and queue type you run.** Up to 4.2: a closed channel and an exception on the late ack (measured on 4.1). From 4.3, quorum queues: a cancelled consumer and a late ack with no error (measured on 4.4). From 4.3, classic queues: no timeout at all (from the docs).
- **Handle consumer cancellation.** In RabbitMQ.Client 7, subscribe to the consumer's `UnregisteredAsync` event and the channel's `ChannelShutdownAsync`. Log both. If the connection is still open, re-subscribe or let the instance restart; after a lost connection, recovery restores the consumer itself, and re-subscribing as well gives you two. After a consumer timeout, automatic recovery will not do it for you: it [restores lost connections](https://www.rabbitmq.com/client-libraries/dotnet-api-guide#automatic-recovery-limitations), not channels the broker closed or consumers it cancelled.
- **Or ask for the loud version.** From 4.3.7 and in 4.4, `consumer_timeout_response = close_channel` in `rabbitmq.conf` [closes the channel again](https://github.com/rabbitmq/rabbitmq-server/blob/main/release-notes/4.3.7.md). I did not test this.
- **Set the timeout deliberately.** Measure your slowest legitimate handler and set the timeout well above it for that queue, rather than raising the global default for everything. A `consumer-timeout` policy can be changed on existing queues; the `x-consumer-timeout` argument is fixed when the queue is declared. From 4.3, quorum queues also accept a [timeout per consumer](https://www.rabbitmq.com/docs/quorum-queues#consumer-timeout).
- **Do not count on the dead-letter queue.** From 4.3 a consumer timeout [does not count](https://www.rabbitmq.com/docs/quorum-queues#poison-message-handling) towards the [quorum queue delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). By the docs, a message that is always too slow comes back without end.
- **Keep handlers idempotent.** A timeout is one more way for a message to be processed twice.

## Checklist

- [ ]  The slowest handler per queue is known and well below that queue's consumer timeout.
- [ ]  Consumer cancellation and channel shutdown are logged and alerted on, and the consumer re-subscribes or the process restarts.
- [ ]  Handlers are idempotent.
- [ ]  Long-running work is not done while holding a delivery: if it takes minutes, accept the message, save the job durably, ack, and do the work outside the consumer.

Related: [what happens when an async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html), [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The same problem elsewhere, measured: Kafka's [`max.poll.interval.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), and Azure Service Bus [peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html) (10 runs of one message with lock renewal off, then the dead-letter queue).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
