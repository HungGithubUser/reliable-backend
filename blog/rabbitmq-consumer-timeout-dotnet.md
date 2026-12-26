# RabbitMQ consumer timeout in .NET: tested on 4.1 and 4.4, and the late ack that raises no error

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html
- Summary: On a quorum queue, RabbitMQ 4.1 closes the channel when an ack is too late (30 min by default). 4.4 redelivers, and the late ack raises no error.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 and 4.4 (Testcontainers) · [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/ConsumerTimeoutTests.cs)

A handler holds a RabbitMQ message for longer than the consumer timeout, 30 minutes by default, without acking it. **The broker takes the message back and gives it to another consumer, so it is processed twice.** Whether your code notices depends on the broker version. With a quorum queue, manual acks and RabbitMQ.Client 7.3.1, I measured:

- **RabbitMQ 4.4: quiet.** The broker cancels the consumer when the timeout expires. The channel stays open, and the late ack raises no error. That is with prefetch 1; [with a higher prefetch](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#prefetch-above-1) the channel can still close.
- **RabbitMQ 4.1: loud.** The broker checks once a minute, then closes the whole channel with `406 PRECONDITION_FAILED`. The late ack throws `AlreadyClosedException`.

**What to do:** set the timeout well above your slowest handler times the prefetch, handle the consumer's cancellation, and [keep handlers idempotent](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#what-to-do). If the work itself takes many minutes, do not hold the message that long: save the job in your database, ack, and do the work outside the consumer (advice, not part of these tests).

The behaviour changed in RabbitMQ 4.3, according to its [release notes](https://github.com/rabbitmq/rabbitmq-server/blob/main/release-notes/4.3.0.md). From that version **classic queues have no consumer timeout at all**. That held on 4.3.7 and 4.4.2. RabbitMQ 4.2.9 behaved like 4.1, on quorum and on classic queues, and 4.3.9 like 4.4 on a quorum queue, in 3 of 3 runs each.

## The test: a 5-second timeout and a handler that holds one message

A quorum queue has three messages and two consumers on the same connection. The slow consumer (prefetch 1, manual acks) takes order-1 and holds it, like a handler that is still working. The other consumer acks everything immediately, and gets order-2 and order-3 straight away. When order-1 shows up at the other consumer, the slow consumer acks it late.

```csharp
await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
{
    ["x-queue-type"] = "quorum",
    ["x-consumer-timeout"] = 5000,   // milliseconds, per-queue since RabbitMQ 3.12; test value, use well above your slowest handler times the prefetch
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

**Do not count on the broker log either.** When 4.1 closes the channel, it logs a warning that the consumer "has timed out waiting for a consumer acknowledgement". In 4.4 that warning is [only in the code that closes the channel](https://github.com/rabbitmq/rabbitmq-server/blob/v4.4.2/deps/rabbit/src/rabbit_channel.erl#L2936-L2984), not in the code that cancels the consumer. An alert on that log line can go silent after an upgrade (from the 4.1.8 and 4.4.2 source, not tested).

### With prefetch above 1, the channel can still close

The test above uses prefetch 1, and its handler returns at once. I ran 4.4.2 again with handlers that really take their time, a 5-second timeout and 45 seconds of watching. Each case gave the same result in 3 of 3 runs:

- **Prefetch 5, 30 messages, 2 seconds each:** the broker closed the channel after 7 seconds with `406 PRECONDITION_FAILED`, and the next ack threw `AlreadyClosedException`. The first timeout, at 5 seconds, cancels the consumer. A message delivered at 2 seconds, after the first ack, times out at 7. By then the consumer is gone, so the broker closes the channel (the reason is from the [source code](https://github.com/rabbitmq/rabbitmq-server/blob/v4.4.2/deps/rabbit/src/rabbit_channel.erl#L2936); it fits the times).
- **Prefetch 20, 20 messages, 7 seconds each:** no error at all. The consumer kept handling messages it no longer owned, and `UnregisteredAsync` had not fired after 45 seconds.
- **Prefetch 1, 7 or 25 seconds:** no error, but `UnregisteredAsync` fired only when the handler was done, not at the timeout.

So do not count on `UnregisteredAsync` as an early warning: by default RabbitMQ.Client runs one callback at a time, and the event waits behind the running handler and the messages already in the client's buffer. `consumer.IsRunning` changes only at that moment too (from the source). Alert on the broker side: on a queue with fewer consumers than you run.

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

- **Know which version and queue type you run.**
  - Up to 4.2: a closed channel and an exception on the late ack (measured on 4.1 and 4.2).
  - From 4.3, quorum queues: a cancelled consumer and a late ack with no error, but with a prefetch above 1 the channel can still close (both measured on 4.4, the first also on 4.3).
  - From 4.3, classic queues: no timeout at all. On 4.3.7 and 4.4.2 a held message stayed unacked for the 4 minutes I watched, with a 1-minute timeout in `rabbitmq.conf` or in a policy.
- **Check your declares before you upgrade to 4.3 or later.** I tested upgrades from 4.1 and from 4.2 with queues that have `x-consumer-timeout`, in 9 runs.
  - **Classic queue: you can remove the argument from the code**, before or after the upgrade, without recreating the queue. An existing queue kept its messages, and the broker accepted the declare with and without the argument. But declaring a **new** classic queue with it, for example in a new environment, fails with `PRECONDITION_FAILED` on 4.3.7 and 4.4.2.
  - **Quorum queue: keep the argument, with exactly the same value.** RabbitMQ 4.1 and 4.2 accepted a declare with another value or without the argument; after the upgrade the same declare failed with `PRECONDITION_FAILED`. Before the upgrade, compare the code with `rabbitmqctl list_queues name arguments` (add `-p` for another virtual host), and change the code to what the queue has.
- **Handle consumer cancellation.** In RabbitMQ.Client 7, subscribe to the consumer's `UnregisteredAsync` event and the channel's `ChannelShutdownAsync`. Log both, but expect `UnregisteredAsync` [only after the running handler](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html#prefetch-above-1) and any buffered messages. If the connection is still open, re-subscribe or let the instance restart: automatic recovery [restores lost connections](https://www.rabbitmq.com/client-libraries/dotnet-api-guide#automatic-recovery-limitations), not channels the broker closed or consumers it cancelled. After a lost connection it restores the consumer itself, and re-subscribing as well gives you two. A closed channel fires both events, so re-subscribe only once. **Do not open the new channel inside these event handlers.** While a channel closes, the client reads nothing from the connection until they return, so the open times out after `ContinuationTimeout`, 20 seconds by default. I tested this on 4.1.8 with client 7.3.1, 3 runs for each event: every open failed after 20 seconds, and a healthy consumer on the same connection got nothing in that time. Only set a signal there, and let a background task re-subscribe: in 3 of 3 runs the new channel opened at once and the healthy consumer had no gap. (When 4.4.2 only cancelled the consumer, with prefetch 1, opening a channel inside `UnregisteredAsync` worked. The background task is right in both cases.) `UnregisteredAsync` also fires after your own `BasicCancelAsync`: do not re-subscribe then. **If you open a new channel, never ack a message from the old channel on it.** Delivery tags start at 1 again on every channel: in a separate test on 4.1, an old tag removed another message that nobody had handled, without an error, in 5 of 5 runs. If the new channel does not have that tag, the broker closes it with `unknown delivery tag`.
- **Pass `ea.CancellationToken` to your work.** When the broker closes a channel, the client waits for the handler that still runs on it. Until that handler ends, it reads nothing for the other channels of the connection. In a later test on 4.1.8, a handler that ignored the token stopped a healthy queue on the same connection for about 40 seconds, and opening a new channel timed out (3 of 3 runs each with client 7.2.2 and 7.3.1). With the token, the handler stopped at once and the healthy queue had no gap. When the broker only cancels the consumer, as 4.4 does with prefetch 1, the token is not cancelled.
- **With MassTransit, pass `context.CancellationToken`.** I tested 8.5.13 with a handler that ignored it, 5 runs per case. On 4.1.8, the other endpoint of the bus received nothing and publishing from that bus failed, until the slow handler ended. When it never ended, that took about 4 minutes, and the slow endpoint did not come back. On 4.4.2 only the slow endpoint stopped, until its handler ended. With the token, it was consuming again after about a second. **The exception is 4.4 with `PrefetchCount` or `ConcurrentMessageLimit` at 1:** the token was not cancelled there, so give the work its own deadline, below the consumer timeout.
- **Or ask for the loud version.** From 4.3.7 and in 4.4, `consumer_timeout_response = close_channel` in `rabbitmq.conf` [closes the channel again](https://github.com/rabbitmq/rabbitmq-server/blob/main/release-notes/4.3.7.md). On both 4.3.7 and 4.4.2, with a 5-second timeout, the channel closed after 5 seconds and the late ack threw `AlreadyClosedException`, in 3 of 3 runs.
- **Set the timeout deliberately.** Measure your slowest legitimate handler and multiply it by the prefetch (divide by the number of handlers that run at once). The clock starts when the broker sends the message, so it also runs while the message waits in your process. With a 60-second timeout and 10-second handlers, prefetch 20 hit the timeout in 3 of 3 runs on both 4.1 and 4.4; prefetch 1 never did. Set that queue's timeout well above the result of the multiplication, rather than raising the global default for everything. For slow handlers, a prefetch of 1 is simplest.
- **Prefer a `consumer-timeout` policy.** You can change it on existing queues. The `x-consumer-timeout` argument is fixed when the queue is declared, and a policy cannot raise it afterwards: the smaller value wins (tested on 4.1.8 and 4.4.2). Only one policy applies to a queue, so add the key to the policy it already has. From 4.3, restart the consumers after a change: they read the timeout when they subscribe. On 4.4.2, a running consumer kept the old timeout in 3 of 3 runs; on 4.1.8 the new value applied to it.
- **Or set the timeout for one slow consumer.** From 4.3, quorum queues also accept a [timeout per consumer](https://www.rabbitmq.com/docs/quorum-queues#consumer-timeout): the argument `x-consumer-timeout` on `BasicConsumeAsync`. On 4.4.2 it overrode the queue argument, with a higher and with a lower value, and it raised the value of a policy, in every run. On 4.1.8 it was ignored without an error.
- **Do not count on the dead-letter queue.** From 4.3 a consumer timeout [does not count](https://www.rabbitmq.com/docs/quorum-queues#poison-message-handling) towards the [quorum queue delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). In my test on 4.3.9 and 4.4.2, a message that was never acked came back until the test stopped it after 12 deliveries, with a delivery limit of 2. So give the handler its own deadline, well below the timeout. When it passes, nack with `requeue: false`, on a queue with a dead-letter exchange.
- **Keep handlers idempotent.** A timeout is one more way for a message to be processed twice.

## Checklist

- [ ]  The slowest handler per queue, times the prefetch, is known and well below that queue's consumer timeout.
- [ ]  Consumer cancellation and channel shutdown are logged and alerted on, and the consumer re-subscribes or the process restarts.
- [ ]  Handlers are idempotent.
- [ ]  Work that takes minutes is not done while holding a delivery: the job is saved durably, the message is acked, and the work is done outside the consumer.

Related: [what happens when an async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html), [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

The same problem elsewhere, measured: Kafka's [`max.poll.interval.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), and Azure Service Bus [peek-lock with a slow handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html) (10 runs of one message with lock renewal off, then the dead-letter queue).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
