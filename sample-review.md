# Sample report: message-processing reliability review

Markdown version of https://hunggithubuser.github.io/reliable-backend/sample-review.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/sample-review.html
- Summary: What the €450 reliability review delivers: a real review of an open-source .NET 10 service on Kafka and PostgreSQL, with 7 prioritised findings, a reproduction test, fixes and effort estimates.

This is what the one-week, €450 review delivers. To show it with real code, I reviewed my own open-source service exactly as I would review yours. You are invoiced after delivery, and you do not pay if nothing in the report is worth acting on.

**About this sample.** The system reviewed is [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the open-source example behind my [blog series](https://hunggithubuser.github.io/reliable-backend/blog/), at commit `2e1b411`. A report on your code stays confidential. Section 1 is for whoever decides what to fix; section 4 is for whoever fixes it.

## 1. Summary

**System:** .NET 10 order service. ASP.NET Core API, event-sourced orders in PostgreSQL, transactional outbox, Kafka, and a read model built by an idempotent consumer.

**Overall:** the foundations are sound. State and messages are written atomically, consumers are idempotent, concurrent writes are rejected by the database, and offsets are committed after processing. The risks are in **how the service behaves when a dependency misbehaves**, and in what happens **once it runs as more than one instance**.

| # | Finding | Severity | Effort |
|---|---|---|---|
| F1 | A 15-second database outage stops the whole service | High | 4 h |
| F2 | With two or more replicas, events of one order can be published out of order | High | 4 h |
| F3 | A Kafka outage keeps a database transaction open for 5 minutes at a time | Medium | 4 h |
| F4 | Outages are invisible: no health checks, lag or backlog metrics | Medium | 1 day |
| F5 | Dead letters cannot be replayed | Medium | 4–8 h |
| F6 | Outbox and processed-message tables grow without limit | Low | 2 h |
| F7 | Synchronous offset commit per message limits throughput | Low | 2 h |

**Recommendation:** fix F1 first, F2 before running more than one instance (a rolling deploy already does), and F3 and F4 in the same sprint. Estimated total for F1–F7: 4–5 days.

**Update:** All seven findings have since been fixed, the last two (F4 and F5) on 25 December 2026. [What was done](https://hunggithubuser.github.io/reliable-backend/sample-review.html#update). **Corrected on 25 December 2026:** I tested F2 to F7 after writing the report. All six problems are real and no severity changed, but details in each were wrong, including [the replay advice in F5](https://hunggithubuser.github.io/reliable-backend/sample-review.html#corrections).

**Want this table for your own service?** One week, €450 fixed, no useful findings, no fee. [How the review works](https://hunggithubuser.github.io/reliable-backend/review.html) · [Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWhat%20worries%20us%3A%20%0AWhat%20the%20service%20uses%20%28Kafka%2C%20RabbitMQ%2C%20...%29%3A%20%0AWhen%20we%20could%20start%3A%20%0A)

## 2. Scope and method

- **In scope:** the write path (API → event store → outbox), the relay, the Kafka producer and consumer, the read-model projector, error handling, tests and configuration.
- **Method:** code reading against the failure modes that cause lost, duplicated, reordered or stuck messages; running the existing test suite (15 tests, green); and writing a reproduction test for the highest-risk finding, F1.
- **Tested afterwards** (an extra beyond the review): F2 to F7, at least five runs each. Every run showed the problem, and none did with its own fix.
- **Run it yourself:** a separate branch has [one test and one small fix per finding](https://github.com/HungGithubUser/reliable-orders/tree/sample-review). Each test fails on the reviewed code and passes with its fix.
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

The consumer treats every exception, a database outage included, as a bad message: four retries over about 3 seconds, then a dead letter. Writing that needs the same database, so it throws too, inside the `catch` block. The exception escapes the `BackgroundService`, and .NET stops the host.

**Impact**

A routine database failover or restart takes the API down with it, not just the read model. If the database is only partly unavailable (timeouts, deadlocks under load), healthy messages are parked as dead letters instead, and the read model silently misses them.

**Evidence**

Reproduced: the test below fails on the reviewed code.

**Fix**

Separate transient failures from poison messages. Retry transient ones (`NpgsqlException { IsTransient: true }`, timeouts) indefinitely with capped backoff; blocking the partition is correct while the database is down. Dead-letter only deserialization and domain errors. Make sure no exception can leave the consume loop, and alert on consumer lag.

**Effort**

4 hours, including a regression test.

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

The read model shows a paid order as "Placed". Any other consumer that does not check versions (billing, e-mail, warehouse) can act on a payment for an order it has not seen yet.

**Evidence**

Tested with two replicas, with `OrderPlaced` held back. How often it happens otherwise was not measured.

**Fix**

Run one active relay: take a PostgreSQL advisory lock (`pg_try_advisory_xact_lock`) at the start of each batch and skip the batch if another instance holds it. If one relay is not enough, partition the outbox by key (`(hashtext(stream_id::text) & 1) = n`), one relay per partition. In the same transaction, set `tcp_keepalives_*` and `tcp_user_timeout`: otherwise a machine that vanishes can keep the lock for about two hours (added on 25 December 2026).

**Effort**

4 hours, including a test with two relays.

### F3. A Kafka outage keeps a database transaction open for 5 minutes at a time Medium

**Where**

[`OutboxRelay.cs` lines 64–75](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OutboxRelay.cs#L64-L75), [`Kafka.cs` lines 38–44](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/Kafka.cs#L38-L44)

**What**

The relay awaits each Kafka produce while its transaction and row locks are open. The producer does not set `MessageTimeoutMs`, so the librdkafka default of 300,000 ms applies: whether the broker hangs or is down, the transaction stays open for 5 minutes, and the next attempt opens another.

**Impact**

One pooled connection is held "idle in transaction", and vacuum cannot clean the outbox behind it. One broker round trip per message also caps relay throughput.

**Evidence**

Tested, Kafka frozen and stopped: 300 seconds, or 30 to 31 with a 30-second timeout.

**Fix**

Set `MessageTimeoutMs` (for example 30 s). Sending a whole batch at once is faster, but after a failed send [a later event can overtake an earlier one](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html#pipelining-is-another-3-to-13-times-faster-but-can).

**Effort**

4 hours.

### F4. Outages are invisible Medium

**Where**

[`Program.cs`](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Program.cs) (no health checks or metrics registered)

**What**

Nothing reports the age of the oldest unpublished outbox row, consumer lag, or the number of dead letters. The relay logs its first warning after 5 minutes (see F3); nobody is told.

**Impact**

A stopped relay or consumer is probably discovered when a customer asks why their order still shows the old status.

**Evidence**

Tested: only an added health check reported a stuck outbox. The rest is from reading the code.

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

**Evidence**

Tested: replayed after its `OrderPaid`, a parked order showed "Placed".

**Fix**

Store key and position; add a small replay command that republishes selected dead letters and marks them replayed. Hold back the order's later events until then: the idempotent consumer makes a second replay harmless, not a late one.

**Effort**

4–8 hours.

### F6. Outbox and processed-message tables grow without limit Low

**What**

Published outbox rows and processed message ids are never deleted.

**Impact**

Slowly growing tables and indexes. The relay's query reads more between vacuums.

**Evidence**

Tested: 400-day-old rows stayed. That query read 30 pages at 10,000 rows and 762 at a million, in under 0.1 seconds.

**Fix**

A scheduled delete: published outbox rows older than 7 days; processed ids older than 21 days, because by default Kafka can keep a message for up to 14 days on a quiet topic.

**Effort**

2 hours.

### F7. Synchronous offset commit per message limits throughput Low

**Where**

[`OrderEventsConsumer.cs` line 42](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs#L42)

**What**

`consumer.Commit(result)` makes a broker round trip for every message.

**Impact**

Fine at today's volume; becomes a main limit at a few hundred messages per second per instance.

**Evidence**

Tested: 2,000 commits for 2,000 messages, 1 to 3 with the fix. Median: 410 messages per second, then 855 (one partition).

**Fix**

Set `EnableAutoOffsetStore = false`, call `StoreOffset(result)` after the transaction commits, and let the client commit stored offsets in the background. The commit-after-processing guarantee is kept.

**Effort**

2 hours.

## 5. Next steps

A client also gets a 30-minute walkthrough call. If you want the fixes done, I implement them at €40/hour: for this system, 1 day for F1 and F2, or 4–5 days for all seven.

**Since this report: all seven findings are fixed.**

- **F1, F2:** fixed, each with a test that failed before the fix. **F3:** fixed with one setting, the timeout tested above. [How, and why those fixes](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html). The F1 fix was later extended to outages longer than five minutes.
- **Found later, a gap in the F2 fix:** this report missed it, and my own second review found it on 25 December 2026. If the machine of the active relay vanished without closing its connection, PostgreSQL kept the lock, and no replica published: for about two hours with Linux defaults. Fixed the same day: in [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/VanishedRelayTests.cs), another replica takes over after about 31 seconds.
- **F3, the throughput part** (16 December): fixed by `linger.ms=0`, with an opt-in pipelined relay ([measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)).
- **F4:** a monitor exports outbox age and open dead letters as metrics and drives `/health/ready` ([README](https://github.com/HungGithubUser/reliable-orders#is-it-healthy-health-checks-and-metrics)). Added on 25 December: consumer lag per partition, and a check that reports when messages wait and the consumer has not moved for 5 minutes, or when Kafka does not answer. Its limit: on a topic with transactional producers, which this service does not use, it can call a consumer stuck that has read everything. The repo has no alert rules: those belong in your monitoring.
- **F5** (16 December): replay and skip endpoints and per-order parking ([details](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html)). A dead letter now keeps its key and, since 25 December, its topic, partition and offset.
- **F6:** a cleanup job deletes old outbox rows (16 December) and processed-message ids.
- **F7:** fixed as recommended.
- **Corrected on 25 December 2026.** No longer claimed: the read model tolerates wrong order, the risk grows with load (F2); only a hanging broker matters, recovery is slower, sending batches has no risk (F3); warnings come at once (F4); replaying is safe (F5); inserts slow down, 14 days is enough (F6); the limit is per partition (F7).

## Want this for your system?

One week, €450 fixed, report and walkthrough included. If the report contains nothing worth acting on, you do not pay.

[How the review works and what it costs](https://hunggithubuser.github.io/reliable-backend/review.html) or [email me about a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review). I reply to every email within one working day.
