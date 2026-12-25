# RabbitMQ.Client 7: what happens to a message when your async handler throws

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Updated: 2026-12-25
- Tested: Measured with a RabbitMQ 4.1 Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html
- Summary: In RabbitMQ.Client 7 the message is not retried or dead-lettered; with prefetch 1 the consumer stalls. Catch, then ack, nack or reject on every path.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 23 December 2026 · Measured with [a RabbitMQ 4.1 Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs)

You consume with `AsyncEventingBasicConsumer` and `autoAck: false` in RabbitMQ.Client 7, and one message makes your `ReceivedAsync` handler throw. Does the broker retry it? Does it go to a dead-letter queue? Does the consumer stop?

**The message just stays unacknowledged.** It is not retried and not dead-lettered, and it holds a prefetch slot until the channel closes. With prefetch 1, the consumer then receives nothing more, and nothing looks broken.

**The fix: [catch inside the handler, and ack, nack or reject on every path](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html#fix).**

**Is this your problem?** Look at the queue twice, a minute apart:

```
rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
```

| What you see | What it means |
|---|---|
| Unacknowledged never goes back to 0, even when the queue is quiet, and the consumer is still there | A handler threw, or is still busy. This post is about the first case. |
| The same, but unacknowledged is at the prefetch value (times the number of consumers) and ready grows | Every slot is taken, so the consumers receive nothing more. |
| Consumers is 0, ready grows | The consumer is gone. One cause is [the consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html). Another is a reconnect that got stuck, [fixed in RabbitMQ.Client 7.3.0](https://github.com/rabbitmq/rabbitmq-dotnet-client/issues/1871). From 7.3.0, [a handler that never ends](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html#hanging-handler) blocks the reconnect too. |
| The same message comes back again and again | Something requeues it: [a nack or reject with `requeue: true`](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). |

**To get going again now,** restart the consumer. When its connection closes, the stuck message goes back to the queue. But it goes back to its old place if possible, so with the same bug it will block the consumer again. Deploy the fix with the restart, but first give the queue [a dead-letter exchange](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html): without one, the fix deletes the stuck message when it fails again.

I tested this with RabbitMQ.Client 7.3.1 against `rabbitmq:4.1-alpine`, on a classic queue, in [five tests (12 cases)](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs). The broker's consumer timeout (30 minutes by default) can also release the message, but [not on every version and queue type](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html#timeout).

## What happens when the handler throws

The handler threw, with no ack or nack in it. Five seconds later, in every run:

- The message is **unacked**: `rabbitmqctl list_queues` shows `messages_ready = 0` and `messages_unacknowledged = 1`.
- It is **not requeued and not redelivered** while the channel stays open: one delivery in the 5-second window.
- The **channel stays open**; there is no `ChannelShutdownAsync` event.
- `CallbackExceptionAsync` fires **once, on the channel**, with the `InvalidOperationException` and the handler's message. The connection's `CallbackExceptionAsync` did not fire.

When the **channel or the connection closes**, the message goes back to ready (unacked 1 to 0, ready 0 to 1). A new consumer then receives it with `Redelivered = true`.

So an exception in the handler is not a negative acknowledgement. From the broker's side, the consumer is still working on the message.

The client's source shows why. [The dispatcher in 7.3.1](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/ConsumerDispatching/AsyncConsumerDispatcher.cs) catches the exception, raises `CallbackExceptionAsync`, and takes the next delivery. It sends nothing to the broker.

The RabbitMQ docs say that exceptions in a consumer ["should be logged, collected and ignored"](https://www.rabbitmq.com/docs/consumers#exceptions). With manual acks, that is only half of the job: you must also ack, nack or reject the message.

## With prefetch 1, one bad message stops the consumer

An unacked message counts against the consumer's prefetch limit (one consumer per channel here, `BasicQosAsync` with `global: false`). What that does depends on the prefetch value:

| Prefetch | Queue | Result |
|---|---|---|
| 1 | poison first, then 2 ok messages | After 5 s: only the poison message was delivered. ready = 2, unacked = 1. The consumer is stalled. After closing the channel: ready = 3, unacked = 0. |
| 3 | poison, then 5 ok messages | All 5 ok messages were handled. The poison message holds one slot (unacked = 1). |
| 10 | poison, then 2 ok messages | Both ok messages were delivered and handled. The poison message stays unacked. |

With prefetch 1, there was no further delivery for the 5 seconds I watched, nothing was logged, and the process looks healthy. Only closing the channel freed it.

With a larger prefetch the queue keeps moving, which hides the problem. Each further poison message takes one more slot. I tested that separately, with prefetch 3. Two poison messages left one slot, and all 5 good messages behind them were handled. With three, the consumer was fully stalled: none of the 5 was delivered in the 30 seconds I watched, and the channel stayed open (3 of 3 runs on 4.1.8 and on 4.4.2).

## What to do

**Catch inside the handler and settle the message yourself.** On failure, call `BasicNackAsync(deliveryTag, multiple: false, requeue: false)`, or `BasicRejectAsync(deliveryTag, requeue: false)`. With `requeue: false`, the queue needs a dead-letter exchange: without one, the broker drops the message. See [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).

This sketch is not part of the linked test file. I ran it in a separate test, together with the wait queue and the parking step from the dead-letter post, with a wait of 200 ms instead of 1 second. Of 12 messages, the 9 that can succeed were handled once, the 3 that always fail were parked after 3 attempts, and nothing was left unacked:

```
consumer.ReceivedAsync += async (_, ea) =>
{
    try
    {
        await HandleAsync(ea, ea.CancellationToken);
    }
    catch (OperationCanceledException) when (ea.CancellationToken.IsCancellationRequested)
    {
        return;   // the channel is closing: no nack, the broker requeues the message
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Handler failed for {MessageId}", ea.BasicProperties.MessageId);
        try
        {
            // to the DLX if the queue has one; no token here, a cancelled one would skip the nack
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
        }
        catch (Exception nackEx)
        {
            // channel already closed: the broker requeues the message anyway
            logger.LogWarning(nackEx, "Nack failed for {MessageId}", ea.BasicProperties.MessageId);
        }
        return;
    }
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);   // outside the try: never nack after an ack
};
```

**Shutdown is not a failure.** If the handler throws because `ea.CancellationToken` was cancelled, return without a nack: closing the channel puts the message back in the queue. A nack at that moment does not help. In a separate test I closed the channel while a handler waited on that token. A handler that nacked on every exception got `AlreadyClosedException` or no error at all, and in every run the message was requeued, not dead-lettered. If your handler also stops on the host's own stopping token, return without a nack there too: the channel can still be open then, and a nack without requeue would dead-letter a good message.

**Decide what a transient failure should do before you copy this.** As printed, every message goes to the dead-letter queue while your database is down. A nack with `requeue: true` puts the message straight back and can loop on a message that will never succeed, so a delayed retry path or a retry count is usually safer than a bare requeue. On quorum queues the default delivery limit of 20 bounds such a loop from RabbitMQ 4.0 to 4.2. From 4.3 a nack is not counted, so it loops without end; a reject with requeue still counts. See [the quorum queue delivery limit post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html).

- **Do not use `CallbackExceptionAsync` as error handling.** It is a good place to log, because it fires once per throw and carries the exception. But by then the message is already stuck, and logging does not release it. If you use tracing, version 7.3.0 and later also [marks the delivery's trace span as failed](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/ConsumerDispatching/AsyncConsumerDispatcher.cs).
- **Still on version 6?** There the event is called `CallbackException`, and [a bug report on 6.2.1](https://github.com/rabbitmq/rabbitmq-dotnet-client/issues/1038) says that it never fired for async consumers. The issue was closed as fixed in 7.0.0.
- **Watch unacked, not only ready.** A stuck message shows as an `unacked` count that does not go back to 0 when the queue is quiet. Ready can stay at 0 until every slot is taken, and only then grows. With prefetch 1, the first throw is enough for that.
- **Keep handlers idempotent.** When the stuck message is released, it comes back with `Redelivered = true`, possibly to a consumer that has seen it before. See [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html).

## The consumer timeout may release the message, after 30 minutes

RabbitMQ has a delivery acknowledgement timeout, `consumer_timeout`, 30 minutes by default. When it fires, the broker puts the message back in the queue, but it also cancels your consumer (quorum queues, 4.3 and later) or closes the channel (older versions). The client's automatic recovery resubscribes in neither case, so a lone consumer stops.

From RabbitMQ 4.3, [the docs](https://www.rabbitmq.com/docs/consumers#acknowledgement-timeout) say the timeout is supported only on quorum queues, and [my test](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html) on 4.3.7 and 4.4.2 agrees. On a classic queue there, the message stays stuck until the channel closes.

My tests here watched 5 seconds on a classic queue and cannot see the timeout. I measured it [separately](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html), on a quorum queue with a 5-second `x-consumer-timeout` and a slow handler: RabbitMQ 4.4 cancelled the consumer and requeued the message, and 4.1 closed the whole channel with `PRECONDITION_FAILED` after up to a minute. Either way, the timeout should not be the thing that finds the bug.

## The test

The tests start a RabbitMQ container with Testcontainers, publish persistent messages to a durable queue, and attach a consumer whose handler throws for any message id starting with `poison` and acks the others. Queue counts come from `rabbitmqctl list_queues` run inside the container.

```
consumer.ReceivedAsync += async (_, ea) =>
{
    var id = ea.BasicProperties.MessageId!;
    rig.Deliveries.Enqueue((id, ea.Redelivered));
    if (id.StartsWith("poison")) throw new InvalidOperationException("handler boom " + id);
    rig.Handled.Enqueue(id);
    await rig.Channel.BasicAckAsync(ea.DeliveryTag, false);
};
```

The channel also subscribes to `CallbackExceptionAsync` and `ChannelShutdownAsync` so the test can count them:

```
rig.Channel.CallbackExceptionAsync += (_, e) => { rig.CallbackEvents.Enqueue(e.Exception.GetType().Name + ": " + e.Exception.Message); return Task.CompletedTask; };
```

### Dispatch concurrency made no difference here

RabbitMQ.Client 7 lets you set how many handler invocations run at once through `ConsumerDispatchConcurrency`, passed in `CreateChannelOptions`. I ran every test with 1 and with 4, with identical results: same counts, same single callback exception, same behaviour on close. Each scenario had one throwing message, so this says nothing about several handlers throwing in parallel.

## Checklist

- [ ]  Every `ReceivedAsync` handler acks, nacks or rejects the message on every path except shutdown, acks outside the try, and survives the nack itself failing.
- [ ]  Queues that receive failed messages have a dead-letter exchange, and something looks at what lands there.
- [ ]  `CallbackExceptionAsync` on the channel is logged, as a second line of defence.
- [ ]  Alerts exist for an unacked count that does not go back to zero when the queue is quiet, and for ready messages that grow while unacked stays at the prefetch value (times the number of consumers).
- [ ]  The prefetch value is chosen knowing that a stuck message takes a slot until the channel closes.
- [ ]  Handlers are idempotent.

## Test it yourself

The tests are in [`HandlerExceptionTests.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs). You need Docker and the .NET SDK. The five tests, each run with dispatch concurrency 1 and 4, are:

- `A_throwing_handler_leaves_the_message_unacked_and_it_is_not_redelivered_while_the_channel_stays_open`
- `After_a_throw_the_same_consumer_still_receives_and_handles_later_messages`
- `With_prefetch_1_one_throwing_message_blocks_every_later_message_until_the_channel_closes`
- `With_prefetch_3_a_throwing_message_holds_one_slot_and_the_others_still_flow`
- `Closing_the_channel_or_connection_requeues_the_unacked_message_flagged_Redelivered` (run for both a channel close and a connection close)

I ran the final version of the suite three times and every run was green (12 of 12 each time). Each test prints its counts. These tests cover only RabbitMQ 4.1 and classic queues.

Related: [RabbitMQ consumer timeout in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html), [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), and the [RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Correction, 23 December 2026: the code under "The test" was the recommended handler, not the handler the test uses. The test's handler is shown there now, and the sketch under "What to do" is the recommended one: the ack after the `try`, and the nack in its own `try`.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
