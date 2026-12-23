# RabbitMQ.Client 7: what happens to a message when your async handler throws

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-23
- Tested: Measured with a RabbitMQ 4.1 Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html
- Summary: Tested with RabbitMQ.Client 7.3.1 on 4.1: a throwing handler leaves the message unacked, the channel open, and prefetch 1 stalls the consumer.

Duong Quang Hung · 23 December 2026 · Measured with [a RabbitMQ 4.1 Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs)

In RabbitMQ.Client 7 you write an `AsyncEventingBasicConsumer`, subscribe to `ReceivedAsync`, and consume with `autoAck: false`. Then one message makes your handler throw. Does the broker retry it? Does it go to a dead-letter queue? Does the consumer stop? I tested this with RabbitMQ.Client 7.3.1 against `rabbitmq:4.1-alpine` in [five tests (12 cases)](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs) on a classic queue, and the answer is the least helpful one: nothing happens. The message sits unacknowledged, and it keeps sitting there until the channel closes, or until the broker’s consumer timeout (30 minutes by default) steps in.

## What happens when the handler throws

Five seconds after the throw, in every run, with the handler throwing and no ack or nack in it:

- The message is **unacked**: `rabbitmqctl list_queues` shows `messages_ready = 0` and `messages_unacknowledged = 1`.
- It is **not requeued and not redelivered** while the channel stays open: one delivery in the 5-second window.
- The **channel stays open**; there is no `ChannelShutdownAsync` event.
- `CallbackExceptionAsync` fires **once, on the channel**, with the `InvalidOperationException` and the handler's message. The connection's `CallbackExceptionAsync` did not fire.
- When the **channel or the connection closes**, the message goes back to ready (unacked 1 to 0, ready 0 to 1). A new consumer then receives it with `Redelivered = true`.

So an exception in the handler is not a negative acknowledgement. From the broker's side the consumer is still working on the message.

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

## The prefetch consequence

An unacked message counts against the consumer's prefetch limit (one consumer per channel here, `BasicQosAsync` with `global: false`), so the stuck message takes a slot until the channel closes. What that does depends on the prefetch value:

| Prefetch | Queue | Result |
|---|---|---|
| 1 | poison first, then 2 ok messages | After 5 s: only the poison message was delivered. ready = 2, unacked = 1. The consumer is stalled. After closing the channel: ready = 3, unacked = 0. |
| 3 | poison, then 5 ok messages | All 5 ok messages were handled. The poison message holds one slot (unacked = 1). |
| 10 | poison, then 2 ok messages | Both ok messages were delivered and handled. The poison message stays unacked. |

With prefetch 1, one poison message stops the consumer: for the 5 seconds I watched there was no error and no further delivery, and the process looks healthy. Only closing the channel freed it. With a larger prefetch the queue keeps moving, which hides the problem; each further poison message takes one more slot, so a consumer with prefetch 3 would be fully stalled after three of them. I did not test more than one poison message, so that last step follows from the slot behaviour above and is not a measurement.

## Dispatch concurrency made no difference here

RabbitMQ.Client 7 lets you set how many handler invocations run at once through `ConsumerDispatchConcurrency`, passed in `CreateChannelOptions`. I ran every test with 1 and with 4. The results were identical in both: same counts, same single callback exception, same behaviour on close. Each scenario had one throwing message, so this says nothing about several handlers throwing in parallel.

## What to do

- **Catch inside the handler and settle the message yourself.** On failure, call `BasicNackAsync(deliveryTag, multiple: false, requeue: false)`, or `BasicRejectAsync(deliveryTag, requeue: false)`. With `requeue: false` and a dead-letter exchange configured on the queue, the message is dead-lettered instead of dropped; see [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).
- **Do not use `CallbackExceptionAsync` as error handling.** It is a good place to log, because it fires once per throw and carries the exception, but by then the message is already stuck. Logging there does not release it.
- **Watch unacked, not only ready.** A queue with `ready = 0` and a constant `unacked` number is what a stuck handler looks like from the outside.
- **Keep handlers idempotent.** Closing the channel (or the consumer timeout) releases the stuck message, and then it comes back with `Redelivered = true`, possibly to a consumer that has seen it before. See [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html).

A sketch of the handler shape (not part of the test file, and I did not run it):

```
consumer.ReceivedAsync += async (_, ea) =>
{
    try
    {
        await HandleAsync(ea, ea.CancellationToken);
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

Decide what a transient failure should do before you copy this. A nack with `requeue: true` puts the message straight back and can loop on a message that will never succeed, so a delayed retry path or a retry count is usually safer than a bare requeue. Quorum queues differ here: they count redeliveries and enforce a delivery limit, which bounds such a loop; see [the quorum queue delivery limit post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html).

## Where this meets the consumer timeout

RabbitMQ also has a delivery acknowledgement timeout, `consumer_timeout`, 30 minutes by default, so with default settings the stuck message is not stuck forever: when the timeout fires, the broker gives the message back and it is delivered again; a handler that throws every time then holds it for another 30 minutes. My tests watched 5 seconds on a classic queue and cannot see that. What I did measure, on a quorum queue with a 5-second `x-consumer-timeout` and a slow handler: RabbitMQ 4.4 cancelled the consumer and redelivered, and 4.1 closed the whole channel with `PRECONDITION_FAILED` after up to a minute. Both are in [the consumer timeout post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html). From RabbitMQ 4.3 the docs say the delivery timeout is supported only on quorum queues, so check your broker version and queue type. Either way, the timeout should not be the thing that finds the bug.

## Checklist

- [ ]  Every `ReceivedAsync` handler has a try/catch that acks, nacks or rejects the message on every path, acks outside the try, and survives the nack itself failing.
- [ ]  Queues that receive failed messages have a dead-letter exchange, and something looks at what lands there.
- [ ]  `CallbackExceptionAsync` on the channel is logged, as a second line of defence.
- [ ]  Alerts exist for unacked messages that stay above zero while ready is zero.
- [ ]  The prefetch value is chosen knowing that a stuck message takes a slot until the channel closes.
- [ ]  Handlers are idempotent.

## Test it yourself

The tests are in [`HandlerExceptionTests.cs`](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/HandlerExceptionTests.cs). You need Docker and the .NET SDK; the file starts `rabbitmq:4.1-alpine` through Testcontainers and uses RabbitMQ.Client 7.3.1. The five tests, each run with dispatch concurrency 1 and 4, are:

- `A_throwing_handler_leaves_the_message_unacked_and_it_is_not_redelivered_while_the_channel_stays_open`
- `After_a_throw_the_same_consumer_still_receives_and_handles_later_messages`
- `With_prefetch_1_one_throwing_message_blocks_every_later_message_until_the_channel_closes`
- `With_prefetch_3_a_throwing_message_holds_one_slot_and_the_others_still_flow`
- `Closing_the_channel_or_connection_requeues_the_unacked_message_flagged_Redelivered` (run for both a channel close and a connection close)

I ran the final version of the suite three times and every run was green (12 of 12 each time). Each test prints its counts, so you can see the numbers above for yourself. Only RabbitMQ 4.1 and classic queues were tested.

Related: [RabbitMQ consumer timeout in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html), [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html), [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), and the [RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Correction, 23 December 2026: the code under "The test" was the recommended handler, not the handler the test uses. The test's handler is shown there now, and the sketch under "What to do" is the recommended one: the ack after the `try`, and the nack in its own `try`.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
