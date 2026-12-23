# RabbitMQ dead-letter queues in .NET: setup, delayed retries, and why nack with requeue: true loops forever on RabbitMQ 4.3+

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-23
- Tested: Tested on RabbitMQ 4.4.2 with RabbitMQ.Client 7.1
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html
- Summary: How to set up a RabbitMQ dead-letter queue in .NET with RabbitMQ.Client 7, add delayed retries with x-death counts, and avoid two traps confirmed on RabbitMQ 4.4: PRECONDITION_FAILED on existing queues, and nack with requeue: true looping past the delivery limit on RabbitMQ 4.3+.

Duong Quang Hung · 16 December 2026 · Tested on RabbitMQ 4.4.2 with RabbitMQ.Client 7.1

When a RabbitMQ consumer in .NET fails to process a message, it has three choices: ack it (the message is gone), requeue it (it comes straight back), or reject it to a dead-letter queue (it is parked where someone can see it). Only the third one is safe by default. This post sets it up with RabbitMQ.Client 7, adds delayed retries, and shows two traps I confirmed against a real broker before writing this.

Everything below was run against RabbitMQ 4.4.2 in Docker with a small .NET 10 console app. Where a result surprised me, I say so, because one of them contradicts what I expected.

## The three outcomes of a failed message

- **Ack anyway.** The message leaves the queue and is lost. Microsoft's eShop sample does this today, with a comment saying a real app should use a dead-letter exchange; I wrote about it in [four messaging bugs in eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html).
- **Nack with `requeue: true`.** The message goes back on the queue and is delivered again immediately. Fine for a one-off blip, terrible for a message that will never succeed (more on that below).
- **Nack with `requeue: false`** on a queue that has a dead-letter exchange. The broker moves the message to a dead-letter queue (DLQ), with a header saying where it came from and why.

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

Then ack only after the handler succeeded, and reject without requeue when it throws:

```
try
{
    await ProcessEvent(eventName, message);
    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
}
catch (Exception ex)
{
    logger.LogWarning(ex, "Processing failed, dead-lettering {EventName}", eventName);
    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
}
```

If the ack itself throws, this shape also sends a nack for the same delivery. The shape that avoids it, with the ack after the `try`, is in [what happens when an async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html).

When I published a message, fetched it and rejected it this way, it showed up in `orders.dlq` with an `x-death` header: `queue=orders reason=rejected count=1`. That header is your audit trail. It tells whoever looks at the DLQ which queue the message failed in and why.

## Trap 1: you can't add dead-lettering to an existing queue

If the queue already exists without those arguments, declaring it again with them does not update it. RabbitMQ refuses and closes the channel:

```
406 PRECONDITION_FAILED - inequivalent arg 'x-dead-letter-exchange' for queue 'legacy'
in vhost '/': received the value 'demo.dlx' of type 'longstr' but current is none
```

In a service that declares its queue at startup, that means the consumer never starts after you deploy the fix. Three ways out:

- **Use a policy instead of queue arguments** (the better option in production). Policies are applied by the broker and can change at any time without redeclaring anything: `rabbitmqctl set_policy DLX "^orders$" '{"dead-letter-exchange":"demo.dlx"}' --apply-to queues`. Leave the code's queue arguments as they were.
- **Move to a new queue name** (`orders.v2`) with the arguments, drain the old one, then delete it.
- **Delete and recreate** the queue. Only acceptable in development, since any messages in it are lost.

## Trap 2: nack with requeue: true is a hot loop, and the delivery limit didn't stop it

This is the result I did not expect. Quorum queues have a delivery limit (`x-delivery-limit`) that is supposed to dead-letter a message after it has been redelivered too often. I set it to 3 and wrote a consumer that nacks every message with `requeue: true`, the way many "retry on failure" handlers do:

```
consumer.ReceivedAsync += async (_, ea) =>
{
    deliveries++;
    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true);
};
```

In two seconds the same message was delivered **993 times**, and nothing reached the dead-letter queue. On RabbitMQ 4.4.2, a `BasicNack` with `requeue: true` from the consumer was not counted against the limit in my test.

The limit did work for the other kind of failure: a consumer that takes the message and then dies before acking (I closed the channel without an ack). After the fourth delivery, the message went to the DLQ as it should.

So on 4.3 and later the delivery limit protects you from consumers that crash, not from consumers that nack with requeue in a loop. (Update, 17 December 2026: a [follow-up test](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) showed that `BasicReject` with requeue is still counted on 4.4.2, and that nack with requeue was counted on 4.1.8. The RabbitMQ docs describe the 4.3 change and recommend reject over nack.) A message that can never succeed (bad JSON, a validation error, a bug) will burn CPU and fill your logs until someone notices. The fix is to stop using `requeue: true` for anything except a deliberate single retry, and to let the broker count attempts for you instead, which is the next section.

## Delayed retries with a wait queue

For transient errors, a timeout or a deadlock, you want "try again in a second", not "try again immediately, forever". RabbitMQ can do that with a wait queue that has a message TTL and dead-letters back to the work queue:

```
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

Now a `BasicNackAsync(requeue: false)` sends the message on a one-second detour. In my run, attempts two and three arrived 1,099 ms and 1,102 ms after the previous rejection, and the `x-death` header counted them: `queue=work reason=rejected count=2` on the third attempt.

That count is what makes a retry limit possible. Read it in the handler, and after a few attempts publish the message to a parking queue instead of rejecting it again:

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

Note that header strings arrive as `byte[]` in RabbitMQ.Client, not `string`. That one costs an hour the first time.

Two refinements: classify errors first (a deserialization failure will never succeed, so park it straight away, don't retry it), and use several wait queues (1 s, 10 s, 60 s) if you want backoff. I covered how to tell transient from permanent errors in [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), with Kafka examples; the decisions are the same for RabbitMQ.

## Test it like any other behaviour

Dead-lettering is easy to break by accident, for example by acking in a `finally`, or after a `catch` that does not return. A unit test against a fake channel catches that. This is the shape of the test I wrote for eShop's consumer, which fails today and passes once the consumer rejects instead of acking:

```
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
- No unconditional `requeue: true`. Retries go through a wait queue with a TTL.
- Handlers read the `x-death` count and park a message after a fixed number of attempts.
- Permanent errors (bad payload, validation) are parked at once, not retried.
- Someone looks at the DLQ: an alert on its length, and a documented way to replay from it.

That covers messages a consumer cannot handle. The publishing side, making sure the broker took the message at all, is in [RabbitMQ publisher confirms in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html).

What a consumer crash does to messages that were delivered but not acknowledged, with manual acks and with autoAck: [what a RabbitMQ consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html).

All RabbitMQ articles on this site, grouped by where messages go missing: [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

Related, measured: [how MassTransit retry and redelivery route a poison message to the _error queue](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
