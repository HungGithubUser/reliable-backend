# Fixing reliability findings in a .NET Kafka service: failing test first, then the smallest fix that holds

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html
- Summary: A 15-second database outage stopped the service, and two replicas could publish out of order. Both fixes start with a failing test and stay small.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders), reviewed at [2e1b411](https://github.com/HungGithubUser/reliable-orders/tree/2e1b41102d9a2c3b64c98c071bfb2b315b9e6f44), first fixed in [a0305a6](https://github.com/HungGithubUser/reliable-orders/commit/a0305a69fb3a52e2177eb4f03a9471334006bd07)

A fifteen-second database outage stopped this .NET Kafka service, and two replicas could publish one order's events out of order. Those were the two High findings in the [report](https://hunggithubuser.github.io/reliable-backend/sample-review.html) from the [previous article](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), which reviewed my own example service, [reliable-orders](https://github.com/HungGithubUser/reliable-orders). This article fixes them, and the most urgent Medium one:

- **[F1, the outage](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html#f1):** retry for as long as the database is away, and dead-letter only bad messages. After an unexpected error, `Seek` back, so no message is skipped.
- **[F2, the order of events](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html#f2):** let one relay publish at a time, with a PostgreSQL advisory lock.
- **[F3, a hanging or stopped broker](https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html#f3):** give up on a send after 30 seconds instead of five minutes.

The fixes for F1 and F2 follow the same rhythm:

1. **A test that fails for the right reason.** Not "a test for this area": a test whose failure message describes the bug.
2. **The smallest change that makes it pass.** Reliability fixes that rewrite a component bring new failure modes of their own.
3. **The whole suite, twice.** A change to failure handling can easily break other failure handling, and timing-dependent tests should be stable before anyone trusts them.

The suite went from fifteen tests to eighteen, all green, on two consecutive runs. That was not enough: on 23 December I found that one new test could not fail, and that an outage longer than five minutes still stopped the service. Both are corrected below.

## F1: a database outage stopped the service

The consumer treated every exception alike: four retries over about three seconds, then the message was dead-lettered. When the database was down, the dead-letter write failed too, inside the `catch` block, and the exception escaped the `BackgroundService`. Since .NET 6 that stops the host.

### The failing test: does the service survive?

The reproduction stops PostgreSQL, publishes one valid message and checks, fifteen seconds later, that the service is still running:

```csharp
[Fact]
public async Task A_short_database_outage_does_not_stop_the_service()
{
    var lifetime = _app.Services.GetRequiredService<IHostApplicationLifetime>();

    await _postgres.StopAsync(); // the database goes away; connections are refused
    await ProduceOrderPlacedAsync(Guid.NewGuid());

    await Task.Delay(TimeSpan.FromSeconds(15));

    Assert.True(_consumerFailures.Count > 0,   // counted from the consumer's log
        "The consumer did not try to handle the message during the outage, so this proves nothing");

    Assert.False(lifetime.ApplicationStopping.IsCancellationRequested,
        "The service stopped because the database was unavailable for 15 seconds");
}
```

Before the fix, the last check failed with exactly that message.

### The second test: was the message applied?

"The service did not stop" is a weak definition of correct. A consumer that survives the outage by dead-lettering every message it sees would pass that test and still be broken. So the fix also needs a test for the **outcome**: freeze the database, deliver a message during the outage, unfreeze it, and check that the message was applied and nothing was parked. The test app connects with `Timeout=2;Command Timeout=2`, much shorter than the pause:

```csharp
[Fact]
public async Task A_message_received_during_a_database_outage_is_applied_after_it_recovers()
{
    var client = _app.CreateClient();
    await _postgres.PauseAsync(); // the database freezes: queries hang until they time out, here after 2 seconds

    var id = Guid.NewGuid();
    await ProduceOrderPlacedAsync(id);
    await Task.Delay(TimeSpan.FromSeconds(20)); // the consumer receives the message during the outage
    Assert.True(_consumerFailures.Count > 0, "The consumer did not try to handle the message during the outage, so this proves nothing");

    await _postgres.UnpauseAsync();

    var deadline = DateTime.UtcNow.AddSeconds(90);
    while ((await client.GetAsync($"/orders/{id}")).StatusCode != HttpStatusCode.OK)
    {
        Assert.True(DateTime.UtcNow < deadline, "The message was not applied after the database recovered");
        await Task.Delay(500);
    }

    await using var db = NpgsqlDataSource.Create(_postgres.GetConnectionString());
    await using var cmd = db.CreateCommand("select count(*) from dead_letters");
    Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!); // an outage is not the message's fault
}
```

The two tests use different faults on purpose. `StopAsync` refuses connections immediately, which is the fast path through the retry code. `PauseAsync` makes queries hang until Npgsql's timeouts fire, if they are shorter than the pause, which is what a database under failover or extreme load can look like. The [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) explains the difference.

**Correction, 23 December 2026:** my first version of the second test could not fail. It used Npgsql's default timeouts, 30 seconds for a command, and paused the database for 20. The query simply waited, and succeeded after the pause, so the test was green on the broken consumer too. With 2-second timeouts it fails on the old consumer (three runs of three: the message is dead-lettered) and passes on the fixed one.

### The fix: an outage is not a poison message

There are two kinds of failure in a consumer, and they need opposite treatment:

- **The message is bad** (it cannot be parsed, it breaks a domain rule). Retrying will never help. Retry a few times in case it was something else, then park it and move on, so the partition is not blocked.
- **The infrastructure is unavailable** (connection refused, timeout, failover). The message is fine, and parking it is wrong: the read model would silently miss it. Retry until the dependency is back, and let the partition wait, because every message behind this one would fail the same way.

The [retries article](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) made exactly this argument, and the example service did not follow it. Npgsql already provides the flag that tells the two apart:

```csharp
/// <summary>Failures of the infrastructure, not of the message: connection refused or reset, timeouts, failover.</summary>
private static bool IsTransient(Exception ex) => ex switch
{
    NpgsqlException { IsTransient: true } => true,
    TimeoutException => true,
    _ => ex.InnerException is { } inner && IsTransient(inner),
};
```

If your server sets a `statement_timeout`, add `PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => true`. Npgsql [does not call that error transient](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html), so a slow database would dead-letter healthy messages. Then also [set a limit for a message that is always too slow](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).

This service only talks to PostgreSQL. If your handler also calls an API, add the errors of an API outage too: connection refused, 429, 502, 503 and 504. [The post on idempotent consumers has that code](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#poison-messages-when-retrying-forever-is-the-bug). Without them, the loop below dead-letters a healthy message about every three seconds while the API is down. In a test with a 20-second outage (connection refused, or 503) that was 6 messages in 5 of 5 runs, and none with those errors added.

The retry loop then has one counter per kind of failure:

```csharp
var attempts = 0;
var outageRetries = 0;
while (true)
{
    try
    {
        var applied = await projector.HandleAsync(messageId, type, message.Value, ct);
        if (!applied) log.LogInformation("Skipped duplicate message {MessageId}", messageId);
        return;
    }
    catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
    {
        // The database or network is unavailable. That is not the message's fault, so it is never
        // dead-lettered for it: wait and try again for as long as the outage lasts. The partition waits
        // too, which is what we want while the dependency is down. Consumer lag is the alert.
        outageRetries++;
        var delay = TimeSpan.FromMilliseconds(Math.Min(200 * Math.Pow(2, Math.Min(outageRetries, 8)), 30_000));
        log.LogWarning(ex, "Dependency unavailable while handling {MessageId}, retrying in {Delay}", messageId, delay);
        await Task.Delay(delay, ct);
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        if (++attempts < MaxAttempts)
        {
            log.LogWarning(ex, "Attempt {Attempt} failed for {MessageId}", attempts, messageId);
            await Task.Delay(TimeSpan.FromMilliseconds(100 * Math.Pow(2, attempts)), ct);
            continue;
        }

        // A poison message must not block the partition forever: park it and move on.
        log.LogError(ex, "Dead-lettering {MessageId} after {Attempts} attempts", messageId, attempts);
        await DeadLetterAsync(messageId, type, message.Value, ex.Message, ct);
        return;
    }
}
```

Retrying "forever" has limits. The wait between attempts is capped at thirty seconds, it applies only to failures classified as transient, and it stops on shutdown through the cancellation token. When the database has a bad minute, a healthy message is not given up. (Since then the repo parks one kind of message: one that times out for 15 minutes while the database answers other queries.) The alert for a long outage is consumer lag, which is finding F4 in the report.

This version parks only the message that failed. A later message of the same order is still applied, so out of order. [Park the later ones behind it](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#poison-messages-when-retrying-forever-is-the-bug); the repo does that now.

### The last line of defence: log, seek back, continue

Something unexpected can still escape, for example the dead-letter write itself, if the database goes down at that exact moment. So the consume loop needs a final `catch` that keeps the host running. The obvious version has a subtle bug:

```csharp
// Looks safe. Is not.
catch (Exception ex)
{
    log.LogError(ex, "Unexpected failure");
    await Task.Delay(TimeSpan.FromSeconds(5), ct);
}
```

The Kafka client tracks its position in memory. After a failure, the next `Consume` returns the **next** message. When that one succeeds, `Commit` stores its offset, and the committed position moves past the message that failed. It is skipped, silently, forever. "The service crashed" has become "the service lost a message without telling anyone", which is worse.

The fix is one line: rewind the consumer to the message that failed, so it is read again. This needs an offset that moves only after the message is handled. Here that is `EnableAutoCommit = false` with `Commit`. The service now uses `EnableAutoOffsetStore = false` with `StoreOffset` ([why](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html)). With the default settings, the client can commit the message before it is handled. Read strings or bytes, as here, and parse them in the handler. With a JSON or Avro deserializer, the loop below skips a message that cannot be read: `Consume` itself throws, so `result` is null and there is no `Seek`.

```csharp
ConsumeResult<string, string>? result = null;
try
{
    result = consumer.Consume(ct); // inside the try: after a long outage it throws once, then rejoins the group
    await HandleWithRetryAsync(result, ct);
    consumer.Commit(result);
}
catch (Exception ex) when (!ct.IsCancellationRequested && ex is not KafkaException { Error.IsFatal: true })
{
    // Last line of defence. Only a fatal client error may stop the host, and nothing may skip the message:
    // without the Seek, the next Consume would return the following message and its commit would
    // silently move past this one.
    log.LogError(ex, "Unexpected failure at {Position}, reading it again", result?.TopicPartitionOffset);
    try { if (result is not null) consumer.Seek(result.TopicPartitionOffset); }
    catch (KafkaException) { } // the partition was taken away: its next owner reads from the committed offset
    await Task.Delay(TimeSpan.FromSeconds(5), ct);
}
```

**Search your consumers for a `catch` that continues the loop, and check that it seeks back.** It is one of the searches in the [review checklist](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), and a common way for a "resilient" consumer to lose data.

### What my first fix did not cover: an outage longer than five minutes

While the loop retries, it does not call `Consume`. After [`max.poll.interval.ms`](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html), five minutes by default, the client leaves its consumer group, and the next `Consume` throws. In my first version that call sat outside the `try`, so the host stopped after all. I found this on 23 December, with the limit set to 10 seconds and the database frozen for 40. With `Consume` inside the `try`, as above, the service kept running in the same check, and the message was applied.

## F2: two replicas could publish one order out of order

Every API instance runs its own outbox relay, and the relays share the outbox table with `FOR UPDATE SKIP LOCKED`. While replica A is publishing a batch that contains `OrderPlaced` for order 42, replica B skips those locked rows, picks up the later `OrderPaid` for the same order, and can publish it first.

### The failing test: a slow relay and a fast one

Reproducing a race reliably means controlling its timing. The test runs two relays against the real database, with fake publishers: replica A's publisher is slow, replica B's is instant. A takes the first event and starts publishing it slowly; as soon as it does, B runs.

```csharp
[Fact]
public async Task Two_relays_publish_the_events_of_one_order_in_order()
{
    await infra.ExecuteAsync("update outbox set published_at = now() where published_at is null");
    var store = new EventStore(infra.Db);
    var id = Guid.NewGuid();
    await store.AppendAsync(id, 0, [new OrderPlaced(id, "c-1", 10m, DateTimeOffset.UtcNow)], default);
    await store.AppendAsync(id, 1, [new OrderPaid(id, "pay-1", DateTimeOffset.UtcNow)], default);

    var published = new ConcurrentQueue<Guid>();
    var publisherA = new RecordingPublisher(published, TimeSpan.FromMilliseconds(500));
    var replicaA = new OutboxRelay(infra.Db, publisherA, NullLogger<OutboxRelay>.Instance);
    var replicaB = new OutboxRelay(infra.Db, new RecordingPublisher(published, TimeSpan.Zero), NullLogger<OutboxRelay>.Instance);

    var slow = replicaA.PublishBatchAsync(1, default); // takes OrderPlaced and publishes it slowly
    await publisherA.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); // it holds the lock now
    await replicaB.PublishBatchAsync(1, default);      // runs while replica A is still busy
    await slow;
    while (await replicaB.PublishBatchAsync(1, default) > 0) { } // publish whatever is left

    // expected: the order's outbox ids in the order they were written
    Assert.Equal(expected, published.Where(expected.Contains).ToList());
}
```

Before the fix: `Assert.Equal() Failure: Collections differ`. Replica B published `OrderPaid` before replica A finished `OrderPlaced`.

The fake publishers are a deliberate choice. What is being tested is the coordination between relays through PostgreSQL, so the database is real and the broker is not. A real Kafka would add seconds and no information.

### Three ways to fix it

The report named the last two options. A fix sprint should say why it picked one:

- **Run the relay as a separate deployment with one replica.** Simple and clear, but it moves the problem to deployment configuration, where nothing tests it. The day someone scales that deployment to two for "high availability", the bug is back.
- **Partition the outbox by key**: relay *n* only takes rows where `(hashtext(stream_id::text) & 1) = n`. This keeps order per order and scales publishing. It also needs a fixed number of relays and a way to assign partitions to instances, which is real machinery for a throughput this service does not need.
- **Let only one relay publish at a time**, coordinated through the database the relays already share. Every replica keeps running a relay, and at any moment only one holds the lock, so another can take over.

The third is the smallest change that removes the bug, so that is the fix.

### The fix: a transaction-scoped advisory lock

PostgreSQL advisory locks are named locks that mean whatever the application decides. The transaction-scoped variant is released automatically when the transaction ends, so the code has nothing to clean up:

```csharp
await using var tx = await conn.BeginTransactionAsync(ct);

// Every API replica runs a relay, but only one may publish at a time: if two did, replica B could
// publish OrderPaid while replica A is still publishing OrderPlaced for the same order.
// The advisory lock is held until this transaction ends; a replica that does not get it skips the batch.
await using (var lockCmd = new NpgsqlCommand("select pg_try_advisory_xact_lock($1)", conn, tx))
{
    lockCmd.Parameters.Add(new NpgsqlParameter { Value = RelayLockKey });
    if (!(bool)(await lockCmd.ExecuteScalarAsync(ct))!) return 0;
}
```

`pg_try_advisory_xact_lock` does not wait: a replica that does not get the lock returns immediately and tries again on its next poll, 200 ms later in this version. If the process holding the lock dies, PostgreSQL ends its transaction and releases the lock, and another replica takes over on its next poll.

If the whole machine vanishes without closing its connection, PostgreSQL keeps the lock until TCP keepalive notices, [about two hours with Linux defaults](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html). Until then, no replica publishes anything. My fix left that gap open, and I only closed it after a second review on 25 December 2026. Each batch now also sets `tcp_keepalives_*` and `tcp_user_timeout`, for its own transaction only. In [the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/VanishedRelayTests.cs), which cuts the connection without a word to either side, another replica now takes over after about 31 seconds. Without those settings, none had after 90.

The lock only works between relays that ask for it: PostgreSQL [does not enforce advisory locks](https://www.postgresql.org/docs/17/explicit-locking.html#ADVISORY-LOCKS). In the rolling deploy that brings this fix, an old replica can still publish next to a new one, so if order matters, stop all old instances before you start the new ones, for this one deploy. The relay runs inside the API, so that means a short downtime (from the docs, not tested).

`FOR UPDATE SKIP LOCKED` stays in the query. With the advisory lock it never skips anything, but it costs nothing and still guarantees that two relays can never publish the same row at the same time if the lock is ever removed by mistake.

## F3: a hanging or stopped broker held a transaction for five minutes

The relay holds its transaction open while it waits for Kafka, and the producer did not set `MessageTimeoutMs`, so librdkafka's default applied: five minutes. The fix is one setting, so it got no new test at the time:

```csharp
EnableIdempotence = true,   // broker drops producer retries, and keeps per-partition order
MessageTimeoutMs = 30_000,  // give up on a hanging broker after 30 s instead of the default 5 minutes;
                            // the relay's transaction stays open while it waits
```

The existing frozen-broker test from the [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) covers the behaviour around it: requests are still accepted while the broker hangs, and messages are delivered once it recovers. The structural part of the finding, publishing one message at a time inside the transaction, was left for later. It limits throughput, not correctness.

**Tested later (25 December 2026):** in the reviewed code the transaction stayed open for 300 seconds, with Kafka frozen and with Kafka stopped. With the 30-second setting it was 30 to 31 seconds (five runs each on GitHub's machines).

## What was deliberately not fixed

A fix sprint has a budget, and spending it on low-severity findings while High ones wait is a common mistake. Of the seven findings, these three were fixed. F4 (no lag or backlog alerts) depends on the client's monitoring stack. F5 (dead-letter replay), F6 (table cleanup) and F7 (commit per message) are real, but none loses data or stops the service. The report stays the backlog for them. (All four have been fixed since: [what was done](https://hunggithubuser.github.io/reliable-backend/sample-review.html#update). So today's code differs from these samples.)

## Checklist

- [ ]  Every fix of a serious finding starts with a test that fails for the reason in the finding, and the failure message says so.
- [ ]  For failure handling, test the **outcome** (the message was applied, nothing was parked), not only survival.
- [ ]  Consumers separate transient failures (retry until the dependency returns) from poison messages (retry a few times, then park).
- [ ]  A catch-all in the consume loop seeks back to the failed message; it never just logs and continues.
- [ ]  Background workers that must run once are coordinated through shared state (an advisory lock, a lease), not through deployment settings.
- [ ]  Races are reproduced by controlling timing in the test (a slow and a fast fake), against the real coordination mechanism.
- [ ]  After the fixes, the whole suite runs green twice in a row.
- [ ]  Findings that were not fixed stay visible in the backlog, with their severity.

The first version of the fixes, with the eighteen tests, is [commit a0305a6](https://github.com/HungGithubUser/reliable-orders/tree/a0305a69fb3a52e2177eb4f03a9471334006bd07). The corrected code, with more tests, is on the main branch of **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*After a review, I can implement the fixes too, at €40/hour, starting with the High findings. [See the sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html), or [email me](mailto:hungduong150698@gmail.com?subject=Reliability%20review).*

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
