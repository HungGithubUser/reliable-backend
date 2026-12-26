# The outbox pattern in .NET: complete code, tested by breaking it

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-15
- Updated: 2026-12-26
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html
- Summary: One C# file with EF Core, PostgreSQL and Kafka that you can run now: the table, the relay, the consumer, and what happens when Kafka or the process stops.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/en.html), .NET backend engineer, available for part-time work and fixed-price reviews · 15 December 2026 (rewritten 25 December 2026: [what changed](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#corrections)) · 11 minutes to read, plus the code

**Save the order and its message in one database transaction. A background relay then sends the message to Kafka and marks the row as sent.** If the process or Kafka stops, no message is lost. A message can arrive twice, so the consumer skips every message id it has already seen.

**This page is for you if** you have a .NET service with EF Core and PostgreSQL, it publishes to Kafka without a messaging framework, and you have to build the outbox this week. All the code is here: [one file](https://hunggithubuser.github.io/reliable-backend/blog/code/outbox.cs) that you start with [three commands](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#run), and then [break on purpose](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#testing).

[![A request writes a row in orders and a row in outbox in one transaction. A relay sends the row to Kafka, then marks it. The consumer saves the message id together with its own change. A crash before the commit leaves neither row. While Kafka is down the rows wait. A crash before the mark sends the same message again, and the consumer skips it.](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-flow.svg)](https://hunggithubuser.github.io/reliable-backend/blog/img/outbox-flow.svg)

Left: the normal path. Right: what happens when something stops.

## Build it, or use one that exists?

| Your situation | My advice |
|---|---|
| You already use Wolverine, MassTransit or NServiceBus | Turn on the outbox they ship. Without it, a MassTransit `Publish` [can hang while RabbitMQ is down](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-rabbitmq-publish-broker-outage-dotnet.html). With Wolverine on RabbitMQ, [turn on publisher confirms too](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html#publisher-confirms): they are off by default, and without them a broker failure can lose messages. The price: a save can hang while the broker is frozen. |
| Your team already runs Kafka Connect | [Debezium is usually the better relay](https://hunggithubuser.github.io/reliable-backend/blog/outbox-polling-vs-debezium-dotnet.html). |
| You use the Kafka or RabbitMQ client directly | Build a small one: this page. For RabbitMQ, keep the table and the relay's lock, and publish [with confirms](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-publisher-confirms-dotnet.html). |
| Nothing outside the database needs the change, or a lost message now and then is fine (an analytics ping) | You need no outbox. |

## Why you cannot just save and publish

```csharp
await db.SaveChangesAsync(ct);
await producer.ProduceAsync("orders", message, ct);
```

1. **The process stops between the two lines,** or Kafka is down. The order exists, and nobody else ever hears about it.
2. **You publish first, then save.** Now the save can fail, and other services act on an order that does not exist.
3. **You add a retry.** Kafka had the message, but its answer got lost, so the retry sends it again. Without a check, the customer is charged twice.

Kafka and PostgreSQL share no transaction, so no order of these two lines is safe. The outbox prevents the first two bugs, and [step 4](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html#consumer) makes the third one harmless. In the [interactive simulator](https://hunggithubuser.github.io/reliable-backend/blog/outbox-explainer.html) you can cause each of them yourself.

## Run it first

You need Docker and the .NET 10 SDK. Download [outbox.cs](https://hunggithubuser.github.io/reliable-backend/blog/code/outbox.cs), or copy the four blocks below into one file, in this order. There is no project file: [.NET 10 runs a single C# file](https://learn.microsoft.com/en-us/dotnet/core/sdk/file-based-apps), and the first lines name the packages.

```bash
docker run -d --name outbox-db -p 5432:5432 -e POSTGRES_PASSWORD=postgres postgres:17-alpine
docker run -d --name outbox-kafka -p 9092:9092 apache/kafka:3.9.1
dotnet run outbox.cs
```

In a second terminal, place an order, then pay for it with the id you get back:

```bash
curl -X POST "http://localhost:5000/orders?amount=10"
curl -X POST "http://localhost:5000/orders/PASTE-THE-ID/pay"
```

The first terminal then shows `Applied OrderPlaced` and `Applied OrderPaid`. A warning or two at the first start is normal: Kafka creates the topic when the first message arrives. To clean up: `docker rm -f outbox-db outbox-kafka`.

## Step 1: the table

This is the start of the file: packages, set-up and the tables.

```csharp
#:sdk Microsoft.NET.Sdk.Web
#:package Npgsql.EntityFrameworkCore.PostgreSQL@10.0.3
#:package Confluent.Kafka@2.16.0
#:property PublishAot=false

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning).AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create("Host=localhost;Username=postgres;Password=postgres"));
builder.Services.AddDbContext<ShopDb>((services, options) => options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
builder.Services.AddHostedService<OutboxRelay>();
builder.Services.AddHostedService<OrderStatusConsumer>();   // in real life: another service, with its own database
var app = builder.Build();

// Created at start-up to keep this sample in one file. In your service, use a migration.
await using (var create = app.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
    create table if not exists orders (
        id      uuid    primary key,
        amount  numeric not null,
        status  text    not null
    );
    create table if not exists outbox (
        seq          bigint generated always as identity primary key,  -- the order in which the relay sends
        id           uuid        not null unique,                      -- the message id: consumers skip an id they have seen
        order_id     uuid        not null,                             -- the Kafka key: keeps one order's messages in order
        type         text        not null,
        payload      jsonb       not null,
        created_at   timestamptz not null default now(),
        published_at timestamptz null
    );
    create index if not exists outbox_unpublished on outbox (seq) where published_at is null;

    -- the consumer's tables
    create table if not exists processed_messages (
        consumer   text not null,
        message_id uuid not null,
        primary key (consumer, message_id)
    );
    create table if not exists order_status (
        order_id uuid primary key,
        status   text not null,
        messages int  not null                                         -- how many messages were applied
    );
    """)) await create.ExecuteNonQueryAsync();
```

- **The relay sends in the order of `seq`, not of `created_at`.** `created_at` is the start time of the transaction, so two messages saved together have the same one. A version 7 UUID does not help: it is random within one millisecond. In a test, that order [swapped messages of one transaction](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OutboxOrderTests.cs).
- **The partial index** keeps the relay's query fast, however many sent rows pile up.

## Step 2: write the order and its message together

Add the outbox row to the same `DbContext` as the change, and call `SaveChangesAsync` once: [one call is one transaction](https://learn.microsoft.com/en-us/ef/core/saving/transactions).

```csharp
app.MapPost("/orders", async (decimal amount, ShopDb db) =>
{
    var order = new Order { Id = Guid.CreateVersion7(), Amount = amount, Status = "Placed" };
    db.Orders.Add(order);
    db.Outbox.Add(OutboxMessage.For(order.Id, "OrderPlaced", new { order.Id, order.Amount }));
    await db.SaveChangesAsync();                 // one call, one transaction: both rows or none
    return Results.Created($"/orders/{order.Id}", order.Id);
});

app.MapPost("/orders/{id:guid}/pay", async (Guid id, ShopDb db) =>
{
    if (await db.Orders.FindAsync(id) is not { } order) return Results.NotFound();
    if (order.Status == "Paid") return Results.NoContent();
    order.Status = "Paid";
    db.Outbox.Add(OutboxMessage.For(id, "OrderPaid", new { id }));
    try { await db.SaveChangesAsync(); }
    catch (DbUpdateConcurrencyException) { return Results.Conflict(); }   // someone else changed this order first
    return Results.NoContent();
});

app.Run();

[Table("orders")]
class Order
{
    [Column("id")] public Guid Id { get; set; }
    [Column("amount")] public decimal Amount { get; set; }
    [Column("status")] public string Status { get; set; } = "";
    [Timestamp] public uint Version { get; set; }   // PostgreSQL's xmin column: the second of two concurrent saves fails
}

[Table("outbox")]
class OutboxMessage
{
    [Key, Column("seq")] public long Seq { get; set; }   // the key must be seq, not id: EF Core inserts in key order
    [Column("id")] public Guid Id { get; set; }
    [Column("order_id")] public Guid OrderId { get; set; }
    [Column("type")] public string Type { get; set; } = "";
    [Column("payload", TypeName = "jsonb")] public string Payload { get; set; } = "";

    public static OutboxMessage For(Guid orderId, string type, object payload) =>
        new() { Id = Guid.CreateVersion7(), OrderId = orderId, Type = type, Payload = JsonSerializer.Serialize(payload) };
}

class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
}
```

### Three traps with EF Core

- **Make `seq` the primary key.** EF Core inserts the rows of one `SaveChanges` in key order, not in the order you added them. With a version 7 UUID as the key, 193 to 200 of 200 saves with 5 rows each were numbered in the wrong order; with `seq`, none ([the test](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/EfConcurrency.Tests/OutboxRowOrderTests.cs), EF Core 10 on PostgreSQL 17).
- **Keep the `[Timestamp]` line.** On a `uint` property, Npgsql's EF Core provider (10.0.3 here) [maps it to `xmin`](https://www.npgsql.org/efcore/modeling/concurrency.html), a hidden column that PostgreSQL changes at every update. So the table needs no extra column, and the second of two concurrent saves of one order fails. In a test, 8 requests at once tried to pay the same order, 200 orders per run. Without this line, 198 to 200 orders got more than one "paid" message, each with its own id, so the consumer cannot see that they are duplicates. With it, none did (six runs each). It only guards orders that the save itself changes: if you add a message without changing the order, nothing is checked.
- **`EnableRetryOnFailure` with your own transaction** can write a message for an order that does not exist: [how to retry it safely](https://hunggithubuser.github.io/reliable-backend/blog/ef-core-retry-strategy-transaction-outbox-dotnet.html). It retries [the errors that Npgsql calls transient](https://hunggithubuser.github.io/reliable-backend/blog/npgsql-transient-errors-retries-dotnet.html), such as a deadlock.

Without EF Core, nothing checks for two changes at once. If a change updates an existing order, run that `update` first and insert its message after it. A second change then waits for the first one, and `seq` follows the order of the changes. Send both statements in one `NpgsqlTransaction`, as [reliable-orders](https://github.com/HungGithubUser/reliable-orders) does, the sample service behind most tests on this page.

## Step 3: the relay

It reads the rows that are not sent yet, sends them one by one, and marks them. Every instance of your service runs one, but only one works at a time.

```csharp
class OutboxRelay(NpgsqlDataSource db, ILogger<OutboxRelay> log) : BackgroundService
{
    readonly IProducer<string, string> producer = new ProducerBuilder<string, string>(new ProducerConfig
    {
        BootstrapServers = "localhost:9092",
        Acks = Acks.All,            // wait for all in-sync replicas
        EnableIdempotence = true,   // the broker drops the producer's own retries
        MessageTimeoutMs = 30_000,  // default 5 minutes; the transaction below stays open while a publish hangs
        LingerMs = 0,               // each message is awaited, so don't wait 5 ms for a second one
    }).Build();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var pause = TimeSpan.FromMilliseconds(200);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var sent = await PublishBatchAsync(ct);
                pause = TimeSpan.FromMilliseconds(200);
                if (sent > 0) continue;                  // there may be more: go on at once
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Outbox relay: {Error}. Next try in {Pause}", ex.Message, pause);
                await Task.Delay(pause, ct);
                pause = TimeSpan.FromSeconds(Math.Min(pause.TotalSeconds * 2, 10));
                continue;
            }
            await Task.Delay(pause, ct);                 // nothing to send
        }
    }

    async Task<int> PublishBatchAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // One relay at a time. The lock ends with the transaction. 42: any number that nothing else in this database locks.
        // The tcp settings end it after about 30 s if this machine vanishes; with Linux defaults that takes about 2 hours.
        // The last one ends it after 5 minutes if this app freezes. It also replaces a limit on the server that is too short for a batch.
        await using var getLock = new NpgsqlCommand("""
            select pg_try_advisory_xact_lock(42),
                   set_config('tcp_keepalives_idle', '10', true), set_config('tcp_keepalives_interval', '5', true),
                   set_config('tcp_keepalives_count', '4', true), set_config('tcp_user_timeout', '30000', true),
                   set_config('idle_in_transaction_session_timeout', '5min', true)
            """, conn, tx);
        if (await getLock.ExecuteScalarAsync(ct) is not true) return 0;

        var batch = new List<(long Seq, Message<string, string> Message)>();
        await using (var select = new NpgsqlCommand(
            "select seq, id, order_id, type, payload::text from outbox where published_at is null order by seq limit 100", conn, tx))
        await using (var row = await select.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct))
                batch.Add((row.GetInt64(0), new Message<string, string>
                {
                    Key = row.GetGuid(2).ToString(),     // same order, same partition
                    Value = row.GetString(4),
                    Headers = new Headers
                    {
                        { "message-id", Encoding.UTF8.GetBytes(row.GetGuid(1).ToString()) },
                        { "type", Encoding.UTF8.GetBytes(row.GetString(3)) },
                    },
                }));

        var sent = new List<long>();
        Exception? failure = null;
        try
        {
            foreach (var (seq, message) in batch)
            {
                await producer.ProduceAsync("orders", message, ct);
                sent.Add(seq);
            }
        }
        catch (Exception ex) { failure = ex; }   // also when the app stops. Later messages must not overtake this one

        if (sent.Count > 0)
        {
            await using var mark = new NpgsqlCommand("update outbox set published_at = now() where seq = any($1)", conn, tx);
            mark.Parameters.Add(new NpgsqlParameter { Value = sent.ToArray() });
            await mark.ExecuteNonQueryAsync(CancellationToken.None);   // not ct: a stop must not undo the marks
            await tx.CommitAsync(CancellationToken.None);              // a crash before this line sends the batch again
        }
        return failure is null ? sent.Count : throw failure;
    }

    public override void Dispose() { producer.Dispose(); base.Dispose(); }
}
```

- **One relay at a time.** Two instances, or one rolling deploy, already give you two relays, and they could send two messages of one order in the wrong order. So a relay first asks for `pg_try_advisory_xact_lock`, and skips the batch if another one has it. All advisory locks in a database share the same numbers. If something else holds yours, such as a [leader election](https://hunggithubuser.github.io/reliable-backend/blog/postgresql-advisory-lock-leader-election-dotnet.html), this relay sends nothing and logs nothing.
- **A time limit on that lock.** If the machine that holds it vanishes without closing its connection, PostgreSQL keeps the lock for about two hours with Linux defaults, and nothing is sent. With the four `tcp` settings, which the repo's relay uses too, another replica took over after about 31 seconds in the repo's test ([VanishedRelayTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/VanishedRelayTests.cs)). Behind PgBouncer they only watch the pooler, so set its own TCP settings too.
- **A time limit on one batch.** While the relay waits for Kafka, its transaction is open and idle. Some servers end such a session after a few seconds, with [`idle_in_transaction_session_timeout`](https://www.postgresql.org/docs/17/runtime-config-client.html#GUC-IDLE-IN-TRANSACTION-SESSION-TIMEOUT). With a limit of 5 seconds and a batch that needed about 10, the relay without its own limit sent the same messages again and again, and marked none. The fifth setting gives this transaction its own limit of 5 minutes. Do not switch the limit off: a relay that freezes would keep the lock, stop the other relays and keep `VACUUM` from cleaning up. If your batches can take longer than 5 minutes, make them smaller.
- **Stop at the first failure.** If message 3 of 10 fails, 1 and 2 are marked, and 4 to 10 wait. Otherwise "paid" could arrive before "placed".
- **Mark after sending, never before.** A crash in between sends the message again. The other way round, it would be lost.
- **A normal stop still marks what was sent.** So the last two calls do not take `ct`. When I stopped the app in the middle of 100 messages, only the last one was sent twice. With a frozen database, the app ended after 30 seconds, .NET's default `ShutdownTimeout`. The batch then goes out again, and nothing is lost (6 runs each).
- **Ask for unsent rows, never for rows newer than the last one.** A row gets its number at the insert, but others see it only after the commit. A relay that asks for newer rows [skips the ones that commit late](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html).
- **Catch exceptions inside the loop.** Since .NET 6, one that escapes a `BackgroundService` [stops the whole host](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling) by default.

### Producer settings

`Acks.All` waits only for the replicas that are in sync at that moment. Set `min.insync.replicas` to 2 on a topic with 3 replicas: [the default is 1](https://kafka.apache.org/39/generated/topic_config.html), so one broker's copy can be enough to mark the row as sent. With only 2 replicas, losing one broker stops publishing to its partitions.

When `ProduceAsync` times out, [the message may still be in the topic](https://hunggithubuser.github.io/reliable-backend/blog/kafka-produceasync-frozen-broker-timeout-duplicate-dotnet.html). This relay leaves the row unmarked and sends it again, and the consumer in step 4 skips the second copy.

With idempotence on, a rare error can be fatal, and that producer [cannot send any more](https://github.com/confluentinc/librdkafka/blob/v2.16.0/INTRODUCTION.md#fatal-producer-errors). This sample then fails on every pass until a restart. To recover without one, build a new producer. [The exception does not show that the error is fatal](https://hunggithubuser.github.io/reliable-backend/blog/kafka-producer-retry-duplicates-reordering-idempotence-dotnet.html#fatal): only the error handler does.

## Step 4: a consumer that skips duplicates

The outbox sends every message **at least** once. So the consumer saves the message id **in the same transaction** as its own change, and commits its Kafka offset only after that.

```csharp
class OrderStatusConsumer(NpgsqlDataSource db, ILogger<OrderStatusConsumer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // On .NET 8 or 9, start with "await Task.Yield();": Consume blocks, and the app would never finish starting.
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = "localhost:9092",
            GroupId = "order-status",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,                    // commit only after the work is saved
        }).Build();
        try
        {
            consumer.Subscribe("orders");
            while (!ct.IsCancellationRequested)
            {
                ConsumeResult<string, string>? message = null;
                try
                {
                    message = consumer.Consume(ct);
                    await ApplyOnceAsync(message.Message, ct);
                    consumer.Commit(message);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Consumer: {Error}. Trying again", ex.Message);
                    if (message is not null && consumer.Assignment.Contains(message.TopicPartition))
                        consumer.Seek(message.TopicPartitionOffset);   // read the same message again, never skip it
                    await Task.Delay(1_000, ct);
                }
            }
        }
        finally { consumer.Close(); }   // leave the group now, so that another instance takes over at once
    }

    async Task ApplyOnceAsync(Message<string, string> message, CancellationToken ct)
    {
        var id = Guid.Parse(Encoding.UTF8.GetString(message.Headers.GetLastBytes("message-id")));
        var type = Encoding.UTF8.GetString(message.Headers.GetLastBytes("type"));

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using var claim = new NpgsqlCommand(
            "insert into processed_messages (consumer, message_id) values ('order-status', $1) on conflict do nothing", conn, tx);
        claim.Parameters.Add(new NpgsqlParameter { Value = id });
        if (await claim.ExecuteNonQueryAsync(ct) == 0)
        {
            log.LogInformation("Skipped a duplicate: {Type} {Id}", type, id);
            return;
        }

        await using var apply = new NpgsqlCommand("""
            insert into order_status (order_id, status, messages) values ($1, $2, 1)
            on conflict (order_id) do update set status = excluded.status, messages = order_status.messages + 1
            """, conn, tx);
        apply.Parameters.Add(new NpgsqlParameter { Value = Guid.Parse(message.Key) });
        apply.Parameters.Add(new NpgsqlParameter { Value = type });
        await apply.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);                        // the claim and the work: both or none
        log.LogInformation("Applied {Type} {Id}", type, id);
    }
}
```

**Keep the `finally` with `Close()`.** When one of two instances was stopped, the other one applied the next message after 2 to 3 seconds. Without `Close()` it took 45 to 49 seconds, because Kafka waited for the stopped one (three runs each).

The code is for .NET 10. In a project on .NET 8 or 9, make `await Task.Yield();` the first line of the consumer's `ExecuteAsync`. Without it, `Consume` [keeps the whole app from starting](https://hunggithubuser.github.io/reliable-backend/blog/backgroundservice-consumer-exceptions-shutdown-dotnet.html#blocking-before-the-first-await-no-longer-blocks).

If you use MassTransit, its EF Core inbox does this job, but [it needs a retry for two copies that arrive at the same time](https://hunggithubuser.github.io/reliable-backend/blog/masstransit-ef-core-inbox-concurrent-duplicates-dotnet.html).

A crash at any point then means "read it again", never "lost". If the consumer calls something outside its database, such as a payment service, it needs more than this: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html).

## Now break it: what the tests did

Mocks hide exactly the failures an outbox exists for. So a script ran the file above against real PostgreSQL and Kafka and broke things on purpose. Three rounds in Docker on one machine, on 25 December 2026, all with the same result. Each order has two messages, "placed" and "paid", and must end with both applied once, in that order.

| What was done | What happened, in every round |
|---|---|
| 50 orders placed and paid | 100 messages applied once |
| Kafka frozen, 20 more orders saved, then the process killed (`kill -9`) before it could send them | All 40 messages were applied after the restart |
| Kafka frozen for more than 40 seconds, 50 more orders meanwhile | Every request succeeded and 100 rows waited. All were applied after Kafka came back. One of them had been sent twice, and was skipped. |
| All 240 rows marked as unsent, as after a crash between send and mark | All were sent again, and the consumer skipped them all |
| Process killed (`kill -9`) while the relay worked through 3,000 rows | Nothing was lost. After the restart, 53 to 80 messages were sent a second time and skipped. |
| Two instances, 100 orders on each at the same time | 400 messages applied once, each order in the right order |
| A server that ends idle transactions after 5 seconds, and a batch of 100 that needs about 10 (26 December) | 100 messages sent and applied once. Without the relay's own limit: none marked after 40 seconds, and each one sent five times in the end |
| The relay frozen in the middle of a batch, with a second one running (26 December) | The second one took over after about 5 minutes. Without the limit, it was still waiting after more than 7 minutes, when the test ended |

Two of them take you a minute. Freeze Kafka, place an order, and wake Kafka up:

```bash
docker pause outbox-kafka
curl -X POST "http://localhost:5000/orders?amount=10"
docker unpause outbox-kafka
```

The order is accepted at once, and `Applied OrderPlaced` appears when Kafka is back. Now do what a crash before the mark does, and watch `Skipped a duplicate` appear:

```bash
docker exec outbox-db psql -U postgres -c "update outbox set published_at = null"
```

For your own service, write these as automated tests with [Testcontainers](https://dotnet.testcontainers.org/): [how to freeze a broker in a test](https://hunggithubuser.github.io/reliable-backend/blog/testing-distributed-failure-testcontainers.html). The repo has them: `dotnet test tests/Orders.Tests` starts PostgreSQL and Kafka itself. In CI these tests run as two parallel jobs of 8 to 11 minutes.

## Four mistakes that still lose or swap messages

If you already have an outbox, check it for these:

| What the relay does | What goes wrong | Tested in |
|---|---|---|
| Marks a row as processed when the publish failed | A failure that happened once loses the message | [publish failures](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) |
| Asks for rows newer than the last id it published | A row that commits late is never published | [commit order](https://hunggithubuser.github.io/reliable-backend/blog/outbox-commit-order-postgresql.html) |
| Orders by `created_at` | Events of one transaction can be swapped | [OutboxOrderTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/OutboxOrderTests.cs) |
| Runs on several instances with only `SKIP LOCKED` | Events of one order can be published out of order | [RelayConcurrencyTests.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayConcurrencyTests.cs) (order kept with the lock) |

## How fast is this relay? Measured

The repo's relay drained a backlog of 10,000 outbox rows into a real Kafka broker with `acks=all`, in six runs on GitHub's machines (4 virtual processors), each setting twice per run. Kafka and PostgreSQL ran in containers on the same machine, so the network round trip was well under a millisecond ([RelayThroughputBenchmark.cs](https://github.com/HungGithubUser/reliable-orders/blob/main/tests/Orders.Tests/RelayThroughputBenchmark.cs)):

| Relay | linger.ms | Throughput |
|---|---|---|
| Await every message | 5 (librdkafka default) | 176–189 msg/s |
| Await every message, as above | 0 | 2,400–5,400 msg/s |
| Pipelined, batch of 100 | 5 | 10,200–12,800 msg/s |
| Pipelined, batch of 500 | 5 | 28,500–42,000 msg/s |

- **Keep `LingerMs = 0`.** Otherwise librdkafka waits 5 ms for a second message that never comes. That one line was more than 10 times faster and changes nothing about ordering ([the details](https://hunggithubuser.github.io/reliable-backend/blog/kafka-outbox-relay-linger-ms-dotnet.html)).
- **Pipelining is faster again, but it can reorder after an outage.** It queues the whole batch and then awaits all delivery reports. If Kafka is unreachable for longer than `message.timeout.ms`, message N of an order can time out while N+1 still gets through. Use it when one relay is too slow and your consumers check a version per order.
- **Polling adds about half its interval:** at 200 ms, the median row waits about 100 ms. PostgreSQL `LISTEN/NOTIFY` brings that down to about 1 ms, but it makes your commits wait for each other: [polling vs LISTEN/NOTIFY, measured](https://hunggithubuser.github.io/reliable-backend/blog/outbox-listen-notify-dotnet.html). Start with polling if you are not sure.

## Before it goes to production

The file above is complete, but small. Add these:

- [ ]  **A plan for a message that can never be sent,** such as one that is too large. The relay above retries it forever, and every row behind it waits. [Stop, or retry and park](https://hunggithubuser.github.io/reliable-backend/blog/outbox-publish-failure-strategies-dotnet.html) compares the choices.

- [ ]  **The same for the consumer:** a message it can never apply blocks its partition. See [retries, backoff and dead letters](https://hunggithubuser.github.io/reliable-backend/blog/retries-dead-letters-dotnet.html), or for RabbitMQ [how to set up a dead-letter queue](https://hunggithubuser.github.io/reliable-backend/blog/rabbitmq-dead-letter-queue-dotnet.html).

- [ ]  **An alert on the oldest unsent row.** It fires when this gives more than a few minutes:

  ```sql
  select now() - min(created_at) as oldest_unsent from outbox where published_at is null;
  ```

- [ ]  **Clean up sent rows** on a schedule. The repo's [OutboxCleanup](https://github.com/HungGithubUser/reliable-orders/blob/main/src/Orders.Api/Messaging/OutboxCleanup.cs) deletes rows sent more than 7 days ago in batches of 1,000, and never touches unsent rows. Keep the consumer's message ids [longer than the oldest message that can still come back](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html#how-long-do-you-keep-processed-ids), from Kafka, from this outbox or from a dead letter. To delete them by age, add `processed_at timestamptz not null default now()` to `processed_messages`.

- [ ]  **Create the topic yourself,** with 3 replicas and `min.insync.replicas` of 2. The sample lets Kafka create it on first use.

- [ ]  **Nothing else calls the broker inside a request.** Search the code for `ProduceAsync`.

A larger version, event-sourced, with parking, dead letters, cleanup, metrics and all tests: **[github.com/HungGithubUser/reliable-orders](https://github.com/HungGithubUser/reliable-orders)**.

*I offer reliability reviews and part-time backend work for .NET teams. More at [hunggithubuser.github.io](https://hunggithubuser.github.io/).*

Related: [Wolverine's durable outbox delivered 200 of 200 through a RabbitMQ outage](https://hunggithubuser.github.io/reliable-backend/blog/wolverine-durable-outbox-rabbitmq-outage-dotnet.html), and what its Inline and Buffered modes lost.

Correction, 26 December 2026: on a server with a short `idle_in_transaction_session_timeout`, a slow batch was sent again and again and never marked. The consumer skipped the copies, and nothing was lost. The relay now sets its own limit of 5 minutes. If you copied it before, copy its first query again.

Correction, 25 December 2026: a normal stop, such as a deploy, in the middle of a batch undid the marks, so every message of that batch that was already sent went out again. The consumer skipped them, and nothing was lost. If you copied the relay before, copy the end of `PublishBatchAsync` again, from `catch` on: changing only the two tokens does not help.

Rewritten, 25 December 2026: the samples were shortened parts of reliable-orders; they are now one complete file with EF Core. Its relay marks the messages that did go out before a failure; the earlier sample sent those again.

Correction, 23 December 2026: the relay query was `order by created_at, id`, which can swap events written in one transaction; the table now has a `seq` identity column and the relay orders by it. The producer settings now include `MessageTimeoutMs`: without it, a publish to an unreachable broker hangs for 5 minutes with the relay's transaction open.

Second correction, 23 December 2026: the throughput table was first measured on a PostgreSQL started by Testcontainers for .NET, which turns off `fsync`, `full_page_writes` and `synchronous_commit` by default. The table now has a new measurement with all three on. The settings changed little: in the same session, only the pipelined relay with batches of 100 was clearly slower with them on. All numbers were lower than in the first version because the machine was busier. Since then the table was replaced once more: it now shows the six runs on GitHub's machines.

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
