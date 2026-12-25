# Retries, backoff and dead letters in .NET: failing without losing messages

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html
- Summary: Retry only what a later attempt can fix, wait longer each time, and retry at one layer. Three layers with 3 retries each turn one request into 64 calls.

Duong Quang Hung · 15 December 2026 (updated 16 December 2026: per-entity parking and replay with code; timeouts, retry budgets and circuit breaker defaults) · Code: [reliable-orders](https://github.com/HungGithubUser/reliable-orders)

Picture a database that has a bad two minutes. Every service that talks to it starts seeing timeouts, and every one of them retries, immediately, three times. Each retry is one more query against a database that is already struggling, so the bad two minutes become a bad twenty. Nobody wrote a bug. Everybody wrote a retry.

So when a message fails in your .NET consumer, should you retry it, how long do you wait, and when do you give up? The short answer:

- **[Retry only what a later attempt can fix](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#classify):** a timeout, a deadlock, a broker electing a leader. Not a payload that cannot be deserialized, and not a bug.
- **[Wait longer after each failure](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#wait)**, up to a cap, and with a random part when you run more than one instance.
- **[Retry at one layer, with a limit](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).** Three layers with 3 retries each turn one request into 64 calls.
- **[Then park the message](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters)** in a dead-letter store that somebody watches and can replay.

**Which one do you need?** For a Kafka consumer:

| What is going on | What to do with the message |
|---|---|
| A database or an API is down, and order matters | [Wait and retry in place](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up), with an alert on consumer lag. For waits near 5 minutes, [pause and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html). |
| A database or an API is down, and each message stands alone | Move it to [a retry topic](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#blocking-retries-keep-the-order-retry-topics-keep). The other messages do not wait. |
| One message always fails, and the others do not depend on it | [Dead-letter it](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters) after a few attempts and go on. |
| One message always fails, and later messages of the same order depend on it | Dead-letter it, and [park the later messages of that order](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters) behind it. |

The examples use Kafka and PostgreSQL, from the example service [reliable-orders](https://github.com/HungGithubUser/reliable-orders); the HTTP defaults are those of `Microsoft.Extensions.Http.Resilience` 10.x. This is the third article in a series. The [outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html) made publishing safe, and [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) made duplicates harmless.

## Question 1: can a later attempt succeed?

A failure is worth retrying only if a later attempt could succeed without anything else changing. That splits errors into two families:

| Transient: retry | Permanent: do not retry |
|---|---|
| Timeouts, connection resets | Payload cannot be deserialized |
| HTTP 503, 429 (respect `Retry-After`), 502/504 | HTTP 400, 401, 403, 404, 422 |
| Database deadlock, serialization failure, failover | Constraint violation from bad data |
| Kafka leader election, broker not available | A referenced entity that will never exist |
| Optimistic concurrency conflict (reload, then retry) | A bug in your handler |

Retrying a permanent failure is not harmless. It delays every message behind it and fills your logs with noise that hides the real problem. A message that fails to deserialize will fail on attempt five exactly as it did on attempt one.

In code, the classification belongs in one place, not scattered through `catch` blocks:

```csharp
static bool IsTransient(Exception? ex) => ex switch
{
    TimeoutException => true,
    NpgsqlException { IsTransient: true } => true,
    PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => true,   // statement_timeout on the server: Npgsql does not call it transient
    HttpRequestException { StatusCode: null } => true,             // connection-level failure
    HttpRequestException { StatusCode: { } status } => (int)status is 408 or 429 or 502 or 503 or 504,
    KafkaException k => k.Error.Code is ErrorCode.Local_Transport or ErrorCode.Local_TimedOut
        or ErrorCode.Local_MsgTimedOut   // ProduceAsync gave up on the broker; the message may still arrive
        or ErrorCode.Local_AllBrokersDown or ErrorCode.LeaderNotAvailable
        or ErrorCode.NotLeaderForPartition or ErrorCode.RequestTimedOut,
    _ => ex?.InnerException is { } inner && IsTransient(inner),   // wrapped errors; anything unknown is permanent
};
```

- **Wrapped errors:** the last line looks at the inner exception. An `HttpClient` timeout arrives as a `TaskCanceledException` with a `TimeoutException` inside, and EF Core wraps database errors in `DbUpdateException`.
- **A concurrency conflict** returns `false` here. Handle it where the state is loaded: reload and decide again, do not repeat the same write.
- **Npgsql** marks deadlocks, serialization failures and connection drops with `IsTransient`, so you do not have to maintain a list of SQLSTATE codes.
- **Kafka:** "not fatal" is not the same as "transient". A message that is too large, or a topic you are not authorized for, will fail forever, so list the codes that really are temporary.
- **HTTP:** a plain `500` is excluded. It is as often a bug as a blip, so retry it only for services you know.
- **Polly is missing here.** If your handler calls HTTP through a Polly pipeline or the standard handler below, add `TimeoutRejectedException` and `BrokenCircuitException`: [Polly's timeout is not a `TimeoutException`](https://learn.microsoft.com/dotnet/core/resilience/http-resilience#add-custom-resilience-handlers), so this code would call both permanent.
- **The default is `false` on purpose.** An exception you have not thought about is more likely to be a bug than a blip, and bugs should surface quickly, not after a minute of retries.

The consumer in reliable-orders uses a small version of this: a database or network outage is retried for as long as it lasts and never dead-lettered, and every other exception, also a permanent one, gets five attempts. That is less strict than the table: a permanent error holds up the partition for about three seconds before it is parked. One case needs more care, a message that is always too slow: see [below](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).

## Question 2: how long to wait

### Immediate retries add load to a struggling dependency

A retry without a delay is useful only for the narrowest failures, like a connection taken from a pool that the server already closed. For anything caused by load or an outage, an immediate retry arrives while the cause is still there, and adds to it.

### Double the delay, up to a cap

The standard answer is exponential backoff: double the delay after each failed attempt, up to a cap. The outbox relay in reliable-orders does this while the broker is down (simplified here):

```csharp
var delay = TimeSpan.FromMilliseconds(200);
while (!ct.IsCancellationRequested)
{
    try
    {
        var published = await PublishBatchAsync(BatchSize, ct);
        delay = TimeSpan.FromMilliseconds(200);
        if (published > 0) continue; // drain quickly while there is a backlog
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        log.LogWarning(ex, "Outbox relay failed, retrying in {Delay}", delay);
        await Task.Delay(delay, ct);
        delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 10_000));
        continue;
    }

    await Task.Delay(delay, ct);
}
```

Two details make this work in practice:

- The delay **resets after a success**, so one bad minute does not leave the relay slow for the rest of the day.
- It is **capped** at ten seconds. Without a cap, a delay that starts at 200 ms passes 13 minutes after a dozen doublings and 3 hours after sixteen, so after a long outage the relay would still be asleep when the broker is back.

### Add jitter, because your instances fail at the same moment

If fifty instances fail together, because the same database failed over, they all wait 200 ms, all retry, all wait 400 ms, and keep arriving as one wave. Backoff spreads the waves out in time but does not flatten them. Jitter randomizes each delay so the retries spread across the window:

```csharp
// "Full jitter": a random delay between zero and the exponential ceiling.
static TimeSpan Backoff(int attempt, TimeSpan baseDelay, TimeSpan cap)
{
    var ceiling = Math.Min(cap.TotalMilliseconds, baseDelay.TotalMilliseconds * Math.Pow(2, attempt));
    return TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * ceiling);
}
```

It feels wrong to sometimes retry *sooner* than plain backoff would, but across a fleet the spikes become a steady trickle, and total completion time usually improves. Marc Brooker's [Exponential Backoff And Jitter](https://aws.amazon.com/blogs/architecture/exponential-backoff-and-jitter/) on the AWS Architecture Blog shows this with simulations. The relay and the consumer in reliable-orders use plain exponential backoff because the example runs a single instance. In a fleet, add jitter.

### For HTTP calls, use the built-in handler, and mind `POST`

For outgoing HTTP calls, `Microsoft.Extensions.Http.Resilience` gives you retries with exponential backoff and jitter, a circuit breaker and timeouts in one line:

```csharp
using Microsoft.Extensions.Http.Resilience;   // for DisableForUnsafeHttpMethods

builder.Services.AddHttpClient<PaymentsClient>()
    .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
```

Note the option. By default the standard handler also retries `POST`, `PUT` and `DELETE`, so a payment or refund whose response was lost can be executed twice. Either disable retries for unsafe methods, as above, or keep them and send an idempotency key the provider honours. The option is marked experimental, so the build fails with `EXTEXP0001` until you add `<NoWarn>$(NoWarn);EXTEXP0001</NoWarn>` to the project file.

If the consumer around this call already retries the whole message, the HTTP client should not retry as well, or a refund can be attempted dozens of times. The defaults are in the [.NET HTTP resilience docs](https://learn.microsoft.com/dotnet/core/resilience/http-resilience).

For anything else, Polly v8 expresses the same policy as a pipeline:

```csharp
var pipeline = new ResiliencePipelineBuilder()
    .AddRetry(new RetryStrategyOptions
    {
        ShouldHandle = new PredicateBuilder().Handle<Exception>(IsTransient),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true,
        MaxRetryAttempts = 4,
        Delay = TimeSpan.FromMilliseconds(200),
    })
    .Build();

await pipeline.ExecuteAsync(async token => await HandleAsync(message, token), ct);
```

Hand-written loops are fine for a background service with one obvious failure mode, like the relay. When you need classification, jitter, timeouts and circuit breaking together, use the library.

## Question 3: when to give up

### Retries multiply, so retry at one layer only

Service A calls B, which calls C. Each layer retries three times. When C goes down, a single user request becomes 4 × 4 × 4 = 64 calls to C. Add a load balancer that also retries, and the number grows again. Each layer's policy looks modest; together they send the most load to the service that is already failing.

The rule that prevents this: **retry at one layer only**, usually the one closest to the user or the one that owns the unit of work. Inner layers fail fast and report. In a message-driven system, that layer is typically the consumer: the handler does not retry its own database calls, the consumer retries the whole message.

**Using a messaging framework? Look up its default first.** NServiceBus, for example, does 5 immediate retries and 3 delayed ones: [up to 24 attempts per message](https://docs.particular.net/nservicebus/recoverability/) on one instance. If the handler also calls an API through [the standard HTTP handler](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#wait), with its default of 3 retries, that is up to 24 × 4 = 96 calls for one message. For MassTransit, see [what I measured with a poison message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html).

### Bound attempts, and bound time

A Kafka partition is processed in order, so a consumer stuck retrying one message processes none of the thousands queued behind it. So limit the total time as well as the number of attempts.

For a failure that is not an outage, the reliable-orders consumer allows five attempts with exponential backoff, a little over three seconds in total, and then stops. A database or network outage is different: it is not the message's fault, so the consumer waits until it ends, at most 30 s at a time, and never dead-letters the message for it. The alert for that case is consumer lag. The loop, shortened:

```csharp
int attempts = 0, outageRetries = 0;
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
        // An outage is not the message's fault: wait for it to end, never dead-letter.
        outageRetries++;
        var delay = TimeSpan.FromMilliseconds(Math.Min(200 * Math.Pow(2, Math.Min(outageRetries, 8)), 30_000));
        log.LogWarning(ex, "Dependency unavailable, retrying in {Delay}", delay);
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
        await InsertDeadLetter(messageId, type, message.Value, ex.Message, ct);
        return;
    }
}
```

Afterwards the consumer commits the offset, because the message has been dealt with. It was parked, not processed, but either way the partition can move on. (Which offset gets committed, and why a failure must be followed by a `Seek` rather than the next message: [Kafka consumer offsets in .NET](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html).)

**Be careful what you count as an outage here.** A query that is always too slow for one message also ends in a timeout, and this loop would repeat it forever and block the partition. A wrong host name in an HTTP call also looks like an outage, and no wait fixes it: only the alert on consumer lag shows it. Before you wait without a limit, check that the dependency is really down, for a database with a `select 1`. If it answers, stop waiting without a limit, but do not use the five quick attempts either: an overloaded database also answers `select 1`. Keep the long delays, and dead-letter the message only after a limit of its own, for example ten tries. reliable-orders parks such a message after 15 minutes of timeouts (`Kafka:ParkSlowMessageAfter`). If the database is overloaded for that long, healthy messages are parked too, so replay those afterwards.

**Kafka sets a time limit of its own.** If one message keeps the loop away from `Consume` for longer than `max.poll.interval.ms`, 5 minutes by default, the group gives the partition to another instance, which starts the same message again, and this consumer's next commit or `Consume` throws: catch that, or the loop and the host stop. For longer waits, [pause the assignment and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

The limit for a message that is always too slow can be longer than this interval. The message then comes again after it was parked, and the waiting starts from zero. So before you handle a message, check whether its id is already an open dead letter. The check by key [below](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#dead-letters) does not cover a message without a key.

If the dead-letter table is in PostgreSQL, replace NUL characters in every text you send to it: payload, key, type and error, and also the key in a lookup. Store an empty text for a missing payload. A `text not null` column accepts neither, and a statement that always fails blocks the partition. Replacing characters damages a binary payload, so read that as `byte[]` and keep it in a `bytea` column. Payloads written by Confluent's Schema Registry serializers are such a case: they start with a NUL byte.

## Timeouts, retry budgets and circuit breakers

Backoff decides when to try again. Three more settings decide how much damage the retries can do. I checked the default values below by printing a fresh `HttpStandardResilienceOptions` from `Microsoft.Extensions.Http.Resilience` 10.x.

### Set timeouts from latency percentiles, not round numbers

The standard handler gives each attempt **10 seconds** and the whole call, retries included, **30 seconds**, with up to **3 retries**, an exponential base delay of **2 seconds** and jitter. If your dependency normally answers in 80 ms at p99, that has two effects:

- A stuck connection holds a socket and the caller's patience for 10 seconds before the first retry even starts.
- When every attempt times out, the 30-second total ends the call after about three attempts, so the fourth attempt you configured never happens.

A better starting point:

- **Attempt timeout**: a little above the dependency's p99.9 latency under normal load. .NET 8 and later record outgoing calls in the `http.client.request.duration` histogram, so the number is one dashboard away.
- **Total timeout**: whatever your own caller will wait, minus your own work. There is no point retrying after the user has given up.
- Then check that attempts × attempt timeout plus the delays fits inside the total, or decide on purpose that it does not.

```csharp
builder.Services.AddHttpClient<PaymentsClient>()
    .AddStandardResilienceHandler(o =>
    {
        o.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(800);   // p99.9 is ~500 ms
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(5);     // our own API promises 6 s
        o.Retry.MaxRetryAttempts = 2;
        o.Retry.Delay = TimeSpan.FromMilliseconds(200);
        o.Retry.DisableForUnsafeHttpMethods();
    });
```

One rule the package enforces at startup: the circuit breaker's sampling duration (30 s by default) must be at least twice the attempt timeout. Shortening the attempt timeout is always fine; raise it above 15 s and the app throws an `OptionsValidationException` until you lengthen `CircuitBreaker.SamplingDuration` too.

### A retry budget caps the extra load

Even one layer of retries multiplies load at the worst moment. With 3 retries, a dependency that is down receives four times its normal traffic from you, exactly while it is trying to recover. A retry budget limits retries to a fraction of recent requests: in normal times a few failures are retried as usual; during an outage the extra load stays near 10%, plus a small floor (10 retries a second by default in the code below). Polly has no built-in budget. For `HttpClient`, `Microsoft.Extensions.Http.Resilience` 11 has one, `o.Retry.UseBudgetedRetries()` (experimental, not tested here). On 10.x, or for other calls, it fits in the `ShouldHandle` predicate:

```csharp
/// Allows retries only while they stay under a fraction of recent requests (plus a small floor).
public sealed class RetryBudget(double ratio = 0.1, int minRetriesPerSecond = 10, TimeSpan? window = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromSeconds(10);
    private readonly Queue<long> _requests = new(), _retries = new();
    private readonly Lock _gate = new();

    public void Deposit() { lock (_gate) { Trim(); _requests.Enqueue(Environment.TickCount64); } }

    public bool TryWithdraw()
    {
        lock (_gate)
        {
            Trim();
            var allowed = _requests.Count * ratio + minRetriesPerSecond * _window.TotalSeconds;
            if (_retries.Count + 1 > allowed) return false;
            _retries.Enqueue(Environment.TickCount64);
            return true;
        }
    }

    private void Trim()
    {
        var cutoff = Environment.TickCount64 - (long)_window.TotalMilliseconds;
        while (_requests.TryPeek(out var t) && t < cutoff) _requests.Dequeue();
        while (_retries.TryPeek(out var t) && t < cutoff) _retries.Dequeue();
    }
}

// Deposit once per request; withdraw once per retry. ShouldHandle also runs after the last attempt, so skip it there.
.AddRetry(new RetryStrategyOptions
{
    MaxRetryAttempts = 3,
    ShouldHandle = args => ValueTask.FromResult(args.AttemptNumber < 3 && IsTransient(args.Outcome.Exception) && budget.TryWithdraw()),
})
```

In a quick run against a dependency that always fails, 1,000 requests with 3 retries made **4,000** calls without the budget and **1,100** with a 10% budget (floor set to zero for the test). The floor (`minRetriesPerSecond`) keeps retries working for low-traffic clients, where 10% of almost nothing would be nothing. Marc Brooker describes a similar limit, a local token bucket, in [Timeouts, retries, and backoff with jitter](https://aws.amazon.com/builders-library/timeouts-retries-and-backoff-with-jitter/); gRPC and Finagle have similar budgets built in.

### Below about 3 calls a second, the default circuit breaker never opens

The standard handler's breaker opens when at least **10%** of calls fail within a **30-second** window, but only once that window holds at least **100** calls, and then stays open for **5 seconds**. The minimum is the part people miss: a client that makes fewer than about 3 calls a second, retries included, never reaches 100 calls in 30 seconds, so its breaker never opens, however broken the dependency is.

That is reasonable for a high-traffic client and useless for a nightly job or a low-volume integration. For those, lower `MinimumThroughput` (for example to 10) and accept that a short burst of failures can open it, or rely on the retry budget and timeouts instead.

When the breaker rejects a call, the handler throws `BrokenCircuitException`. Classify it as transient, so the consumer waits and tries again instead of dead-lettering good messages because a dependency had a bad minute.

## Dead letters: a parking lot, not a graveyard

Using RabbitMQ? The setup in .NET, delayed retries with a TTL queue, and two traps I confirmed on a real broker are in [RabbitMQ dead-letter queues in .NET](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).

A dead-letter store is where messages go when retrying has stopped making sense: a holding area for work that a human or a fix will bring back.

### What to store

The reliable-orders table is deliberately small:

```sql
create table dead_letters (
    message_id uuid primary key,
    type       text not null,
    payload    text not null,
    error      text not null,
    failed_at  timestamptz not null default now()
);
```

The `message_id` primary key with `on conflict do nothing` means that a message redelivered after a crash, and failing again, does not create a second row.

In a production system, store enough to answer "what was this, where did it come from, and why did it fail" without opening another tool:

- the original topic, partition and offset, so you can find it in the broker and see what came before and after it (reliable-orders now stores these too, in three extra columns);
- the message key (in reliable-orders, the order id), so you can see whether other messages for the same entity are also failing;
- all headers, including correlation and causation ids for tracing;
- the exception type and stack trace, not just the message;
- the number of attempts and the consumer name and version that gave up.

### Table or topic?

You can dead-letter to a database table, as reliable-orders does, or to a Kafka topic, like `orders.dlq`. A table is easier to query, filter and update, and replaying a row is an ordinary `select`. A topic keeps everything inside the broker and fits naturally with stream tooling. For most .NET teams running a few services, a table next to the consumer's own data is the most practical choice, because the people who will triage it already know SQL.

The Kafka client does not dead-letter anything for you. Kafka Connect has a built-in dead-letter-queue setting for connectors, but a plain `Confluent.Kafka` consumer gets exactly what you write.

### When order matters, park the entity, not just the message

Dead-lettering one message and moving on means later messages for the same entity can be processed while an earlier one is parked. Sometimes that is fine: if every event carries the full state, a later event has already brought the read model up to date, and a version check skips the parked one when it is replayed. But if only the parked event carries some of the data, that same check [loses it](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version). Sometimes it is not: if `OrderPaid` is parked, `OrderShipped` should probably not proceed.

In that case, check before handling a message whether its key already has an open dead letter; if so, send this one straight to the dead-letter store too, behind it. The partition stays alive, and that one order waits as a unit until someone fixes it. In reliable-orders that takes four columns and one check. The insert in the retry loop above must now also store the message key in `entity_key`, or the check never finds anything:

```sql
alter table dead_letters add column entity_key  text;        -- the Kafka key (order id)
alter table dead_letters add column parked_seq  bigint generated always as identity;
alter table dead_letters add column resolved_at timestamptz; -- set when replayed or skipped
alter table dead_letters add column resolution  text;        -- 'replayed' | 'skipped'
create index dead_letters_open_by_key_hash on dead_letters using hash (entity_key) where resolved_at is null;
```

It is a hash index because a B-tree index refuses a key over about 2,700 bytes. A message with such a key could then not be parked.

```csharp
// In the consumer, after reading the headers and before calling the handler:
if (message.Key is { } key && await HasOpenDeadLettersAsync(key, ct))
{
    // Inserts only while an earlier message is still open, and locks that row, so a replay cannot finish in between.
    if (await ParkBehindOpenAsync(messageId, key, type, message.Value, ct)) return; // the partition moves on, this order waits
    if (await HasOpenDeadLettersAsync(key, ct)) return;                             // an earlier delivery parked it already
    // Otherwise a replay has just resolved the last open message: handle this one.
}
```

The SQL of `ParkBehindOpenAsync` is in [OrderEventsConsumer.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs).

A test proves it on a real broker: a malformed `OrderPaid` arrives first, then the same order's `OrderPlaced` and another order's `OrderPlaced`. The other order is applied. The first order's `OrderPlaced` is not, because its earlier message is parked.

### Build the replay path too

A dead-letter store without a replay path is a log file with extra steps. The replay can be modest. reliable-orders has three admin endpoints ([DeadLetterReplayer.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/DeadLetterReplayer.cs)):

```bash
GET  /admin/dead-letters/{orderId}                    # what is parked for this order, in arrival order
POST /admin/dead-letters/messages/{messageId}/skip    # a message that should never be applied
POST /admin/dead-letters/{orderId}/replay             # after the fix: apply the rest in order
```

Replay calls the handler directly for each parked message in `parked_seq` order and marks it resolved. Skip also records the message id as processed. Otherwise a redelivery after the bug is fixed would apply the skipped message.

- **It keeps the order.** It stops at the first message that still fails and returns 409, so nothing behind it is applied. There is one exception: if an event was parked because it arrived before its `OrderPlaced`, and `OrderPlaced` is parked behind it, the replay applies `OrderPlaced` first. Otherwise every replay would stop at that event.
- **It re-reads the list after every message**, because the consumer may park more for the same order while the replay runs. The consumer locks the open row when it parks, so no message can end up behind an order that the replay just reported as done.
- **It is safe to run twice.** Marking a row resolved happens after the handler commits. If the process dies in between, the handler's `processed_messages` check turns the second attempt into a no-op.

In the test, replaying before the fix returns 409 and changes nothing. After skipping the malformed message, replay applies the parked `OrderPlaced`, and the order's next event flows straight through because nothing is open for it any more. Put these endpoints behind your admin authorization; the sample leaves them open.

### Somebody has to look

The most common dead-letter failure is not technical. Messages pile up in a table nobody watches, until a customer asks why an order from three weeks ago never arrived. At minimum:

- an alert, not a dashboard someone might open, when the count of open dead letters (here, rows where `resolved_at` is null) goes from zero to non-zero;
- an owner, by name or by rota, for each consumer's dead letters;
- a target for how quickly they are triaged, even if it is just "by the next working day".

## Blocking retries keep the order, retry topics keep the partition moving

Everything above uses **blocking retries**: the consumer retries in place, and every partition that this consumer owns waits. That keeps ordering simple and costs a few seconds of delay per failing message, which is fine when failures are rare and brief.

When a dependency can be down for minutes, blocking retries either stall the partition for minutes or give up too early. The usual answer is **non-blocking retries with retry topics**:

1. On failure, publish the message to `orders.retry.1m`, wait until the broker has confirmed it, and only then commit the original offset.
2. A separate consumer processes the retry topic after a delay.
3. If it fails again, move it to `orders.retry.10m`, and finally to the dead-letter topic.

Uber's engineering blog described this design in [Building Reliable Reprocessing and Dead Letter Queues with Kafka](https://www.uber.com/us/en/blog/reliable-reprocessing/), and frameworks such as Spring Kafka ship it as a feature.

[![Flow: messages that fail move from the main topic to a 1-minute retry topic, a 10-minute retry topic, then the dead-letter topic, and are replayed after the fix](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-topics.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-topics.svg)

Each failure moves the message one step to the right. The main partition never waits.

The core of it in C#, shortened from [a test with a real broker](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaConsumerRetry.Tests/Pipeline.cs). Both consumers run with `EnableAutoOffsetStore = false` and `AutoOffsetReset = AutoOffsetReset.Earliest`. With the default, `Latest`, a new retry consumer [skips the messages that are already in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html):

```csharp
// Main consumer
var r = consumer.Consume(ct);
if (!TryHandle(r))
    await PublishToRetryAsync(r, failedAttempts: 1);
consumer.StoreOffset(r);   // only after the broker has confirmed the retry message

// Retry consumer: every message in this topic waits equally long, so the oldest is due first
var r = retryConsumer.Consume(ct);
var wait = r.Message.Timestamp.UtcDateTime + retryDelay - DateTime.UtcNow;
if (wait > TimeSpan.Zero) Thread.Sleep(wait);
if (!TryHandle(r))
    await PublishToRetryAsync(r, FailedAttempts(r) + 1);
retryConsumer.StoreOffset(r);

async Task PublishToRetryAsync(ConsumeResult<string, string> r, int failedAttempts)
{
    var headers = new Headers { { "failed-attempts", Encoding.UTF8.GetBytes(failedAttempts.ToString()) } };
    await producer.ProduceAsync(retryTopic,
        new Message<string, string> { Key = r.Message.Key, Value = r.Message.Value, Headers = headers });
}
```

Five things to add before you use it:

- **A limit.** When `failed-attempts` reaches it, publish to the dead-letter topic instead. The test has no limit.
- **Idempotent handlers.** A crash between the publish and the offset commit publishes the retry message twice.
- **The original headers.** Copy them too, or the message id and the trace id are gone.
- **A failed publish.** If `ProduceAsync` throws, do not go on to the next message: `Seek` back to this one. Otherwise the next stored offset skips it.
- **Long delays.** `Thread.Sleep` must stay well below `max.poll.interval.ms`, 5 minutes by default. For a 10-minute topic, [pause all partitions of the consumer and keep polling](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html). If you pause only one, the polling can return messages of the others, and they are lost if your loop drops them.

It solves the stall, and it gives up per-key ordering entirely, because a retried message is processed after newer ones for the same key. Use it for work where each message stands alone (sending notifications, calling a webhook), and keep blocking retries plus per-entity parking for state changes where order matters.

I later measured this trade-off with one failing message: [what a blocking retry, a paused partition and a retry topic cost the messages behind it, and their order](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-retry-blocking-vs-retry-topic-dotnet.html).

## Test it by breaking things on purpose

Retry and dead-letter code only runs when something breaks, which is why it is so often broken. Three tests cover most of it:

- **A dependency that fails, then recovers.** The reliable-orders test suite runs the outbox relay against a publisher that fails, asserts the rows stay unpublished, then swaps in a healthy publisher and asserts they are published and marked. The same shape works for a consumer handler.
- **A message that can never succeed.** Feed the consumer a payload it cannot deserialize and assert that it lands in the dead-letter table, that the offset moves on, and that the next healthy message is processed.
- **Replay.** Fix the cause, replay the dead letter, and assert that the effect is applied exactly once, even if you replay twice.

Running these against real PostgreSQL and Kafka in containers catches the bugs that matter here: transactions that do not roll back, offsets committed too early, a dead-letter insert that fails for the very reason the message failed. A later article in this series covers that test setup in detail.

## Checklist

- [ ]  Errors are classified once, as transient or permanent; unknown exceptions are treated as permanent, and a shutdown is neither.
- [ ]  Retries use exponential backoff with a cap, reset after success, and add jitter when more than one instance runs.
- [ ]  HTTP calls use `AddStandardResilienceHandler` or a Polly pipeline, not a hand-written loop, with retries disabled for unsafe methods unless an idempotency key is sent.
- [ ]  Only one layer retries a given unit of work; inner layers fail fast.
- [ ]  Every retry loop has a bound on attempts and on total time. The one exception is waiting for an outage to end, and that has an alert and a check that the dependency is really down.
- [ ]  Messages that exhaust their retries go to a dead-letter store with topic, partition, offset, key, headers and the full error.
- [ ]  When per-entity ordering matters, later messages for a parked entity are parked behind it.
- [ ]  Attempt and total timeouts come from measured latency and the caller's deadline, not the defaults.
- [ ]  Retries are capped by a budget, and the circuit breaker's minimum throughput fits the client's real traffic.
- [ ]  There is a tested replay path. Idempotent consumers make a second replay harmless; parking the entity's later messages keeps a late replay in order.
- [ ]  A non-empty dead-letter store pages someone who owns it.

The code for the relay, the consumer and the dead-letter handling is at **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Which database errors are worth retrying, and why the unit of retry is the whole transaction: [Npgsql transient errors in .NET](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html).

Measured: [what the RabbitMQ quorum delivery limit does to a poison message](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html).

Measured: [MassTransit retry and redelivery with a poison message](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html) (handler calls, error queue headers, and what happens without the delayed-exchange plugin).

Correction, 24 December 2026: the parking code first checked for an open dead letter and then inserted. If a replay finished between the two, the message stayed parked and nobody replayed it. The check and the insert are now one statement with a row lock.

Redis Streams has no built-in dead-letter queue: [what that looks like, measured](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

A message that fails before the handler runs, in the deserializer: [a Kafka poison message in .NET, measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
