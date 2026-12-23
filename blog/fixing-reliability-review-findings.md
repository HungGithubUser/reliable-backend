# Fixing reliability findings in a .NET Kafka service: failing test first, then the smallest fix that holds

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/fixing-reliability-review-findings.html
- Summary: Three findings from a reliability review, fixed the way a fix sprint should: a test that fails for the right reason, the smallest change that makes it pass, and why the obvious alternatives were worse. Transient errors vs poison messages, the Seek that keeps a consumer from skipping a message, and one relay at a time with an advisory lock.

Duong Quang Hung · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

The [previous article](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html) reviewed a .NET order service and produced a [report](https://hunggithubuser.github.io/reliable-backend/sample-review.html) with seven findings. Two were rated High: a fifteen-second database outage stopped the whole service, and two replicas could publish one order's events out of order. A report is only worth what gets fixed, so this article fixes the three findings that matter most, in the order a fix sprint would.

Every fix follows the same rhythm, and the rhythm is the point of the article:

1. **A test that fails for the right reason.** Not "a test for this area": a test whose failure message describes the bug.
2. **The smallest change that makes it pass.** Reliability fixes that rewrite a component bring new failure modes of their own.
3. **The whole suite, twice.** Fixes to failure handling are exactly the changes that break other failure handling, and timing-dependent tests should be stable before anyone trusts them.

The service is [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the example behind this series. The suite went from fifteen tests to eighteen, all green, on two consecutive runs.

## F1: a database outage stopped the service

### The failing test

The finding: the consumer treated every exception alike. Four retries over about three seconds, then the message was dead-lettered. When the database was down, the dead-letter write failed too, inside the `catch` block, and the exception escaped the `BackgroundService`. Since .NET 6 that stops the host.

The reproduction stops PostgreSQL, publishes one valid message and checks, fifteen seconds later, that the service is still running:

```csharp
[Fact]
public async Task A_short_database_outage_does_not_stop_the_service()
{
    var lifetime = _app.Services.GetRequiredService<IHostApplicationLifetime>();

    await _postgres.StopAsync(); // the database goes away; connections are refused
    await ProduceOrderPlacedAsync(Guid.NewGuid());

    await Task.Delay(TimeSpan.FromSeconds(15));

    Assert.False(lifetime.ApplicationStopping.IsCancellationRequested,
        "The service stopped because the database was unavailable for 15 seconds");
}
```

Before the fix it failed with exactly that message. But "the service did not stop" is a weak definition of correct. A consumer that survives the outage by dead-lettering every message it sees during it would pass this test and still be broken. So the fix also needs a test for the **outcome**: freeze the database, deliver a message during the outage, unfreeze it, and check that the message was applied and nothing was parked.

```csharp
[Fact]
public async Task A_message_received_during_a_database_outage_is_applied_after_it_recovers()
{
    var client = _app.CreateClient();
    await _postgres.PauseAsync(); // the database freezes: queries hang until they time out

    var id = Guid.NewGuid();
    await ProduceOrderPlacedAsync(id);
    await Task.Delay(TimeSpan.FromSeconds(20)); // the consumer receives the message during the outage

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

The two tests use different faults on purpose. `StopAsync` refuses connections immediately, which is the fast path through the retry code. `PauseAsync` makes queries hang until Npgsql's timeouts fire, which is what a database under failover or extreme load looks like. The difference between the two is explained in the [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html).

### The fix: an outage is not a poison message

The root cause was a missing distinction. There are two kinds of failure in a consumer, and they need opposite treatment:

- **The message is bad** (it cannot be parsed, it breaks a domain rule). Retrying will never help. Retry a few times in case it was something else, then park it and move on, so the partition is not blocked.
- **The infrastructure is unavailable** (connection refused, timeout, failover). The message is fine. Parking it is wrong: the read model would silently miss it. Retry until the dependency is back, and let the partition wait, because every message behind this one would fail the same way.

The [retries article](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html) made exactly this argument, and the example service did not follow it. Here is the classification, using the flag Npgsql already provides:

```csharp
/// <summary>Failures of the infrastructure, not of the message: connection refused or reset, timeouts, failover.</summary>
private static bool IsTransient(Exception ex) => ex switch
{
    NpgsqlException { IsTransient: true } => true,
    TimeoutException => true,
    _ => ex.InnerException is { } inner && IsTransient(inner),
};
```

And the retry loop, with one counter per kind of failure:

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

Retrying "forever" sounds alarming, so it is worth being precise about what it means. The wait is capped at thirty seconds between attempts, it only applies to failures classified as transient, and it stops immediately on shutdown through the cancellation token. What it does not do is give up on a healthy message because the database had a bad minute. The alerting signal for a long outage is consumer lag, which is finding F4 in the report, and the right place for it.

### The second fix: a last line of defence that does not skip

Classification handles the expected failures. Something unexpected can still escape, for example the dead-letter write itself failing because the database went down at that exact moment. The consume loop needs a final `catch` so that no exception can ever stop the host again. The obvious version has a subtle bug:

```csharp
// Looks safe. Is not.
catch (Exception ex)
{
    log.LogError(ex, "Unexpected failure");
    await Task.Delay(TimeSpan.FromSeconds(5), ct);
}
```

The Kafka client tracks its position in memory. After a failure, the next `Consume` returns the **next** message. When that one succeeds, `Commit` stores its offset, and the committed position moves past the message that failed. It is skipped, silently, forever. A catch-all that logs and continues turns "the service crashed" into "the service lost a message without telling anyone", which is worse.

The fix is one line: rewind the consumer to the message that failed, so it is read again.

```csharp
var result = consumer.Consume(ct);
try
{
    await HandleWithRetryAsync(result, ct);
    consumer.Commit(result);
}
catch (Exception ex) when (!ct.IsCancellationRequested)
{
    // Last line of defence. An exception must never stop the host, and must never skip the message:
    // without the Seek, the next Consume would return the following message and its commit would
    // silently move past this one.
    log.LogError(ex, "Unexpected failure at {Position}, reading it again", result.TopicPartitionOffset);
    consumer.Seek(result.TopicPartitionOffset);
    await Task.Delay(TimeSpan.FromSeconds(5), ct);
}
```

If you take one thing from this article, take this: **search your consumers for a `catch` that continues the loop, and check that it seeks back.** It is one of the searches in the [review checklist](https://hunggithubuser.github.io/reliable-backend/blog/reliability-review-checklist.html), and it is a common way for a "resilient" consumer to lose data.

## F2: two replicas could publish one order out of order

### The failing test

The finding: every API instance runs its own outbox relay, and the relays share the outbox table with `FOR UPDATE SKIP LOCKED`. While replica A is publishing a batch that contains `OrderPlaced` for order 42, replica B skips those locked rows, picks up the later `OrderPaid` for the same order, and can publish it first.

Reproducing a race reliably means controlling its timing. The test runs two relays against the real database, with fake publishers: replica A's publisher is slow, replica B's is instant. A takes the first event and starts publishing it slowly; 100 ms later, B runs.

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
    var replicaA = new OutboxRelay(infra.Db, new RecordingPublisher(published, TimeSpan.FromMilliseconds(500)), NullLogger<OutboxRelay>.Instance);
    var replicaB = new OutboxRelay(infra.Db, new RecordingPublisher(published, TimeSpan.Zero), NullLogger<OutboxRelay>.Instance);

    var slow = replicaA.PublishBatchAsync(1, default); // takes OrderPlaced and publishes it slowly
    await Task.Delay(100);
    await replicaB.PublishBatchAsync(1, default);      // runs while replica A is still busy
    await slow;
    while (await replicaB.PublishBatchAsync(1, default) > 0) { } // publish whatever is left

    // expected: the order's outbox ids in the order they were written
    Assert.Equal(expected, published.Where(expected.Contains).ToList());
}
```

Before the fix: `Assert.Equal() Failure: Collections differ`. Replica B published `OrderPaid` before replica A finished `OrderPlaced`.

The fake publishers are a deliberate choice here. What is being tested is the coordination between relays through PostgreSQL, so the database is real and the broker is not. A real Kafka would add seconds and no information.

### Three ways to fix it

The report named two options. A fix sprint should say why it picked one:

- **Run the relay as a separate deployment with one replica.** Simple and clear, but it moves the problem to deployment configuration, where nothing tests it. The day someone scales that deployment to two for "high availability", the bug is back.
- **Partition the outbox by key**: relay *n* only takes rows where `(hashtext(stream_id::text) & 1) = n`. This keeps order per order and scales publishing. It also needs a fixed number of relays and a way to assign partitions to instances, which is real machinery for a throughput this service does not need.
- **Let only one relay publish at a time**, coordinated through the database the relays already share. Every replica keeps running a relay, so there is no single point of failure; at any moment exactly one of them works.

The third is the smallest change that removes the bug, so that is the fix.

### The fix: a transaction-scoped advisory lock

PostgreSQL advisory locks are named locks that mean whatever the application decides. The transaction-scoped variant is released automatically when the transaction ends, so there is nothing to clean up and no lock left behind by a crashed process:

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

`pg_try_advisory_xact_lock` does not wait: a replica that does not get the lock returns immediately and tries again on its next poll, 200 ms later. If the replica holding the lock dies, PostgreSQL ends its transaction and releases the lock, and another replica takes over on its next poll. That is leader election in five lines, with the database as the referee.

`FOR UPDATE SKIP LOCKED` stays in the query. With the advisory lock it never skips anything, but it costs nothing and still guarantees that two relays can never publish the same row at the same time if the lock is ever removed by mistake.

## F3: a hanging broker held a transaction for five minutes

This one needed no new test, because its effect is a configuration value: the relay holds its transaction open while it waits for Kafka, and the producer did not set `MessageTimeoutMs`, so librdkafka's default applied: five minutes. The fix is one setting:

```csharp
EnableIdempotence = true,   // broker drops producer retries, and keeps per-partition order
MessageTimeoutMs = 30_000,  // give up on a hanging broker after 30 s instead of the default 5 minutes;
                            // the relay's transaction stays open while it waits
```

The existing frozen-broker test from the [testing article](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html) covers the behaviour around it: requests are still accepted while the broker hangs, and messages are delivered once it recovers. The structural part of the finding, publishing one message at a time inside the transaction, is left for later. It limits throughput, not correctness, and the report rated it accordingly.

## What was deliberately not fixed

A fix sprint has a budget, and spending it on low-severity findings while High ones wait is a common mistake. Of the seven findings, these three were fixed. F4 (no lag or backlog alerts) depends on the client's monitoring stack. F5 (dead-letter replay), F6 (table cleanup) and F7 (commit per message) are real, but none loses data or stops the service. The report stays the backlog for them.

## Checklist

- [ ]  Every fix starts with a test that fails for the reason in the finding, and the failure message says so.
- [ ]  For failure handling, test the **outcome** (the message was applied, nothing was parked), not only survival.
- [ ]  Consumers separate transient failures (retry until the dependency returns) from poison messages (retry a few times, then park).
- [ ]  A catch-all in the consume loop seeks back to the failed message; it never just logs and continues.
- [ ]  Background workers that must run once are coordinated through shared state (an advisory lock, a lease), not through deployment settings.
- [ ]  Races are reproduced by controlling timing in the test (a slow and a fast fake), against the real coordination mechanism.
- [ ]  After the fixes, the whole suite runs green twice in a row.
- [ ]  Findings that were not fixed stay visible in the backlog, with their severity.

The fixes and all eighteen tests are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*After a review, I can implement the fixes too, at €40/hour, starting with the High findings. [See the sample report](https://hunggithubuser.github.io/reliable-backend/sample-review.html), or [email me](mailto:hungduong150698@gmail.com?subject=Reliability%20review).*

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
