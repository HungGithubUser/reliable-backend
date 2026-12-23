# When an outbox publish fails: mark it done, stop, or retry and park (tested)

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-23
- Tested: Measured with a PostgreSQL + MassTransit (in-memory) test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html
- Summary: Outbox relay strategies against a transient failure, a poison message and a broker outage, on PostgreSQL 17 with MassTransit in-memory: marking the row processed lost a message after a one-off failure; stopping left 3 messages stuck behind a poison one; naive retry-then-park parked 2 healthy messages during an outage.

Duong Quang Hung · 17 December 2026 · Measured with [a PostgreSQL + MassTransit (in-memory) test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/OutboxPublishFailureTests.cs)

Every outbox relay eventually meets a message it cannot publish. A publish times out, the broker connection drops, or the row holds something that will never serialize. Should the relay mark the row done, stop, or set it aside?

**For most services: retry, then park the row after a few tries, but never count a broker outage as a try.** In my test it parked the message that could never be published, after 3 tries. In an outage it lost nothing and parked nothing. The simpler answers each went wrong:

- **[Mark it processed, with the error](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#mark):** a failure that happened once lost the message.
- **[Stop at the first failure](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#stop):** one message that can never be published blocked the 3 behind it, on every pass.
- **[Retry, then park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#park):** handled both, but [a broker outage parked 2 healthy messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#outage) until outages stopped counting.

Choose stopping instead if your consumers need strict order and someone can react quickly.

## What I tested

Three failures:

- **A transient failure:** the publish of message 3 fails once, then works.
- **A poison message:** message 3 can never be published.
- **A broker outage:** every publish fails, with a `TimeoutException`, for the first 6 passes. Only the two versions of "retry, then park" ran against this one.

The setup:

- Six outbox rows and eight relay passes, each pass in order (`ORDER BY seq`) and inside one transaction.
- The rows are in real PostgreSQL 17.
- The bus is MassTransit's in-memory transport, and the failures are thrown by a publish filter before the send. Nothing here is a real broker failure.
- Each case ran at least twice, with identical results.

[The test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/OutboxPublishFailureTests.cs) is in reliable-orders.

## The results

| Strategy | Transient failure | Poison message |
|---|---|---|
| Mark it processed, with the error | 1,2,4,5,6: **message 3 lost** | 1,2,4,5,6: 3 marked done with an error after 1 try |
| Stop at the first failure | 1,2,3,4,5,6, in order | 1,2 only: **3 messages stuck** behind 3 (4 rows pending), on every pass |
| Retry, then park after 3 tries | 1,2,3,4,5,6, in order | 1,2,4,5,6: 3 parked on the 3rd pass, and 4 to 6 went out in that same pass |

Messages delivered after each of the eight passes:

```
MarkProcessedWithError, transient: 5,5,5,5,5,5,5,5   (3 never delivered)
StopAtFirstFailure,     transient: 2,6,6,6,6,6,6,6
RetryThenPark,          transient: 2,6,6,6,6,6,6,6
MarkProcessedWithError, poison:    5,5,5,5,5,5,5,5
StopAtFirstFailure,     poison:    2,2,2,2,2,2,2,2   (8 failed publishes, 4 rows pending)
RetryThenPark,          poison:    2,2,5,5,5,5,5,5   (3 failed publishes, 1 row parked)
```

## 1. Mark it processed, with the error: a one-off failure loses the message

```csharp
catch (Exception ex)
{
    // processed_on = now(), error = ex.Message
}
```

The relay never gets stuck, and the error is recorded. But a row with `processed_on` set is never selected again, so a *transient* failure loses the message just like a poison one does. In the test, message 3 was never delivered, though its next publish would have worked.

This is a reasonable choice only if something watches the error column and replays those rows: an alert, a dashboard, a runbook. Without that, it is message loss with a log line.

### An example you may have copied

The high-throughput demo [outbox-scaling](https://github.com/m-jovanovic/outbox-scaling) takes this approach.

- Its [processor](https://github.com/m-jovanovic/outbox-scaling/blob/12aab087de93d9f6a5377df0353f118d42dbb5fd/OutboxScaling/OutboxProcessing/Outbox/OutboxProcessor.cs) records `ProcessedOnUtc` together with `Error` on any exception, from a failed publish as much as from a type it cannot deserialize.
- Nothing in the repository reads that column.
- It publishes each batch of up to 1,000 in parallel, with several processors at once, so ordering is not kept anyway.

It is a throughput demo, so error handling is not its focus. Do not copy it as-is.

## 2. Stop at the first failure: a poison message blocks everything behind it

```csharp
catch (Exception ex)
{
    logger.LogError(ex, "...");
    break;            // commit what was published; retry this row next pass
}
```

Nothing is lost and order is kept. This is the fix I proposed and tested in the [EshopModularMonoliths review](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html). A transient failure costs one pass of delay.

A poison message, though, stops the relay for good. Message 3 failed on all eight passes, and messages 4 to 6 were never sent. In production that is an outbox table that only grows while every new event waits behind the bad row. It usually shows up as "events stopped arriving", not as an error anyone looks for.

Commit the rows that did go out, as here. A relay that rolls the whole pass back sends the rows before the poison message again on every pass.

## 3. Retry, then park: the rest flows

```csharp
catch (Exception ex)
{
    if (attempts + 1 >= MaxAttempts)
    {
        // attempts++, parked = true, error = ex.Message
        continue;     // set it aside; the rest goes on
    }
    // attempts++, error = ex.Message
    break;            // keep order; retry next pass
}
```

A transient failure behaves like strategy 2. A poison message blocks the relay for a bounded number of passes, then is parked, and the rest flows.

A real poison message of this kind is a row too large for the broker: [Kafka 'Message size too large' in .NET, measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-message-size-too-large-dotnet.html), with a relay that parks the row on that error.

Do not use this version as it is: the next section shows why.

### The catch: a broker outage parks innocent messages

During an outage, every publish fails, so the message at the head of the queue collects attempts it did nothing to deserve:

```
RetryThenPark, outage (6 passes):                  delivered 3,4,5,6; messages 1 and 2 parked
RetryThenParkMessageErrorsOnly, outage (6 passes): delivered 1,2,3,4,5,6; nothing parked
```

The first message was parked after 3 failed passes and each further one after 2 more, because the pass that parks a row also gives the next row its first failed attempt. With a 1-second poll and publishes that fail at once, a 10-minute outage would park roughly 300 healthy messages, all of which then need a manual replay and arrive out of order.

The second line is the fix: do not count broker-level failures as attempts. In the test, a `TimeoutException` means "wait and retry the same row", and only other exceptions count toward parking. The same variant still parked the poison message after 3 tries.

The corrected version (the shutdown filter is not in the test):

```csharp
catch (Exception ex) when (!ct.IsCancellationRequested)
{
    // The broker is unavailable: that says nothing about this message. Don't count an attempt.
    if (IsBrokerFailure(ex)) break;      // in the test: TimeoutException. Include your own publish timeout

    if (attempts + 1 >= MaxAttempts)
    {
        // attempts++, parked = true, error = ex.Message
        continue;     // set it aside; the rest goes on
    }
    // attempts++, error = ex.Message
    logger.LogWarning(ex, "Outbox message {Id} failed", message.Id);
    break;            // keep order; retry next pass
}
```

### Which exceptions mean "the broker is down"

Decide that for your transport and version, by testing it. The cancellation when your service shuts down is not a failed try either. A circuit breaker that pauses the relay does the same job.

If you use a time limit instead of a count, measure it from the row's first failure, not from when it was created. Otherwise a backlog after an outage parks at once.

### Consumers see parked messages out of order

Consumers see 4, 5 and 6 without 3, and if 3 is replayed later, it arrives after 6. So consumers need version or sequence checks, or must tolerate stale events. A gentler variant holds back only later messages *for the same aggregate* as the parked one. That keeps per-aggregate order without blocking the whole outbox.

### Parked rows need an alert and a replay

- Treat them like dead-lettered messages: an alert when one appears, and a way to replay it after the fix.
- Clear the `error` column when a retried row finally succeeds (the test does), or alert on `parked` only. Otherwise rows that recovered look like failures.
- The relay query must skip parked rows. A partial index with the same predicate, for example `ON outbox (seq) WHERE processed_on IS NULL AND NOT parked`, keeps it cheap.

## Which one to choose

This is my judgement, not a measurement:

- **Strategy 3** is the better default for most services, but only with broker failures excluded from the attempt count.
- **Strategy 2** fits when consumers depend on strict order and someone can react quickly. Pair strategy 2 or 3 with an alert on "the oldest unprocessed row is older than N minutes".
- **Strategy 1** is only safe with monitoring and a replay path, because a transient failure loses the message.

Telling "the broker is down" apart from "this message is bad" is the same problem consumers have. See [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## What this test does not cover

- **Real broker behaviour.** The failure is thrown before the send. A real client may wait for a reconnect instead of throwing at once. A publish-confirm timeout can also fail *after* the broker accepted the message: then strategies 2 and 3 deliver it again on retry, and strategy 1 delivers it once.
- **Crashes.** If the process dies, or the commit fails, after some publishes in a pass, every strategy publishes those rows again. Publishing is at-least-once whatever you choose, so [consumers must be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Several relay instances.** With `SKIP LOCKED`, instances take different rows and publish in parallel, so ordering across them is lost even without failures. To keep order, run one active relay ([for example with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html)) or partition by aggregate.
- **Locks during publishing.** The relay holds its transaction while publishing. See the caveat about locks and broker outages in [the review](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

More on the pattern: [the transactional outbox in .NET](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Follow-up, measured on a real broker: [MassTransit Publish when RabbitMQ goes away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). A publish without a token waited 150+ seconds, and a cancelled publish was sometimes delivered.

How one library handles a publish failure, measured: [Wolverine durable outbox under a RabbitMQ outage and a crash](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the estimate for a 10-minute outage was "roughly 200" parked messages. By the tested code it is roughly 300: after the first, a message is parked every 2 failed passes, not every 3.

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
