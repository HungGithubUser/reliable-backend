# Azure Service Bus peek-lock in .NET: with lock renewal off, a slow handler ran 10 times and was dead-lettered

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with an Azure Service Bus emulator Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html
- Summary: With lock renewal off, an 8 s handler on a 5 s lock ran 10 times and was dead-lettered. With the default renewal, a 12 s handler ran once. Emulator test.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [an Azure Service Bus emulator Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusPeekLockSlowHandlerTests.cs)

Your Azure Service Bus handler is slower than the message lock. Does the message go to a second handler while the first is still working?

- **With the SDK's default lock renewal: not in this test.** A 12-second handler on a 5-second lock ran once and completed. The default renews for up to 5 minutes.
- **With renewal off: yes.** An 8-second handler ran 10 times. Every `CompleteMessageAsync` threw `MessageLockLost`, and the message ended in the dead-letter queue.

So keep renewal on, **set `MaxAutoLockRenewalDuration` above your slowest handler**, and make the side effect idempotent, because a lock can still be lost. [The full list is below](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-peek-lock-slow-handler-dotnet.html#do).

I measured this with `ServiceBusProcessor` from Azure.Messaging.ServiceBus 7.21.0, against the Service Bus emulator 2.0.1 in Testcontainers, not against Azure itself. The queues had a lock duration of 5 seconds and a max delivery count of 10. The emulator shows how the SDK and the lock rules behave. It does not prove the timing on Azure.

**Do you use sessions?** Version 7.21.0 has [a bug that can stop a `ServiceBusSessionProcessor`](https://github.com/Azure/azure-sdk-for-net/issues/63538). On 24 December 2026 [the fix](https://github.com/Azure/azure-sdk-for-net/blob/main/sdk/servicebus/Azure.Messaging.ServiceBus/CHANGELOG.md) was not in a stable release yet. This page is about the plain `ServiceBusProcessor`.

## The results

All three queues had a 5 s lock.

| Scenario | Handler starts | Side effects | Most running at once | `DeliveryCount` values | `CompleteMessageAsync` | Where the message ended |
|---|---|---|---|---|---|---|
| 8 s handler, renewal off | **10**, one every 5 s | **10** | 2 | 1 to 10 | `MessageLockLost`, all 10 times | Dead-letter queue, `MaxDeliveryCountExceeded`, seen at 50.8 s |
| 12 s handler, default renewal (5 min) | 1 | 1 | 1 | 1 | OK at 12.2 to 12.3 s | Completed. Queue and dead-letter queue empty |
| Handler always throws | 10, all within 0.2 s | 0 | 1 | 1 to 10 | Not called (the processor abandons; inferred: 10 deliveries in 0.2 s, faster than any lock expiry) | Dead-letter queue, `MaxDeliveryCountExceeded`, seen at 0.5 to 0.6 s |

Scenario 1, as the test prints it (run 2, shortened):

```
Renewal off, lock 5 s, handler works 8 s, MaxConcurrentCalls 4
  handler starts: 10, max running at once: 2, side effects: 10, in 50.8 s
  start handler 1 at 0.4 s, DeliveryCount 1, lock left 5.0 s
  start handler 2 at 5.4 s, DeliveryCount 2, lock left 5.0 s
  start handler 3 at 10.4 s, DeliveryCount 3, lock left 5.0 s
  ...
  start handler 10 at 45.5 s, DeliveryCount 10, lock left 5.0 s
  finish handler 1 at 8.7 s, complete: ServiceBusException Reason=MessageLockLost
  finish handler 2 at 13.7 s, complete: ServiceBusException Reason=MessageLockLost
  ...
  finish handler 10 at 53.8 s, complete: ServiceBusException Reason=MessageLockLost
  MessageLockLostAsync events: 10: handler 1 at 5.4 s (lock expired),
    handler 2 at 10.4 s (lock expired), ... handler 10 at 50.5 s (lock expired)
  ProcessErrorAsync calls: 0
  dead-lettered at 50.8 s: MessageId=order-1 DeliveryCount=10
    DeadLetterReason=MaxDeliveryCountExceeded
    DeadLetterErrorDescription=Message could not be consumed after 10 delivery attempts.
```

## The setup: a 5 s lock, three handlers

The emulator ran in Testcontainers with a config file that declared three queues, each with `LockDuration` `PT5S` and `MaxDeliveryCount` 10. One message per queue, one `ServiceBusProcessor` per scenario:

1. **Renewal off.** `MaxAutoLockRenewalDuration = TimeSpan.Zero`, `MaxConcurrentCalls = 4`, `AutoCompleteMessages = false`. The handler works for 8 seconds, counts a side effect ("card charged"), then calls `CompleteMessageAsync` itself and records what it throws.
2. **Default renewal.** The same, but `MaxAutoLockRenewalDuration` left at its default, and a handler that works for 12 seconds, more than two lock durations. While it works, it records every new value of `Message.LockedUntil`.
3. **A handler that always throws.** All processor options at their defaults.

Every handler start records the message's `DeliveryCount`. Every handler also subscribes to `args.MessageLockLostAsync`. The test polls the dead-letter queue and records the dead-letter reason and description.

```
await using var processor = client.CreateProcessor(queue, new ServiceBusProcessorOptions
{
    MaxAutoLockRenewalDuration = TimeSpan.Zero,  // renewal off
    MaxConcurrentCalls = 4,
    AutoCompleteMessages = false,
});
processor.ProcessMessageAsync += async args =>
{
    await Task.Delay(TimeSpan.FromSeconds(8));  // slower than the 5 s lock
    Interlocked.Increment(ref sideEffects);
    await args.CompleteMessageAsync(args.Message);  // what does this throw?
};
```

The final version of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/AzureServiceBus.Tests/ServiceBusPeekLockSlowHandlerTests.cs) passed twice in a row. The counts were the same in both runs. The times below are from both runs.

## 1. Without renewal, the message went to a second handler while the first was still working

Handler 1 started at 0.4 s. Its lock ran out at 5.4 s, and in the same tenth of a second handler 2 started with the same message and `DeliveryCount` 2. Handler 1 was still in the middle of its 8 seconds. For about 3 seconds, two handlers worked on the same message at once.

That went on. A new handler started every 5 seconds, each with the next `DeliveryCount`: 1, 2, 3 and up to 10. Never more than two ran at once, because each one finished 8 seconds after it started.

### What about one call at a time, or two instances?

I tested neither. The processor had `MaxConcurrentCalls = 4`. With the default of 1, the runs would not overlap in one processor. Handler 1 would return at 8 s, and only then would the processor receive the message again, with DeliveryCount 2. Reading `ServiceBusProcessor.cs`, the same 10 runs and the dead-letter queue would follow, one after another.

A second instance of your service, or any other receiver on the queue, would get the message while handler 1 is still working. Service Bus does not know who is still working.

## 2. Every `CompleteMessageAsync` threw `MessageLockLost`, and the message was never completed

Handler 1 finished at 8.7 s and called `CompleteMessageAsync`. It threw a `ServiceBusException` with `Reason = MessageLockLost`. Its lock had expired at 5.4 s, and the message now belonged to handler 2.

The same happened to all 10 handlers. Without lock renewal, an 8-second handler on a 5-second lock can never complete. The message was not stuck in a loop forever, though: after the 10th lock expired, Service Bus moved it to the dead-letter queue. The test saw it there at 50.8 s, in both runs, with:

- `DeadLetterReason`: `MaxDeliveryCountExceeded`
- `DeadLetterErrorDescription`: "Message could not be consumed after 10 delivery attempts."
- `DeliveryCount`: 10

So one message caused 10 handler runs and 10 side effects, and still ended in the dead-letter queue as if it had failed. No exception escaped the handlers. `ProcessErrorAsync` was called 0 times, because the handler caught the exception from `CompleteMessageAsync`. With `AutoCompleteMessages = true` the processor would complete the message itself and, reading `ReceiverManager.cs`, pass the lock-lost exception to `ProcessErrorAsync` with error source `Complete`. I did not test that.

Handler 10 did its side effect and tried to complete at 53.8 s. By then the message had been in the dead-letter queue for at least 3 seconds. A slow handler can do its work after the message is already "failed".

## 3. The SDK raised `MessageLockLostAsync` within 0.1 s of each expired lock

Every handler got a `MessageLockLostAsync` event within 0.1 s of its lock running out: handler 1 at 5.4 s, handler 2 at 10.4 s, and so on, 10 events in all. That was with renewal off. `ProcessMessageEventArgs` starts a timer on `Message.LockedUntil` for every message it hands out ([`ProcessMessageEventArgs.cs`](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/src/Processor/ProcessMessageEventArgs.cs)). Its doc comment says it is raised when the lock "has expired based on the `LockedUntil` property", or when renewing it fails with a non-transient error.

My handlers ignored the event and kept working. A real handler could use it to stop before doing the side effect: cancel your own `CancellationTokenSource` in the event, and pass its token to the work. `args.CancellationToken` is not that signal: it is the processor's own token, for stopping the processor.

## 4. With default renewal, one 12-second run, one completion

With `MaxAutoLockRenewalDuration` at its default of 5 minutes, the 12-second handler ran once, with `DeliveryCount` 1. `CompleteMessageAsync` succeeded at 12.2 s (run 1) and 12.3 s (run 2). No second delivery came in the 10 seconds the test waited afterwards. No lock-lost event, no `ProcessErrorAsync` call. The queue and its dead-letter queue were empty at the end.

The handler saw `Message.LockedUntil` move forward while it worked. As seconds after the first value:

- Run 2: 0.0, 2.4, 4.7, 7.2, 9.6. A renewal about every 2.4 seconds.
- Run 1: 0.0, 2.4, 4.7, 9.8, 12.2. One step was 5.1 s: that renewal arrived about 2.7 s late, within roughly 0.1 s of the lock running out (my reading, assuming the emulator sets LockedUntil to renewal time + 5 s). The output does not show why. There was no lock-lost event and the complete succeeded, but with a 5 s lock that margin is thin.

The 2.4-second steps match the SDK's renewal timing. `CalculateRenewDelay` in `ReceiverManager.cs` renews when the remaining lock time minus a buffer has passed. The buffer is half the remaining time, capped at 10 seconds (`MaximumRenewBufferDuration` in [`Constants.cs`](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/src/Constants.cs)), and there is up to 200 ms of jitter. With a 5-second lock that is a renewal at about 2.5 seconds. With the 1-minute default lock it would be about every 50 seconds.

The default renewal covers 5 minutes: `RenewMessageLockAsync` in `ReceiverManager.cs` stops renewing when `MaxAutoLockRenewalDuration` has passed. Reading that, a handler that runs longer than 5 minutes plus about one lock duration would be back in scenario 1. I did not wait that long. Setting it to `Timeout.InfiniteTimeSpan` renews without a limit, according to the property's doc comment.

## 5. A handler that always throws used its 10 deliveries in 0.2 s

When the handler threw, the processor abandoned the message and Service Bus delivered it again right away. Ten handler calls, with `DeliveryCount` 1 to 10, all within 0.2 seconds. `ProcessErrorAsync` was called 10 times, each with error source `ProcessMessageCallback` and the `InvalidOperationException`.

Then the message was in the dead-letter queue with the same reason and description as in scenario 1: `MaxDeliveryCountExceeded`, "Message could not be consumed after 10 delivery attempts." The test saw it there at 0.5 to 0.6 seconds (it polls every 500 ms).

From the dead-letter queue, the two failures look the same. A handler that threw 10 times and a handler that was 10 times too slow both end with `MaxDeliveryCountExceeded`. Only your logs can tell them apart. Service Bus also does not wait between attempts: an abandon makes the message available again at once. If you want a delay, you have to add it yourself ([how to wait between retries](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html)).

## What the docs and the source say about locks

- The lock: in peek-lock "the service holds an exclusive lock so that other competing receivers can't see it". When "the lock expires, the message goes back to the front of the retrieval order for redelivery." The default lock duration is 1 minute and the maximum is 5 minutes. ([Message transfers, locks, and settlement](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-transfers-locks-settlement))
- The count: "Whenever a message is delivered under a peek-lock, but is either explicitly abandoned or the lock has expired, the delivery count on the message is incremented." The default max delivery count is 10. Past it, the message moves to the dead-letter queue with reason `MaxDeliveryCountExceeded`. ([Service Bus dead-letter queues](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-dead-letter-queues))
- Renewal: `ServiceBusProcessorOptions.MaxAutoLockRenewalDuration` defaults to `TimeSpan.FromMinutes(5)`. Renewal is on only when the value is above zero or infinite, so `TimeSpan.Zero` turns it off. ([`ServiceBusProcessorOptions.cs`](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/src/Processor/ServiceBusProcessorOptions.cs), [`ReceiverManager.cs`](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/src/Processor/ReceiverManager.cs))
- When the handler throws, the processor abandons the message, unless the error was a lost lock. It also does not abandon after a `TaskCanceledException` while the processor is stopping: that message comes back when its lock runs out. (`ProcessOneMessage` in `ReceiverManager.cs`)
- `MaxConcurrentCalls` defaults to 1. (`ServiceBusProcessorOptions.cs`)

## What to do

- **Leave auto lock renewal on.** Turning it off with `TimeSpan.Zero` is what gave 10 runs and no completion.
- **Set `MaxAutoLockRenewalDuration` above your slowest handler.** The default is 5 minutes. If a handler can run longer, raise it, or use `Timeout.InfiniteTimeSpan` and put your own timeout in the handler. In Azure Functions the setting is [`maxAutoLockRenewalDuration` in `host.json`](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus#hostjson-settings), also 5 minutes by default. It does not apply to functions that receive a batch: there the lock duration of the queue or subscription is the limit (from the docs, not tested).
- **Be careful with `PrefetchCount`** (default 0, not tested here). The lock [starts when a message enters the prefetch buffer](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-prefetch), but in the source the processor renews only messages it has handed to a handler. So a message can lose its lock while it waits.
- **Set the lock duration above your normal processing time anyway.** The docs recommend this (the maximum is 5 minutes), so renewal is a safety net, not the plan. Do not make the lock much longer than you need: if your process crashes, the message comes back only when the lock runs out (from the docs, not tested).
- **Subscribe to `args.MessageLockLostAsync`** and stop the work when it fires, before the side effect if you can. In this test it fired within 0.1 s of the next handler starting. It is a client-side timer, so the SDK notes it can be subject to clock drift.
- **Treat `MessageLockLost` from `CompleteMessageAsync` as "I no longer hold this message".** Do not retry the complete. Another handler may have the message already, it may still come back, or it may be in the dead-letter queue. The [dead-letter docs](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-dead-letter-queues) say: "receive the message again and process it, rather than retrying the settlement on the original message." Log it as a warning: it means your work may run twice.
- **If you get `MessageLockLost` before the lock time is up, look at the connection.** When the link drops, or is closed after 10 idle minutes, completing a message you received on it [can fail with this error](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.21.0/sdk/servicebus/Azure.Messaging.ServiceBus/TROUBLESHOOTING.md#message-or-session-lock-is-lost-before-lock-expiration-time), although the lock has not expired (from the docs, not tested). The docs also list service updates and entity changes as causes. More renewal does not stop a link from dropping, so the handler still has to be idempotent.
- **Make the side effect idempotent.** Set the `MessageId` when you send, the same one on every attempt, and use it as the key. In this test one message ran its side effect 10 times. See [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Look at the logs before you replay the dead-letter queue.** `MaxDeliveryCountExceeded` came from both a throwing handler and a slow one. Replaying a "failed" message whose side effect already ran 10 times makes it 11.
- **Wait a moment before you rethrow a transient error.** 10 deliveries took 0.2 seconds. A short outage of a dependency is enough to dead-letter a message.

RabbitMQ has a similar problem with a different shape. There, a slow consumer runs into the [consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html). In my tests with a quorum queue, RabbitMQ 4.1 then closed the channel. RabbitMQ 4.4 cancelled the consumer and, with prefetch 1, left the channel open.

## What this test does not cover

- **The emulator, not the real service.** Service Bus emulator 2.0.1. Microsoft says it is "meant only for development and test purposes", and intended "specifically for sequential testing use cases"; scenario 1 had two handlers on one message at once. None of its listed limitations (no JMS, no partitioned entities, no AMQP web sockets) apply to these scenarios, but lock timing and the dead-letter description text may differ on Azure. The docs give it as "Message couldn't be consumed after maximum delivery attempts"; the emulator said "Message could not be consumed after 10 delivery attempts."
- **Licenses.** The emulator is under its own [Microsoft license terms](https://github.com/Azure/azure-service-bus-emulator-installer/blob/main/EMULATOR_EULA.txt), for local development and testing only, with no SLA. The test accepts that license in code (`WithAcceptLicenseAgreement(true)`), and the Testcontainers module also accepts the license of the SQL Server container it starts (`ACCEPT_EULA=Y`), so running the test means accepting both. Read them before you do.
- A max delivery count of 10, but set explicitly in the emulator config. The docs say 10 is the default; I did not check what the emulator uses when it is left out.
- One message, one processor, one client. Not a second service instance, not `MaxConcurrentCalls = 1` with a slow handler, not prefetch.
- `AutoCompleteMessages = true`. The handlers completed the message themselves so the test could catch the exception.
- A handler longer than `MaxAutoLockRenewalDuration`, and a lock lost for other reasons (a dropped connection, a service update).
- Sessions and `ServiceBusSessionProcessor`, which lock the session instead of the message: see [what happens when the session lock is lost mid-handler](https://hunggithubuser.github.io/reliable-backend/blog/azure-service-bus-session-lock-lost-order-dotnet.html). Topics and subscriptions.
- Manual renewal with `RenewMessageLockAsync`, and `ServiceBusReceiver` without the processor.

The same slow-handler problem on Redis Streams: [XAUTOCLAIM took a message from a consumer that was still working](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
