# Four ways a .NET RabbitMQ app loses or duplicates messages, shown on Microsoft's eShop

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-16
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/eshop-messaging-reliability-review.html
- Summary: A reliability review of the messaging path in dotnet/eShop: failed messages acked and lost, an outbox that never re-sends, no publisher confirms, and a handler that removes stock twice. Each finding proven by a failing test, with the fix.

Duong Quang Hung · 16 December 2026 · Code and tests: [eshop-reliability-review](https://github.com/HungGithubUser/eshop-reliability-review)

eShop is Microsoft's reference app for .NET microservices. Its messaging code is clean, readable and close to what many teams ship. That makes it a good place to show the four failure paths I look for first in any review, each with a test that proves it.

A fair warning before we start: eShop is a demo, not a shop. Its authors say so in the code, and several gaps below are flagged in their own comments. The point here is not that eShop is wrong. It is that the same code, copied into a real system, behaves exactly like this. I checked commit `f75cb1d` (30 November 2026). All quotes are from eShop, MIT licensed.

The foundations are good, so let's credit them first. Business changes and their outgoing events are saved in one database transaction (an outbox). Messages are published as persistent, queues are durable, the consumer uses manual acknowledgement, and order status changes ignore late or repeated events. The trouble is in what happens **after** something fails.

## 1. The handler fails, the message is acknowledged anyway

Here is the end of `RabbitMQEventBus.OnMessageReceived`:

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

The ack sits outside the `try`, so it runs whether the handler worked or not. The queue is declared with `arguments: null`, so there is no dead-letter exchange either. A database timeout inside a handler means the message is gone, with one warning in the log as the only trace.

What that costs: if Ordering's payment-succeeded handler hits that timeout, the order stays in "stock confirmed" forever and Catalog never reduces stock. Nobody is told.

**The test** runs eShop's real consumer against a fake channel, makes the handler throw, and asserts the message was not acked. It fails: the delivery tag is acked once.

**The fix:** ack only on success. Send transient failures to a retry queue with a delay; send permanent ones (bad JSON, validation) to a parking queue with `BasicNackAsync(requeue: false)` and a dead-letter exchange. Then someone can see them and replay them. The setup, with delayed retries and two traps, is in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).

## 2. The outbox writes the event, but nothing ever re-sends it

eShop saves events in the same transaction as the order, which is exactly right. Publishing happens right after the commit:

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

The pending query looks for events of **this** transaction that were **never tried**. An event marked "failed", or left "in progress" because the process died between two lines, matches neither condition, and no background job looks for it later. The publish does retry two network exceptions with backoff, which covers short blips inside one process. It does not survive a restart.

So the outbox has the event safely stored, and that is where it stays. The order waits in "awaiting validation" until someone notices and fixes it by hand.

**The tests** use eShop's own event log service on in-memory SQLite: one marks an event failed, one leaves it in progress, and both then ask "what still needs sending?" Both get an empty list.

**The fix:** a small background relay that publishes everything not yet published, by state and age instead of transaction id. That is the half of the outbox pattern that turns "stored" into "delivered". (I wrote about the full pattern in [the outbox post](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).)

## 3. "Published" before the broker says it has it

The publish channel is created with `CreateChannelAsync()` and no options, so publisher confirms are off. `BasicPublishAsync` returns once the message is written to the socket, and the event is marked published. If the broker restarts before writing it to disk, the event is lost, and the outbox says it was sent.

There is a second gap. eShop publishes with `mandatory: true`, which tells RabbitMQ to send back messages that no queue is bound for. But nothing subscribes to those returns, so they vanish too.

**The tests** check the channel options and the return handler: confirms are not requested, and a returned message reaches no listener. This one is partly protocol knowledge rather than a crash you can watch, and the report says so.

**The fix:** turn on publisher confirms with tracking, and handle returned messages as failures so the relay from point 2 tries again.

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

RabbitMQ delivers at least once. If Catalog saves and then crashes before the ack, the same message comes back and stock is reduced again. The test starts with 10 units, delivers an order of 2 twice, and expects 8. It gets 6.

This matters more once you fix point 2: a relay that re-sends events will deliver some of them twice by design. Duplicates stop being rare.

**The fix:** record processed event ids per handler in the same transaction as the stock change, and skip ids already seen. My [idempotent consumers post](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) walks through it.

## What was checked and was fine

- Order status transitions are guarded, so a late or repeated status event is ignored.
- OrderProcessor's grace-period loop re-sends its event every cycle, so it heals itself.
- The Basket delete and the Catalog stock check are safe to repeat.
- I suspected a message without trace headers would crash the consumer before the ack. A test showed OpenTelemetry handles it, so I dropped that finding.

That list matters as much as the findings. A review that only reports problems leaves you wondering what was looked at.

## How to check your own system

Four questions, one per finding. You can answer each in an hour with a code search:

1. Find every `Ack`, `Complete` or `Commit` in your consumers. Does it run when the handler threw?
2. Find what publishes your outbox rows. Does anything pick up a row whose first publish failed, after a restart?
3. Are publisher confirms (or your broker's equivalent) on, and are returned or rejected messages handled?
4. Pick your handler with the biggest side effect: money, stock, email. What happens if its message arrives twice?

The full report, with business impact, effort estimates and all ten tests, is on GitHub: [eshop-reliability-review](https://github.com/HungGithubUser/eshop-reliability-review). The tests need no Docker: they run on fakes and in-memory SQLite. I have shared the findings and tests with the eShop team in [issue #1134](https://github.com/dotnet/eShop/issues/1134), with an offer to send fixes.

The same method on another widely copied reference application, with an outbox and inbox per module: [What I would change in modular-monolith-with-ddd's outbox and inbox before production](https://hunggithubuser.github.io/reliable-backend/blog/modular-monolith-with-ddd-outbox-review.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
