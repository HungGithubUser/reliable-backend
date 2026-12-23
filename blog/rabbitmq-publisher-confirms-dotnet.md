# RabbitMQ publisher confirms in .NET: what an unconfirmed publish hides, and what confirms really cost

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Tested: Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers)
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html
- Summary: Tested on a real broker with RabbitMQ.Client 7: without confirms, 20 publishes to a full queue all succeed and 10 messages vanish; confirms don't catch unroutable messages; awaiting each confirm caps at about 2,500 msg/s, batches of 100 bring it back to 55,000+.

Duong Quang Hung · 16 December 2026 · Tested with RabbitMQ.Client 7.3.1 on RabbitMQ 4.1 (Testcontainers) · [the tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs)

In RabbitMQ.Client 7, `await channel.BasicPublishAsync(...)` reads like "the message is published". Without publisher confirms it means much less: the frame was written to the connection. Whether the broker stored the message, dropped it or rejected it, the call cannot tell you. I tested what that means on a real broker, and what confirms cost, with [four tests](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs) against RabbitMQ 4.1 in Testcontainers.

## A full queue: 20 publishes succeed, 10 messages are gone

The queue has `x-max-length = 10` and `x-overflow = reject-publish`, the setting that protects a broker from a runaway producer. Publish 20 persistent messages on a channel without confirms:

```csharp
await using var channel = await connection.CreateChannelAsync();   // confirms off (the default)
for (var i = 0; i < 20; i++)
    await channel.BasicPublishAsync("", queue, mandatory: false, persistent, body);
```

All 20 calls complete without an exception. The queue holds 10 messages. The other 10 were rejected by the broker, and nothing in the application knows. The same goes for any other case where the broker refuses a message it has received.

Now the same loop on a channel with confirms and tracking on:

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
    // basic.nack: the broker did not take the message. Retry, park it, or fail the operation.
}
```

With tracking on, `BasicPublishAsync` completes only when the broker confirms the message, and a nack becomes a [`PublishException`](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/Exceptions/PublishException.cs#L115-L131). In the test, exactly the 10 rejected publishes throw. For a persistent message on a durable queue, the broker [confirms after writing it to disk](https://www.rabbitmq.com/docs/confirms), so a confirm is the point where it is safe to mark an outbox row as sent or ack the message you are handling.

## Confirms do not catch an unroutable message

The third test publishes to an exchange with no queue bound. The broker drops the message and **still confirms it**: a confirm means "I handled it", and dropping an unroutable message is handling it. A typo in a routing key, or a consumer whose queue was never declared, loses messages even with confirms on.

The fix is `mandatory: true`. The broker then returns the message, and with tracking on the awaited publish throws a `PublishReturnException` with reply code 312 (NO_ROUTE). Use both: confirms for "the broker has it", `mandatory` for "some queue has it".

## What confirms cost, measured

The usual objection is speed. The benchmark ([same file](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/RabbitMqConfirms.Tests/PublisherConfirmTests.cs), run with `ORDERS_BENCH=1`) publishes 5,000 persistent messages to a durable queue on a broker on the same machine, and stops the clock when the queue holds all of them, so the no-confirms case is not credited for messages still in flight. Two runs each:

| 5,000 persistent messages | Time | Throughput |
|---|---|---|
| No confirms | 0.03–0.04 s | but failures are invisible |
| Confirms, await each publish | 1.98–2.06 s | about 2,400–2,500 msg/s |
| Confirms, batches of 100 | 0.07–0.09 s | about 55,000–70,000 msg/s |

Awaiting each publish costs about 0.4 ms per message here, a full round trip plus the broker's disk write, and on a real network the round trip alone is often a few milliseconds. Confirms are not what is slow: RabbitMQ [writes messages to disk in batches](https://www.rabbitmq.com/docs/confirms) to save fsync calls, so when several publishes are outstanding they share the wait. In batches of 100 the cost almost disappears, and every message is still confirmed.

```csharp
var pending = new List<(OutboxRow Row, Task Publish)>();
foreach (var row in batch)
    pending.Add((row, channel.BasicPublishAsync(exchange, row.RoutingKey, mandatory: true, persistent, row.Body).AsTask()));

foreach (var (row, publish) in pending)
{
    try { await publish; await MarkSentAsync(row); }
    catch (PublishException) { await RecordFailureAsync(row); } // retried on the next pass
}
```

Check each task, not `Task.WhenAll`, which only gives you the first exception; you need to know which rows failed. Two things to decide on purpose. Retrying a failed message after later ones succeeded changes the order, so if consumers rely on per-key order, stop the batch for that key at the first failure. And if a confirm never arrives because the connection drops, the message may or may not be stored, so a retry can create a duplicate. That is normal at-least-once delivery, and why consumers [must be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) anyway.

To cap how many confirms are outstanding across channels, `CreateChannelOptions` takes a `RateLimiter`. Options you build yourself [have none unless you pass one](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.1/projects/RabbitMQ.Client/CreateChannelOptions.cs), so a loop that does not await can have any number in flight.

## Checklist

- [ ]  Every channel that publishes business messages has confirms and tracking on.
- [ ]  `PublishException` is handled: retried, parked or surfaced, never swallowed.
- [ ]  Publishes use `mandatory: true`, or the exchange has an alternate exchange, so unroutable messages are noticed.
- [ ]  An outbox row is marked sent, or an incoming message acked, only after the confirm.
- [ ]  High-volume publishers confirm in batches, and handle failures per message.

Confirms are the publishing half; the consuming half, what happens to messages a consumer cannot handle, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html). Where the same gap shows up in real code: [Microsoft's eShop](https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html) and [a MassTransit outbox bug](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). All 40 checks: [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

All RabbitMQ articles on this site, grouped by where messages go missing: [RabbitMQ in .NET, tested](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
