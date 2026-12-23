# RabbitMQ consumer timeout in .NET: tested on 4.1 and 4.4, and the late ack that raises no error

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html
- Summary: Tested with RabbitMQ.Client 7 and a 5 s x-consumer-timeout on a quorum queue: RabbitMQ 4.4 redelivered after about 5 s, cancelled the consumer, and the late ack raised no error; 4.1, which checks once a minute, acted after 60 s and closed the whole channel with PRECONDITION_FAILED.

Duong Quang Hung · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerTimeoutTests.cs)

Kafka has [`max.poll.interval.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html); RabbitMQ has the delivery acknowledgement timeout, usually called the consumer timeout. If a consumer holds a message without acknowledging it for longer than the timeout, the broker takes the message back and gives it to another consumer. The default is 30 minutes, so most teams never see it until the day a report job or a batch import runs long. I tested what happens with RabbitMQ.Client 7.3.1 on two broker versions, RabbitMQ 4.1 and 4.4, in [one test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerTimeoutTests.cs) that ran three times on each version with the same timings. The two versions behave very differently.

## The test

A quorum queue declared with `x-consumer-timeout` of 5 seconds, three messages, and two consumers on the same connection. The slow consumer (prefetch 1, manual acks) takes order-1 and holds it, standing in for a handler that is still working. The other consumer acks everything immediately; it gets order-2 and order-3 straight away. Then we wait for order-1 to show up at the other consumer, and the slow consumer acks it late.

```csharp
await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
{
    ["x-queue-type"] = "quorum",
    ["x-consumer-timeout"] = 5000,   // milliseconds; per-queue since RabbitMQ 3.12
});
```

## RabbitMQ 4.4: on time, consumer cancelled, and the late ack raises no error

```
  0.1s slow got order-1, starts working
  5.0s other got order-1 redelivered=True
  5.0s slow consumer unregistered, channel open: True
  6.1s slow acks late: no error (channel still open)
```

About five seconds after the slow consumer received order-1, the broker returned it to the queue and the other consumer received it with `Redelivered = true`. At the same moment the slow consumer's `UnregisteredAsync` event fired while its channel stayed open, and the test never cancels it itself, so this was the broker cancelling the consumer. That matches [the current documentation](https://www.rabbitmq.com/docs/consumers): the consumer is cancelled if the client supports consumer cancel notifications, otherwise its channel is closed.

The dangerous part is the end: **the slow handler's late ack produced no error**, and the channel was still open a second later. AMQP acks get no reply, so the test cannot tell whether the broker applied or discarded it; either way, the handler finished, acked, and as far as its own code could tell, everything worked, while the same order had already been processed by the other consumer. Unless the application handles the cancellation, nothing tells it that this message was handled twice, and a cancelled consumer gets no further deliveries: if it was the instance's only consumer on that queue, the instance keeps running but stops consuming (by definition of a cancel; the test did not wait to observe it).

## RabbitMQ 4.1: checked once a minute, and the whole channel closes

```
  0.0s slow got order-1, starts working
 60.0s slow channel closed: 406 PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out. Timeout value used: 5000 ms.
 60.0s slow consumer unregistered, channel open: False
 60.0s other got order-1 redelivered=True
 60.0s slow acks late: AlreadyClosedException
```

Same test, same 5-second timeout, on RabbitMQ 4.1: the broker acted 60.0 seconds after the channel opened in every run, not after 5. The [older documentation](https://www.rabbitmq.com/docs/3.13/consumers) explains it: whether the timeout should be enforced is evaluated at one minute intervals, and values below one minute are not supported (below five minutes not recommended). So my 5-second value is outside what that behaviour supports; with a realistic value the point is that the timeout can fire up to a minute after it expires. It closed the whole channel with `406 PRECONDITION_FAILED`, which by AMQP semantics ends every consumer on that channel (the test had one), and the late ack failed with `AlreadyClosedException`. The unregistered event fired here too, but because the channel shut down, not because of a cancel.

The current docs also say that from RabbitMQ 4.3 the delivery acknowledgement timeout is supported only by quorum queues, so **classic queues on 4.3 and later have no consumer timeout at all**. I tested only quorum queues, and only versions 4.1 and 4.4, so where exactly between them the behaviour changed I did not measure.

## What to do

- **Know which version and queue type you run**, because the symptom differs completely: a closed channel and an exception on the late ack on 4.1, a cancelled consumer and a late ack with no error on 4.4, and no timeout at all for classic queues on 4.3 and later.
- **Handle consumer cancellation.** In RabbitMQ.Client 7, subscribe to the consumer's `UnregisteredAsync` event (and `ChannelShutdownAsync` for the channel), log it as an error, and either re-subscribe or let the instance restart. Otherwise a long handler can leave an instance running but consuming nothing, on either version: RabbitMQ.Client's automatic recovery restores lost connections, not channels the broker closed or consumers it cancelled.
- **Set the timeout deliberately.** Measure your slowest legitimate handler and set the timeout well above it for that queue, rather than raising the global default for everything. A `consumer-timeout` policy can be changed on existing queues; the `x-consumer-timeout` argument is fixed when the queue is declared. Quorum queues also support a per-consumer timeout. The docs' advice is the same: increase it for consumers that legitimately need longer.
- **Keep handlers idempotent**, because a timeout is one more way for a message to be processed twice, and on 4.4 the slow instance will not notice unless it handles cancellation.

## Checklist

- [ ]  The slowest handler per queue is known and well below that queue's consumer timeout.
- [ ]  Consumer cancellation and channel shutdown are logged and alerted on, and the consumer re-subscribes or the process restarts.
- [ ]  Handlers are idempotent.
- [ ]  Long-running work is not done while holding a delivery: if it takes minutes, accept the message, record the job, ack, and do the work outside the consumer.

Related: [what happens when an async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html), [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The Azure Service Bus version of this problem, measured: [peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html) (10 runs of one message with lock renewal off, then the dead-letter queue).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
