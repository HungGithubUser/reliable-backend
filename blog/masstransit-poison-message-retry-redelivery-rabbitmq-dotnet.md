# MassTransit poison messages on RabbitMQ: in-memory retry holds the consumer, redelivery multiplies handler calls, and without the delayed-exchange plugin the endpoint stalls

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a RabbitMQ Testcontainers test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html
- Summary: By default a failing message runs once, then goes to _error. Retry holds its slot; UseDelayedRedelivery stalled without the delayed-exchange plugin.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a RabbitMQ Testcontainers test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitPoisonMessageRetryTests.cs)

A message comes in and the handler throws. Every time. Maybe the payload is bad, maybe it points at a row that does not exist. How many times does MassTransit run your handler on RabbitMQ, where does the message end up, and what happens to the messages behind it?

- **[With the defaults](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#defaults)**, the handler runs once and the message goes to the `_error` queue. A database that was busy for a second gets the same treatment as a bad message.
- **[In-memory retry](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#retry)** (`UseMessageRetry`) keeps the message and its concurrency slot while it waits. At a concurrency of 1, `Interval(3, 1 s)` delayed every message behind it by at least 3 seconds.
- **[Delayed redelivery](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#redelivery)** (`UseDelayedRedelivery`) frees the slot, but multiplies the calls: 2 redeliveries with 1 retry ran the handler 6 times.
- **[Without the delayed-exchange plugin](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#plugin)**, delayed redelivery stopped the endpoint: no other message was handled, and nothing reached the error queue. It also held up a healthy queue on the same bus, for about 20 seconds at a time.

So use a short in-memory retry for transient failures, redelivery for longer waits, and `Ignore` in both for exceptions that never succeed. The details are in [what to do](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#todo).

I measured this with MassTransit 8.5.13 against a real RabbitMQ 4.1 container, with one message handled at a time.

## The results

Three messages are published one after the other: **P** (poison) always throws, **T** (transient) throws on its first two calls and then succeeds, **O** (ok) never throws. All times are seconds after the first publish. [The setup](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#setup) has the exact policies.

|  | P calls | P in error queue at | T (transient) | O handled at | Queue during retries |
|---|---|---|---|---|---|
| Defaults | 1 | 0.1 s | **1 call, error queue** | 0.0 s | 0 ready, 0 unacked |
| Interval(3, 1 s) | 4 | 3.0 s | 3 calls, succeeded at 5.0 s | **5.0 s** | **0 ready, 3 unacked** |
| Exponential(4, ...) | 5 | 6.9 to 7.1 s | 3 calls, succeeded at 8.5 to 8.9 s | **8.5 to 8.9 s** | **0 ready, 3 unacked** |
| Interval + Ignore\<ArgumentException> | 1 | 0.1 s | 3 calls, succeeded at 2.0 s | 2.0 s | 0 ready, 2 unacked |
| Interval + Handle\<TimeoutException> | 1 | 0.1 s | **1 call, error queue** | 0.0 s | 0 ready, 0 unacked |
| Delayed redelivery (1 s, 2 s) + Immediate(1) | **6** | 3.1 s | 3 calls, succeeded at 1.0 s | 0.0 s | 0 ready, 0 unacked |
| Scheduled redelivery (1 s, 2 s) + Immediate(1) | **6** | 3.3 s | 3 calls, succeeded at 1.1 to 1.2 s | 0.1 to 0.2 s | 0 ready, 0 to 1 unacked |
| Delayed redelivery, no plugin | 2, then 2 more at 21.0 s ([sometimes at 1.0 s](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#plugin)) | **never** | **never handled** | **never handled** | 3 ready, 0 unacked |

Ranges are over the two final runs. The default prefetch was 32 in every case (`rabbitmqctl list_consumers`), although only one message was handled at a time. One run of the Interval case, as the test prints it, shortened:

```
Case RetryInterval3x1s (queue mpm-RetryInterval3x1s, prefetch mpm-RetryInterval3x1s 32):
  calls:          P=4 T=3 O=1
  call timeline:  P@0.0s r0 d0; P@1.0s r1 d0; P@2.0s r2 d0; P@3.0s r3 d0;
                  T@3.0s r0 d0; T@4.0s r1 d0; T@5.0s r2 d0; O@5.0s r0 d0
  succeeded:      O@5.0s, T@5.0s
  error queue:    1 [P@3.0s] settled@8.1s
  queue samples:  ready/unacked 0/3@0.0s, 0/2@2.7s, 0/0@4.8s
```

## 1. Defaults: one call, then the error queue, with the exception in the headers

With nothing configured, the handler ran once. The message was in `mpm-Defaults_error` 0.1 seconds after the publish. MassTransit created that queue and an exchange of the same name the first time it needed them. The docs say the same: ["The message is moved to the _error queue (prefixed by the queue name)."](https://masstransit.massient.com/concepts/exceptions) In the code, that is the [`ErrorTransportFilter`](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/ErrorTransportFilter.cs#L24).

The transient message T also went to the error queue after one call.

The moved message carried 17 headers:

- `MT-Reason`: `fault`.
- `MT-Fault-ExceptionType` (`System.InvalidOperationException`), `MT-Fault-Message` (the exception message, `P always fails`), `MT-Fault-StackTrace` (1,444 characters here), `MT-Fault-Timestamp`.
- `MT-Fault-ConsumerType`, `MT-Fault-MessageType`, `MT-Fault-InputAddress` (the queue it failed on).
- `MT-Host-MachineName`, `MT-Host-ProcessName`, `MT-Host-ProcessId`, `MT-Host-Assembly`, `MT-Host-AssemblyVersion`, `MT-Host-FrameworkVersion`, `MT-Host-MassTransitVersion` (`8.5.13.0`), `MT-Host-OperatingSystemVersion`.
- `x-dotnet-pub-seq-no`, a RabbitMQ.Client header.

There was no retry count header. The broker also had a `MassTransit:Fault--...Work--` exchange, which is where MassTransit would publish `Fault<Work>`. Nothing was subscribed to it in this test.

## 2. In-memory retry holds the message, and the messages behind it

With `Interval(3, 1 s)`, P was called 4 times: at 0.0, 1.0, 2.0 and 3.0 seconds. Then it went to the error queue, at 3.0 seconds, with `MT-Fault-RetryCount: 3`.

While that happened, nothing else ran. T started at 3.0 seconds, right after P gave up. T then took its own 2 seconds of retries and succeeded on its third call at 5.0 seconds. O, which never fails, was handled at 5.0 seconds instead of 0.0.

### Why the others wait

The docs say it plainly: ["MassTransit retry filters execute in memory and maintain a lock on the message."](https://masstransit.massient.com/configuration/middleware/retry) On RabbitMQ the lock is the unacked delivery. The retry delay is a wait inside the consumer, and the slot is taken for the whole of it.

During P's retries the queue had 0 ready and 3 unacked. All three messages had been delivered to the consumer, because the prefetch was 32. They sat unacked in the client, waiting for the one concurrency slot that P was holding. MassTransit's default prefetch is the larger of 16 and twice the processor count ([source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Configuration/Configuration/TransportConfiguration.cs#L63)); the test machine has 16 logical processors, hence 32. Setting `ConcurrentMessageLimit` did not lower it.

With a higher concurrency, a poison message takes one slot. I tested a concurrency of 4 with the same retry: 1 or 3 poison messages did not delay the good messages behind them. With 4 poison messages every slot was taken, and the good ones waited 3 seconds (3 of 3 runs each).

### Exponential retry: the same, with random waits

`Exponential(4, 200 ms, 3 s, 400 ms)` gave 5 calls. The last one came at 7.0 and 6.8 seconds in the two final runs, and between 5.8 and 7.6 seconds over all eight runs that printed it. Again T and O waited for all of it, and the queue showed 0 ready and 3 unacked. `MT-Fault-RetryCount` was 4.

The delays are random on purpose: each interval is the minimum plus 2^n times a random value between 0.8 and 1.2 times the delta, capped at the maximum, and each wait is then multiplied by a jitter between 0.75 and 1.25 ([source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/RetryPolicies/ExponentialRetryPolicy.cs#L58-L77)).

## 3. Ignore and Handle: what is not retried goes straight to the error queue

With `r.Ignore<ArgumentException>()`, P threw `ArgumentException`, was called once, and was in the error queue at 0.1 seconds. It had no `MT-Fault-RetryCount` header. T, which throws `InvalidOperationException`, still got its retries and succeeded on its third call at 2.0 seconds.

The other direction is easy to get wrong. With `r.Handle<TimeoutException>()`, only `TimeoutException` is retried. P and T both threw `InvalidOperationException`. Both were called once and both went to the error queue at 0.1 seconds, the same as with no retry at all. A Handle list that misses the exception your transient failure actually throws turns the retry policy off for it.

The docs warn against mixing the two in one policy: ["combining them has unpredictable effects"](https://masstransit.massient.com/configuration/middleware/retry). In my test of 8.5.13 a mix was predictable: an exception was retried only if it was on the `Handle` list and not on the `Ignore` list, in either order. Derived types count too. With `Handle<ArgumentNullException>` and `Ignore<ArgumentException>`, nothing was retried. Using only one of the two is still easier to read.

## 4. Redelivery: the calls multiply, but the slot is free

Redelivery takes the message out of the queue and puts it back later. With `UseDelayedRedelivery(Intervals(1 s, 2 s))` and `UseMessageRetry(Immediate(1))`, P was called 6 times: (1 call + 1 retry) times (1 delivery + 2 redeliveries). Twice at 0.0 seconds, twice at 1.0 (`MT-Redelivery-Count` 1), twice at 3.0 (count 2). Then it went to the error queue at 3.1 seconds.

Nothing waited behind P. O was handled at 0.0 seconds. T failed twice at 0.0, was redelivered, and succeeded at 1.0 seconds, on its first redelivery. The queue sample showed 0 ready and 0 unacked: during the delays, the message was in the delayed exchange, not in the queue and not in the consumer.

### Count the calls before you ship the policy

Each redelivery runs the whole retry policy again. The redelivery docs' own example, `Immediate(5)` inside three redeliveries, is described as ["a total of 15 retry attempts (on top of the initial four attempts prior to the retry/redelivery filters taking control)"](https://masstransit.massient.com/configuration/middleware/redelivery). By the count measured here, it is (1 + 5) times (1 + 3) = 24 handler calls for one poison message. (The docs quotes in this post are from the current v9 docs at masstransit.massient.com; the v8 docs say the same.)

### How it works on RabbitMQ

MassTransit sends the same message back to the endpoint's input address with a delay ([source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/DelayedMessageRedeliveryContext.cs#L33-L35)). For a send with a delay, it sets an `x-delay` header and publishes to a `<queue>_delay` exchange instead ([source](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Transports/MassTransit.RabbitMqTransport/RabbitMqTransport/RabbitMqSendTransportContext.cs#L146-L153)). In the test, that exchange had type `x-delayed-message` and was bound to the queue's exchange.

### The headers count redeliveries, not retries

The message in the error queue had 20 headers: the 17 above, plus `MT-Redelivery-Count: 2`, `x-delay` and `MT-Fault-RetryCount`. That last one was 2, the same as the redelivery count, although the in-memory retry limit was 1. In the source, the [redelivery filter](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Middleware/RedeliveryRetryFilter.cs#L82-L89) stores its own retry context on the message, so the header most likely counts redeliveries here. So with redelivery, do not read `MT-Fault-RetryCount` as "how often the retry filter ran".

`MT-Fault-RedeliveryCount` is also in MassTransit's [header names](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit.Abstractions/MessageHeaders.cs). It was not on the error queue copy in any case: the source sets it on the published [`Fault<T>` event](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Contexts/ConsumeContextEndpointExtensions.cs#L185-L187) instead.

## 5. Scheduled redelivery: same counts, a new MessageId every time

`UseScheduledRedelivery` with the delayed message scheduler gave the same picture: 6 calls for P, T succeeded on its first redelivery, O was handled at once, and P was in the error queue at 3.3 seconds. On RabbitMQ the delayed scheduler uses the same delayed exchange.

One difference. With delayed redelivery, all 6 calls for P saw the same `MessageId`. With scheduled redelivery, every redelivery had a new one: 3 different MessageIds for one message. The error queue copy also had `MT-Scheduling-TokenId` and `MT-OriginalMessageId` (22 headers). If you deduplicate, log or trace by `MessageId`, scheduled redelivery makes one message look like three.

The docs prefer the delayed kind: ["In most cases, however, using UseDelayedRedelivery (as configured above) is preferred to avoid overloading the scheduler with delayed redeliveries that typically have short redelivery times"](https://masstransit.massient.com/configuration/middleware/redelivery).

## 6. Without the plugin, delayed redelivery stops the endpoint

The docs say: ["When using UseDelayedRedelivery on RabbitMQ, the delayed-exchange plug-in is required."](https://masstransit.massient.com/configuration/middleware/redelivery) Here is what happens if it is missing. The configuration is accepted and the bus starts normally.

- P was called twice at 0.0 seconds (the call and the immediate retry).
- MassTransit then tried to declare the `x-delayed-message` exchange. RabbitMQ refused with 406 `PRECONDITION_FAILED - unknown exchange type`. MassTransit logged it as an error (`S-FAULT`, `OperationInterruptedException`).
- The channel closed. P went back to the queue. The queue showed 3 ready and 0 unacked, and stayed like that.
- At 21.0 seconds, in all six runs that watched that long, P was delivered again, with the redelivered flag set. Same two calls, same 406. So it is a repeating cycle, not a one-off stop. In 2 of 6 later runs on GitHub's machines, the first restart came after 1.0 second, and the next one 21 seconds after that.
- T and O were never handled in the 32 seconds the test watched. At the end there were 0 consumers on the queue. No error queue was ever created. `StopAsync` returned only when its 5-second cancellation token ran out.

So a missing plugin does not just break redelivery for the bad message. The endpoint stops working, and the poison message comes back to break it again. All it logged was an error for the failed send.

### It also holds up the other queues on the same bus

In a small test, a second, healthy queue on the same bus was sent a message every 0.4 seconds. In all 17 runs with the default settings it received nothing for about 20 seconds, and then everything at once.

The cause is two waits that block each other (MassTransit 8.5.13 with RabbitMQ.Client 7.3.0):

- After the 406, MassTransit publishes a `Fault` event for the failed message. For that it opens a new channel, and waits for the broker's answer.
- RabbitMQ.Client cannot read that answer. The loop that reads from the connection is still [closing the old channel](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.0/projects/RabbitMQ.Client/Impl/Channel.cs#L919), and that [waits for the failed message to finish](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.0/projects/RabbitMQ.Client/ConsumerDispatching/ConsumerDispatcherChannelBase.cs#L295). All queues on the connection share this loop.
- Opening the channel times out after the `ContinuationTimeout`, [20 seconds in MassTransit](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Transports/MassTransit.RabbitMqTransport/RabbitMqTransport/Configuration/ConfigurationHostSettings.cs#L33). MassTransit then [waits 1 second](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/MassTransit/Transports/ReceiveTransport.cs#L171) and starts the endpoint again: 21 seconds.

Two checks fit this. With a `ContinuationTimeout` of 5 seconds, the restart came after about 6 seconds (5 of 5 runs). With `PublishFaults = false` on the endpoint, no channel is opened: the endpoint restarted every second and the healthy queue was not held up (6 of 6 runs).

The 1-second restarts have the same source. Sometimes MassTransit cancels the failed send before it gets to the `Fault` event. Then only the 1 second is left.

`PublishFaults = false` is not a fix. The endpoint with the bad message still handled nothing else, and you lose the `Fault` events. The fix is to have the plugin, or not to use delayed redelivery.

### The plugin is no longer maintained

Its README now starts with ["Team RabbitMQ no longer maintains this project."](https://github.com/rabbitmq/rabbitmq-delayed-message-exchange#readme), and its repository is archived. It stores delayed messages in Mnesia "with a single disk replica on the current node", and Mnesia was removed from RabbitMQ in the 4.3.0 development cycle. The README points to message delivery delay in quorum queues from RabbitMQ 4.4 instead. I tested the plugin on 4.1 only.

That delay does not replace the plugin for MassTransit 8.5.13. On 4.4.2 without the plugin, `UseDelayedRedelivery` stopped the endpoint in the same way. The delayed retry of the quorum queue did nothing for a consumer that throws, because MassTransit moves the message to `_error` first.

On RabbitMQ 4.4 or later, delivery delay does work for a message that you send yourself. With the header `x-opt-delivery-time` (a time in Unix milliseconds, as a `long`) and an `exchange:my-queue` address, a quorum queue delivered it at that time, 5 seconds later. A classic queue ignored the header and delivered at once. The queue must exist before you send: the `exchange:` address does not create it, and without a queue the message is lost.

In MassTransit 8, delayed redelivery on RabbitMQ depends on the delayed-exchange plugin. MassTransit 9.1 added `UseQueueBasedDelayedRedelivery`, which uses delay queues instead; it is not in 8.5.13 and I have not tested it. v9 [needs a license, and the end date of v8 support is 31 December 2026](https://massient.com/).

## What to do

A starting point (compiled, not the policy I tested). Configure redelivery before the retry. In the other order, the retry never ran. Here `e` is the receive endpoint. If you use `ConfigureEndpoints`, make the same calls on `cfg` inside [`x.AddConfigureEndpointsCallback((context, name, cfg) => { ... })`](https://masstransit.massient.com/configuration/middleware/outbox) (from the docs, not tested). The policy:

```csharp
// needs the delayed-exchange plugin on every node; without it the endpoint stalls
e.UseDelayedRedelivery(r =>
{
    r.Intervals(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10));
    r.Ignore<ArgumentException>();                                        // repeat it here, or it is still redelivered
});
e.UseMessageRetry(r =>
{
    r.Interval(3, TimeSpan.FromSeconds(1));
    r.Ignore<ArgumentException>();
});
```

- **Configure a short in-memory retry for transient failures.** In this test, `Interval(3, 1 s)` was enough for T to succeed on its third call. Keep the total to seconds, not minutes: each failing message keeps its slot for the sum of the intervals, and what is prefetched behind it can wait.
- **Use `Ignore` for exceptions that will never succeed**, such as validation errors and `ArgumentException`. They then go to the error queue in a tenth of a second instead of holding a slot. A body that cannot be deserialized does not need it: it fails before the retry filter.
- **Repeat the `Ignore` in the redelivery policy.** Each policy has its own filter. In a small check outside the test (8.5.13, in-memory transport), an exception ignored only in `UseMessageRetry` was still redelivered twice.
- **Be careful with `Handle`.** It is an allow list: anything not on it gets one call. Write down which exceptions your transient failures actually throw (database timeouts, HTTP 503 wrappers) and test that they are on the list.
- **Use redelivery for longer waits, and count the calls.** Total handler calls are (1 + retries) times (1 + redeliveries). Make the handler [idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html): with the policy above it runs 12 times for one poison message. Later messages overtake a redelivered one, so do not use redelivery where order matters. If several consumers on the endpoint handle the message, a redelivery goes to all of them again, also to those that succeeded. In a separate test with two redeliveries and no inbox, the consumer that succeeded ran 3 times, in 3 of 3 runs. With each consumer on its own endpoint it ran once. While a message waits, the plugin has the only copy, on one node. [If that node is lost, the message is lost](https://github.com/rabbitmq/rabbitmq-delayed-message-exchange#limitations), also in a cluster (from its README, not tested).
- **If the handler publishes or sends messages, add an outbox.** Otherwise a handler that publishes and then throws can publish again on every call. [MassTransit's outbox](https://masstransit.massient.com/concepts/exceptions) holds those messages until the handler succeeds and drops them if it throws. The simplest one is `UseInMemoryOutbox(context)`, [configured after the redelivery and the retry](https://masstransit.massient.com/configuration/middleware/outbox). In five runs, a message that failed five times and then succeeded gave one event with it, and six without it. **Configured before them, it does not help:** six events again. It lives in memory, so your database commit and your messages are still two steps. To make them one, use the [transactional outbox](https://masstransit.massient.com/configuration/middleware/outbox) (`UseEntityFrameworkOutbox`). Publish through the `ConsumeContext`, or an injected `IPublishEndpoint` or `ISendEndpointProvider`; **not through `IBus`**. That skips the in-memory outbox: every failed call still sent its event.
- **Check that the plugin is there before you use delayed redelivery.** `rabbitmq-plugins list` on every node, or a startup check that the `x-delayed-message` exchange type exists. Without the plugin the bus still starts normally, and the first message that needs a redelivery then [can hold up the other queues on that bus](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#blocked).
- **With MassTransit 8, take `UseDelayedRedelivery` out before you upgrade to RabbitMQ 4.3 or later.** The plugin's [last release](https://github.com/rabbitmq/rabbitmq-delayed-message-exchange/releases) is for RabbitMQ 4.2, and RabbitMQ 4.4 [does not replace it](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#plugin). Do it in this order, because [disabling the plugin deletes every message that still waits in it](https://github.com/rabbitmq/rabbitmq-delayed-message-exchange#disabling-the-plugin) (lost in 5 of 5 runs on 4.1.8). First replace every instance of the service with a version without `UseDelayedRedelivery`. Then keep the plugin on for longer than your longest redelivery interval: in my test the new version handled the waiting message. The delayed message scheduler (`UseDelayedMessageScheduler`) keeps its messages in the same plugin. If you use it, for example for scheduled redelivery or saga timeouts, move to another scheduler too, and wait until its last message is delivered (from the source, not tested). Only then disable the plugin and upgrade.
- **Prefer delayed over scheduled redelivery if you track by `MessageId`.** Scheduled redelivery gave each redelivery a new one.
- **Watch the error queue.** Alert on its depth. `MT-Fault-ExceptionType`, `MT-Fault-Message` and `MT-Host-MachineName` tell you what failed and where, so you can fix the cause and move the messages back. More on that in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).
- **Remove `MT-Redelivery-Count` when you move a message back.** With the old count still on it, a message sent in the same small check got its retries but no redelivery.

## The setup

Each case gets its own receive endpoint with `ConcurrentMessageLimit = 1`, so one message is handled at a time. The messages are [P, T and O](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html#the-results), published in that order, and the failing calls throw `InvalidOperationException`. The cases:

- **Defaults:** nothing configured.
- **Interval:** `UseMessageRetry(r => r.Interval(3, TimeSpan.FromSeconds(1)))`.
- **Exponential:** `r.Exponential(4, 200 ms, 3 s, 400 ms)` (retry limit, minimum, maximum, delta).
- **Interval + Ignore:** the Interval policy plus `r.Ignore<ArgumentException>()`; P throws `ArgumentException`.
- **Interval + Handle:** the Interval policy plus `r.Handle<TimeoutException>()`, so only `TimeoutException` is retried.
- **Delayed redelivery:** `UseDelayedRedelivery(r => r.Intervals(1 s, 2 s))` plus `UseMessageRetry(r => r.Immediate(1))`.
- **Scheduled redelivery:** the same, with `UseScheduledRedelivery` and the delayed message scheduler (`AddDelayedMessageScheduler()`, `UseDelayedMessageScheduler()`).
- **Delayed redelivery, no plugin:** the delayed redelivery case on a stock RabbitMQ.

### How it is measured

The test records every handler call with its time, `context.GetRetryAttempt()` and the `MT-Redelivery-Count` header. While it runs, `rabbitmqctl list_queues` samples the queue's ready and unacked counts. The sample times are when each `rabbitmqctl` call started, and a call takes a few hundred milliseconds. The test polls the `<queue>_error` queue every 50 ms with RabbitMQ.Client. At the end, every message in the error queue is read with `basic.get` so its headers can be printed.

### The plugin in the test

Redelivery on RabbitMQ needs the `rabbitmq_delayed_message_exchange` plugin. The `rabbitmq:4.1-alpine` image does not include it. The test downloads version 4.1.0 from the plugin's GitHub release, checks its SHA-256, and enables it on a second container. The release publishes no checksum, so the hash is the one I got on the first download (17 December 2026), and the test needs network access to GitHub. The no-plugin case runs on a plain container.

### The runs

The numbers here come from two runs of [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/MassTransitPoisonMessageRetryTests.cs); the whole class took about 2 minutes each time. I have since made its checks less sensitive to a busy computer, and that version passed five of five local runs. On GitHub's machines its no-plugin case failed in 2 of 6 runs, because the test expected the first restart after about 21 seconds and it came after 1.0 second. A later run there had 8.0 seconds between two restarts, for a reason I did not find. The test now checks that the message comes back within 30 seconds, not after exactly how long. The second queue, the shorter timeout and `PublishFaults = false` were checked in a separate small program, not in this test. Earlier versions with the same configuration ran five more times with the same call counts and error queue contents (apart from the no-plugin case, which an earlier version watched for only 12 s), except one early run where a bus left running by a failed case added two calls to another case. That was a bug in the test, fixed since.

## What this test does not cover

- One version set: MassTransit 8.5.13, RabbitMQ 4.1 (classic durable queues), delayed-exchange plugin 4.1.0. One consumer instance with a concurrency of 1, three messages per case.
- Redelivery with a concurrency above 1. In-memory retry was tested with a concurrency of 4, in a separate test.
- Retry intervals longer than a few seconds, or ones that run into RabbitMQ's [consumer timeout](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-consumer-timeout-dotnet.html).
- Quorum queues. Their [delivery limit](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html) counts broker redeliveries. I did not check whether MassTransit's redelivery, which publishes a new copy, counts towards it. Quorum queue delivery delay was tested with one message at a time, on RabbitMQ 4.4.2.
- Anything on the `Fault<T>` side: I saw the exchange but did not consume the fault events.
- The transactional outbox or inbox together with retry and redelivery.
- A RabbitMQ cluster, and what happens to delayed messages when the node holding them goes away.
- How long the stalled endpoint in the no-plugin case keeps cycling. I watched it for 32 seconds.

More about the general patterns in [retries, backoff and dead letters in .NET](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html). Related tests: the [broker restart test](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-consumer-rabbitmq-restart-mid-message-dotnet.html), which uses the same setup, and [MassTransit Publish when RabbitMQ goes away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). See also [the RabbitMQ .NET reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dotnet-reliability-guide.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
