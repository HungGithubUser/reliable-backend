# Sample report: message-processing reliability review

Markdown version of https://hunggithubuser.github.io/reliable-backend/sample-review.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/sample-review.html
- Summary: What the €450 reliability review delivers: a review of my own open-source .NET 10 order service on Kafka and PostgreSQL. One-page summary, 7 findings in order, each with a test you can run, a fix and an effort estimate.

This is the report you get from the one-week, €450 review, shown on real code. Here every finding has a test. In yours, the serious ones have a test where your setup allows it, otherwise a step-by-step scenario.

**This is not client work.** It is a review of my own open-source sample project, [reliable-orders](https://github.com/HungGithubUser/reliable-orders), a small order service, at commit [`2e1b411`](https://github.com/HungGithubUser/reliable-orders/tree/2e1b411) of 15 December 2026. AI tools helped write the service, its tests and this report. I use AI tools on your code only if you say yes first. Your report stays confidential.

## 1. Summary for whoever decides

**Orders are stored safely, but a short database outage stops the whole service.** Fix the two High findings first: one day of work, €320 at my rate. All seven take 28 to 32 hours, €1,120 to €1,280.

| # | What can go wrong for the business | Severity | Work |
|---|---|---|---|
| [F1](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f1) | **Ordering goes down.** A database outage of 15 seconds is enough to stop the service. It takes no orders until it is restarted. | High | 4 h |
| [F2](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f2) | **A paid order shows as unpaid.** This can happen when two copies of the service run, as during a rolling deploy. | High | 4 h |
| [F3](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f3) | **One outage strains a second system.** While the message broker is down, the service holds a database transaction open for 5 minutes at a time. | Medium | 4 h |
| [F4](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f4) | **Nobody is told.** When orders stop moving, a customer is probably the first to notice. | Medium | 8 h |
| [F5](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f5) | **Repairs by hand.** After an incident, someone has to write database scripts to recover the orders that were set aside. | Medium | 4–8 h |
| [F6](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f6) | **The database keeps growing.** No harm now, and cheap to prevent. | Low | 2 h |
| [F7](https://hunggithubuser.github.io/reliable-backend/sample-review.html#f7) | **A limit on growth.** It matters from a few hundred messages per second. | Low | 2 h |

**High:** an ordinary event, such as a database restart or a deploy, stops the service or shows wrong data. **Medium:** an incident spreads, lasts longer or is noticed late. **Low:** no harm at a small volume. A sample project has no sales, so I put no price on waiting.

### What to do first

| When | What | Hours | At €40/hour |
|---|---|---|---|
| Now | F1, then F2. Until F2 is fixed, run one copy and stop it before you start the new version. | 8 | €320 |
| Same sprint | F3 and F4 | 12 | €480 |
| Later | F5, F6 and F7 | 8–12 | €320–480 |
| **Total** | 3.5 to 4 days of 8 hours | **28–32** | **€1,120–1,280** |

Your own team can do the work from section 4. The hours are estimates.

**Since then:** all seven findings have been fixed, the last two (F4 and F5) on 25 December 2026. [Section 6](https://hunggithubuser.github.io/reliable-backend/sample-review.html#update) has the fixes, and what later checks added and corrected.

**Want this page for your own service?** One week, €450 fixed. No useful findings, no fee. [How the review works](https://hunggithubuser.github.io/reliable-backend/review.html) · [Ask for a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review&body=Hi%20Hung%2C%0A%0AWhat%20worries%20us%3A%20%0AWhat%20the%20service%20uses%20%28Kafka%2C%20RabbitMQ%2C%20...%29%3A%20%0AWhen%20we%20could%20start%3A%20%0A)

## 2. Scope and method

- **System:** .NET 10, ASP.NET Core API, event-sourced orders in PostgreSQL, a transactional outbox, Kafka, and a read model (the data behind the order page) built by an idempotent consumer.
- **In scope:** the write path (API → event store → outbox), the relay that sends outbox rows to Kafka, the Kafka producer and consumer, the read-model projector, error handling, tests and configuration.
- **Out of scope:** security, infrastructure as code, load testing.
- **Method:** I read the code against the failures that lose, duplicate, reorder or block messages, ran the existing 15 tests (green), and wrote a failing test for the highest risk, F1.
- **More than a normal review:** F2 to F7 got a test afterwards. In a client review, serious findings get a failing test where your setup allows it, otherwise a step-by-step scenario.

### Run the evidence yourself

You need Git, Docker and the .NET 10 SDK. A [separate branch](https://github.com/HungGithubUser/reliable-orders/tree/sample-review) has the reviewed code, one test per finding and one small fix per finding. Get it once:

```
git clone -b sample-review https://github.com/HungGithubUser/reliable-orders.git
cd reliable-orders
```

Then each finding in section 4 has one command. On the reviewed code the test **fails**, with a message that starts with "Finding". To see a test pass, apply the fix, for example `git apply fixes/F1.patch`, and run it again. Undo it with `git apply -R fixes/F1.patch` before the next one. A test takes about a minute, F3 about 11.

## 3. What is already good

- Events and outbox rows are written in one transaction, so a crash cannot save a change without its message, or the other way round.
- The producer uses `Acks.All` and `EnableIdempotence`, keyed by order id.
- A unique `(stream_id, version)` constraint rejects concurrent decisions; the code reloads and decides again.
- The projector records processed message ids in the same transaction as its update; duplicates are harmless.
- Auto-commit is off; offsets are committed after the handler's transaction.
- Clients choose order ids, so retried requests cannot create duplicates.
- Integration and fault-injection tests run against real PostgreSQL and Kafka.

## 4. Findings, for whoever fixes them

### F1. A 15-second database outage stops the whole service High

**Where**

[`OrderEventsConsumer.cs` lines 75–86](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs#L75-L86)

**What**

The consumer treats every exception, a database outage included, as a bad message: four retries over about 3 seconds, then a dead letter. Writing that needs the same database, so it throws too, inside the `catch` block. The exception escapes the `BackgroundService`, and .NET stops the host.

**Impact**

A routine database failover or restart takes the API down with it, not just the read model. If the database is only partly unavailable (timeouts, deadlocks under load), healthy messages are parked as dead letters instead, and the read model silently misses them.

**Evidence**

The test stops PostgreSQL, sends one valid message and waits 15 seconds.

```
dotnet test tests/SampleReview.Tests --filter F1
```

```
Finding F1: the service stopped because the database was unavailable for 15 seconds
```

**Fix**

Separate transient failures from poison messages. Retry transient ones (`NpgsqlException { IsTransient: true }`, timeouts) indefinitely with capped backoff; it is right that the consumer, with all its partitions, waits while the database is down. If the server sets a `statement_timeout`, retry its error (57014) too: Npgsql does not call it transient. Give that retry [a limit](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up), because one message can always be too slow. Dead-letter only deserialization and domain errors. Make sure no exception can leave the consume loop, and alert on consumer lag. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F1.patch)

**Effort**

4 hours, including a regression test.

The core of [the test](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/tests/SampleReview.Tests/F1_DatabaseOutageTests.cs):

```
await Postgres.StopAsync(); // connections are refused
var id = Guid.NewGuid();
using (var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = Options.BootstrapServers }).Build())
{
    await producer.ProduceAsync(Options.Topic, OrderPlacedMessage(id));
}
await Task.Delay(TimeSpan.FromSeconds(15));

Assert.False(lifetime.ApplicationStopping.IsCancellationRequested,
    "Finding F1: the service stopped because the database was unavailable for 15 seconds");
```

### F2. With two or more replicas, events of one order can be published out of order High

**Where**

[`Program.cs` line 19](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Program.cs#L19), [`OutboxRelay.cs` lines 44–50](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OutboxRelay.cs#L44-L50)

**What**

Every API instance runs its own outbox relay. The relays share the outbox with `FOR UPDATE SKIP LOCKED`: while instance A holds a batch containing `OrderPlaced` for order 42, instance B skips it and can publish the later `OrderPaid` for the same order first.

**Impact**

The read model shows a paid order as "Placed". Any other consumer that does not check versions (billing, e-mail, warehouse) can act on a payment for an order it has not seen yet.

**Evidence**

The test runs two replicas and holds back `OrderPlaced` in one of them. How often it happens without that was not measured.

```
dotnet test tests/SampleReview.Tests --filter F2
```

```
Finding F2: the events reached Kafka as OrderPaid, OrderPlaced, and the paid order is shown as Placed
```

**Fix**

Run one active relay: take a PostgreSQL advisory lock (`pg_try_advisory_xact_lock`) at the start of each batch and skip the batch if another instance holds it. If one relay is not enough, partition the outbox by key (`(hashtext(stream_id::text) & 1) = n`), one relay per partition. In the same transaction, set `tcp_keepalives_*` and `tcp_user_timeout`: otherwise a machine that vanishes can keep the lock for about two hours (added on 25 December 2026, see [what this report missed](https://hunggithubuser.github.io/reliable-backend/sample-review.html#missed)). [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F2.patch), without those timeouts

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

The test freezes Kafka, then stops it, and times the transaction. With a 30-second timeout it was open for 30 to 31 seconds (runs on GitHub, as is the output below). The effect on vacuum was not measured.

```
dotnet test tests/SampleReview.Tests --filter F3
```

```
Finding F3: with a frozen broker, the relay kept one database transaction open for 300 seconds
Finding F3: with a stopped broker, the relay kept one database transaction open for 300 seconds
```

**Fix**

Set `MessageTimeoutMs` (for example 30 s). Sending a whole batch at once is faster, but after a failed send [a later event can overtake an earlier one](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html#pipelining-is-another-3-to-13-times-faster-but-can). [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F3.patch)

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

The test freezes Kafka until an order is stuck, then asks for the health status and the metrics. Consumer lag and dead letters are from reading the code.

```
dotnet test tests/SampleReview.Tests --filter F4
```

```
Finding F4: an order has been stuck in the outbox for 10 seconds. Health check: none. Metrics about orders, the outbox, Kafka, lag or dead letters: none
```

**Fix**

Add `MapHealthChecks` for PostgreSQL and Kafka, three metrics (oldest unpublished outbox age, consumer lag, dead-letter count), and alerts: outbox age over 2 minutes, lag growing for 5 minutes, any new dead letter. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F4.patch), for the outbox age only

**Effort**

1 day, depending on the monitoring stack.

### F5. Dead letters cannot be replayed Medium

**Where**

[`Schema.cs` lines 35–41](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Infrastructure/Schema.cs#L35-L41)

**What**

Messages that failed five times are parked in a table as dead letters. They keep their payload and error, but not their key, topic, partition or offset, and there is no way to send them back after a fix.

**Impact**

Every incident ends with someone hand-writing SQL or a script under pressure.

**Evidence**

The test parks an order during a fault, repairs the fault, lets the customer pay, then asks for a replay. The 404 means that there is no replay command.

```
dotnet test tests/SampleReview.Tests --filter F5
```

```
Finding F5: the cause is repaired, but the paid order is still missing. The replay request returned 404
```

**Fix**

Store key and position; add a small replay command that republishes selected dead letters and marks them replayed. Hold back the order's later events until then: the idempotent consumer makes a second replay harmless, not a late one. In a test, an order replayed after its `OrderPaid` showed "Placed". [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F5.patch)

**Effort**

4–8 hours.

### F6. Outbox and processed-message tables grow without limit Low

**Where**

[`Schema.cs` lines 18–33](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Infrastructure/Schema.cs#L18-L33) (no code deletes from these two tables)

**What**

Published outbox rows and processed message ids are never deleted.

**Impact**

Slowly growing tables and indexes. The relay's query reads more between vacuums: 30 pages at 10,000 rows and 762 at a million, in under 0.1 seconds.

**Evidence**

The test adds rows of 400 days old and starts the service.

```
dotnet test tests/SampleReview.Tests --filter F6
```

```
Finding F6: 100 published outbox rows and 100 processed ids of 400 days old are still there
```

**Fix**

A scheduled delete: published outbox rows older than 7 days; processed ids older than 21 days, because by default Kafka can keep a message for up to 14 days on a quiet topic. On a table that is already large, delete in batches of a few thousand rows: the smallest fix deletes everything at once, and Npgsql stops a command after 30 seconds by default, which undoes the whole delete. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F6.patch)

**Effort**

2 hours.

### F7. Synchronous offset commit per message limits throughput Low

**Where**

[`OrderEventsConsumer.cs` line 42](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/OrderEventsConsumer.cs#L42)

**What**

`consumer.Commit(result)` makes a broker round trip for every message.

**Impact**

Fine at a small volume; becomes a main limit at a few hundred messages per second per instance.

**Evidence**

The test counts the commits for 2,000 messages: 1 to 6 with the fix. In a separate measurement on one partition, the median went from 410 messages per second to 855.

```
dotnet test tests/SampleReview.Tests --filter F7
```

```
Finding F7: 2000 offset commits for 2000 messages
```

**Fix**

Set `EnableAutoOffsetStore = false`, call `StoreOffset(result)` after the transaction commits, and let the client commit stored offsets in the background. The commit-after-processing guarantee is kept, because this consumer already sets `AutoOffsetReset.Earliest`; [with the default, messages can be skipped](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html). [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/sample-review/fixes/F7.patch)

**Effort**

2 hours.

## 5. Next steps

1. **Walk through the report.** A client gets a 30-minute call about it.
2. **Decide on F1 and F2.** That is one day of work. Your team does it, or I do it at €40/hour.
3. **Keep each test.** Added to your own build, it shows when a problem comes back.

## 6. What happened after this report

**All seven findings are fixed** in the [current code](https://github.com/HungGithubUser/reliable-orders). On 25 December 2026 I ran the seven tests above against commit [`9045b86`](https://github.com/HungGithubUser/reliable-orders/tree/9045b86): all pass.

| # | Fixed | How |
|---|---|---|
| F1 | 15 Dec | Waits for the database and tries again. Later extended to outages longer than five minutes. [How F1 to F3 were fixed, and why so](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html) |
| F2 | 15 Dec | One active relay, with a PostgreSQL lock. This fix had a gap, closed on 25 December: see below. |
| F3 | 15 Dec | A 30-second timeout. The throughput part followed on 16 December: `linger.ms=0`, and an opt-in pipelined relay ([measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)). |
| F4 | 16 and 25 Dec | Metrics and `/health/ready` for outbox age and dead letters, then for consumer lag and a stuck consumer ([README](https://github.com/HungGithubUser/reliable-orders#is-it-healthy-health-checks-and-metrics), with the limits). The repo has no alert rules: those belong in your monitoring. |
| F5 | 16 and 25 Dec | Replay and skip commands; later events of an order wait behind its dead letter ([details](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html)). A dead letter now also keeps its key, topic, partition and offset. |
| F6 | 16 Dec | A cleanup job for both tables. It keeps processed ids for 21 days since 23 December. |
| F7 | 16 Dec | As recommended. |

### What this report missed

A review does not prove that there are no other problems. My later checks found more in the same code. The four that matter most, all fixed by 25 December 2026:

- **The F2 advice was incomplete.** If the machine of the active relay loses power or its network, PostgreSQL keeps its lock for about two hours with Linux defaults. Orders are still accepted, but no events go out. With the fix, another replica takes over after about 31 seconds ([test](https://github.com/HungGithubUser/reliable-orders/blob/9045b86/tests/Orders.Tests/VanishedRelayTests.cs)).
- **One very large order held up all others.** Kafka refused its event (the limit is about 1 MB by default), and the relay stops at the first failure. Now such an order is refused at once ([tests](https://github.com/HungGithubUser/reliable-orders/blob/9045b86/tests/Orders.Tests/OversizedEventTests.cs)).
- **One empty message stopped the service,** in the same way as F1. This service never sends one, but another program on the same topic can.
- **Kafka kept one copy of the messages.** The service created its topic with [replication factor 1](https://github.com/HungGithubUser/reliable-orders/blob/2e1b411/src/Orders.Api/Messaging/Kafka.cs#L75), so losing one broker's disk could lose messages. Now a new topic gets the cluster's default.

### Corrected in this report

**25 December 2026, after testing F2 to F7.** All six problems are real and no severity changed, but details in each were wrong. No longer claimed:

- **F2:** that the read model tolerates wrong order, and that the risk grows with load.
- **F3:** that only a hanging broker matters, that recovery is slower, and that sending batches has no risk.
- **F4:** that warnings come at once.
- **F5:** that replaying is safe.
- **F6:** that inserts slow down, and that 14 days is enough.
- **F7:** that the limit is per partition.

**25 December 2026, the total.** The summary said 4–5 days. The seven estimates add up to 28 to 32 hours, which is 3.5 to 4 days. Added the same day: the line about AI tools, and the full list of what this report missed.

## Want this for your system?

One week, €450 fixed, report and walkthrough included. You are invoiced after delivery. If the report contains nothing worth acting on, you do not pay.

[How the review works and what it costs](https://hunggithubuser.github.io/reliable-backend/review.html) or [email me about a review](mailto:hungduong150698@gmail.com?subject=Reliability%20review). I reply to every email within one working day.
