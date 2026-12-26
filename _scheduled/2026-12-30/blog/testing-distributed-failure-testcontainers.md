# Testing distributed failure in .NET with Testcontainers: freeze the broker, replay the duplicates, feed it poison

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html
- Summary: Freeze the broker with PauseAsync, send the same message twice, send one that cannot be processed. xUnit tests on real containers, and a bug they found.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

To know what your service does when something breaks, start real Kafka and PostgreSQL from your xUnit tests with Testcontainers, and break one thing per test:

- **[Freeze the broker](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html#fault-1)** with `PauseAsync`: orders are still accepted, and delivered once it is back.
- **[Publish the same messages twice](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html#fault-2)**: each is applied once.
- **[Send a message that cannot be processed](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html#fault-3)**: it is parked, and the messages behind it move on.
- **Send a message without headers**: this one failed the first time it ran.

I added these four tests to [reliable-orders](https://github.com/HungGithubUser/reliable-orders), the example service behind this series, while writing this article. The message without headers did not get parked in the dead-letter table, as the code clearly intended. It **stopped the whole service**:

```
System.Collections.Generic.KeyNotFoundException: The key message-id was not present in the headers collection.
   at Orders.Api.Messaging.MessageHeaders.Read(Headers headers, String key)
   at Orders.Api.Messaging.OrderEventsConsumer.HandleWithRetryAsync(...)
The HostOptions.BackgroundServiceExceptionBehavior is configured to StopHost. A BackgroundService has
thrown an unhandled exception, and the IHost instance is stopping.
```

The consumer had careful poison-message handling: five attempts with backoff, then a row in `dead_letters`, then move on. All of it sat inside a `try`. The two lines that read the message id and type from the headers sat just above it. Since .NET 6, an unhandled exception in a `BackgroundService` stops the host by default, so one malformed message from another team's producer would have taken the service down. It would have crashed again on every restart, because the offset was never committed.

The code had been reviewed, it had unit tests, and its end-to-end test passed. None of those tests broke anything on purpose.

This is the sixth part of a series on reliable message processing in .NET. It tests the claims of the earlier parts: the [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html), [retries and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), [ordering](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html) and [optimistic concurrency](https://hunggithubuser.github.io/reliable-backend/blog/optimistic-concurrency-event-sourcing-dotnet.html).

## Why happy-path integration tests are not enough

A typical integration test for a message-driven service places an order through the API and waits until the read model shows it. That test is worth having: it proves that serialization, configuration, topics and the database schema line up. It says nothing about reliability, because every component was healthy for its whole run.

Reliability is a claim about what happens when a component is **not** healthy:

- The broker is unreachable or hangs. Does the API still accept orders? Are they delivered afterwards?
- The process dies between two steps. Is anything lost? Is anything applied twice?
- A message cannot be processed. Does it block the partition forever, or crash the consumer?
- Two requests race. Do both win?

A design that answers one of these questions is a hypothesis until a test breaks the thing it protects against. The tests have to break **real** components, because the failures live in the behaviour of real clients: how `librdkafka` behaves when a broker stops answering, what Npgsql does when a transaction holds row locks, how a `BackgroundService` exception propagates. A fake publisher that throws on command only tells you that your `catch` block runs, not what your service does when the broker goes quiet for thirty seconds.

## Three layers of failure tests

Not every failure test needs containers. In reliable-orders, the tests fall into three layers:

| Layer | Example | Needs | Speed |
|---|---|---|---|
| Pure logic | A paid order cannot be cancelled; paying twice emits one event | nothing | microseconds |
| One component, real database | Two writers on the same version cannot both win; the relay marks rows only after publishing | PostgreSQL | milliseconds |
| Whole service, broken infrastructure | The broker freezes; messages are published twice; a poison message arrives | PostgreSQL + Kafka + the running app | seconds |

Most failure logic should be tested in the first two layers, because they are fast and precise. This test, from the previous article, proves the concurrency guarantee against a real database in a few milliseconds:

```csharp
[Fact]
public async Task Two_writers_on_the_same_version_cannot_both_win()
{
    var store = new EventStore(infra.Db);
    var id = Guid.NewGuid();
    await store.AppendAsync(id, 0, [Placed(id)], default);

    await store.AppendAsync(id, 1, [new OrderPaid(id, "pay-1", DateTimeOffset.UtcNow)], default);
    await Assert.ThrowsAsync<ConcurrencyException>(() =>
        store.AppendAsync(id, 1, [new OrderCancelled(id, "too late", DateTimeOffset.UtcNow)], default));

    var (state, version) = await store.LoadAsync(id, default);
    Assert.Equal(OrderStatus.Paid, state.Status);
    Assert.Equal(2, version);
}
```

The third layer is the subject of this article. It is slower, but it is the only one that catches bugs like the one above, which lived in the wiring between components.

## The setup: real infrastructure, started by the test

[Testcontainers](https://dotnet.testcontainers.org/) starts Docker containers from test code and throws them away afterwards. The shared fixture in reliable-orders starts PostgreSQL and Kafka once per test run (simplified here; the real one can also reuse running services through environment variables, and it turns on [PostgreSQL's crash safety](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html#durability)):

```csharp
public sealed class Infrastructure : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;
    private KafkaContainer? _kafka;

    public async Task InitializeAsync()
    {
        _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await _postgres.StartAsync();

        _kafka = new KafkaBuilder("confluentinc/cp-kafka:7.7.1").Build();
        await _kafka.StartAsync();
        // ... create the schema, expose connection strings
    }

    public async Task DisposeAsync()
    {
        if (_kafka is not null) await _kafka.DisposeAsync();
        if (_postgres is not null) await _postgres.DisposeAsync();
    }

    public KafkaOptions NewKafkaOptions() => new()
    {
        BootstrapServers = KafkaBootstrapServers,
        Topic = $"orders-{Guid.NewGuid():N}",          // isolate tests from each other
        ConsumerGroup = $"order-summaries-{Guid.NewGuid():N}",
        Partitions = 3,
    };
}
```

Test classes share this fixture through a collection, which needs its own definition:

```csharp
[CollectionDefinition(nameof(InfrastructureCollection))]
public sealed class InfrastructureCollection : ICollectionFixture<Infrastructure>;
```

The packages, besides the usual `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio`: `Testcontainers.PostgreSql`, `Testcontainers.Kafka`, `Microsoft.AspNetCore.Mvc.Testing` and `xunit` 2.9.3. With xunit v3 this code does not compile, because the methods of `IAsyncLifetime` return `ValueTask` there.

Two details make this work in practice:

- **Pin the image versions.** A test suite that pulls `latest` breaks on someone else's release schedule.
- **Isolate by name, not by container.** Every test gets a fresh topic and consumer group, so tests can share one broker without seeing each other's messages. Starting a broker takes several seconds; doing it per test for the whole suite would be slow.

### Testcontainers starts PostgreSQL with crash safety switched off

To make tests faster, [`PostgreSqlBuilder`](https://github.com/testcontainers/testcontainers-dotnet/blob/4.17.0/src/Testcontainers.PostgreSql/PostgreSqlBuilder.cs) starts the server with `fsync`, `full_page_writes` and `synchronous_commit` set to `off` (checked in version 4.17.0). For a test about failure, that matters mainly in one case: when the test kills PostgreSQL itself.

- **Not affected:** transactions, locks, constraints and rollbacks, and tests that freeze the database or stop it cleanly. No test in this article kills PostgreSQL, so their results stand.
- **Affected:** a killed database can lose transactions it had already confirmed. I killed the container with `SIGKILL` during a stream of inserts, three times: 197 to 334 confirmed rows were gone. With the settings on, also three times, none were. Commit timings are also faster than in production.
- **Not testable this way:** a power failure. Killing a container does not remove what the operating system has already cached, so this cannot test `fsync`.

To turn them on for a test that crashes the database, add `.WithCommand("-c", "fsync=on", "-c", "full_page_writes=on", "-c", "synchronous_commit=on")` before `Build()`. The arguments come after the ones from Testcontainers, and PostgreSQL uses the last value; `show synchronous_commit` confirms it.

### A test that breaks a container gets its own

A test that freezes the broker would freeze it for everyone, so each fault test starts its **own** Kafka container and its own copy of the application:

```csharp
[Collection(nameof(InfrastructureCollection))]
public class FaultInjectionTests(Infrastructure infra) : IAsyncLifetime
{
    private KafkaContainer _kafka = null!;
    private KafkaOptions _options = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _kafka = new KafkaBuilder("confluentinc/cp-kafka:7.7.1").Build();
        await _kafka.StartAsync();

        _options = infra.NewKafkaOptions();
        _options.BootstrapServers = _kafka.GetBootstrapAddress();

        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("ConnectionStrings:Postgres", infra.PostgresConnectionString);
            web.UseSetting("Kafka:BootstrapServers", _options.BootstrapServers);
            web.UseSetting("Kafka:Topic", _options.Topic);
            web.UseSetting("Kafka:ConsumerGroup", _options.ConsumerGroup);
        });
        _http = _app.CreateClient(); // starts the app: schema, topic, relay and consumer
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        await _kafka.DisposeAsync();
    }
}
```

`WebApplicationFactory` runs the real `Program`: the HTTP endpoints, the outbox relay and the Kafka consumer as hosted services. The test talks to it over HTTP like any client would. Nothing is mocked. At first, each fault test took about eight seconds on my laptop, most of it starting the broker, and the whole suite of fifteen tests ran in about a minute; the repository has grown since.

## Fault 1: the broker freezes

The outbox article claimed that the request path never talks to Kafka, so orders keep being accepted while the broker is down, and are delivered when it returns. Here is that claim as a test:

```csharp
[Fact]
public async Task Orders_are_accepted_while_the_broker_is_frozen_and_delivered_after_it_recovers()
{
    var before = Guid.NewGuid();
    await PlaceAsync(before);
    await EventuallyAsync(before, s => s.Status == "Placed"); // the whole pipeline is warm

    await _kafka.PauseAsync(); // the broker process freezes: connections hang, nothing is refused

    var during = Guid.NewGuid();
    var clock = Stopwatch.StartNew();
    var response = await PlaceAsync(during);
    clock.Stop();

    Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"The request waited {clock.Elapsed} for something");

    await Task.Delay(TimeSpan.FromSeconds(3));
    Assert.Equal(1, await infra.CountAsync(
        "select count(*) from outbox where stream_id = $1 and published_at is null", during));

    await _kafka.UnpauseAsync();

    await EventuallyAsync(during, s => s.Status == "Placed", TimeSpan.FromSeconds(60));
}
```

The test pins down three things:

- **The request is accepted quickly**, so it does not wait on Kafka.
- **The message is still in the outbox three seconds later**, so it was neither lost nor marked as published to a frozen broker.
- **After the broker recovers, the order reaches the read model**, so the relay recovered without help.

The `before` order at the top matters too. Without it, a broken pipeline would pass the first half of the test, because "nothing arrived" is also what a misconfigured consumer looks like.

### Pausing and stopping are different failures

A **stopped** broker refuses connections. Clients notice immediately, log an error and retry, and most code handles that reasonably. An awaited produce call is the exception: it waits as long as with a frozen broker, 300 seconds by default in my test.

A **paused** container is frozen by the kernel: its sockets stay open, but nothing answers. To the client this looks like a broker under extreme load, or a network that silently drops packets, and it is the nastier case in production. Requests do not fail; they **hang** until a timeout fires, and the default timeouts are long: `librdkafka` waits up to five minutes (`message.timeout.ms`) before it gives up on a produced message. Code that awaits a produce call inside an HTTP request will hang with it.

Pausing also keeps the container's mapped ports, so the broker comes back at the same address. A stop and start does not guarantee that: in my checks the container got a new host port every time. To test a restart, bind a fixed host port. For PostgreSQL that is `new PostgreSqlBuilder("postgres:17-alpine").WithPortBinding(port, 5432).Build()`, with a `port` that is free on the machine.

## Fault 2: the same message, published twice

The outbox relay publishes a batch, then marks the rows as published. If the process dies in between, the rows are published again after the restart. The idempotent consumers article claimed that the read model applies each message once anyway. Killing a process at exactly the right instruction is hard to do reliably in a test. Reproducing its **effect** is easy: put the database back in the state the crash would leave behind.

```csharp
[Fact]
public async Task Messages_published_twice_are_applied_once()
{
    var id = Guid.NewGuid();
    await PlaceAsync(id);
    await _http.PostAsJsonAsync($"/orders/{id}/payment", new { paymentId = "pay-1" });
    await EventuallyAsync(id, s => s.Status == "Paid");

    // Applying an event twice would leave the same row behind, so the row itself cannot show it. Without the row,
    // a second OrderPlaced that is applied creates it again.
    await infra.ExecuteAsync("delete from order_summaries where order_id = $1", id);

    // Reproduce a relay that crashed after Kafka acknowledged the messages but before it marked them:
    // the rows look unpublished again, so the running relay publishes them a second time.
    await infra.ExecuteAsync("update outbox set published_at = null where stream_id = $1", id);
    await EventuallyAsync(() => infra.CountAsync(
        "select count(*) from outbox where stream_id = $1 and published_at is null", id), 0);
    await WaitForConsumerToCatchUpAsync();

    Assert.Equal(4, CountMessagesInTopicWithKey(id.ToString())); // Kafka really holds the duplicates
    Assert.Equal(2, await infra.CountAsync(                     // ...and each was applied once
        "select count(*) from processed_messages where message_id in (select id from outbox where stream_id = $1)", id));
    Assert.Null(await GetAsync(id));                             // the second delivery changed nothing
}
```

This test has two traps. The first: **it is easy to write a test for "nothing happened" that passes because nothing has happened yet.** If the assertions ran right after the relay republished, the consumer might not have read the duplicates. The test would pass whether or not deduplication works.

Two lines close it. `CountMessagesInTopicWithKey` reads the topic from the beginning and proves that the duplicates really are in Kafka: four messages for this order, two of them repeats. `WaitForConsumerToCatchUpAsync` proves that the consumer has read them:

```csharp
private async Task WaitForConsumerToCatchUpAsync()
{
    // Only asks questions: it never subscribes, so it does not join the group.
    using var probe = new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
    {
        BootstrapServers = _options.BootstrapServers,
        GroupId = _options.ConsumerGroup,
    }).Build();
    var partitions = Enumerable.Range(0, _options.Partitions).Select(p => new TopicPartition(_options.Topic, p)).ToList();

    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (DateTime.UtcNow < deadline)
    {
        var committed = probe.Committed(partitions, TimeSpan.FromSeconds(5));
        var caughtUp = committed.All(c =>
        {
            var end = probe.QueryWatermarkOffsets(c.TopicPartition, TimeSpan.FromSeconds(5)).High.Value;
            var position = c.Offset == Offset.Unset ? 0 : c.Offset.Value;
            return position >= end;
        });
        if (caughtUp) return;
        await Task.Delay(200);
    }
    throw new TimeoutException("The consumer did not catch up with the topic in time");
}
```

It compares the consumer group's committed offsets with the end of each partition (the high watermark). Because the consumer commits only after its database transaction commits, "committed offset reached the end" means "every message was handled". Only then are the negative assertions meaningful: two processed-message rows, not four, and no order row.

Two set-ups break this helper (from the source, not tested). With the default automatic commit, an offset can be committed before its message is handled, so the helper can return too early. With a transactional producer, the commit marker takes an offset too, so the helper can wait until it times out.

The usual alternative, `Task.Delay(5000)` followed by the assertions, is slow when the system is fast and wrong when it is slow.

Until 25 December 2026 this helper called `ListConsumerGroupOffsetsAsync` on an admin client. In Confluent.Kafka 2.0.2 to 2.16.0 that call can end the whole process, without an exception, while Kafka has no coordinator ready for the group, for example just after it starts. This helper never crashed in these tests, but the sample service did, [with exit code 139](https://hunggithubuser.github.io/reliable-backend/blog/confluent-kafka-exit-code-139-listconsumergroupoffsets-dotnet.html). The [fix in librdkafka](https://github.com/confluentinc/librdkafka/pull/5611) was merged after 2.16.0.

The second trap: **a result that looks the same whether the event was applied once or twice proves nothing.** My first version ended with "the status is still `Paid`". Applying both events again also ends in `Paid`, so that test stayed green when I made the consumer ignore the result of its duplicate check. The test now deletes the order row before it publishes the duplicates: a second `OrderPlaced` that is applied would bring the row back. With the same broken consumer it fails in three runs of three. (Corrected on 23 December 2026.)

## Fault 3: a message that cannot be processed

The retries article claimed that a poison message is retried a few times, parked in a dead-letter table, and does not block the messages behind it. The test produces a broken message straight to the topic, bypassing the outbox, the way a buggy producer in another service would. It then places an order with the **same key**, so it lands on the same partition, right behind the poison message:

```csharp
[Fact]
public async Task A_message_that_cannot_be_parsed_is_parked_and_the_partition_keeps_moving()
{
    var orderId = Guid.NewGuid();
    var poisonId = Guid.NewGuid();

    // Produced straight to the topic, as a buggy producer in another service would.
    await ProduceRawAsync(orderId.ToString(), "{ this is not json", new()
    {
        [MessageHeaders.MessageId] = poisonId.ToString(),
        [MessageHeaders.Type] = "OrderPaid",
    });

    await PlaceAsync(orderId); // same key, same partition: queued right behind the poison message

    await EventuallyAsync(orderId, s => s.Status == "Placed", TimeSpan.FromSeconds(60));
    Assert.Equal(1, await infra.CountAsync("select count(*) from dead_letters where message_id = $1", poisonId));
}
```

If the consumer retried forever, the order would never appear and the test would time out. If it skipped the message silently, the dead-letter assertion would fail. This one passed on the first run.

The repository has gone further since: it also parks later messages of the *same* order, to keep them in sequence. Its version of this test therefore uses a different order behind the poison message.

### The bug: a message without headers

The variant from the opening is the same test, with a message that has **no headers at all**. That is not an exotic case. A producer written by another team, a manual test message from a CLI tool, or a connector that does not copy headers can all produce one.

The fix is to treat "cannot identify this message" as one more kind of poison message, and to park it too:

```csharp
// A message we cannot even identify is a poison message too, so park it.
// Throwing here would stop the whole service (BackgroundServiceExceptionBehavior.StopHost).
if (!TryReadHeaders(message.Headers, out var messageId, out var type, out var problem))
{
    log.LogError("Dead-lettering message at {Position}: {Problem}", result.TopicPartitionOffset, problem);
    await DeadLetterAsync(IdFromPosition(result.TopicPartitionOffset), type ?? "unknown", message.Value ?? "", problem, ct);
    return;
}
```

A message without an id still needs an id in the dead-letter table, and it must be **the same id if the message is delivered again**, or a redelivery after a crash would park it twice. The message's position is unique and stable until the topic is deleted and created again, so the id is derived from it:

```csharp
private static Guid IdFromPosition(TopicPartitionOffset position) =>
    new(MD5.HashData(Encoding.UTF8.GetBytes($"{position.Topic}/{position.Partition.Value}/{position.Offset.Value}")));
```

The test now passes, and it will keep the bug from coming back.

**Parking a message can fail too.** The call above is outside the retry `try`, so an exception there still stops the host. Handle two cases, as [the repository](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs) does:

- **A NUL character.** A PostgreSQL `text` column refuses it, and values from Confluent's Schema Registry serializers start with one by default. Replace `'\0'` in every text you insert, or [store the raw bytes](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html).
- **The database is down.** Catch the exception in the consume loop, `Seek` back to the message, wait a few seconds and try again. Do not count an outage as one of the five attempts either, or a short one parks healthy messages.

## Writing assertions for an asynchronous system

These habits separate failure tests that teams trust from ones they learn to re-run until green.

**Poll for the outcome, with a deadline.** The read model is eventually consistent, so tests wait for the state they expect instead of sleeping for a fixed time. This is the version that waits for an order; the one above that waits for a count is a second overload, in [the test file](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/FaultInjectionTests.cs):

```csharp
private async Task<OrderSummary> EventuallyAsync(Guid id, Func<OrderSummary, bool> condition, TimeSpan? timeout = null)
{
    var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
    while (DateTime.UtcNow < deadline)
    {
        if (await GetAsync(id) is { } summary && condition(summary)) return summary;
        await Task.Delay(200);
    }
    throw new TimeoutException($"Order {id} did not reach the expected state in time");
}
```

A generous deadline costs nothing when the test passes, because the loop returns as soon as the condition holds. It only adds time to a failing test.

- **Before asserting that something did not happen, prove that it could have.** That is what the warm-up order in the broker test does, and the check that the consumer has read past the duplicates.
- **Assert on durable state, not on logs.** Rows in `outbox`, `processed_messages` and `dead_letters` are the system's own record of what it did. Log assertions are brittle and say nothing about whether the effect was committed.
- **Use unique ids everywhere.** Every test uses fresh order ids, topics and consumer groups, so tests never depend on running order or on a clean database.

## What else is worth breaking

The four tests above cover the claims of this series. A real service usually has a few more failure points worth a test:

| Failure | How to inject it | What to assert |
|---|---|---|
| Broker unreachable (connections refused) | `StopAsync` on the container | Requests still succeed; relay backs off; delivery after restart (use a fixed port) |
| Broker hangs | `PauseAsync` / `UnpauseAsync` | Requests do not hang; nothing lost |
| Database unavailable | `PauseAsync` on the PostgreSQL container | Requests fail within the timeout you set (Npgsql's defaults take about a minute); consumer does not commit offsets for unprocessed messages |
| Slow or lossy network | A [Toxiproxy](https://github.com/Shopify/toxiproxy) container between the service and a dependency, adding latency or cutting connections. There is a [Testcontainers module](https://dotnet.testcontainers.org/modules/toxiproxy/) for it. With Kafka, pointing `BootstrapServers` at the proxy is not enough: the broker [advertises its own address](https://github.com/testcontainers/testcontainers-dotnet/blob/4.17.0/src/Testcontainers.Kafka/ConfluentConfiguration.cs#L60-L82), and the client then connects to that one, past the proxy (from the source, not tested) | Timeouts fire where you expect; no duplicate side effects |
| Crash between steps | Put the database in the state the crash would leave (as in fault 2) | At-least-once delivery, exactly-once effect |
| Consumer rebalance | Start a second consumer instance in the same group mid-stream | No message skipped; per-key order kept |
| Concurrent commands | `Task.WhenAll` of two conflicting HTTP calls | Exactly one wins; the other gets a conflict |

Start with the failures that have already hurt you, or that would hurt most: usually the broker hanging and the poison message. A test per failure is enough. These tests are slower than unit tests, and their value is in covering each failure mode once, not in combinations.

## Running them in CI

Testcontainers needs a Docker daemon and nothing else: no shared test environment and no services to keep running. The hosted Ubuntu runners on GitHub Actions and Azure Pipelines have Docker installed, so `dotnet test` works unchanged. Three tips from running these suites:

- **Count on the image download.** A GitHub-hosted runner is normally [a new virtual machine](https://docs.github.com/en/actions/concepts/runners/github-hosted-runners), so expect it to download the Kafka image again, unless you set up caching for Docker images yourself. Pinning the version does not change that.
- **Give eventual assertions generous deadlines.** Shared CI runners are slower and noisier than a laptop. A 60-second deadline on a test that normally finishes in two seconds costs nothing on a pass.
- **Docker without the SDK works too.** If a machine has Docker but no .NET SDK, run the tests inside the official SDK image and pass the Docker socket through: `docker run --network host -v /var/run/docker.sock:/var/run/docker.sock -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test`. Testcontainers inside the container starts its siblings on the host's daemon. A variant of this command ran the tests for this article.

## When you do not need this

- **No asynchronous messaging:** the fault tests in this article have nothing to break; the concurrency test in the second layer still applies.
- **A prototype:** a single end-to-end happy-path test is a better use of the time.
- **A failure that would only cost the user a retry:** it may not deserve a test that takes ten seconds to run.

Failure tests earn their cost where a failure would lose money, data or trust: payments, orders, anything a customer would notice twice.

## Checklist

- [ ]  Integration tests run against real broker and database containers, with pinned image versions.
- [ ]  Tests share containers but isolate by name: fresh topic, consumer group and ids per test.
- [ ]  Each failure the design claims to handle has one test that injects it: broker down, broker hanging, duplicate delivery, poison message, concurrent writers.
- [ ]  Fault tests that break shared infrastructure get their own containers.
- [ ]  Asynchronous outcomes are polled with a deadline, never awaited with a fixed sleep.
- [ ]  "Did not happen" assertions wait for the consumer to catch up (committed offset at the high watermark) first.
- [ ]  Assertions use durable state (outbox, processed messages, dead letters), not log lines.
- [ ]  Message headers and payloads are read inside the consumer's error handling; nothing a producer sends can stop the host.
- [ ]  The suite runs in CI on every change, not only on a developer's laptop.

The tests, including the fault-injection tests and the fixed consumer, are in **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
