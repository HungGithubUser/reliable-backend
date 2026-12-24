# Sample report: message-processing reliability review

Markdown version of https://hunggithubuser.github.io/reliable-backend/sample-review.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/sample-review.html
- Summary: What the €450 reliability review delivers: a real review of an open-source .NET 10 service on Kafka and PostgreSQL, with 7 prioritised findings, a reproduction test, fixes and effort estimates.

This is what the one-week, €450 review delivers. To show it with real code, I reviewed my own open-source service exactly as I would review yours. You are invoiced after delivery, and you do not pay if nothing in the report is worth acting on.

**About this sample.** The system reviewed is [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the open-source example behind my [blog series](https://hunggithubuser.github.io/reliable-backend/blog/), at commit `2e1b411`. It was written to demonstrate good practice, and it still has the findings below. A report on your code stays confidential; this one is public because the code is mine. Section 1 is for whoever decides what to fix; section 4 is for whoever fixes it.

**Update:** all seven findings have since been fixed. [What was done for each](https://hunggithubuser.github.io/reliable-backend/sample-review.html#update) is at the end of this page. The report below is as it was delivered.

## 1. Summary

**System:** .NET 10 order service. ASP.NET Core API, event-sourced orders in PostgreSQL, transactional outbox, Kafka, and a read model built by an idempotent consumer.

**Overall:** the foundations are sound. State and messages are written atomically, consumers are idempotent, concurrent writes are rejected by the database, and offsets are committed after processing. The risks are in **how the service behaves when a dependency misbehaves**, and in what happens **once it runs as more than one instance**.

| # | Finding | Severity | Effort |
|---|---|---|---|
| F1 | A 15-second database outage stops the whole service (reproduced) | High | 4 h |
| F2 | With two or more replicas, events of one order can be published out of order | High | 4 h |
| F3 | A hanging broker keeps a database transaction open for up to 5 minutes | Medium | 4 h |
| F4 | Outages are invisible: no health checks, lag or backlog metrics | Medium | 1 day |
| F5 | Dead letters cannot be replayed | Medium | 4–8 h |
| F6 | Outbox and processed-message tables grow without limit | Low | 2 h |
| F7 | Synchronous offset commit per message limits throughput | Low | 2 h |

**Recommendation:** fix F1 and F2 before running more than one instance in production; F3 and F4 in the same sprint. Estimated total for F1–F7: 4–5 days.

## 2. Scope and method

- **In scope:** the write path (API → event store → outbox), the relay, the Kafka producer and consumer, the read-model projector, error handling, tests and configuration.
- **Method:** code reading against the failure modes that cause lost, duplicated, reordered or stuck messages; running the existing test suite (15 tests, green); and writing a reproduction test for the highest-risk finding.
- **Out of scope:** security, infrastructure as code, load testing.

## 3. What is already good

- Events and outbox rows are written in one transaction, so a crash can never publish a change that was not saved, or save one that is never published.
- The producer uses `Acks.All` and `EnableIdempotence`, keyed by order id.
- A unique `(stream_id, version)` constraint rejects concurrent decisions; the code reloads and decides again.
- The projector records processed message ids in the same transaction as its update; duplicates are harmless.
- Auto-commit is off; offsets are committed after the handler's transaction.
- Clients choose order ids, so retried requests cannot create duplicates.
- Integration and fault-injection tests run against real PostgreSQL and Kafka.

## 4. Findings

### F1. A 15-second database outage stops the whole service High

**Where**

[`OrderEventsConsumer.cs` lines 75–86](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs#L75-L86)

**What**

The consumer treats every exception the same way: four retries over about 3 seconds, then the message is dead-lettered. A database outage is not a bad message, but it is handled as one. Writing the dead letter needs the same database, so that write throws too, inside the `catch` block. The exception escapes the `BackgroundService`, and .NET stops the host.

**Impact**

A routine database failover or restart takes the API down with it, not just the read model. If the database is only partly unavailable (timeouts, deadlocks under load), healthy messages are parked as dead letters instead, and the read model silently misses them.

**Evidence**

Reproduced with the test below: stop PostgreSQL, publish one valid message, wait 15 seconds. The test fails with *"The service stopped because the database was unavailable for 15 seconds."*

**Fix**

Separate transient failures from poison messages. Retry transient ones (`NpgsqlException { IsTransient: true }`, timeouts) indefinitely with capped backoff; blocking the partition is correct while the database is down. Dead-letter only deserialization and domain errors. Make sure no exception can leave the consume loop, and alert on consumer lag.

**Effort**

4 hours, including turning the reproduction into a regression test.

```
[Fact]
public async Task A_short_database_outage_does_not_stop_the_service()
{
    var lifetime = _app.Services.GetRequiredService<IHostApplicationLifetime>();

    await _postgres.StopAsync(); // the database goes away; connections are refused
    await ProduceValidOrderPlacedAsync(Guid.NewGuid());

    await Task.Delay(TimeSpan.FromSeconds(15));

    Assert.False(lifetime.ApplicationStopping.IsCancellationRequested,
        "The service stopped because the database was unavailable for 15 seconds");
}
```

### F2. With two or more replicas, events of one order can be published out of order High

**Where**

[`Program.cs` line 19](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Program.cs#L19), [`OutboxRelay.cs` lines 44–50](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OutboxRelay.cs#L44-L50)

**What**

Every API instance runs its own outbox relay. The relays share the outbox with `FOR UPDATE SKIP LOCKED`: while instance A holds a batch containing `OrderPlaced` for order 42, instance B skips it and can publish the later `OrderPaid` for the same order first.

**Impact**

Consumers can receive events of one order out of order. The read model tolerates some of this, but any consumer that does not check versions (billing, e-mail, warehouse) will act on a payment for an order it has not seen yet. The risk appears the day the deployment is scaled to two replicas, and it grows with load.

**Fix**

Run one active relay: take a PostgreSQL advisory lock (`pg_try_advisory_lock`) at the start of each batch and skip the batch if another instance holds it. If one relay is not enough, partition the outbox by key (`(hashtext(stream_id::text) & 1) = n`), one relay per partition.

**Effort**

4 hours, including a test with two relays.

### F3. A hanging broker keeps a database transaction open for up to 5 minutes Medium

**Where**

[`OutboxRelay.cs` lines 64–75](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OutboxRelay.cs#L64-L75), [`Kafka.cs` lines 38–44](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/Kafka.cs#L38-L44)

**What**

The relay awaits each Kafka produce while its transaction and row locks are open. The producer does not set `MessageTimeoutMs`, so the librdkafka default of 300,000 ms applies: if the broker hangs rather than refuses connections, the transaction stays open for up to 5 minutes.

**Impact**

One pooled connection is held "idle in transaction", vacuum cannot clean the outbox behind it, and recovery after the broker returns is slower. One broker round trip per message also caps relay throughput.

**Fix**

Set `MessageTimeoutMs` (for example 30 s). Produce the whole batch without awaiting each message, then `Flush` and check delivery reports before marking rows.

**Effort**

4 hours.

### F4. Outages are invisible Medium

**Where**

[`Program.cs`](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Program.cs) (no health checks or metrics registered)

**What**

Nothing reports the age of the oldest unpublished outbox row, consumer lag, or the number of dead letters. The relay logs warnings while the broker is down; nobody is told.

**Impact**

A stopped relay or consumer is discovered when a customer asks why their order still shows the old status.

**Fix**

Add `MapHealthChecks` for PostgreSQL and Kafka, three metrics (oldest unpublished outbox age, consumer lag, dead-letter count), and alerts: outbox age over 2 minutes, lag growing for 5 minutes, any new dead letter.

**Effort**

1 day, depending on the monitoring stack.

### F5. Dead letters cannot be replayed Medium

**Where**

[`Schema.cs` lines 35–41](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Infrastructure/Schema.cs#L35-L41)

**What**

Parked messages keep their payload and error, but not their key, topic, partition or offset, and there is no way to send them back after a fix.

**Impact**

Every incident ends with someone hand-writing SQL or a script under pressure.

**Fix**

Store key and position; add a small replay command that republishes selected dead letters to the topic and marks them replayed. The idempotent consumer makes replaying safe.

**Effort**

4–8 hours.

### F6. Outbox and processed-message tables grow without limit Low

**What**

Published outbox rows and processed message ids are never deleted.

**Impact**

Slowly growing tables and indexes; the relay's query and the projector's insert get slower over months.

**Fix**

A scheduled delete: published outbox rows older than 7 days; processed ids older than the longest possible redelivery window plus a margin (for example 14 days).

**Effort**

2 hours.

### F7. Synchronous offset commit per message limits throughput Low

**Where**

[`OrderEventsConsumer.cs` line 42](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs#L42)

**What**

`consumer.Commit(result)` makes a broker round trip for every message.

**Impact**

Fine at today's volume; becomes the bottleneck at a few hundred messages per second per partition.

**Fix**

Set `EnableAutoOffsetStore = false`, call `StoreOffset(result)` after the transaction commits, and let the client commit stored offsets in the background. The commit-after-processing guarantee is kept.

**Effort**

2 hours.

## 5. Next steps

In a client engagement, this report is followed by a 30-minute walkthrough call. If you want the fixes done, I implement them at €40/hour; for this system the estimate is 4–5 days for F1–F7, or 1 day for F1 and F2 alone.

**Since this report: all seven findings are fixed.**

- **F1, F2:** fixed, each with a test that failed before the fix. **F3:** fixed with one setting, without a new test. How, and why those fixes: [Fixing the findings](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html). On 23 December the F1 fix was extended: a database outage longer than five minutes still stopped the service, and no longer does.
- **F3, the throughput part** (16 December): fixed by `linger.ms=0`, with an opt-in pipelined relay ([measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)).
- **F4:** a monitor exports outbox age and open dead letters as metrics and drives `/health/ready` ([README](https://github.com/HungGithubUser/reliable-orders#is-it-healthy-health-checks-and-metrics)). It does not measure consumer lag: take that from Kafka or your monitoring.
- **F5** (16 December): replay and skip endpoints and per-order parking ([details](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html)).
- **F6:** a cleanup job handles the outbox half (16 December). Processed-message ids are deleted after 21 days, not after the 14 days that the report gives as an example: with default settings, Kafka can keep a message for up to 14 days on a quiet topic.
- **F7:** the offset is stored after processing and the client commits in the background.

## Want this for your system?

One week, €450 fixed, report and walkthrough included. If the report contains nothing worth acting on, you do not pay.

[How the review works and what it costs](https://hunggithubuser.github.io/reliable-backend/review.html) or [email me about a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review). I reply to every email within one working day.
