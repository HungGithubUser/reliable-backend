# How to review a .NET message-processing system for reliability: the method, the searches, and what it found in a real codebase

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html
- Summary: A one-week review in five steps, with code searches for lost, duplicate and reordered messages. It found seven problems in my own example service.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 (updated 16, 23, 24 and 25 December 2026) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

The service I reviewed for this article was written to demonstrate good practice. It has a transactional outbox, idempotent consumers, optimistic concurrency, and tests against real Kafka and PostgreSQL. It is my own, and this series had just spent six articles on exactly these patterns.

The review still produced [seven findings](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#findings), and two of them were serious. A fifteen-second database outage stopped the whole service. And the service could publish events of the same order out of order whenever two instances ran, which every rolling deploy does.

Code review and the test suite caught neither, because every component did what it was designed to do. The bugs lived **between** the components: in what one does when another misbehaves, and in what changes when there are two of something.

**Only have an hour?** Do the two searches that led to my two serious findings:

- `rg -n "AddHostedService"`: for each hit, ask what happens when two instances run it at the same time.
- `rg -n "catch \(Exception"`: for each hit in a consumer or a background service, ask whether the catch block needs the thing that has just failed.

The full review fits in one week: about four days of work, in five steps you can follow on your own system:

1. [Map the flows](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#map) (half a day).
2. [Trace one message's life](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#trace) (one day).
3. [Search the codebase](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#search) (half a day). These searches find most problems in an afternoon.
4. [Break the scariest thing](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#break) (one day).
5. [Rate and write it up](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html#rate) (one day). My own report is published as a [sample](https://hunggithubuser.github.io/reliable-backend/sample-review.html).

## Why pull-request review misses these bugs

A pull request shows a diff, and reliability bugs rarely live in a diff. The consumer bug in my service came from three things written at different times:

- a retry loop,
- a dead-letter write that used the same database as the handler,
- a .NET default that nobody chose: an unhandled exception in a `BackgroundService` stops the host.

Each piece looked right on its own.

A code review asks "is this change correct?". A reliability review picks each message flow and asks "what happens to this message if any component on its path is slow, down, duplicated, restarted or doubled?". That question has a finite number of answers, and they are the same in most systems. That is what makes a checklist and a fixed one-week format possible.

## Step 1: map the flows (half a day)

Before reading any code in detail, list every flow where a change in one place must cause an effect somewhere else. For each one, write down four things:

1. **The trigger.** An HTTP request, a scheduled job, a message from another service.
2. **The state change.** Which table or stream is written.
3. **The hand-off.** How the rest of the world finds out: a published message, a webhook, a call to another API.
4. **The side effects downstream.** What consumers do with it, especially anything that costs money or cannot be undone: charging, refunding, e-mailing, shipping.

Also note how many instances run each component in production, and how many could. A rolling deploy already gives you two.

One finished entry, for placing an order in reliable-orders:

- **Trigger:** `PUT /orders/{id}`.
- **State change:** the event and an outbox row, in one PostgreSQL transaction.
- **Hand-off:** a relay reads the outbox and publishes to Kafka.
- **Downstream:** a consumer updates the order summary that `GET /orders/{id}` reads.
- **Instances:** the relay and the consumer run inside every API instance.

A team usually knows its two or three most important flows by heart. Look hardest for the flows nobody thinks of as flows: the nightly job that publishes invoice events, the admin endpoint that cancels orders in bulk, the webhook from the payment provider. Those are where the hand-offs were written in a hurry.

## Step 2: trace one message's life (one day)

Pick the most valuable flow and follow one message through the code, from trigger to the last side effect. At every hop, ask the same five questions:

- **Crash:** if the process dies right after this line, what is saved and what is lost?
- **Retry:** if this step runs twice, what happens twice?
- **Slow:** if the next component takes five minutes to answer, what waits, and what is held while waiting (transactions, locks, connections, a partition)?
- **Down:** if the next component refuses connections for an hour, where does the work pile up, and does anyone find out?
- **Two:** if there are two instances of this component, can they both do this at once, and does the order still hold?

Write down every answer you are not sure about. Most findings start as "I am not sure what happens here".

These were the answers for my own service, at the time of the review:

| Question | Answer in reliable-orders |
|---|---|
| **Crash:** the consumer dies after its database commit, before the offset commit | Fine. The message comes again and is skipped, because its id was saved in the same transaction. |
| **Retry:** the relay publishes a message twice | Fine, for the same reason. |
| **Slow:** the broker hangs while the relay publishes | **Finding F3.** A database transaction stays open for 5 minutes at a time. A stopped broker does the same. |
| **Down:** the database is away for 15 seconds | **Finding F1, serious.** The consumer gives up and writes a dead letter to the same database. That fails too, and the whole service stops. |
| **Two:** two instances each run a relay | **Finding F2, serious.** The second can publish a later event of an order before the first has published the earlier one. |

Two answers were fine and three became findings. All three are [fixed now](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html).

## Step 3: search the codebase (half a day)

Tracing goes deep in one flow. Searching covers the rest of the code quickly, and in my service it led to both serious findings. Run these with `rg` (ripgrep) or your IDE's find-in-files. Not every hit is a bug; every hit deserves a look.

| Search | What it finds | Why it matters |
|---|---|---|
| `rg -n "SaveChanges(Async)?\(" -C 15` and look for `Produce`, `Publish`, `SendAsync` in the lines around it | **Dual writes**: save and publish in one method | A crash between the two lines loses the message; publish-first creates phantom events. See the [outbox article](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html). |
| `rg -n "ConsumerConfig" -A 10` and check `EnableAutoCommit` with `EnableAutoOffsetStore` | Consumers that commit offsets **before** processing | The Confluent client defaults to auto-commit with automatic offset storage: a crash after the commit and before your transaction loses the message. |
| `rg -n "\bcatch\b" -g "*.cs"` | What consumers and background services do with errors | Swallowed exceptions lose messages; ones that escape a `BackgroundService` stop the host. Read every `catch` body, and whatever it calls. |
| `rg -n "Task\.Delay" -B 5` | **Hand-written retry loops** | Check for a bound on attempts and total time, error classification, and jitter. |
| `rg -n "AddStandardResilienceHandler\|AddStandardHedgingHandler\|AddPolicyHandler\|AddTransientHttpErrorPolicy\|AddResilienceHandler"` | HTTP retries, especially on `POST` | The standard handler retries unsafe methods by default; on a payment call that can charge twice. See the [retries article](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html). |
| `rg -n "new Message<" -A 6` and check for `Key =` | Messages produced **without a key** | No key, no per-entity order. |
| `rg -n "ProducerConfig" -A 10` and check `EnableIdempotence`, `MessageTimeoutMs` | Producer settings | Without idempotence, producer retries can duplicate or reorder; without a message timeout, a hanging or stopped broker blocks for five minutes. |
| `rg -n "Parallel\.ForEach\|Task\.WhenAll\|Task\.Run" -g "*Consumer*.cs"` | Parallel processing inside a consumer | Breaks per-key order and offset tracking unless parallelism is strictly across keys, offsets are committed only up to the oldest unfinished message, and in-flight work is drained on rebalance. See [per-key parallel consumers](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html). |
| `rg -n "AddHostedService"` | Background workers that run in **every** replica | Relays, schedulers and pollers that must run once, but run once per instance. |
| `rg -n "select .* from .*processed\|Exists(Async)?\(\|AnyAsync\(" -i` | Deduplication by "check, then insert" | Two instances can both see "not processed". The insert must be the check. See [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). |
| `rg -n "StringSetAsync\|SETNX\|IDistributedCache" -i` | Processed-message ids kept in Redis or a cache | A separate "seen" store cannot commit atomically with the side effect. |
| `rg -n "\.Version\b\|RowVersion\|xmin\|ExpectedVersion" -i` | Whether concurrent writes are detected at all | No hits on a write-heavy model usually means lost updates. See [optimistic concurrency](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html). |
| `rg -n "await .*ProduceAsync" -B 4` inside a `foreach`, then check `LingerMs` | A producer that **awaits every message** | Each message then waits out librdkafka's default `linger.ms` of 5 ms: I measured under 200 messages a second instead of 2,400 to 5,400, depending on the machine. See [the linger.ms post](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html). |
| `rg -n "(id\|position\|sequence) > @?last\|LastProcessed\|HighWaterMark" -i` | Readers that ask for rows **newer than the last one seen** | Ids are handed out at insert but rows appear at commit, so a row that commits late is skipped forever, with no error. See [the relay that silently skips messages](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html). |
| `rg -n "pg_notify\|NOTIFY \|LISTEN " -i` | PostgreSQL notifications on the write path | Great for latency, but PostgreSQL serializes the commits of notifying transactions; at 32 concurrent writers that cut throughput 4 to 9 times. See [polling vs LISTEN/NOTIFY](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html). |
| `rg -n "PartitionsRevoked\|PartitionsLost\|SetPartitions"` | What a consumer does when partitions move | No hits, and messages run in parallel or are committed in batches: usually duplicates or out-of-order handling at a deploy. A loop that handles and commits one message at a time does not need a revoked handler, and with one, [`Close()` can hang](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-sigterm-sigkill-graceful-shutdown-dotnet.html#do). |
| RabbitMQ: `rg -n "BasicConsume(Async)?\(" -A 3` and check `autoAck` | Consumers that let the broker forget a message **before** it is handled | With `autoAck: true`, a crash loses every message that was delivered but not finished. See [what a consumer crash redelivers](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-prefetch-consumer-crash-redelivery-dotnet.html). |
| RabbitMQ: `rg -n "Received(Async)? \+=" -A 15` | Handlers **without a catch** | A message whose handler throws stays unacknowledged. With prefetch 1 the consumer then stands still. See [when your async handler throws](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-async-consumer-exception-unacked-dotnet.html). |
| RabbitMQ: `rg -n "Basic(Nack\|Reject)(Async)?\("` and check `requeue` | Failed messages that go **straight back** to the queue | A message that always fails can come back without end. With `requeue: false` and no dead-letter exchange on the queue, it is deleted instead: [add the dead-letter exchange](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html) first. See also [the delivery limit post](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html). |
| RabbitMQ: `rg -n "CreateChannelAsync\(\|CreateModel\(" -A 3` and check for publisher confirms | Publishers that **do not wait** for the broker's answer | Without confirms, a publish that the broker refused looks like a success. See [publisher confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). |

### The two searches that found the most serious problems in my service

- `AddHostedService` showed that the outbox relay runs in every API instance. Combined with `FOR UPDATE SKIP LOCKED`, that lets two instances publish events of the same order in parallel.
- Reading the `catch` bodies in the consumer showed a dead-letter write that depends on the database whose failure it is handling.

## Step 4: break the scariest thing (one day)

Pick the one or two findings with the highest impact and reproduce them with a failing test. A failing test convinces a team and its product owner more than a page of reasoning. It also shows that the fix works, and stays behind as a regression test. The [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) has the techniques: real containers, a fault injected on purpose, an assertion on what should have happened.

For the consumer finding in my service, the reproduction is ten lines: start the app with its own PostgreSQL and Kafka, stop PostgreSQL, publish one valid message, wait fifteen seconds, assert that the host is still running.

```csharp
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

It failed on the first run. Add one more check: [that the consumer tried to handle the message](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html#f1). Without it, the test also passes when the message never reached the consumer. The fixed `Task.Delay` is deliberate: the test asserts that the service survives an outage of a given length, so the length is part of the scenario.

## Step 5: rate and write it up (one day)

A list of forty concerns is not useful to a team with a backlog. A short list, in the order to fix it, is. I rate each finding on one question: **what does it cost, and how routine is the event that triggers it?**

| Severity | Meaning | Examples |
|---|---|---|
| **High** | Loses or duplicates money or data, or takes the service down, under routine events (a deploy, a failover, a retry, scaling out) | Dual writes; a database failover that stops the service; parallel relays that reorder events of one entity |
| **Medium** | Delays processing, needs manual repair, or hides a failure until a customer notices | No backlog or lag alerts; dead letters that cannot be replayed; a hanging broker holding a transaction open |
| **Low** | Costs performance or operations effort later, not correctness now | Unbounded table growth; a commit per message limiting throughput |

Each finding gets the same structure, because the team will act on the report one finding at a time:

- **Where**: file and lines, linked to the exact commit reviewed.
- **What**: the mechanism, in two or three sentences.
- **Impact**: what a customer or the business would see.
- **Evidence**: the reproduction test, or the reasoning when there is none.
- **Fix**: concrete enough to estimate, not a full implementation.
- **Effort**: hours or days.

The report also lists **what is already good**. That tells the team which patterns to keep when they fix the rest, and it stops a fix for one finding from undoing a guarantee somewhere else.

## What the review found: seven findings, two of them serious

This is the summary from the [sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html) on my own service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders). F1 was reproduced for the report; I tested F2 to F7 afterwards and corrected details on 25 December 2026:

| # | Finding | Severity | Effort |
|---|---|---|---|
| F1 | A 15-second database outage stops the whole service | High | 4 h |
| F2 | With two or more replicas, events of one order can be published out of order | High | 4 h |
| F3 | A Kafka outage keeps a database transaction open for 5 minutes at a time | Medium | 4 h |
| F4 | Outages are invisible: no health checks, lag or backlog metrics | Medium | 1 day |
| F5 | Dead letters cannot be replayed | Medium | 4–8 h |
| F6 | Outbox and processed-message tables grow without limit | Low | 2 h |
| F7 | Synchronous offset commit per message limits throughput | Low | 2 h |

Atomic publishing, idempotent consumption, keyed and idempotent producing, and concurrency control are **not** on the list. They were all in place, because the service was designed around them. The findings are all about **behaviour under failure and scale**: what happens when the database hiccups, when the broker hangs, when there are two replicas, and when something goes wrong at 3 a.m. with nobody watching.

That shape is common in systems built by competent teams: the patterns get implemented, and the failure behaviour around them does not get tested. The next article [fixes the first three](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html).

## Doing it yourself

The steps above and the [free checklist PDF](https://hunggithubuser.github.io/reliable-backend/checklist.html) (40 checks, one per line, grouped as in this series) are enough. Two suggestions:

- **Timebox it to a week** and keep the written report short. A review that takes a month will be finished after the next incident.
- **Have someone review a service they did not build.** The author knows what the code is supposed to do, and reads that instead of what it does. The service above is my own, and it still needed a deliberate review to see its two worst problems.

An outside review is worth it when the flows move money, when the team that built them has moved on, before scaling out or migrating brokers, or after an incident nobody fully explained.

## Checklist

The full checklist is the [free PDF](https://hunggithubuser.github.io/reliable-backend/checklist.html). The review itself, in one list:

- [ ]  Every flow is mapped: trigger, state change, hand-off, downstream side effects, and the number of instances of each component.
- [ ]  One high-value message is traced end to end, asking at every hop: crash, retry, slow, down, two.
- [ ]  The codebase is searched for dual writes, auto-commit, catch blocks in consumers, hand-written retries, unsafe HTTP retries, unkeyed messages, producer settings, producers that await every message, parallel consumers, rebalance handling, per-replica workers, check-then-insert deduplication, processed ids kept in a cache, missing concurrency checks, "newer than last seen" readers and NOTIFY on the write path. With RabbitMQ, also for `autoAck`, handlers without a catch, failed messages that are requeued, and publishers without confirms.
- [ ]  The highest-impact findings are reproduced with a test against real infrastructure.
- [ ]  Findings are rated by cost and how routine the trigger is, and written up with where, what, impact, evidence, fix and effort.
- [ ]  The report lists what is already good, so fixes do not undo it.

Each pattern in depth: the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), [ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html), [optimistic concurrency](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html) and [testing failure](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html).

*I review .NET message-processing systems for reliability: one week, €450 fixed, written report and a walkthrough call, and no fee if the report finds nothing worth fixing. [See the sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html), or [email me](mailto:hungduong150698@gmail.com?subject=Reliability%20review).*

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
