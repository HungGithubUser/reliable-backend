# MassTransit Publish when RabbitMQ goes away: it waits, a cancelled publish may still arrive, and one success can deliver twice

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a RabbitMQ Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html
- Summary: Without a cancellation token, Publish waits and does not throw: with a frozen broker it was still pending after 150 s. A cancelled one may still be delivered.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqPublishOutageTests.cs)

**Does MassTransit `Publish` hang when RabbitMQ is down? In my tests of 8.5.13 it did: without a cancellation token, it waited for the broker and did not throw.** Pass a token with a deadline. After a timeout, the message may still be delivered.

An outbox relay, or any code that publishes after a database commit, has to decide what a failed publish means. The [strategies I tested earlier](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) assumed two things: a failure shows up as an exception, and a failed publish was not delivered. With MassTransit on RabbitMQ, neither held when the broker went away:

- **[Without a token, `Publish` waits and does not throw.](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#waits)** With a frozen broker it was still pending after 150 seconds.
- **[A cancelled `Publish` may still be delivered.](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#unknown)** With a frozen broker and the default heartbeat, 4 of 4 were.
- **[One successful `Publish` can deliver twice.](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#twice)** The two copies had different `MessageId`s, so an inbox does not drop the second one, unless you set the id yourself.

**So give every publish a deadline and your own `MessageId`, and treat a timeout as "maybe delivered".** [The details are below](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#todo).

If an API request hangs on `Publish`, consider MassTransit's [EF Core bus outbox](https://masstransit.massient.com/concepts/outbox). The message is then saved with your data in `SaveChangesAsync`, and a background service sends it to RabbitMQ later. **Call `Publish` before `SaveChangesAsync`:** outside a consumer, an event published after the save is [dropped without an error](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html). Inject `IPublishEndpoint` for this, not `IBus`: only the scoped interfaces write to the outbox, and [not in every set-up](https://hunggithubuser.github.io/reliable-backend/blog/evolutionary-architecture-masstransit-outbox-review.html#other-ways).

I tested MassTransit 8.5.13 against a real RabbitMQ 4.1 container, with default settings unless stated. v9 changed how a publish recovers from a lost connection; I did not test it.

## The results

Two publishes start at the same moment during each outage: one without a cancellation token, and one with a 5-second token.

|  | Publish, no token | Publish, 5 s token |
|---|---|---|
| Broker restart (10 s) | Waited, completed after the restart (13.0 to 20.7 s). Delivered once. | Cancelled at 5.0 s. Not delivered (0 of 4). |
| Broker frozen | Still pending at 150 s, no exception. Completed the moment the broker resumed. Delivered once. | Cancelled at 5.0 s. **Delivered anyway** (4 of 4). |
| Frozen, 10 s heartbeat | Still pending at 60 s, no exception. **Delivered twice** (4 of 4). | Cancelled at 5.0 s. Delivered in 1 of 4 runs. |

- **Broker restart:** `rabbitmqctl stop_app`, then `start_app` 10 seconds later. This stops the RabbitMQ application while its Erlang node keeps running, and closes all connections.
- **Broker frozen:** `docker pause`. The TCP connection stays open and nothing answers, as in a hung VM or some network partitions.
- **Broker frozen, 10-second heartbeat:** the same freeze, with `h.Heartbeat(10)` on the host. The default heartbeat is 60 seconds.

A consumer records what arrives. [The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/RabbitMqPublishOutageTests.cs) is in reliable-orders. Each scenario ran four times with the new test, and the plain frozen case five more times with an earlier version.

## What to do in a relay or publisher

```csharp
// row.MessageId was stored with the outbox row, so every attempt sends the same id
using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
deadline.CancelAfter(TimeSpan.FromSeconds(10));
try
{
    await bus.Publish(message, ctx => ctx.MessageId = row.MessageId, deadline.Token);
    row.PublishedAt = DateTime.UtcNow;    // confirmed (also if no queue was bound); save this
}
catch (OperationCanceledException)
{
    // unknown, not failed: leave the row unpublished, do not count an attempt, send it again later
}
```

I ran this block as a relay, with `Send` to a fixed exchange instead of `Publish`. The broker was frozen for 40 seconds and later stopped for 10, while 450 rows were written. In 6 of 6 runs every message arrived, and the one or two that arrived twice had the same `MessageId` both times. Without the `MessageId` line, the two copies had different ids.

- **Always pass a token with a deadline** to `Publish`, linked to the host's stopping token as above. A cancellation at shutdown is just as "unknown" as one from the timeout.
- **Update to 8.5.13 before you rely on the token.** A user of 8.x [reported](https://github.com/MassTransit/MassTransit/issues/6271) publishes that never completed after a network failover, although their tokens were cancelled. MassTransit's author ran the same reproduction on 8.5.13 and every publish completed or failed. That version moved to RabbitMQ.Client 7.3.0. If you cannot update, the reporter's workaround is `Task.WaitAsync(timeout)` around the publish. It throws a `TimeoutException`, so catch that as well. It frees your code, but the publish itself stays pending: treat it as "maybe delivered" too.
- **Set the `MessageId` yourself, on the first attempt too**: `Publish(message, ctx => ctx.MessageId = id, token)`. Store the id with the outbox row. A plain second `Publish` gets a new id, and so does each retry inside MassTransit.
- **Catch other exceptions too.** The block above catches only the cancellation. When MassTransit's author ran the reproduction above on 8.5.13, 27 of about 192,000 publishes ended with an `AlreadyClosedException` or a `ChannelClosedException`. In a `BackgroundService`, an exception that nobody catches stops the whole host by default. After one of these two, log it, leave the row unpublished and send it again later with the same `MessageId`. Another exception can mean that this message will never succeed: [count those, and park the row](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) after a few tries.
- **Treat cancellation and timeouts as "maybe delivered".** If order matters, stop at that row until it is sent: later rows can overtake it. Retry the same message with the same `MessageId`, and make consumers [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Do not count these as message failures.** They are usually broker-level failures. In a retry-then-park relay, counting them parks healthy messages, as [that post measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html).
- **Alert on a row that keeps timing out.** A timeout can also hide a rejection by the broker, because MassTransit 8.5.13 retries a nack instead of throwing. I tested it with a full queue that rejects new messages (`reject-publish`). RabbitMQ.Client threw a `PublishException` at once. MassTransit gave only the timeout, with no reason. If the exchange also feeds a healthy queue, every retry puts one more copy there: 2 copies in 10 seconds, and 4 or 5 after a minute without a deadline.
- **Let a row wait after a timeout.** My test relay read the oldest 20 rows at a time. With 20 rows for a full queue at the front, none of the 48 good rows behind them was sent in 4 minutes. With a wait of 5 minutes before a row was tried again, all 48 were sent within those 4 minutes. The wait has to be longer than one pass over the bad rows (20 rows × 10 seconds here). After a real outage, the good rows that timed out wait that long too. Rows then overtake each other, so do not do this where order matters.
- **Keep database transactions short.** If the relay holds locks while publishing, a frozen broker holds them too. Claiming rows with a lease avoids that. Make it much longer than the publish deadline, or than all deadlines of a batch together: in the relay test with a 10-second heartbeat, one publish in every freeze was cancelled only after 20 seconds, although its deadline was 10.
- **Alert on the age of the oldest unpublished row.** A hung publish produces no error to alert on.

MassTransit's own EF Core bus outbox already sets the deadline and the `MessageId` for you: in the 8.5.13 source it sends with the stored `MessageId` and a deadline of 10 seconds (`MessageDeliveryTimeout`).

## 1. Why Publish hangs: without a token, it waits for the broker

In no scenario did a publish without a token throw.

- Across the restart, it waited and went through once the broker was back. That is helpful.
- Against a frozen broker, it waited for at least 150 seconds, the longest window I ran.
- With a 10-second heartbeat, it still had not failed after 60 seconds.

MassTransit has no publish timeout of its own. Its RabbitMQ host settings cover the connection, not a publish. Its own tests bound a publish by passing a `CancellationToken`, and that is the tool to use.

The heartbeat does not replace it. The RabbitMQ client uses it to declare a silent connection dead, but MassTransit then retries the publish on a new connection, up to 1000 times in the source. So in the 10-second case the publish went on waiting.

A relay that publishes inside a database transaction (as in the [EshopModularMonoliths review](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html)) holds its transaction, its row locks and a pooled connection for as long as that lasts.

## 2. A cancelled publish may or may not be delivered

The 5-second publish was cancelled in every run. Whether its message arrived depended on the outage:

- always, after the plain freeze;
- once in four runs, with the 10-second heartbeat;
- never, across the restart.

When the broker is frozen, the client has already written the message to the socket, and the broker's network stack accepts the bytes. When the broker resumes, it reads them. AMQP has no way to take a published message back, so cancelling only stops the caller from waiting for the confirmation. It cannot unsend.

So a cancelled or timed-out publish means *unknown*, not *failed*. A relay that retries it may deliver it twice. One that marks it as failed ([strategy 1](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html)) may record a failure for a message that was delivered.

## 3. A publish that "completed" once was delivered twice

With the 10-second heartbeat, the publish without a token completed once, after the broker resumed. Its message reached the consumer twice in all four runs. In at least one run neither copy was flagged as a broker redelivery. So the message was published twice: once on the old connection and again after MassTransit reconnected. The caller saw a single successful `Publish`.

### The two copies do not share a MessageId

The test did not record the ids, so I ran the same 60-second freeze twice in a small check outside it. Each time, the two copies of a plain `Publish` had **different** `MessageId`s. With `ctx.MessageId = id`, both copies had that id.

The reason is in the source: MassTransit's retry [builds a new send context for each attempt](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Transports/SendTransport.cs), and a new context gets a new id. A consumer or [inbox](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-duplicate-detection-window-dotnet.html) that deduplicates by `MessageId` then sees two different messages.

Two deliveries are ordinary at-least-once behaviour: duplicates do not need a crash or a retry in your code.

## What this test does not cover

- One version pair (MassTransit 8.5.13, RabbitMQ 4.1). I did not run the default 60-second heartbeat past 150 seconds.
- MassTransit v9. Its [release notes](https://masstransit.massient.com/reference/change-log) list changes to RabbitMQ reconnecting and publisher-confirm recovery (9.1 to 9.2.5). Support for v8 [has 31 December 2026 as its end date](https://massient.com/), and v9 needs a license.
- `docker pause` keeps the TCP connection accepting bytes. A partition that drops packets behaves differently for writes; in that case, a cancelled publish is less likely to have reached the broker.
- Publisher confirms are on by default in MassTransit's RabbitMQ transport. With them off, a publish can "complete" without the broker having the message. See [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html).
- Delivery order is not measured. MassTransit consumers run concurrently by default, so the order the test's consumer recorded says nothing about queue order.

## Related tests

- The database side of the same problem, a COMMIT that times out and commits anyway: [Npgsql when PostgreSQL stops answering](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-frozen-postgresql-timeouts-commit-dotnet.html).
- The Kafka version of this test: [Confluent.Kafka ProduceAsync when the broker freezes](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html).
- The consumer side: [a MassTransit consumer when RabbitMQ goes away mid-message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html) (measured: the handler runs twice if the connection closes before the ack).
- The same broker outage with Wolverine instead of MassTransit: [durable outbox vs Inline vs Buffered](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html), measured.

More: [the RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the advice to retry with the same id now says that you have to set `MessageId` yourself, because a plain second `Publish` gets a new one, and to set it on the first attempt too, because MassTransit's own retry also gets a new one. The description now gives the cancelled publish as delivered in 4 of 4 freezes with the default heartbeat and 1 of 4 with a 10 s heartbeat, as the table always did.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
