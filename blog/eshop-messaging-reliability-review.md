# Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html
- Summary: eShop acks a message even when its handler fails, so it is lost. Also: an outbox that never re-sends, no publisher confirms, and stock removed twice.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 16 December 2026 · Code and tests: [eshop-reliability-review](https://github.com/HungGithubUser/eshop-reliability-review)

When something fails, eShop's messaging can lose an event for good or apply it twice. I reviewed that code as I would a client's, and backed each of the four findings below with a failing test. For finding 3, the test shows the missing setting, not a lost message.

eShop is Microsoft's reference app for .NET microservices: a demo, not a shop. Its authors say in the code that a real app should handle the first of these gaps differently, so this page shows a review method, not faults in their work. Microsoft did not order this review. The findings matter if you copied the same code into a real system.

There is also an [open pull request by someone else](https://github.com/dotnet/eShop/pull/1138) that proposes a fix for each of them. On 25 December 2026 it was not merged, and the eShop team had not replied.

1. **High. A handler fails:** the message is acknowledged anyway, and lost. **Fix:** acknowledge only on success, and keep failed messages in a retry or parking queue.
2. **High. A publish fails:** the event stays in the outbox, and nothing sends it again. **Fix:** a background relay that sends what is left.
3. **Medium. An event is marked "published"** before the broker confirms it has it. **Fix:** turn on publisher confirms.
4. **Medium. "Order paid" arrives twice:** stock is reduced twice. **Fix:** remember which events were handled.

Fix 4 goes before 1 and 2, or together with them, because retries and a relay deliver some events twice. My estimate in the report is about three days for all four, tests included.

I checked commit [`f75cb1d`](https://github.com/dotnet/eShop/tree/f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd) (30 November 2026). It was still the newest on the main branch on 24 December, so all four findings still applied then. All quotes are from eShop, MIT licensed, with log lines left out.

The foundations are good. Business changes and their outgoing events are saved in one database transaction (an outbox). Messages are published as persistent, queues are durable, the consumer uses manual acknowledgement, and almost all order status changes ignore late or repeated events. The gaps are in what happens **after** something fails.

## 1. The handler fails, the message is acknowledged anyway

This is the end of `RabbitMQEventBus.OnMessageReceived`:

```
catch (Exception ex)
{
    logger.LogWarning(ex, "Error Processing message \"{Message}\"", message);
    activity.SetExceptionTags(ex);
}

// Even on exception we take the message off the queue.
// in a REAL WORLD app this should be handled with a Dead Letter Exchange (DLX).
await _consumerChannel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false);
```

The ack sits outside the `try`, so it runs whether the handler worked or not. The queue is declared with `arguments: null`, so there is no dead-letter exchange either. The message is gone, and one warning in the log is the only trace.

**What it costs:** say the database is down while Ordering handles "payment succeeded". EF Core's own retries, which Ordering turns on, cover a short outage. If it lasts longer, the order stays in "stock confirmed" forever, Catalog never reduces stock, and nobody is told.

**The test** runs eShop's real consumer against a fake channel, makes the handler throw, and asserts the message was not acked. It fails: the delivery tag is acked once.

**The fix:** ack only on success.

- Transient failures go to a retry queue with a delay.
- Permanent ones (bad JSON, validation) go to a parking queue, with `BasicNackAsync(requeue: false)` and a dead-letter exchange, where someone can see and replay them.

The setup is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), with delayed retries and two traps. One of them: declaring an existing queue again with a dead-letter exchange fails.

## 2. The outbox stores the event, but nothing sends it again

eShop saves events in the same transaction as the order, which is exactly right. It publishes them right after the commit:

```
var pendingLogEvents = await _eventLogService
    .RetrieveEventLogsPendingToPublishAsync(transactionId);

foreach (var logEvt in pendingLogEvents)
{
    try
    {
        await _eventLogService.MarkEventAsInProgressAsync(logEvt.EventId);
        await _eventBus.PublishAsync(logEvt.IntegrationEvent);
        await _eventLogService.MarkEventAsPublishedAsync(logEvt.EventId);
    }
    catch (Exception ex)
    {
        await _eventLogService.MarkEventAsFailedAsync(logEvt.EventId);
    }
}
```

The pending query returns only events of **this** transaction that were **never tried**. An event marked "failed", or left "in progress" because the process died between two lines, is not returned, and no background job looks for it later.

The publish code has a retry with backoff for two network exceptions, but it never runs: the asynchronous publish is started with Polly's synchronous `Execute`, which returns before the publish has failed. In a later check, a `SocketException` from the channel led to one attempt and no retry. (The report, and this page until 23 December, said this retry covers short outages. That was wrong.)

**What it costs:** the event is safely stored, and that is where it stays. The order waits in "awaiting validation" until someone notices and fixes it by hand.

**The tests** use eShop's own event log service on in-memory SQLite: one marks an event failed, one leaves it in progress, and both then ask "what still needs sending?" Both get an empty list.

**The fix:** a small background relay that publishes everything not yet published, by state and age instead of transaction id. That half of the [outbox pattern](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) turns "stored" into "delivered". Let only one instance do this at a time, as that page shows. An event sent late can arrive after a newer one, so a handler that sets a value, such as a price, needs a [version check](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#version).

## 3. "Published" before the broker says it has it

The publish channel is created with `CreateChannelAsync()` and no options, so publisher confirms are off. `BasicPublishAsync` returns once the client has queued the message for sending, and the event is marked published. If the broker restarts before it has stored the message, the event is lost, and the outbox says it was sent.

There is a second gap. eShop publishes with `mandatory: true`, which tells RabbitMQ to send back messages that no queue is bound for. But nothing subscribes to those returns, so they vanish too.

**The tests** check the channel options and the return handler: confirms are not requested, and nothing listens for returned messages. They prove the precondition. The loss itself follows from how the RabbitMQ protocol works and was not reproduced, and the report says so.

**The fix:** turn on [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html) with tracking, and treat a returned message as a failed publish, so the relay from point 2 tries again. An event that no service subscribes to comes back every time. After a few returns, set that event aside, keep it, and raise an alert. Do not count failures while the broker is down: those events must still be sent.

## 4. A redelivered "order paid" removes stock twice

Catalog's handler for `OrderStatusChangedToPaid`:

```
foreach (var orderStockItem in @event.OrderStockItems)
{
    var catalogItem = await catalogContext.CatalogItems.FindAsync(orderStockItem.ProductId);
    catalogItem?.RemoveStock(orderStockItem.Units);
}
await catalogContext.SaveChangesAsync();
```

RabbitMQ delivers at least once. If Catalog saves and then crashes before the ack, the same message comes back and stock is reduced again.

**The test** starts with 10 units, delivers an order of 2 twice, and expects 8. It gets 6.

**The fix:** record processed event ids per handler in the same transaction as the stock change, and skip ids already seen. My [idempotent consumers post](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) walks through it.

**Do this before fixes 1 and 2, or together with them.** Retries and a relay deliver some events twice by design, so duplicates stop being rare.

**Check your payment handler too.** eShop only simulates the payment, so a repeated "stock confirmed" event does no harm there. If your copy calls a real payment provider, a repeat can charge the customer twice. Pass the order id as the provider's idempotency key, and check how long the provider remembers it.

## What was checked and was fine

- Order status transitions are guarded, so a late or repeated status event is ignored. The exception is a repeated "payment failed": it cancels the order again and sends a second "cancelled" event, which is harmless today.
- One case of this is not fine in a real shop, and I had missed it (from reading the code, not tested). If a customer cancels while the payment is running, the late "payment succeeded" is ignored too. The log shows that the event arrived, but not that it was ignored. In a real shop that is a paid, cancelled order that needs a refund. Someone else has proposed a change in [pull request #1077](https://github.com/dotnet/eShop/pull/1077).
- OrderProcessor's grace-period loop sends its event again every cycle while the order is still waiting, so a lost event is replaced. From reading the code: a publish that throws stops the whole process, so something has to restart it.
- The Catalog stock check is safe to repeat. The Basket delete is safe to repeat at once, but a late one empties a basket the customer has filled again.
- I suspected a message without trace headers would crash the consumer before the ack. A test showed OpenTelemetry handles it, so I dropped that finding.

That list matters as much as the findings. A review that only reports problems leaves you wondering what was looked at.

## How to check your own system

Four questions, one per finding. You can answer each in an hour with a code search:

1. Find every `Ack`, `Complete` or `Commit` in your consumers. Does it run when the handler threw?
2. Find what publishes your outbox rows. Does anything pick up a row whose first publish failed, after a restart?
3. Are publisher confirms (or your broker's equivalent) on, and are returned or rejected messages handled?
4. Pick your handler with the biggest side effect: money, stock, email. What happens if its message arrives twice?

## The report and the tests

The full report, with business impact, effort estimates and all ten tests, is on GitHub: [eshop-reliability-review](https://github.com/HungGithubUser/eshop-reliability-review). The tests need no Docker: they run on fakes and in-memory SQLite. I have shared the findings and tests with the eShop team in [issue #1134](https://github.com/dotnet/eShop/issues/1134), with an offer to send fixes.

The same method on another widely copied reference application, with an outbox and inbox per module: [What I would change in modular-monolith-with-ddd's outbox and inbox before production](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
