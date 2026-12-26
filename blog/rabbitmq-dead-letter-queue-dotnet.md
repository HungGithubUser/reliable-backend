# RabbitMQ dead-letter queues in .NET: setup, delayed retries, and the nack that keeps looping

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested on RabbitMQ 4.4.2 with RabbitMQ.Client 7.1, and again with 7.3.1
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html
- Summary: Nack with requeue: false on a queue with a dead-letter exchange. On RabbitMQ 4.4.2, requeue: true brought one message back 993 times in two seconds.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested on RabbitMQ 4.4.2 with RabbitMQ.Client 7.1, and again with 7.3.1 · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/DeadLetterQueueTests.cs)

Your RabbitMQ consumer in .NET fails to process a message. Which answer to the broker keeps the message, without blocking the queue or looping?

- **Nack with `requeue: false`**, on a queue with a dead-letter exchange. The broker moves the message to a dead-letter queue (DLQ), with a header saying where it came from and why. **Use this by default.**
- **Nack with `requeue: true`** delivers the message again immediately. Fine for a one-off blip, terrible for a message that will never succeed: on RabbitMQ 4.4.2, one message came back [993 times in two seconds](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#hot-loop), past a quorum queue's delivery limit of 3.
- **Ack anyway**, and the message is lost. Microsoft's eShop sample does this today, with a comment saying a real app should use a dead-letter exchange; see [four messaging bugs in eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html).

For errors that may pass, add a [delayed retry](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#delayed-retries). I ran the setup, the retries and both traps below against RabbitMQ 4.4.2 in Docker, with RabbitMQ.Client 7 and a small .NET 10 console app. [Public tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/DeadLetterQueueTests.cs) now reproduce the behaviour; where their timings differ, I say so.

## Setting up a dead-letter queue

You need a dead-letter exchange, a queue bound to it, and two arguments on the work queue:

```
await channel.ExchangeDeclareAsync("demo.dlx", "direct", durable: true);
await channel.QueueDeclareAsync("orders.dlq", durable: true, exclusive: false, autoDelete: false);
await channel.QueueBindAsync("orders.dlq", "demo.dlx", routingKey: "orders");

await channel.QueueDeclareAsync("orders", durable: true, exclusive: false, autoDelete: false,
    arguments: new Dictionary<string, object?>
    {
        ["x-dead-letter-exchange"] = "demo.dlx",
        ["x-dead-letter-routing-key"] = "orders"
    });
```

Arguments are easy to copy into a test. For production, [RabbitMQ recommends a policy](https://www.rabbitmq.com/docs/dlx): you can change it at any moment, while arguments cannot be added to an existing queue ([trap 1](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#trap-1-you-cant-add-dead-lettering-to-an-existing)).

Then ack only after the handler succeeded, and reject without requeue when it throws:

```
try
{
    await ProcessEvent(eventName, message, ea.CancellationToken);   // pass it on to every database and HTTP call: a handler that hangs and ignores it blocks the reconnect (7.3.0 and later)
}
catch (OperationCanceledException) when (ea.CancellationToken.IsCancellationRequested)
{
    return;   // the channel is closing: the broker delivers the message again
}
catch (Exception ex)
{
    logger.LogWarning(ex, "Processing failed, dead-lettering {EventName}", eventName);
    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
    return;
}
await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);   // outside the try: never nack after an ack
```

For a handler that also shuts down cleanly, see [what happens when an async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html).

When I published a message, fetched it and rejected it this way, it showed up in `orders.dlq` with an `x-death` header: `queue=orders reason=rejected count=1`. That header tells whoever looks at the DLQ which queue the message failed in and why.

### When dead-lettering itself can lose the message

The broker [drops the message silently](https://www.rabbitmq.com/docs/dlx) if the dead-letter exchange does not exist, and by default it can also lose it when the DLQ is unavailable. Quorum queues offer [at-least-once dead-lettering](https://www.rabbitmq.com/docs/quorum-queues#dead-lettering) instead (`x-dead-letter-strategy: at-least-once` with `x-overflow: reject-publish`). I measured one such loss: when a broker restart pushed a message in a quorum queue over its delivery limit, a classic DLQ never got it. A quorum queue as the DLQ did ([the test](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html)).

## Trap 1: you can't add dead-lettering to an existing queue

If the queue already exists without those arguments, declaring it again with them does not update it. RabbitMQ refuses and closes the channel:

```
406 PRECONDITION_FAILED - inequivalent arg 'x-dead-letter-exchange' for queue 'legacy'
in vhost '/': received the value 'demo.dlx' of type 'longstr' but current is none
```

In a service that declares its queue at startup, that means the consumer never starts after you deploy the fix. Three ways out:

- **Use a policy instead of queue arguments** (the better option in production). Policies are applied by the broker and can change at any time without redeclaring anything. In this order:

  1. Create the exchange, the DLQ and the binding. Leave the code's queue arguments as they were.
  2. Look at `rabbitmqctl list_policies`. Only one policy applies to a queue, so if `orders` already has one, add the two keys below to that policy. If not, choose a name that is not in use: an existing name is overwritten without a warning, and the queue that needed it loses its policy.
  3. Set the policy: `rabbitmqctl set_policy DLX "^orders$" '{"dead-letter-exchange":"demo.dlx","dead-letter-routing-key":"orders"}' --apply-to queues`. Without the routing key, a message published with another key, such as `order.created`, matches no binding and is lost when you reject it.
  4. Check that `rabbitmqctl list_queues name policy` shows the right policy next to `orders`.

  For a queue in another virtual host, all three commands need `-p`: without it, `set_policy` succeeds and changes nothing for that queue.

- **Move to a new queue name** (`orders.v2`) with the arguments: bind it, unbind the old one, drain the old one, then delete it. Messages can go to both queues for a moment, so the consumer must be idempotent.

- **Delete and recreate** the queue. Only acceptable in development, since any messages in it are lost.

## Trap 2: nack with requeue: true is a hot loop, and the delivery limit didn't stop it

Quorum queues have a delivery limit (`x-delivery-limit`) that is supposed to dead-letter a message after it has been redelivered too often. I set it to 3 and wrote a consumer that nacks every message with `requeue: true`, the way many "retry on failure" handlers do:

```
consumer.ReceivedAsync += async (_, ea) =>
{
    deliveries++;
    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true);
};
```

In two seconds the same message was delivered **993 times**, and nothing reached the dead-letter queue. The public test, on a busy machine, gave 300 to 880 deliveries, also with an empty dead-letter queue. On RabbitMQ 4.4.2, a `BasicNack` with `requeue: true` was not counted against the limit.

The limit did work for a consumer that takes the message and then dies before acking (I closed the channel without an ack). After the fourth delivery, the message went to the DLQ as it should.

### What counts depends on the RabbitMQ version

From 4.3, the delivery limit protects you from consumers that crash, not from consumers that nack with requeue in a loop. A [follow-up test](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) on 17 December 2026 showed that `BasicReject` with requeue is still counted on 4.4.2, and that nack with requeue was counted on 4.1.8. The RabbitMQ docs describe the 4.3 change and recommend reject over nack.

### What to do instead

A message that can never succeed (bad JSON, a validation error, a bug) will burn CPU and fill your logs until someone notices. Use `requeue: true` only for a deliberate single retry, or in a reject (not a nack) with [the built-in delayed retry](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#built-in-retry), and let the broker count attempts for you, as in the next section.

## Delayed retries: built into the queue, or a wait queue

For transient errors, a timeout or a deadlock, you want "try again in a second", not "try again immediately, forever". **A delayed retry changes the order:** later messages are handled while the failed one waits, so the handler must accept a later event of the same order first. Which way depends on your broker and queue:

| You have | Use |
|---|---|
| A quorum queue on RabbitMQ 4.3 or later | [Delayed retry built into the queue](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#built-in-retry). The [docs recommend it](https://www.rabbitmq.com/docs/dlx), and there is no extra queue to manage |
| A classic queue, or RabbitMQ before 4.3 | A wait queue, below |
| An error that will never pass, such as bad JSON | No retry: [dead-letter it](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#setting-up-a-dead-letter-queue) at once |

A wait queue has a message TTL and dead-letters back to the work queue. This code is for one work queue and one routing key, `work`:

```
await channel.ExchangeDeclareAsync("work.main", "direct", durable: true);
await channel.ExchangeDeclareAsync("work.retry", "direct", durable: true);

// work queue: rejected messages go to the retry exchange
await channel.QueueDeclareAsync("work", durable: true, exclusive: false, autoDelete: false,
    arguments: new Dictionary<string, object?> { ["x-dead-letter-exchange"] = "work.retry" });
await channel.QueueBindAsync("work", "work.main", "work");

// wait queue: holds a message for 1 s, then dead-letters it back to the work queue
await channel.QueueDeclareAsync("work.wait-1s", durable: true, exclusive: false, autoDelete: false,
    arguments: new Dictionary<string, object?>
    {
        ["x-message-ttl"] = 1000,
        ["x-dead-letter-exchange"] = "work.main"
    });
await channel.QueueBindAsync("work.wait-1s", "work.retry", "work");
```

If you publish with other keys, such as `order.created`, bind both queues with each of them, or those messages are lost at the first rejection. Do not bind another queue to `work.main` with the same key: it gets a copy of every retry (both from the docs, not tested).

Now a `BasicNackAsync(requeue: false)` sends the message on a one-second detour. In the public test, attempts two and three arrived about 1,005 ms after the previous rejection, and the `x-death` header counted them: `queue=work reason=rejected count=2` on the third attempt.

[![Flow: the work queue delivers to the consumer. On a failure the consumer nacks without requeue, and the message waits one second in work.wait-1s before it returns to the work queue. After too many tries the consumer publishes it to a parking queue.](https://hunggithubuser.github.io/reliable-backend/blog/img/rabbitmq-wait-queue.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/rabbitmq-wait-queue.svg)

One failed attempt is one round trip. The consumer decides when to stop.

### Stop after a few attempts

Read that count in the handler, and after a few attempts publish the message to a parking queue instead of rejecting it again. Publish it to a durable queue with `Persistent = true` (off by default), `mandatory: true` and [confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html), and ack the original only after that succeeded. If the publish throws, nack without requeue, as the handler in the test below did: the message then takes another round through the wait queue.

Without mandatory, a publish to a missing queue is confirmed too. I tried both in a separate test on RabbitMQ 4.1 with RabbitMQ.Client 7.3.1, with the parking queue missing. With `mandatory: true` the publish threw `PublishReturnException`, and the message was parked as soon as the queue existed. With `mandatory: false` the consumer acked, and the message was in no queue.

This reads the count from the `x-death` header:

```
static long RejectedCount(IReadOnlyBasicProperties props, string queue)
{
    if (props.Headers?.TryGetValue("x-death", out var raw) != true || raw is not IList<object> deaths)
        return 0;

    return deaths.Cast<IDictionary<string, object?>>()
        .Where(d => Encoding.UTF8.GetString((byte[])d["queue"]!) == queue
                 && Encoding.UTF8.GetString((byte[])d["reason"]!) == "rejected")
        .Sum(d => (long)d["count"]!);
}
```

Header strings arrive as `byte[]` in RabbitMQ.Client, not `string`.

Four refinements:

- **Classify errors first.** A deserialization failure will never succeed, so park it straight away, don't retry it. I covered how to tell transient from permanent errors in [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), with Kafka examples; the decisions are the same for RabbitMQ.
- **An outage uses up the attempts too.** The code on this page counts every rejection, whatever the cause. (It does not count a crash: a message that kills the process comes back without end on a classic queue. On a quorum queue the [delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) stops it.) If your database is down for longer than all the waits together (about 6 seconds with the quorum queue settings below), healthy messages end up in the parking queue or the DLQ. For longer outages, stop consuming with `BasicCancelAsync` until the database answers, so that new messages wait in the queue. Messages that were already prefetched can still use up their attempts, so be ready to replay them (by reasoning, not tested).
- **Use several wait queues** (1 s, 10 s, 60 s) if you want backoff, but do not bind them all with the key `work`. Each one then gets a copy of every rejected message: with three, one message became 3 and then 9. Instead, publish the message to the wait queue you choose, through the default exchange, with the same `MessageId`, `Persistent = true`, `mandatory: true` and confirms, and then ack the original. Keep exactly one wait queue bound to `work.retry`: if that publish fails and you nack, a message without a bound queue is lost (from the routing rules, not tested). Declare these wait queues with `x-dead-letter-routing-key` set to `work`: without it the message was lost after the wait. Count the attempts in a header of your own, because `RejectedCount` stays 0 here (all tested on 4.1.8 and 4.4.2, 5 of 5 runs each).
- **Leave the `x-death` header out when you replay a parked message.** RabbitMQ keeps the header you send, so the old count is still there and the message is parked again at once, without a new attempt (tested with quorum queues on 4.1.8 and 4.4.2).

### On RabbitMQ 4.3 and later, a quorum queue can do this itself

[Delayed retry](https://www.rabbitmq.com/docs/quorum-queues#delayed-retry) needs no wait queue and no counting in the handler:

```
await channel.QueueDeclareAsync("orders", durable: true, exclusive: false, autoDelete: false,
    arguments: new Dictionary<string, object?>
    {
        ["x-queue-type"] = "quorum",
        ["x-dead-letter-exchange"] = "demo.dlx",
        ["x-dead-letter-routing-key"] = "orders",
        ["x-delivery-limit"] = 3,
        ["x-delayed-retry-type"] = "all",
        ["x-delayed-retry-min"] = 1000,      // ms
        ["x-delayed-retry-max"] = 30_000
    });

// in the handler, when the error may pass:
await channel.BasicRejectAsync(ea.DeliveryTag, requeue: true);   // reject, not nack
```

This needs a new queue: if `orders` already exists with other arguments, you get the 406 of [trap 1](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#trap-1-you-cant-add-dead-lettering-to-an-existing). On an existing quorum queue, set `delayed-retry-type`, `delayed-retry-min` and `delayed-retry-max` by policy instead (from RabbitMQ 4.3.1). If the queue has no dead-letter exchange yet, add `dead-letter-exchange` and `dead-letter-routing-key` to the same policy, as in [trap 1](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html#trap-1-you-cant-add-dead-lettering-to-an-existing). Without an exchange, a message that passes the delivery limit (20 by default) is deleted.

Make `orders.dlq` a quorum queue too. A classic one, as in the first example, [lost the message when a broker restart was the last failure](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). You cannot change the type of an existing queue, so replace a classic one with a new queue.

On 4.4.2, a rejected message came back after 1, 2 and 3 s, then reached its delivery limit of 3 and went to the DLQ.

**A low limit also hits good messages.** Every lost connection or closed channel uses one try of each message that the consumer holds, [also of those it had not started](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html#what-to-do). With a limit of 3, the fourth time dead-letters them. Keep the prefetch low, or set a higher limit.

**Do not requeue with nack here.** A nacked message came back every second for the 12 s I watched, and was not in the DLQ by then. With type `failed` instead of `all`, it was not delayed at all: 60 times in under a second (4.3.9 and 4.4.2).

**Check your broker version first.** RabbitMQ 4.1.8 accepted these arguments and ignored them: in one run, the message was delivered 4 times within 62 ms and went to the DLQ.

## Test it like any other behaviour

Dead-lettering is easy to break by accident, for example by acking in a `finally`, or after a `catch` that does not return. A unit test against a fake channel catches that. This is the shape of my test for eShop's consumer, which fails today and passes once the consumer rejects instead of acking:

```
// the harness was built with a handler that throws
await harness.DeliverAsync(nameof(OrderStatusChangedToPaidIntegrationEvent),
    RabbitMQHarness.Serialize(PaidEvent));

var calls = harness.ConsumerChannelCalls();
Assert.DoesNotContain("BasicAckAsync", calls);
Assert.Contains(calls, c => c is "BasicNackAsync" or "BasicRejectAsync");
```

The full test, and a fake channel that records broker calls, are in [eshop-reliability-review](https://github.com/HungGithubUser/eshop-reliability-review). For the broker-level behaviour (TTL, x-death, delivery limits), test against a real RabbitMQ in a container, as in [testing distributed failure with Testcontainers](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html). Trap 2 is a good reason: no fake would have shown it.

## Checklist

- Ack only after the handler succeeded; never ack in a `finally`, or after a `catch` that does not return.
- Every work queue has a dead-letter exchange, set by policy where the queue already exists.
- No unconditional `requeue: true`. Retries are delayed: a wait queue with a TTL, or delayed retry on a quorum queue (4.3 and later).
- Retries stop after a fixed number of attempts: with a wait queue, the handler reads the `x-death` count and parks the message; with delayed retry, the queue has a delivery limit and the handler uses reject, not nack.
- Permanent errors (bad payload, validation) are parked at once, not retried.
- Someone looks at the DLQ: an alert on its length, and a documented way to replay from it.

More:

- The publishing side, making sure the broker took the message at all: [RabbitMQ publisher confirms in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html).
- Messages delivered but not acknowledged, with manual acks and with autoAck: [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html).
- [How MassTransit retry and redelivery route a poison message to the _error queue](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html).
- All RabbitMQ articles, grouped by where messages go missing: [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
