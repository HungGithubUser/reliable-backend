# A message keeps failing in .NET: retry it, park it, replay it safely

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html
- Summary: One Kafka message blocks your .NET consumer, or the dead-letter queue is full: which errors to retry, when to park, how to replay in order. One C# file.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 (rewritten 25 December 2026: [what changed](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#corrections)) · 16 minutes to read, plus the code

**First ask whether the database still answers. If it does not, wait: the message is fine, so do not park it. If it does, try the message a few times, then move it to a dead-letter table and go on with the next one. Hold back later messages of the same order. After the fix, replay them in order.**

**This page is for you if** one bad message blocks your .NET consumer right now ([start here](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#blocked)), or your dead-letter queue is full and nobody knows what to do with it ([start here](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#full)). To build it properly, take [one C# file](https://hunggithubuser.github.io/reliable-backend/blog/code/retries.cs), start it with [three commands](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#run), and break it on purpose.

[![A message fails. If the database does not answer, wait without a limit, keep polling Kafka and park nothing. If it answers, try broken data once, an unknown error 3 times, and a timeout or deadlock 10 times. Then park the message and alert its owner. Other orders go on. Later messages of the same order are parked behind it. A person fixes the cause or skips the message, and then this order is replayed in order.](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-or-park.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-or-park.svg)

The numbers of tries are the ones in the example. Change them to fit your system.

## Your queue is blocked now: four steps

These commands are for Kafka in the example's container. Use your own broker, group and topic names.

**1. Find the message.** A partition is stuck when `LAG` grows and `CURRENT-OFFSET` stays the same. That offset is the message to look at, **if your error log shows the same one**. If the log shows a lower offset, your consumer commits before the work is done, as Confluent.Kafka does by default. Then use the offset from the log in step 2, and leave out step 4: any restart skips the bad message, and step 4 would skip a healthy one.

```bash
docker exec retries-kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --describe --group order-service
```

**2. Save it before you do anything else.** Kafka deletes it when the topic's retention time ends. Here the partition is 0 and the offset is 17:

```bash
docker exec retries-kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server localhost:9092 --topic orders --partition 0 --offset 17 --max-messages 1 --property print.key=true --property print.headers=true > message-17.txt
```

**3. Decide whose fault it is.** Read the error in your log. If the database or an API is down, repair that and skip nothing. If other messages of the same type fail too, you probably have a bug or a bad deployment: roll back. Only when this one message is the problem, go on.

**4. Step over it.** Stop every instance of the consumer first: the tool refuses to move a group that is running. Then move this one partition forward by one message, and start the consumer again.

```bash
docker exec retries-kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --group order-service --topic orders:0 --reset-offsets --shift-by 1 --execute
```

It must print `NEW-OFFSET` 18, one more than the message you saved. If it answers that assignments can only be reset when the group is inactive, nothing has moved: a consumer is still running, or one was killed less than a minute ago. **Once it has worked, do not run it again:** each run skips one more message. If you are not sure, look at `CURRENT-OFFSET` with the command of step 1. If the offset went too far, set it back with `--to-offset 18` instead of `--shift-by 1`.

You now owe somebody that message. Later messages of the same order are applied without it, so check that order by hand. The rest of this page shows how to avoid doing this by hand.

On another broker: [RabbitMQ](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html), [MassTransit](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-poison-message-retry-redelivery-rabbitmq-dotnet.html). Azure Service Bus moves a message to its dead-letter queue by itself, [after 10 deliveries by default](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-dead-letter-queues), and never cleans that queue up.

## Run the example and break it

You need Docker and the .NET 10 SDK. Put [retries.cs](https://hunggithubuser.github.io/reliable-backend/blog/code/retries.cs) into a new, empty folder. There is no project file: [.NET 10 runs a single C# file](https://learn.microsoft.com/en-us/dotnet/core/sdk/file-based-apps). If the folder has a project file, `dotnet run` starts that project instead.

```bash
docker run -d --name retries-db -p 5432:5432 -e POSTGRES_PASSWORD=postgres postgres:17-alpine
docker run -d --name retries-kafka -p 9092:9092 apache/kafka:3.9.1
dotnet run retries.cs
```

In a second terminal, place order A. Then change it twice. The first change comes from a producer that sends the amount as text, `"20"`, and the consumer cannot read that. Then place order B:

```bash
curl -X POST "http://localhost:5000/demo/A/placed?amount=10"
curl -X POST "http://localhost:5000/demo/A/changed?amount=20&asText=true"
curl -X POST "http://localhost:5000/demo/A/changed?amount=30"
curl -X POST "http://localhost:5000/demo/B/placed?amount=10"
```

After a few seconds, the first terminal shows what happened to each:

```text
Applied A, offset 0
Parked A, offset 1: The JSON value could not be converted to Handler+OrderEvent. Path: $.amount ...
Parked behind an open dead letter: A, offset 2
Applied B, offset 3
```

Order B did not wait. The change to 30 did, because it belongs to the same order. **Look at what is parked, and try a replay before you fix anything:**

```bash
curl "http://localhost:5000/dead-letters"
curl -X POST "http://localhost:5000/dead-letters/replay?key=A"
```

The replay answers `"replayed":0` and changes nothing. Now fix the bug. Stop the program with Ctrl+C. In the class `Handler`, replace `new() { PropertyNameCaseInsensitive = true }` with `JsonSerializerOptions.Web`, which also reads numbers that were sent as text. Start it again and replay:

```bash
curl -X POST "http://localhost:5000/dead-letters/replay?key=A"
docker exec retries-db psql -U postgres -c "select * from orders order by id"
```

Order A has the amount 30: both changes were applied, in the right order.

**Now an outage.** Stop the database and send an order:

```bash
docker stop retries-db
curl -X POST "http://localhost:5000/demo/C/placed?amount=10"
```

The log says `Database down`, again and again. Leave it for a while, and then start the database:

```bash
docker start retries-db
```

Within about half a minute the log says `Applied C`. Nothing was parked. To clean up: `docker rm -f retries-db retries-kafka`.

**The start of the file: set-up, tables and endpoints**

```csharp
#:sdk Microsoft.NET.Sdk.Web
#:package Npgsql@10.0.3
#:package Confluent.Kafka@2.16.0
#:property PublishAot=false

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddSimpleConsole(o => o.SingleLine = true).AddFilter("Microsoft", LogLevel.Warning);
// 5 seconds per query, so that a frozen database becomes an error. The keepalives free a lock when its machine vanishes.
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create("Host=localhost;Username=postgres;Password=postgres;Timeout=5;Command Timeout=5;" +
    "Options=-c tcp_keepalives_idle=10 -c tcp_keepalives_interval=5 -c tcp_keepalives_count=4 -c tcp_user_timeout=30000"));
builder.Services.AddSingleton<Inbox>();
builder.Services.AddHostedService<OrderConsumer>();
var app = builder.Build();

// Created at start-up to keep this sample in one file. In your service, use a migration.
await using (var create = app.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
    create table if not exists orders (id text primary key, amount numeric not null);

    create table if not exists processed_messages (message_id text primary key);

    create table if not exists dead_letters (
        seq         bigint generated always as identity primary key,  -- the order in which they were parked
        message_id  text        not null unique,                      -- the same message is parked only once
        key         text        not null,                             -- the Kafka key: here, the order id
        payload     bytea       not null,                             -- the exact bytes, also when they are not text
        headers     text        not null,
        topic       text        not null,
        partition   int         not null,
        "offset"    bigint      not null,
        failed      boolean     not null,                             -- false: it only waits behind one that failed
        error       text        not null,
        parked_at   timestamptz not null default now(),
        resolved_at timestamptz null,                                 -- null: still open
        resolution  text        null                                  -- 'replayed' or 'skipped'
    );
    create index if not exists dead_letters_open on dead_letters using hash (key) where resolved_at is null;
    create index if not exists dead_letters_failed on dead_letters (parked_at) where failed and resolved_at is null;
    """)) await create.ExecuteNonQueryAsync();

app.MapGet("/dead-letters", (Inbox inbox, CancellationToken ct) => inbox.OpenAsync(ct));
app.MapPost("/dead-letters/replay", (string? key, Inbox inbox, CancellationToken ct) => inbox.ReplayAsync(key, ct));
app.MapPost("/dead-letters/skip", (string id, Inbox inbox, CancellationToken ct) => inbox.SkipAsync(id, ct));

// Only for playing: sends one message. amount=oops makes broken JSON, asText=true sends the number as text.
var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = "localhost:9092", LingerMs = 0 }).Build();
app.MapPost("/demo/{order}/{type}", async (string order, string type, string amount, bool? asText) =>
{
    var value = $$"""{"type":"{{type}}","orderId":"{{order}}","amount":{{(asText == true ? $"\"{amount}\"" : amount)}}}""";
    var headers = new Headers { { "message-id", Encoding.UTF8.GetBytes(Guid.CreateVersion7().ToString()) } };
    await producer.ProduceAsync("orders", new Message<string, string> { Key = order, Value = value, Headers = headers });
    return value;
});

app.Run();
```

## Which errors to retry

Retry an error only if a later attempt can work without anybody changing anything. That gives three groups, and a fourth case that is not about the message at all:

| What failed | Examples | Tries |
|---|---|---|
| The data is wrong | broken JSON, an unknown type, a missing value, HTTP 400, 401, 403, 404 or 422 | 1 |
| You do not know | any other exception: usually a bug, sometimes two messages that raced each other | 3, within a second |
| It may work later | a timeout, a deadlock, a dropped connection, HTTP 408, 429, 502, 503 or 504 | 10, over one to two minutes |
| The database does not answer | a restart, a failover, a wrong password | no limit, and never parked |

All of this is in one small class, below your handler:

```csharp
static class Handler   // your code goes here
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    // Without JsonRequired, a missing amount would silently become 0.
    record OrderEvent([property: JsonRequired] string Type, [property: JsonRequired] string OrderId, [property: JsonRequired] decimal Amount);

    public static async Task HandleAsync(Incoming message, NpgsqlConnection conn, CancellationToken ct)
    {
        var e = JsonSerializer.Deserialize<OrderEvent>(message.Payload, Json) ?? throw new JsonException("the payload is null");
        if (e.OrderId is null) throw new JsonException("the orderId is null");   // JsonRequired lets a null through
        var sql = e.Type switch
        {
            "placed" => "insert into orders (id, amount) values ($1, $2)",
            "changed" => "update orders set amount = $2 where id = $1",
            _ => throw new NotSupportedException($"unknown type '{e.Type}'"),
        };
        if (await conn.Sql(sql, e.OrderId, e.Amount).ExecuteNonQueryAsync(ct) == 0)
            throw new InvalidOperationException($"order {e.OrderId} does not exist");
    }
}

static class Failure
{
    // How often to try a message that fails while the database is up.
    public static int TriesFor(Exception error) => error switch
    {
        JsonException or FormatException or NotSupportedException => 1,                  // it will never work
        PostgresException { SqlState: ['2', '2', ..] or "23502" or "23514" } => 1,       // the data itself is wrong
        PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => 10,          // statement_timeout on the server
        NpgsqlException { IsTransient: true } or TimeoutException => 10,                 // deadlock, dropped connection, timeout
        HttpRequestException { StatusCode: null } => 10,                                 // no answer at all
        HttpRequestException { StatusCode: { } status } => (int)status is 408 or 429 or 502 or 503 or 504 ? 10 : 1,
        { InnerException: { } inner } => TriesFor(inner),                                // EF Core and HttpClient wrap errors
        _ => 3,                                                                          // unknown: probably a bug, maybe a race
    };

    // 0.2 s, 0.4 s, 0.8 s ... up to 30 s, minus a random part of up to a half.
    public static TimeSpan Wait(int failures) =>
        TimeSpan.FromSeconds(Math.Min(0.2 * Math.Pow(2, Math.Min(failures, 20) - 1), 30) * (1 - Random.Shared.NextDouble() / 2));
}
```

- **Npgsql already knows** which PostgreSQL errors are temporary: use `IsTransient` instead of your own list. It leaves out `statement_timeout`, so that one is added. More: [Npgsql transient errors](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html).
- **Look inside.** EF Core wraps a database error in `DbUpdateException`, and an `HttpClient` timeout is a `TaskCanceledException` with a `TimeoutException` inside.
- **Polly has its own exceptions.** If your handler uses it, add `TimeoutRejectedException` and `BrokenCircuitException` to the group with 10 tries. [Polly's timeout is not a `TimeoutException`](https://learn.microsoft.com/dotnet/core/resilience/http-resilience#add-custom-resilience-handlers).
- **HTTP 500 is only tried once here.** It is as often a bug as a short problem. Move it for an API that you know.
- **If the API answers 429 with `Retry-After`,** wait at least that long. The example does not read this header.

## How long to wait, and how to wait without losing the partition

Double the wait after each failure, and stop doubling at a limit. The example goes 0.2, 0.4, 0.8 seconds and so on, up to 30. Without a limit, sixteen doublings are more than 3 hours, and your consumer still sleeps long after the database is back.

**Take off a random part.** If fifty instances lose the same database, they all fail at the same moment, and without it they all come back at the same moment too. AWS shows the effect in [a simulation](https://aws.amazon.com/blogs/architecture/exponential-backoff-and-jitter/).

**Do not just sleep.** Kafka takes the partition away when a consumer has not called `Consume` for 5 minutes (`max.poll.interval.ms`), and an outage can last longer than that. So the example pauses its partitions and keeps calling `Consume` while it waits. In a test with that limit set to 40 seconds and the database frozen for 2 minutes, the example kept its partition in 3 of 3 rounds. The same file with `Thread.Sleep` instead lost it in 3 of 3, and got its message a second time. [What else can go wrong there](https://hunggithubuser.github.io/reliable-backend/blog/kafka-max-poll-interval-slow-handler-dotnet.html).

```csharp
class OrderConsumer(Inbox inbox, ILogger<OrderConsumer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // On .NET 8 or 9, start with "await Task.Yield();": Consume blocks, and the app would never finish starting.
        await CreateTopicAsync();
        using var consumer = new ConsumerBuilder<string?, byte[]?>(new ConsumerConfig   // raw bytes: Consume itself cannot fail on a bad payload
        {
            BootstrapServers = "localhost:9092",
            GroupId = "order-service",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,                       // commit only when a message is applied or parked
        }).Build();
        try
        {
            consumer.Subscribe("orders");
            while (!ct.IsCancellationRequested)
            {
                ConsumeResult<string?, byte[]?> result;
                try { result = consumer.Consume(ct); }
                catch (ConsumeException ex) when (!ex.Error.IsFatal)
                {
                    log.LogWarning("Kafka: {Error}", ex.Error.Reason);
                    await Task.Delay(1_000, ct);
                    continue;
                }
                if (!await FinishAsync(consumer, result, ct)) continue;
                try { consumer.Commit(result); }
                catch (KafkaException ex) when (!ex.Error.IsFatal)
                {
                    log.LogWarning("Commit failed: {Error}", ex.Error.Reason);   // the message can come again, and is then skipped
                }
            }
        }
        finally { consumer.Close(); }                       // leave the group now, so that another instance takes over at once
    }

    // True when the message is applied or parked. False when the partition has moved to another instance.
    async Task<bool> FinishAsync(IConsumer<string?, byte[]?> consumer, ConsumeResult<string?, byte[]?> result, CancellationToken ct)
    {
        var message = Incoming.From(result);
        for (int failures = 1, tries = 1; ; failures++)
        {
            try
            {
                log.LogInformation("{What} {Order}, offset {Offset}", await inbox.ReceiveAsync(message, ct), message.Key, message.Offset);
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var wait = Failure.Wait(failures);
                if (!await inbox.DatabaseAnswersAsync(ct))
                    log.LogWarning("Database down, offset {Offset} waits {Wait:0.0} s", message.Offset, wait.TotalSeconds);
                else if (tries++ >= Failure.TriesFor(ex) && await inbox.TryParkAsync(message, ex.Message, ct))
                    return true;
                else
                    log.LogWarning("Offset {Offset} failed: {Error} Next try in {Wait:0.0} s", message.Offset, ex.Message, wait.TotalSeconds);

                if (!KeepPolling(consumer, result.TopicPartition, wait, ct)) return false;
            }
        }
    }

    // Waits, but keeps calling Consume. Otherwise Kafka gives the partition away after max.poll.interval.ms, 5 minutes.
    static bool KeepPolling(IConsumer<string?, byte[]?> consumer, TopicPartition partition, TimeSpan wait, CancellationToken ct)
    {
        for (var end = DateTime.UtcNow + wait; DateTime.UtcNow < end;)
        {
            ct.ThrowIfCancellationRequested();
            consumer.Pause(consumer.Assignment);            // again each time: a partition may have been added
            try
            {
                if (consumer.Consume(TimeSpan.FromMilliseconds(100)) is { } early) consumer.Seek(early.TopicPartitionOffset);   // read it again later
            }
            catch (ConsumeException ex) when (!ex.Error.IsFatal) { Thread.Sleep(100); }
        }
        consumer.Resume(consumer.Assignment);
        return consumer.Assignment.Contains(partition);
    }

    static async Task CreateTopicAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = "localhost:9092" }).Build();
        try { await admin.CreateTopicsAsync([new TopicSpecification { Name = "orders", NumPartitions = 1, ReplicationFactor = 1 }]); }
        catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists)) { }
    }
}
```

- **It reads raw bytes.** With a JSON or Avro deserializer in the consumer, a bad payload fails inside `Consume`. The raw bytes are then only in `ConsumeException.ConsumerRecord`, and the `catch` above would log the error and skip the message.
- **It commits the offset only after the message is applied or parked.** A crash in between brings the message back, and its id is already known: [idempotent consumers](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html). More about [which offset to commit](https://hunggithubuser.github.io/reliable-backend/blog/kafka-consumer-offset-commit-dotnet.html).
- **While one message waits, all partitions of this instance wait.** That is simple, and right for a database outage. If slow single messages are normal for you, [work on several keys at once](https://hunggithubuser.github.io/reliable-backend/blog/kafka-parallel-consumer-dotnet.html).

## When to stop trying

### Count tries only while the database answers

After each failure the example sends `select 1`. No answer means an outage, and then nothing counts. With PostgreSQL stopped for a minute while 100 orders arrived, all 100 were applied afterwards and none was parked, in 3 of 3 rounds.

The other side matters as much. A query that is too slow for this one message also ends in a timeout, and "wait until the outage is over" would then block the partition for ever. Here the database answers, so the tries count. In a test, one message could never get its row lock. It was parked after 10 tries, and the 20 orders behind it were done about two minutes after the start. Until then they had to wait.

**If your handler needs an API, check that API in the same place.** As it stands, the file only knows about the database. When the API is down, it tries each message up to 10 times and then parks it, although the message is fine. I stopped an API for 200 seconds, three times. Each time 2 or 3 of the 40 orders were parked and needed a replay.

The example stops parking after 20 failed messages in 10 minutes (next section), but that does not help here. Ten tries take about a minute, so one instance never gets to 20 in that time. In one run of 26 minutes, 25 healthy messages were parked.

**The fix:** add this to the class `OrderConsumer`, with the health address of your API:

```csharp
static readonly HttpClient Api = new() { Timeout = TimeSpan.FromSeconds(2) };

static async Task<bool> ApiAnswersAsync(CancellationToken ct)
{
    try { using var answer = await Api.GetAsync("http://localhost:7000/health", ct); return answer.IsSuccessStatusCode; }
    catch (Exception) when (!ct.IsCancellationRequested) { return false; }
}
```

Then change the condition in `FinishAsync` to `if (!await inbox.DatabaseAnswersAsync(ct) || !await ApiAnswersAsync(ct))`, and the text "Database down" in the log line below it. With this check, the same test parked nothing in 3 of 3 rounds. It does not help if the health address answers while the real call fails.

### Stop parking when everything fails

A bad deployment makes every message fail. Then "park it and go on" moves your whole topic into the dead-letter table. So the example counts: **after 20 open failures in 10 minutes it stops parking and waits,** with a critical log line.

In a test, a bug made 200 of 200 orders fail. The example parked 20 and left 180 in Kafka. After the fix and a restart, the 180 were applied without any extra work, and one replay did the other 20. Without the limit, all 200 were in the dead-letter table.

This has a price: with 20 really bad messages in 10 minutes, the good ones behind them wait too, until a person looks or the 10 minutes pass. After that it can park up to 20 more, so answer the alert. Choose the number from your own traffic. If one stopped partition is worse for you than a full table, leave the check out.

### Retries multiply, so retry in one place only

Service A calls B, and B calls C. A and B each retry 3 times. When C is down, one request becomes 4 × 4 = 16 calls to C. In a consumer, let the consumer retry the whole message, and turn retries off below it: in `HttpClient`, and EF Core's `EnableRetryOnFailure`.

If you use a framework, look up its default first. NServiceBus tries a message [24 times](https://docs.particular.net/nservicebus/recoverability/) on one instance. With a standard HTTP handler inside, which makes up to 4 calls, that is up to 96 calls for one message.

## Park and replay without mixing up the order

A dead-letter table is a place to wait, not a place to forget. Kafka has none, so your consumer writes it. Here it is a table in the same database as the orders: you can search it with SQL, and a replay can change the order and close the dead letter in one transaction. A dead-letter topic is the better choice when many teams share one tool for it, or when the consumer has no database.

### A plain dead-letter queue can give you wrong data

Order A is changed to 20, and that message fails. The change to 30 arrives and is applied. Two days later you replay the first one, and the order is back at 20. Nothing fails, and no log shows it.

I tested this with 200 such orders, with the limit of 20 above switched off. With a plain dead-letter table, **all 200 ended at 20, the old amount**. With the example, all 200 ended at 30. Three rounds, the same result each time. The plain table is the same file without the check for an earlier dead letter.

So the example parks every later message of an order behind the first one that failed. Other orders go on. If your messages do not depend on each other, such as emails, you do not need this. If every message carries the full state and a version, you can [skip the older one](https://hunggithubuser.github.io/reliable-backend/blog/kafka-ordering-dotnet.html#version) instead.

```csharp
class Inbox(NpgsqlDataSource db, ILogger<Inbox> log)
{
    const int MaxParked = 20;   // still open, from the last 10 minutes. More is not a bad message, but a bug or a bad deployment.

    public async Task<string> ReceiveAsync(Incoming m, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockKeyAsync(conn, m.Key, ct);
        // A skipped message stays skipped, also if you empty processed_messages to build your tables again.
        if (await conn.Sql("""
            select 1 from processed_messages where message_id = $1
            union all select 1 from dead_letters where message_id = $1 and resolution = 'skipped'
            """, m.Id).ExecuteScalarAsync(ct) is not null)
            return "Skipped a duplicate for";

        var behind = await conn.Sql("select 1 from dead_letters where key = $1 and resolved_at is null limit 1", m.Key).ExecuteScalarAsync(ct) is not null;
        if (behind)
            await InsertDeadLetterAsync(conn, m, failed: false, "waits for an earlier message of this key", ct);
        else
        {
            await Handler.HandleAsync(m, conn, ct);
            await conn.Sql("insert into processed_messages values ($1)", m.Id).ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);                          // the change and the message id, both or none
        return behind ? "Parked behind an open dead letter:" : "Applied";
    }

    // False: not parked, so the caller has to wait and try again.
    public async Task<bool> TryParkAsync(Incoming m, string error, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await LockKeyAsync(conn, m.Key, ct);
            if (await conn.Sql("select 1 from processed_messages where message_id = $1", m.Id).ExecuteScalarAsync(ct) is not null)
                return true;                               // another instance has applied it in the meantime
            if (await conn.Sql("select count(*) from dead_letters where failed and resolved_at is null and parked_at > now() - interval '10 minutes'").ExecuteScalarAsync(ct) is >= (long)MaxParked)
            {
                log.LogCritical("{Max} messages parked within 10 minutes. Parking has stopped: look for a bug or a bad deployment", MaxParked);
                return false;
            }
            await InsertDeadLetterAsync(conn, m, failed: true, error, ct);
            await tx.CommitAsync(ct);
            log.LogError("Parked {Order}, offset {Offset}: {Error}", m.Key, m.Offset, error);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError("Could not park offset {Offset}: {Error}", m.Offset, ex.Message);
            return false;
        }
    }

    public async Task<bool> DatabaseAnswersAsync(CancellationToken ct)
    {
        try { await using var ping = db.CreateCommand("select 1"); await ping.ExecuteScalarAsync(ct); return true; }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    // One key, or all keys. Each key in order, and it stops at the first message that still fails.
    public async Task<object> ReplayAsync(string? key, CancellationToken ct)
    {
        var keys = new List<string>();
        await using (var select = db.CreateCommand("select key from dead_letters where resolved_at is null and ($1::text is null or key = $1) group by key order by min(seq)"))
        {
            select.Parameters.Add(new NpgsqlParameter { Value = (object?)key ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            await using var row = await select.ExecuteReaderAsync(ct);
            while (await row.ReadAsync(ct)) keys.Add(row.GetString(0));
        }
        var replayed = 0;
        var stillFailing = new Dictionary<string, string>();
        foreach (var k in keys)
        {
            try { while (await ReplayNextAsync(k, ct)) replayed++; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { stillFailing[k] = ex.Message; }
        }
        return new { replayed, stillFailing };
    }

    async Task<bool> ReplayNextAsync(string key, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockKeyAsync(conn, key, ct);                 // the consumer cannot park or apply for this key meanwhile
        Incoming m;
        await using (var row = await conn.Sql("""
            select message_id, key, payload, headers, topic, partition, "offset" from dead_letters
            where key = $1 and resolved_at is null   -- in the order of Kafka, also if an older message was parked later
            order by min(seq) over (partition by topic, partition), "offset" limit 1
            """, key).ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;    // nothing open any more
            m = new Incoming(row.GetString(0), row.GetString(1), row.GetFieldValue<byte[]>(2), row.GetString(3), row.GetString(4), row.GetInt32(5), row.GetInt64(6));
        }
        await Handler.HandleAsync(m, conn, ct);
        await ResolveAsync(conn, m.Id, "replayed", ct);
        await tx.CommitAsync(ct);                          // the change and the mark, both or none: safe to stop or run twice
        return true;
    }

    public async Task<string> SkipAsync(string id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (await conn.Sql("select key from dead_letters where message_id = $1", id).ExecuteScalarAsync(ct) is not string key) return "not found";
        await LockKeyAsync(conn, key, ct);
        var done = await ResolveAsync(conn, id, "skipped", ct);
        await tx.CommitAsync(ct);
        return done ? "skipped" : "already resolved";
    }

    static async Task<bool> ResolveAsync(NpgsqlConnection conn, string id, string how, CancellationToken ct) =>
        await conn.Sql("""
            with done as (update dead_letters set resolved_at = now(), resolution = $2 where message_id = $1 and resolved_at is null returning message_id)
            insert into processed_messages select message_id from done
            """, id, how).ExecuteNonQueryAsync(ct) == 1;

    static async Task InsertDeadLetterAsync(NpgsqlConnection conn, Incoming m, bool failed, string error, CancellationToken ct)
    {
        // Replayed before, and now it fails again: it gets a new row, so that you see it again. A skipped message stays closed.
        await conn.Sql("delete from dead_letters where message_id = $1 and resolution = 'replayed'", m.Id).ExecuteNonQueryAsync(ct);
        await conn.Sql("""
            insert into dead_letters (message_id, key, payload, headers, topic, partition, "offset", failed, error)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9) on conflict (message_id) do nothing
            """, m.Id, m.Key, m.Payload, m.Headers, m.Topic, m.Partition, m.Offset, failed, Incoming.Clean(error)).ExecuteNonQueryAsync(ct);
    }

    // One transaction at a time per key, until it commits. The consumer and a replay use the same lock.
    static Task LockKeyAsync(NpgsqlConnection conn, string key, CancellationToken ct) =>
        conn.Sql("select pg_advisory_xact_lock(hashtextextended($1, 0))", key).ExecuteNonQueryAsync(ct);

    public async Task<object> OpenAsync(CancellationToken ct)
    {
        await using var select = db.CreateCommand("""
            select message_id, key, failed, error, left(encode(payload, 'escape'), 200), parked_at
            from dead_letters where resolved_at is null order by seq limit 100
            """);
        await using var row = await select.ExecuteReaderAsync(ct);
        var open = new List<object>();
        while (await row.ReadAsync(ct))
            open.Add(new { id = row.GetString(0), key = row.GetString(1), failed = row.GetBoolean(2), error = row.GetString(3), payload = row.GetString(4), parkedAt = row.GetDateTime(5) });
        return open;
    }
}

record Incoming(string Id, string Key, byte[] Payload, string Headers, string Topic, int Partition, long Offset)
{
    public static Incoming From(ConsumeResult<string?, byte[]?> r)
    {
        var place = $"{r.Topic}/{r.Partition.Value}/{r.Offset.Value}";
        var id = r.Message.Headers.TryGetLastBytes("message-id", out var bytes) && bytes is { Length: > 0 and <= 200 } ? Text(bytes) : place;
        var headers = string.Join('\n', r.Message.Headers.Select(h => $"{h.Key}: {Text(h.GetValueBytes() ?? [])}"));
        return new Incoming(id, Clean(r.Message.Key ?? place), r.Message.Value ?? [], Clean(headers), r.Topic, r.Partition.Value, r.Offset.Value);
    }

    static string Text(byte[] bytes) => Clean(Encoding.UTF8.GetString(bytes));
    public static string Clean(string text) => text.Replace('\0', '\uFFFD');   // PostgreSQL refuses a NUL character in text
}

static class SqlExtensions
{
    public static NpgsqlCommand Sql(this NpgsqlConnection conn, string sql, params object[] values)
    {
        var command = new NpgsqlCommand(sql, conn);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value });
        return command;
    }
}
```

- **One lock per order.** The consumer and the replay take the same lock. So a message can never be parked behind an order just as the replay reports it as done. The lock also makes it safe to look for the message id first and to save it last. If you take the lock out, [insert the id first](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#processed-messages), or two copies at the same moment can both run your handler.
- **One consumer group per database.** The ids are saved without a consumer name. A second consumer group with this code in the same database skips every message that the first one has handled, and so loses it. Give each group its own database, or its own schema with `Search Path` in the connection string.
- **The replay stops at the first message that still fails,** and goes on with the next order. It never jumps over one.
- **The replay may stop or run twice.** The change and the mark "replayed" are one transaction.
- **A replayed message can be parked again.** Say you empty `orders` and `processed_messages` and read the topic again from the start, to build your data again. A message that failed the first time may fail again. It then gets a new row, so you see it and can replay it in order. If the old row just stayed closed, nobody would notice.
- **Before you empty the tables, replay or skip every open dead letter.** If you cannot, because the bug is not fixed yet, wait with the next replay until the consumer has read everything again (`LAG` is 0). The older messages of that order are then parked too, and the replay applies all of them in the order of Kafka. If you replay too early, the messages that are not read yet are applied after newer ones.
- **A change that arrives before its order blocks the replay.** This can happen when the two come from different topics. The change is parked first, the order behind it, and each replay stops at the change. This file cannot turn them around: skip the change, replay the order, and then make the change by hand. The [replay in reliable-orders](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/DeadLetterReplayer.cs) does it by itself: it applies the parked `OrderPlaced` first.
- **To drop a message for good,** call `/dead-letters/skip?id=...` and then replay the key. The skipped id is remembered, so a second copy from Kafka does nothing. This is also true after you empty `processed_messages`, as long as the skipped row stays in `dead_letters`.
- **The payload is stored as bytes.** PostgreSQL refuses a NUL character in text, and then the parking itself would fail for ever.
- **Every retry and every replay runs your handler again.** When I froze an API for 200 seconds, one message reached it up to 11 times. If your handler calls a payment API, it must [send the same key each time](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#downstream-keys), or the customer can pay twice. The API may forget the key after a day or so: before a later replay, check whether the payment was made.

Put your admin login in front of the three dead-letter endpoints, and remove the `/demo` one. The example has no login.

## Your dead-letter queue is already full

**Do not replay everything at once.** If later messages were not held back, newer changes have been applied already, and an old message can overwrite them. And check whether your queue deletes messages: a Kafka topic does so after 7 days by default. If yes, copy them first.

1. **Stop the inflow.** If new messages still arrive with one error, fix that error first.

2. **Group them.** Thousands of messages usually have a few causes:

   ```sql
   select left(error, 60) as error, count(*), min(parked_at) as first, max(parked_at) as last
   from dead_letters where resolved_at is null and failed
   group by 1 order by 2 desc;
   ```

3. **Ask the owner of the data about each group:** replay, skip, or repair by hand? An old "send a reminder" message should often not be sent any more. If a newer change to the same order has been applied, skip or repair. Then call `/dead-letters/skip?id=...` for each message that you skip or have repaired by hand: the next two steps replay every message that is still open.

4. **Fix one cause and replay one key.** Look at the result in the data, not only at the answer of the call.

5. **Then replay the rest.** Without `key`, the endpoint of the example goes through all of them, one by one.

6. **Delete what is done.** Payloads can hold personal data, so give resolved rows an end date, for example 30 days.

## What to alert on

"More than zero dead letters" is a good alert until the first day it stays above zero. After that it never fires again. Alert on age:

| Alert | What it tells you | A first value |
|---|---|---|
| Age of the oldest open dead letter | nobody has looked | one working day; less for payments |
| Consumer lag that grows, on any partition | an outage, a slow message, or parking has stopped | 10 minutes |
| The critical line "Parking has stopped" | a bug or a bad deployment | at once |
| New failed messages per hour | one cause that grows | twice your normal day |

The values are my starting points, not measurements. The first alert as a query:

```sql
select count(*) as open, now() - min(parked_at) as oldest from dead_letters where resolved_at is null;
```

Lag alone is not enough: a parked message is committed, so it does not count as lag. And every alert needs the name of a person or a team. Without one, the table is a log file.

## What the tests did

Retry code runs only when something breaks, so it is easy to ship it broken. A script ran this file against real PostgreSQL 17 and Kafka 3.9.1 in containers. Each test ran three times, with the same counts each time unless the table gives a range. In the two replay tests with 600 and 400 parked messages, the limit of 20 was switched off. All scripts and logs count messages; the machine was busy with other work, so I give no speeds.

| What was done | What happened |
|---|---|
| 10 strange messages: broken JSON, an empty body, a NUL character in the body and in the key, a key of 5,000 characters, no key, no id, an unknown type and others. 20 good orders behind them | All 10 were parked, and all 20 orders were applied |
| Replay of 600 messages before the fix | Nothing changed |
| Replay after the fix, killed with `kill -9` after 132 to 135 messages, then two replays at the same time | All 300 orders had each change once, in the right order |
| Replay of one order with 400 parked messages while 1,100 more arrived for it | All applied once, none out of order, nothing left parked |
| Seven messages were replayed and two were skipped. Then the orders and the processed ids were deleted, and the topic was read again from the start. The replayed ones failed again | All seven were open again, in the right order, and a second replay applied each one once. The two skipped ones stayed skipped |
| Messages without an amount, an order id or a type, and with `null` instead, with both serializer settings of this page | Each one was parked after one try, and no amount changed. The good messages were applied |
| The orders and the processed ids were deleted while two changes of an order were still parked. The topic was read again, and then the order was replayed | The order and its two changes were applied in the right order. When I replayed before the consumer had read everything, one change was applied too late |
| A second consumer group on the same database, started after the first | It skipped all 20 messages that the first one had applied. With its own database or its own schema, it applied all 120 |
| Kafka frozen for 70 seconds in the middle of 3,000 messages | All 3,000 applied once. In two of the three rounds one message came twice and was skipped |
| A second instance started while the first waited for a locked row | The partition moved to the second instance. All 53 messages were applied once, in the right order |
| Six partitions, two instances, 3,000 messages for 600 orders. The database was frozen for about two minutes, and one instance was killed during that time | All 3,000 applied once, in the right order. Two messages came twice and were skipped. Without the check of the message id, one or two were applied twice |
| An instance lost its network while it held the lock of an order. Then a second instance was started | PostgreSQL freed the lock after 31 to 39 seconds. The second instance applied the order 48 to 51 seconds after the cut |
| The same without the keepalive settings in the connection string | With an idle connection, the lock was still held after 10 minutes, when I stopped. With a query running, it was freed after 16 to 18 minutes |
| The four steps for [a blocked queue](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#blocked), on a consumer that retried for ever | The one message was skipped, and the order behind it was applied |

For your own service, start with three tests: a database that stops and comes back, a message that can never work, and a replay that is killed halfway. [How to write them with Testcontainers](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html).

## If your handler calls an API: timeouts, budgets, circuit breakers

If the consumer retries the message, the HTTP client below it should give up early. `AddStandardResilienceHandler` from `Microsoft.Extensions.Http.Resilience` 10 does the opposite by default: 10 seconds per attempt, 3 retries, 30 seconds in total. It also repeats a `POST`, so a payment whose answer was lost [can be made twice](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html).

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

- **The two retries are for calls outside a consumer.** If the consumer already retries the message, use a plain `HttpClient` with a short `Timeout`.
- **Attempt timeout:** a little more than the slowest normal answer (p99.9). **Total:** no more than your own caller waits.
- `DisableForUnsafeHttpMethods` stops the repeated `POST`. It is marked experimental: add `EXTEXP0001` to `NoWarn` in the project file.
- **A circuit breaker may never open.** The default one needs 100 calls in 30 seconds before it counts failures. Below about 3 calls a second it does nothing. Lower `MinimumThroughput` for a quiet client.
- **A retry budget** allows retries only for a small part of the calls. An API that always failed got 4,000 calls for 1,000 requests with 3 retries each, and 1,100 with a budget of 10%.

**A retry budget for Polly (30 lines)**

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
    ShouldHandle = args => ValueTask.FromResult(args.AttemptNumber < 3 && args.Outcome.Exception is { } ex && IsTransient(ex) && budget.TryWithdraw()),
})
```

For the count above, the floor (`minRetriesPerSecond`) was set to zero. Marc Brooker describes a similar limit in [Timeouts, retries, and backoff with jitter](https://aws.amazon.com/builders-library/timeouts-retries-and-backoff-with-jitter/). `Microsoft.Extensions.Http.Resilience` 11 has one built in, `o.Retry.UseBudgetedRetries()` (experimental, not tested here).

## Or use a retry topic

The example retries in place, so the partition waits. With a retry topic, a failed message moves to a second topic, waits there, and the partition goes on. Uber described the design in [2018](https://www.uber.com/us/en/blog/reliable-reprocessing/).

|  | Retry in place, then park | Retry topic |
|---|---|---|
| Order of one key | kept | lost: newer messages go first |
| While one message waits | the instance waits | the others go on |
| Good for | state: orders, balances, stock | single jobs: emails, webhooks |
| When the database is down | waits | moves every message to the retry topic |

[![Flow: messages that fail move from the main topic to a 1-minute retry topic, a 10-minute retry topic, then the dead-letter topic, and are replayed after the fix](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-topics.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/retry-topics.svg)

Each failure moves the message one step to the right. The main partition never waits.

**The core of a retry topic in C#, and five things to add**

Shortened from [a test with a real broker](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/KafkaConsumerRetry.Tests/Pipeline.cs). Both consumers run with `EnableAutoOffsetStore = false` and `AutoOffsetReset.Earliest`. With the default, `Latest`, a new retry consumer [skips what is already in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-auto-offset-reset-new-consumer-group-dotnet.html).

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

- **A limit.** When `failed-attempts` reaches it, publish to the dead-letter topic.
- **Idempotent handlers.** A crash between the publish and the commit publishes the message twice.
- **The original headers.** Copy them, or the message id is gone.
- **A failed publish.** `Seek` back to the message. Otherwise the next stored offset skips it.
- **Long waits.** `Thread.Sleep` must stay well below 5 minutes. For more, pause and keep polling, as in the example above.

## Checklist, and what this example does not do

- [ ]  Errors are sorted in one place. Broken data is tried once.
- [ ]  An outage never sends a message to the dead letters.
- [ ]  Every other retry has a limit, also for a message that is always too slow.
- [ ]  Waits grow, have an upper limit and a random part, and the consumer keeps polling.
- [ ]  Only one layer retries.
- [ ]  Parking stops when everything fails.
- [ ]  A dead letter has its bytes, key, headers, topic, partition, offset and error.
- [ ]  Later messages of the same key wait behind a parked one.
- [ ]  The replay is tested, also twice and killed halfway.
- [ ]  The oldest open dead letter has an alert, and the alert has an owner.

**What the example leaves out:**

- Its tests ran on one machine with one broker, and all but one of them with one partition. They count messages. They do not say how fast it is.
- It does not check an API that your handler needs. [Add that check yourself](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html#give-up).
- Not tested: several brokers, a slow network or one that loses packets, and a connection pooler such as PgBouncer in front of PostgreSQL.
- If the database is only overloaded, it still answers `select 1`. Healthy messages are then parked after 10 tries, and with one instance the limit of 20 is too slow to stop that. Replay them afterwards.
- A message without a `message-id` header gets its place in Kafka as its id. If the producer sends it twice, it is applied twice. If you create the topic again or move to a new cluster, the offsets start again, and new messages can be skipped as duplicates. Use a new topic name then, or let the producer send the header.
- If the message that fails is large or secret, the table now holds a copy of it.
- It has no clean-up job, no login and no metrics.

A larger service with an outbox and tests: **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**. It has its own [consumer](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OrderEventsConsumer.cs) and [replay](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/DeadLetterReplayer.cs). The page before this one in the series: [the outbox](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html), for the same problem on the sending side.

*I help teams make their .NET message processing reliable: reliability reviews and part-time backend work. More at [Reliable Backend](https://hunggithubuser.github.io/reliable-backend/).*

Measured: [what the RabbitMQ quorum delivery limit does to a poison message](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-quorum-queue-delivery-limit-dotnet.html).

Redis Streams has no built-in dead-letter queue: [what that looks like, measured](https://hunggithubuser.github.io/reliable-backend/blog/redis-streams-consumer-group-crash-xautoclaim-dotnet.html).

A message that fails before the handler runs, in the deserializer: [a Kafka poison message in .NET, measured](https://hunggithubuser.github.io/reliable-backend/blog/kafka-poison-message-deserialization-error-dotnet.html).

Corrected, 25 December 2026: a message without an amount set the amount of the order to 0. It is now parked after one try, like every message with a missing value. And if you emptied your tables while a dead letter was still open, the replay got stuck or ran in the wrong order. It now follows the order of Kafka. If you copied the file before, copy the `using` lines, the class `Handler` and the query in `ReplayNextAsync` again. Added: what to do with two consumers in one database, and when a change arrives before its order.

Corrected, 25 December 2026: if you emptied your tables and read the topic again, a message that had been replayed before and failed again was not parked, and nobody could see it. A skipped message could be applied after all. Both are fixed in two places of the class `Inbox`: at the start of `ReceiveAsync`, and in `InsertDeadLetterAsync`. If you copied the file before, copy these two again.

Added, 25 December 2026: a check for an API that is down, and tests with a stopped API, six partitions, and an instance that vanishes with a lock. Corrected: with the default settings of Confluent.Kafka, a blocked group shows the offset after the bad message. With one instance, the limit of 20 does not stop the parking of healthy messages when the database is overloaded. In the example with A, B and C, C gets 16 calls, not 64.

Rewritten, 25 December 2026: the samples were shortened parts of reliable-orders; they are now one complete file that you can run. New: the steps for a blocked queue and a full dead-letter queue, the limit on parking, and the tests. The earlier loop used `Task.Delay` for its waits. In an outage longer than 5 minutes such a loop loses its partition; the new one keeps polling.

Correction, 24 December 2026: the parking code first checked for an open dead letter and then inserted. If a replay finished between the two, the message stayed parked and nobody replayed it. The check and the insert are now one statement with a row lock. (The new file uses one lock per order for this.)

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
