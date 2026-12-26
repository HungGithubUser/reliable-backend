# RabbitMQ publisher confirms in .NET: what an unconfirmed publish hides, and what confirms really cost

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html
- Summary: Without confirms, 20 publishes to a full queue all succeeded and 10 messages were gone. Batches of 100: 5,000 confirmed in under 0.2 s on a local broker.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs)

In RabbitMQ.Client 7, does `await channel.BasicPublishAsync(...)` mean that the broker has your message? **Not by default.** Without publisher confirms, the client has only queued the message for sending. The broker can still drop or reject it, and the call cannot tell you.

What I measured with [four tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs) on a real RabbitMQ 4.1:

- **Without confirms**, 20 publishes to a full queue all succeeded, and 10 messages were gone.
- **With confirms**, exactly the 10 rejected publishes threw.
- **Confirms do not catch an unroutable message.** You also need `mandatory: true`.
- **The cost** of 5,000 confirmed messages: 1.2 to 2.5 s when awaiting each publish, under 0.2 s in batches of 100.

## A full queue: 20 publishes succeed, 10 messages are gone

The queue has `x-max-length = 10` and `x-overflow = reject-publish`, the setting that protects a broker from a runaway producer. Publish 20 persistent messages on a channel without confirms:

```csharp
var persistent = new BasicProperties { Persistent = true };

await using var channel = await connection.CreateChannelAsync();   // confirms off (the default)
for (var i = 0; i < 20; i++)
    await channel.BasicPublishAsync("", queue, mandatory: false, persistent, body);
```

All 20 calls complete without an exception. The queue holds 10 messages. The broker rejected the other 10, and nothing in the application knows. The same goes for any other case where the broker refuses a message it has received.

## With confirms and tracking on, the 10 rejected publishes throw

```csharp
var options = new CreateChannelOptions(
    publisherConfirmationsEnabled: true,
    publisherConfirmationTrackingEnabled: true);
await using var channel = await connection.CreateChannelAsync(options);

try
{
    await channel.BasicPublishAsync("", queue, mandatory: false, persistent, body);
}
catch (PublishException e) when (!e.IsReturn)
{
    // basic.nack: a queue did not take the message. With several queues, others may have it.
    // Retry with the same MessageId, park it, or fail the operation.
}
```

With tracking on, `BasicPublishAsync` completes only when the broker confirms the message, and a nack becomes a [`PublishException`](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/Exceptions/PublishException.cs#L115-L131). The client sets no time limit on that wait: pass a `CancellationToken` with a timeout, and treat a timeout as "maybe stored". Publish the message again with the same `MessageId`, so that [the consumer can skip a duplicate](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). Set that id yourself, on the first attempt too: the client does not.

Set both options. With only `publisherConfirmationsEnabled`, the broker sends confirms, but `BasicPublishAsync` [does not wait for them](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/Impl/Channel.PublisherConfirms.cs) and a nack does not throw. You then have to handle the channel's ack and nack events (`BasicAcksAsync` and `BasicNacksAsync`) yourself. In a separate test (not in the linked file), with the same full queue, the broker nacked 10 of 20 publishes and none of them threw.

**A full queue only gives you a nack with `reject-publish`** (or `reject-publish-dlx`, on classic queues). The default for a queue with a maximum length is `drop-head`: the broker [drops or dead-letters the oldest messages](https://www.rabbitmq.com/docs/maxlength#overflow-behaviour) to make room. Your publish does not fail, and an older message that was already confirmed can be gone. In another separate test, 20 publishes to a queue of 10 gave 20 acks and no exception, and only the newest 10 messages were left.

For a persistent message on a durable queue, the broker confirms after writing it to a file. A classic queue in RabbitMQ 4.1 does not wait for an fsync ([4.1.8 source](https://github.com/rabbitmq/rabbitmq-server/blob/v4.1.8/deps/rabbit/src/rabbit_msg_store.erl#L1473), although the [confirms page](https://www.rabbitmq.com/docs/confirms) still describes one); a quorum queue does. The confirm is the point where you can mark an outbox row as sent, or ack the message you are handling. If a power loss must not lose a confirmed message, use a quorum queue.

## Confirms do not catch an unroutable message

The third test publishes to an exchange with no queue bound. The broker drops the message and **still confirms it**: a confirm means "I handled it", and dropping an unroutable message is handling it. A typo in a routing key, or a consumer whose queue was never declared, loses messages even with confirms on.

The fix is `mandatory: true`. The broker then returns the message, and with tracking on the awaited publish throws a `PublishReturnException` with reply code 312 (NO_ROUTE). Use both: confirms for "the broker has it", `mandatory` for "some queue has it".

Watch out for the short call `BasicPublishAsync(exchange, routingKey, body)`. It [sends `mandatory: false` and empty properties](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/IChannelExtensions.cs#L153-L163), so the message is not marked persistent either.

## What confirms cost: almost nothing in batches

The benchmark ([same file](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs), run with `ORDERS_BENCH=1`) publishes 5,000 persistent messages to a durable queue on a broker on the same machine. It stops the clock when the queue holds all of them, so the no-confirms case is not credited for messages still in flight. Six runs on GitHub's machines (4 virtual processors), each setting twice per run:

| 5,000 persistent messages | Time | Throughput |
|---|---|---|
| No confirms | 0.05–0.13 s | not comparable: failures are invisible |
| Confirms, await each publish | 1.2–2.5 s | about 2,000–4,100 msg/s |
| Confirms, batches of 100 | 0.08–0.17 s | about 29,000–62,000 msg/s |

The rates differ per machine, but in every run the batches were 14 to 17 times faster. Awaiting each publish costs 0.2 to 0.5 ms per message here: a full round trip, plus a write that a classic queue does not fsync. On a quorum queue, awaiting each confirm took 1.3 to 3.8 times as long in the same runs. On a real network the round trip takes longer, and every awaited publish pays for it.

Publishes that are outstanding together share the round trip. In batches of 100 the cost almost disappears, and every message is still confirmed.

## Publish in batches, and check every publish

```csharp
// ct: cancelled after your publish timeout, because the client sets none
var pending = new List<(OutboxRow Row, Task Publish)>();
foreach (var row in batch)
{
    // the same id on every attempt, so that the consumer can skip a duplicate
    var props = new BasicProperties { Persistent = true, MessageId = row.Id.ToString() };
    pending.Add((row, channel.BasicPublishAsync(exchange, row.RoutingKey, mandatory: true, props, row.Body, ct).AsTask()));
}

foreach (var (row, publish) in pending)
{
    try { await publish; }
    catch (Exception e)             // nack or return (PublishException), or the connection was lost
    {
        await RecordFailureAsync(row, e);   // retried on the next pass; what counts as an attempt: see below
        continue;
    }
    await MarkSentAsync(row);       // outside the try: a database error is not a failed publish
}
```

Check each task, not `Task.WhenAll`, which only gives you the first exception; you need to know which rows failed. Then decide on purpose about:

- **A lost connection.** If the connection drops before a confirm arrives, the message may or may not be stored, so a retry can create a duplicate. That is normal at-least-once delivery, and why consumers [must be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) anyway. In RabbitMQ.Client 7.3.1 the publish then throws an `AlreadyClosedException`, which is not a `PublishException`: catch it too. If the connection was lost or your own timeout ended the publish, [do not count it as an attempt against the message](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html). A nack from a full queue says nothing about the message either: try that row again later, and alert if it goes on.
- **A message the broker refuses.** If a message is too large (over 16 MiB by default in RabbitMQ 4.1), the broker closes the channel. Every publish still waiting on it then gets the same `AlreadyClosedException`, with `ShutdownReason.ReplyCode` 406. Open a new channel, send those rows one at a time, and count an attempt only for the row that fails this way again. Otherwise that row blocks its batch on every pass (from the source, not tested).
- **Order.** Retrying a failed message after later ones succeeded changes the order. In a batch like this, the later ones are already sent when you see the failure. If consumers rely on per-key order, send at most one message per key in a batch, and hold back the rest of that key until it is confirmed.
- **How many confirms are outstanding.** A loop that does not await can have any number in flight, so the batch size is your limit. The `RateLimiter` in `CreateChannelOptions` does not do this: it [limits publishes being sent, not unconfirmed messages](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/CreateChannelOptions.cs).

## Checklist

- [ ]  Every channel that publishes business messages has confirms and tracking on.
- [ ]  `PublishException` is handled: retried, parked or surfaced, never swallowed.
- [ ]  Publishes use `mandatory: true`, or the exchange has an alternate exchange, so unroutable messages are noticed.
- [ ]  An outbox row is marked sent, or an incoming message acked, only after the confirm.
- [ ]  High-volume publishers confirm in batches, and handle failures per message.

Confirms are the publishing half; the consuming half, what happens to messages a consumer cannot handle, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html). Where the same gap shows up in real code: [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) and [a MassTransit outbox bug](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

All RabbitMQ articles on this site, grouped by where messages go missing: [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
