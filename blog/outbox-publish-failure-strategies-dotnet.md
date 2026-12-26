# When an outbox publish fails: mark it done, stop, or retry and park (tested)

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-17
- Updated: 2026-12-25
- Tested: Measured with a PostgreSQL + MassTransit (in-memory) test
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html
- Summary: Retry, then park the row, but never count a broker outage as a try. Marking it done lost a message; stopping blocked 3 messages behind a poison one.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 17 December 2026 · Measured with [a PostgreSQL + MassTransit (in-memory) test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/MassTransitOutbox.Tests/OutboxPublishFailureTests.cs)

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

Do not use this first version as it is: the [next section](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html#outage) shows why, and has the corrected one.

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

### The catch: a broker outage parks innocent messages

During an outage, every publish fails, so the message at the head of the queue collects attempts it did nothing to deserve:

```
RetryThenPark, outage (6 passes):                  delivered 3,4,5,6; messages 1 and 2 parked
RetryThenParkMessageErrorsOnly, outage (6 passes): delivered 1,2,3,4,5,6; nothing parked
```

With a 1-second poll and publishes that fail at once, a 10-minute outage would park roughly 300 healthy messages. All of them then need a manual replay and arrive out of order. (The first message is parked after 3 failed passes and each further one after 2 more, because the pass that parks a row also gives the next row its first failed attempt.)

The second line is the fix: do not count broker-level failures as attempts. In the test, a `TimeoutException` means "wait and retry the same row", and only other exceptions count toward parking. The same variant still parked the poison message after 3 tries.

The corrected version (the first line is not in the linked test). Mark the rows and commit with `CancellationToken.None`, not with `ct`, the token that stops the service:

```csharp
catch (Exception ex)
{
    if (ct.IsCancellationRequested) break;   // a normal stop: still commit what went out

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

Both matter on a normal stop, such as a deploy. If the cancellation leaves the loop, or the commit uses `ct`, the pass is rolled back and what it already published goes out again. In a separate test (real PostgreSQL, a fake publisher) I stopped the service while message 3 was being published. If either one was missing, messages 1 and 2 went out twice; with both, once, in 5 of 5 runs. Strategy 2 needs `CancellationToken.None` too. The message that is being published at the stop can still go out twice.

### Which exceptions mean "the broker is down"

**With Confluent.Kafka, turn the check around:** count a try only for an error that you know is about the message, such as `ErrorCode.MsgSizeTooLarge`, and treat all others as a broker failure. An outage is not a `TimeoutException` there, but [a `ProduceException` with `Local_MsgTimedOut`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html), and after a fatal producer error every message fails. [reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/Kafka.cs) does it this way. If you add parking to the relay of [the outbox page](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#relay), also commit when nothing was sent: otherwise a failed try on the first row is not saved.

For another transport, decide it for your version, by testing it. There may be no exception at all: with MassTransit on RabbitMQ, [a publish without a token was still waiting after 150 seconds with a frozen broker](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). So give every publish its own timeout, and treat that timeout as a broker failure. The cancellation when your service shuts down is not a failed try either. A circuit breaker that pauses the relay does the same job.

Alert on a row that keeps timing out. With MassTransit 8.5.13, a timeout is also [all you get when a full queue rejects the message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html#todo). The loop above then stops at that row on every pass and never parks it.

### Leave time between the tries

With a 1-second poll, 3 tries are over about 2 seconds after the first failure. An error that lasts longer than that parks the row, even if it would clear within a minute. Store a `next_attempt_at` on the row and move it further away after each failure. To keep order, end the pass when the first row is not due yet; do not skip it. The rows behind it then wait longer too, so choose the total wait on purpose (my advice, not tested).

If you use a time limit instead of a count, measure it from the row's first failure, not from when it was created. Otherwise a backlog after an outage parks at once.

### Consumers see parked messages out of order

Consumers see 4, 5 and 6 without 3, and if 3 is replayed later, it arrives after 6. So consumers need version or sequence checks, or must tolerate stale events. A version check skips the late message 3. If only that message carried some of the data, [that data is lost](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version). A gentler variant holds back only later messages *for the same aggregate* as the parked one. That keeps per-aggregate order without blocking the whole outbox.

### Parked rows need an alert and a replay

- Treat them like dead-lettered messages: an alert when one appears, and a way to replay it after the fix. The replay must set `attempts` back to 0 as well as clear `parked`. Otherwise the first new failure parks the row again.
- Clear the `error` column when a retried row finally succeeds (the test does), or alert on `parked` only. Otherwise rows that recovered look like failures.
- The relay query must skip parked rows. A partial index with the same predicate, for example `ON outbox (seq) WHERE processed_on IS NULL AND NOT parked`, keeps it cheap. On a large table in use, build it with `CREATE INDEX CONCURRENTLY`: a normal build [blocks all writes to the table](https://www.postgresql.org/docs/17/sql-createindex.html#SQL-CREATEINDEX-CONCURRENTLY) until it is done. It cannot run inside a transaction, and a build that fails leaves an invalid index: drop that one before you try again.

## Which one to choose

This is my judgement, not a measurement:

- **Strategy 3** is the better default for most services, but only with broker failures excluded from the attempt count.
- **Strategy 2** fits when consumers depend on strict order and someone can react quickly.
- **Strategy 1** is only safe with monitoring and a replay path.

Pair strategy 2 or 3 with an alert on "the oldest unprocessed row is older than N minutes".

### If you use a library

Check which strategy it has before you build your own (from docs and source, not tested here):

- **MassTransit 8.5.13, Entity Framework bus outbox (`UseBusOutbox`), on PostgreSQL:** strategy 2, so expect one message that can never be sent to hold up the later ones. [A failed send logs a warning and stops there](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/BusOutboxDeliveryService.cs). The row stays in the table, I found no attempt limit in that code, and the next pass [picks the oldest unlocked outbox first](https://github.com/MassTransit/MassTransit/blob/v8.5.13/src/Persistence/MassTransit.EntityFrameworkCoreIntegration/EntityFrameworkCoreIntegration/PostgresLockStatementFormatter.cs#L29) again. With several instances, another one can send later messages, but only while the first has the bad outbox locked.
- **CAP:** retry, then stop. By default it [stops after 50 retries](https://github.com/dotnetcore/CAP/blob/v10.1.1/docs/content/user-guide/en/cap/messaging.md#send-retry), and the docs list a crashed broker among the failures it retries. After the first tries it retries once a minute, so an outage of about an hour can use them all up. Failed messages are [deleted after 15 days](https://github.com/dotnetcore/CAP/blob/v10.1.1/docs/content/user-guide/en/cap/messaging.md#data-cleanup) by default. Set `FailedThresholdCallback` to hear about them in time, and retry them from the dashboard.

Telling "the broker is down" apart from "this message is bad" is the same problem consumers have. See [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).

## What this test does not cover

- **Real broker behaviour.** The failure is thrown before the send. A real client may wait for a reconnect instead of throwing at once. A publish-confirm timeout can also fail *after* the broker accepted the message: then strategies 2 and 3 deliver it again on retry, and strategy 1 delivers it once.
- **Crashes.** If the process dies, or the commit fails, after some publishes in a pass, every strategy publishes those rows again. Publishing is at-least-once whatever you choose, so [consumers must be idempotent](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).
- **Several relay instances.** With `SKIP LOCKED`, instances take different rows and publish in parallel, so ordering across them is lost even without failures. To keep order, run one active relay ([for example with an advisory lock](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html)) or partition by aggregate. Even with one relay, a row can go out late [if its transaction commits after one with a higher number](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).
- **Locks during publishing.** The relay holds its transaction while publishing. See the caveat about locks and broker outages in [the review](https://hunggithubuser.github.io/reliable-backend/blog/eshop-modular-monoliths-outbox-review.html).

More on the pattern: [the transactional outbox in .NET](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) and [the .NET message processing reliability checklist](https://hunggithubuser.github.io/reliable-backend/checklist.html).

Follow-up, measured on a real broker: [MassTransit Publish when RabbitMQ goes away](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). A cancelled publish was sometimes delivered.

How one library handles a publish failure, measured: [Wolverine durable outbox under a RabbitMQ outage and a crash](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html).

Part of the [MassTransit reliability guide](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-dotnet-reliability-guide.html).

Correction, 23 December 2026: the estimate for a 10-minute outage was "roughly 200" parked messages. By the tested code it is roughly 300: after the first, a message is parked every 2 failed passes, not every 3.

Correction, 24 December 2026: in the corrected version of strategy 3, a normal stop skipped the commit, so messages that were already published went out again. It now ends the loop and commits.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
